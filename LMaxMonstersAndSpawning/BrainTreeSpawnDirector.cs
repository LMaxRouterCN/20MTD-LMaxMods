using System;
using System.Collections;
using System.Collections.Generic;
using flanne;
using flanne.Core;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 无尽模式「树后脑怪」导演：
    //   1. 盯住当前这局的 GameTimer，只在无尽地图（gameTimer.endless）且开局计时达到配置的起始时间后工作；
    //   2. 定时从玩家视野附近挑一棵还活着的树，把一只 BrainMonster 从对象池取出来；
    //   3. 生成位置放在树的背面（相对玩家方向），先把它的所有 SpriteRenderer 压到树的排序层级之下，
    //      关闭碰撞、冻结 AI、暂时改成 Untagged，沿二次贝塞尔曲线从树后绕到树侧边；
    //   4. 钻出完成后恢复排序、标签和碰撞，解冻 AI；血量 / 伤害 / 速度沿用本局 HordeSpawner 的无尽倍率；
    //   5. 对象池里的脑怪死亡时由原版 onDeath 自己 SetActive(false)，这里只按 activeInHierarchy 回收名额。
    // 2.0.3：本组件挂在环境模拟作用域内，房客副本世界整个作用域不激活；组件内部不再包含联机判断。
    public sealed class BrainTreeSpawnDirector : MonoBehaviour
    {
        // 选树范围：太近会在玩家脸上冒出来，太远则在镜头外没有“从树后钻出来”的观感
        private const float MinTreeDistance = 2.8f;
        private const float MaxTreeDistance = 14f;

        // 钻出路径的几何参数（以树心为原点、远离玩家的方向为 away）：
        // 起点藏在树冠背面，控制点绕向树侧，终点停在树冠侧前方，刚好从树后露出来
        private const float PathStartRadius = 0.55f;
        private const float PathControlRadius = 1.25f;
        private const float PathEndRadius = 1.9f;
        private const float PathSideAngleDegrees = 110f;
        private const float PathControlAngleDegrees = 55f;

        // 帧率无关的失败重试间隔（找不到树 / 场上满员 / 预制体尚未加载时用）
        private const float RetryIntervalSeconds = 0.25f;

        private float _startTimeSeconds = 300f;
        private float _intervalSeconds = 5f;
        private int _maxAlive = 50;
        private float _emergeDuration = 0.8f;
        // 说明：以上四项都是基础配置值；2.1.0 起实际的单次数量 / 间隔 / 同时在场上限由 SpawnTimeScaling 按 GameTimer 时间实时缩放。

        private GameTimer _trackedTimer;
        private ObjectPooler _trackedPooler;
        private HordeSpawner _trackedHorde;
        private float _nextSpawnTimer = -1f;
        private float _prefabRetryRealtime;

        private readonly List<GameObject> _spawned = new List<GameObject>();
        private readonly List<Health> _treeCandidates = new List<Health>();
        private bool _treeListBuilt;
        private Transform _lastTree;
        private bool _loggedFirstSpawn;

        internal void Configure(float startTimeSeconds, float intervalSeconds, int maxAlive, float emergeDuration)
        {
            _startTimeSeconds = Mathf.Max(0f, startTimeSeconds);
            _intervalSeconds = Mathf.Max(0.2f, intervalSeconds);
            _maxAlive = Mathf.Max(1, maxAlive);
            _emergeDuration = Mathf.Max(0.05f, emergeDuration);
        }

        // 2.0.3：模拟作用域被关闭（房客副本世界）时清理计时器/协程/已生成引用，重新启用后从干净状态开始
        private void OnDisable()
        {
            ResetRun();
        }

        private void Update()
        {
            try
            {
                GameTimer timer = GameTimer.SharedInstance;
                if (timer == null)
                {
                    if (_trackedTimer != null)
                    {
                        ResetRun();
                    }
                    return;
                }

                if (!ReferenceEquals(timer, _trackedTimer))
                {
                    ResetRun();
                    _trackedTimer = timer;
                }

                // 只有无尽模式地图才触发；普通地图保持原版行为
                if (!timer.endless)
                {
                    return;
                }
                // LMax的测试地图不运行树后脑怪导演（测试地图只保留莎布逃逸游走系统，由总导演单独驱动）。
                if (EndlessRunContext.IsTestMap())
                {
                    return;
                }

                PlayerController player = PlayerController.Instance;
                if (player == null)
                {
                    return;
                }

                // 预制体在进主菜单后才会随地图选择界面加载出来，找不到时低频重试，不卡帧
                if (!BrainPrefabCatalog.HasTemplate)
                {
                    if (Time.unscaledTime < _prefabRetryRealtime)
                    {
                        return;
                    }
                    _prefabRetryRealtime = Time.unscaledTime + 0.5f;
                    if (!BrainPrefabCatalog.TryAcquire())
                    {
                        return;
                    }
                }

                // 每局游戏场景都会重建 ObjectPooler，所以按实例判断是否需要把脑怪池注册进去
                ObjectPooler pooler = ObjectPooler.SharedInstance;
                if (pooler == null)
                {
                    return;
                }
                if (!ReferenceEquals(pooler, _trackedPooler))
                {
                    _trackedPooler = pooler;
                    // 池 key 用原版预制体名，初始 8 只、允许不够时自动扩容
                    pooler.AddObject(BrainPrefabCatalog.PoolKey, BrainPrefabCatalog.Template, 8, true);
                }

                if (_trackedHorde == null)
                {
                    _trackedHorde = UnityEngine.Object.FindObjectOfType<HordeSpawner>();
                }

                // 暂停（ESC / 升级菜单 / 慢动作归零）时不推进出怪，避免在菜单背后偷偷生成
                if (PauseController.isPaused || Time.timeScale <= 0f)
                {
                    return;
                }

                PruneSpawned();

                float now = timer.timer;
                if (now < _startTimeSeconds)
                {
                    return;
                }
                if (_nextSpawnTimer < _startTimeSeconds)
                {
                    _nextSpawnTimer = _startTimeSeconds;
                }
                if (now < _nextSpawnTimer)
                {
                    return;
                }

                // 2.1.0：树后脑怪也按游戏时间线性成长——单次数量、刷出频率（间隔缩短）、同时在场上限三项分别随 GameTimer 计时增加。
                int spawnAmount = SpawnTimeScaling.ScaleAmount(1, now);
                float spawnInterval = Mathf.Max(0.02f, SpawnTimeScaling.ScaleCooldown(_intervalSeconds, now));
                int maxAlive = SpawnTimeScaling.ScaleCap(_maxAlive, now);

                if (_spawned.Count >= maxAlive)
                {
                    // 满员时短间隔重试，有脑怪死掉后能尽快补下一只
                    _nextSpawnTimer = now + RetryIntervalSeconds;
                    return;
                }

                // 单次可能刷多只（随时间线性增长），但不超过当前时间下的在场上限；任意一只失败就停在本次，等下一个间隔再试。
                int spawnedCount = 0;
                for (int i = 0; i < spawnAmount && _spawned.Count < maxAlive; i++)
                {
                    if (!TrySpawnFromTree(player.transform, _trackedHorde, pooler))
                    {
                        break;
                    }
                    spawnedCount++;
                }
                _nextSpawnTimer = now + (spawnedCount > 0 ? spawnInterval : RetryIntervalSeconds);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] Update 失败: " + e);
            }
        }

        // 换局 / 回主菜单时清掉本局状态（也供 EndlessForestDirector 统一重置调用）：
        //   - 停掉还在钻树的协程；
        //   - 把本模组还活着的脑怪放回对象池（防止换局后留在场景里）；
        //   - 重置对象池、树木缓存和计时进度。
        internal void ResetRun()
        {
            StopAllCoroutines();
            for (int i = 0; i < _spawned.Count; i++)
            {
                GameObject go = _spawned[i];
                if (go != null && go.activeSelf)
                {
                    go.SetActive(false);
                }
            }
            _spawned.Clear();
            _treeCandidates.Clear();
            _treeListBuilt = false;
            _lastTree = null;
            _trackedTimer = null;
            _trackedPooler = null;
            _trackedHorde = null;
            _nextSpawnTimer = -1f;
            _loggedFirstSpawn = false;
        }

        // 只保留还在场景里激活的脑怪；死亡时原版会把对象 SetActive(false)，这里会自动释放名额
        private void PruneSpawned()
        {
            for (int i = _spawned.Count - 1; i >= 0; i--)
            {
                GameObject go = _spawned[i];
                if (go == null || !go.activeInHierarchy)
                {
                    _spawned.RemoveAt(i);
                }
            }
        }

        // 从玩家视野附近挑一棵活着的树；优先选不是上一次用的那棵，避免总从同一棵树里冒出
        private Transform PickTree(Transform player)
        {
            EnsureTreeCandidates();

            Vector3 playerPos = player.position;
            Camera cam = Camera.main;
            Transform visibleAny = null;
            int visibleAnyCount = 0;
            Transform visibleOther = null;
            int visibleOtherCount = 0;
            Transform nearest = null;
            float nearestSqr = float.MaxValue;

            for (int i = 0; i < _treeCandidates.Count; i++)
            {
                Health health = _treeCandidates[i];
                if (health == null || !health.gameObject.activeInHierarchy || health.isDead)
                {
                    continue;
                }

                Transform tr = health.transform;
                Vector3 treePos = tr.position;
                float dx = treePos.x - playerPos.x;
                float dy = treePos.y - playerPos.y;
                float sqr = dx * dx + dy * dy;
                if (sqr < MinTreeDistance * MinTreeDistance || sqr > MaxTreeDistance * MaxTreeDistance)
                {
                    continue;
                }
                if (sqr < nearestSqr)
                {
                    nearestSqr = sqr;
                    nearest = tr;
                }

                if (cam == null)
                {
                    continue;
                }
                Vector3 vp = cam.WorldToViewportPoint(treePos);
                bool onScreen = vp.z > 0f && vp.x > 0.05f && vp.x < 0.95f && vp.y > 0.05f && vp.y < 0.95f;
                if (!onScreen)
                {
                    continue;
                }

                // 蓄水池抽样：视野内任选，同时尽量避开上一次那棵树
                visibleAnyCount++;
                if (UnityEngine.Random.Range(0, visibleAnyCount) == 0)
                {
                    visibleAny = tr;
                }
                if (tr != _lastTree)
                {
                    visibleOtherCount++;
                    if (UnityEngine.Random.Range(0, visibleOtherCount) == 0)
                    {
                        visibleOther = tr;
                    }
                }
            }

            if (visibleOther != null)
            {
                return visibleOther;
            }
            if (visibleAny != null)
            {
                return visibleAny;
            }
            // 视野内恰好没有树时退回最近的一棵，保证出怪节奏不长时间中断
            return nearest;
        }

        // 树木缓存：优先从 EndlessTreeSystem 读取本局「静态树」槽位（树枝被砍后会在 Tile 轮转时补种新树，
        // 所以每次选树前刷新一次列表）；没有树系统实例时退回旧的全场景扫描兜底。
        // 行走的树不参与定时树后出怪——它们只在出现时一次性钻出 5 只脑怪。
        private void EnsureTreeCandidates()
        {
            EndlessTreeSystem treeSystem = EndlessTreeSystem.Instance;
            if (treeSystem != null && treeSystem.FillActiveStaticTrees(_treeCandidates))
            {
                _treeListBuilt = true;
                return;
            }

            if (_treeListBuilt && HasActiveCachedTree())
            {
                return;
            }
            RebuildTreeCandidates();
        }

        private bool HasActiveCachedTree()
        {
            for (int i = 0; i < _treeCandidates.Count; i++)
            {
                Health h = _treeCandidates[i];
                if (h != null && h.gameObject.activeInHierarchy && !h.isDead)
                {
                    return true;
                }
            }
            return false;
        }

        private void RebuildTreeCandidates()
        {
            _treeListBuilt = true;
            _treeCandidates.Clear();

            WorldScroller scroller = UnityEngine.Object.FindObjectOfType<WorldScroller>();
            if (scroller != null)
            {
                Health[] underMap = scroller.GetComponentsInChildren<Health>(true);
                for (int i = 0; i < underMap.Length; i++)
                {
                    Health h = underMap[i];
                    if (IsTreeHealth(h))
                    {
                        _treeCandidates.Add(h);
                    }
                }
            }
            if (HasActiveCachedTree())
            {
                return;
            }

            // 兜底：树被替换成 WalkingTree（或在别的根节点下）时，全场景找活着的树
            Health[] all = UnityEngine.Object.FindObjectsOfType<Health>();
            for (int i = 0; i < all.Length; i++)
            {
                Health h = all[i];
                if (IsTreeHealth(h))
                {
                    _treeCandidates.Add(h);
                }
            }
        }

        private static bool IsTreeHealth(Health health)
        {
            if (health == null)
            {
                return false;
            }
            string name = health.gameObject.name;
            // 兜底扫描只认静态树；行走的树由 EndlessTreeSystem 出现时单独释放脑怪
            return name.StartsWith("PF_TreeMonster", StringComparison.Ordinal);
        }

        // 从一棵树后面生成一只脑怪：
        // 取池对象 → 算树后起点/绕行控制点/树侧终点 → 隐藏渲染与碰撞 → 激活并应用本局倍率 → 启动钻出协程
        private bool TrySpawnFromTree(Transform player, HordeSpawner horde, ObjectPooler pooler)
        {
            Transform tree = PickTree(player);
            if (tree == null)
            {
                return false;
            }
            return TrySpawnFromTree(tree, player, horde, pooler);
        }

        // 指定树锚点生成一只脑怪（行走的树一次性释放配置数量（默认 15 只）脑怪时也复用这里的钻树动画与状态还原）
        internal bool TrySpawnFromTree(Transform tree, Transform player, HordeSpawner horde, ObjectPooler pooler)
        {
            if (tree == null || player == null || pooler == null)
            {
                return false;
            }

            Vector3 playerPos = player.position;
            Vector3 treePos = tree.position;
            Vector3 away = treePos - playerPos;
            away.z = 0f;
            if (away.sqrMagnitude < 0.0001f)
            {
                return false;
            }
            away.Normalize();

            // 随机选左/右侧绕出，避免所有脑怪都从同一侧冒出来
            float side = UnityEngine.Random.value < 0.5f ? -1f : 1f;
            Vector3 sideDir = Quaternion.Euler(0f, 0f, PathSideAngleDegrees * side) * away;
            Vector3 controlDir = Quaternion.Euler(0f, 0f, PathControlAngleDegrees * side) * away;
            Vector3 start = treePos + away * PathStartRadius;
            Vector3 control = treePos + controlDir * PathControlRadius;
            Vector3 end = treePos + sideDir * PathEndRadius;

            GameObject go = pooler.GetPooledObject(BrainPrefabCatalog.PoolKey);
            if (go == null)
            {
                return false;
            }

            Health health = go.GetComponent<Health>();
            AIComponent ai = go.GetComponent<AIComponent>();
            MoveComponent2D move = go.GetComponent<MoveComponent2D>();
            Rigidbody2D rb = go.GetComponent<Rigidbody2D>();
            BrainInstanceState state = go.GetComponent<BrainInstanceState>();
            if (state == null)
            {
                state = go.AddComponent<BrainInstanceState>();
            }
            state.Capture();

            if (health == null || ai == null)
            {
                Debug.LogWarning("[LMax的怪物和出怪] BrainMonster 缺少 Health 或 AIComponent，跳过本次生成");
                return false;
            }

            // 位置 / 刚体 / 速度全部归零，防止池里上一次死亡时的残留状态带过来
            go.transform.position = start;
            go.transform.rotation = Quaternion.identity;
            if (rb != null)
            {
                rb.position = start;
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }
            if (move != null)
            {
                move.vector = Vector2.zero;
            }

            // 血量沿用 HordeSpawner 的无尽倍率（在 SetActive 前设置，OnEnable 会把 HP 重置成 maxHP）
            float healthMul = horde != null ? horde.healthMultiplier : 1f;
            health.maxHP = Mathf.Max(1, Mathf.RoundToInt(BrainPrefabCatalog.BaseHealth * healthMul));

            // 钻出期间冻结 AI（AIController 的 FixedUpdate 遇到 frozen 会强制把移动向量清零）
            ai.frozen = true;

            // 钻出期间：角色碰撞关闭、标签改成 Untagged、全部 SpriteRenderer 压到树下面
            state.SetCollidersEnabled(false);
            SpriteRenderer treeRenderer = tree.GetComponent<SpriteRenderer>();
            if (treeRenderer == null)
            {
                treeRenderer = tree.GetComponentInChildren<SpriteRenderer>();
            }
            state.HideBehind(treeRenderer);
            state.TagUntagged();

            go.SetActive(true);

            // 首次激活会执行 AIComponent.Awake 把速度重置成 prefab 基础值，所以倍率必须在 SetActive 之后再写一次
            ai.frozen = true;
            if (horde != null)
            {
                ai.damageToPlayer = horde.enemyDamage;
                ai.maxMoveSpeed = ai.baseMaxMoveSpeed * horde.speedMultiplier;
                ai.acceleration = ai.baseAcceleration * horde.speedMultiplier;
            }
            if (rb != null)
            {
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }

            _spawned.Add(go);
            _lastTree = tree;

            if (!_loggedFirstSpawn)
            {
                _loggedFirstSpawn = true;
                Debug.Log("[LMax的怪物和出怪] 首只脑怪从树后钻出，树=" + tree.name
                    + "，血量倍率=" + healthMul + "，伤害=" + ai.damageToPlayer
                    + "，速度倍率=" + (horde != null ? horde.speedMultiplier : 1f));
            }

            StartCoroutine(EmergeRoutine(go, start, control, end, _emergeDuration));
            return true;
        }

        // 行走的树出现时释放脑怪用入口：自己补齐模板 / 对象池 / HordeSpawner 引用，
        // 不依赖定时导演本帧是否已经完成 Update 初始化。
        internal bool TrySpawnFromWalkingTree(Transform tree)
        {
            if (tree == null)
            {
                return false;
            }
            if (!BrainPrefabCatalog.HasTemplate && !BrainPrefabCatalog.TryAcquire())
            {
                return false;
            }
            ObjectPooler pooler = ObjectPooler.SharedInstance;
            if (pooler == null)
            {
                return false;
            }
            if (!ReferenceEquals(pooler, _trackedPooler))
            {
                _trackedPooler = pooler;
                pooler.AddObject(BrainPrefabCatalog.PoolKey, BrainPrefabCatalog.Template, 8, true);
            }
            if (_trackedHorde == null)
            {
                _trackedHorde = UnityEngine.Object.FindObjectOfType<HordeSpawner>();
            }
            PlayerController player = PlayerController.Instance;
            if (player == null)
            {
                return false;
            }
            return TrySpawnFromTree(tree, player.transform, _trackedHorde, pooler);
        }

        // 钻出协程：二次贝塞尔曲线 + smoothstep 缓动，走完后恢复外观/碰撞并解冻 AI
        private IEnumerator EmergeRoutine(GameObject go, Vector3 p0, Vector3 p1, Vector3 p2, float duration)
        {
            float elapsed = 0f;
            float d = Mathf.Max(0.05f, duration);
            while (elapsed < d)
            {
                if (go == null || !go.activeInHierarchy)
                {
                    yield break;
                }
                elapsed += Time.deltaTime;
                float k = Mathf.Clamp01(elapsed / d);
                // smoothstep：起止速度为 0，像从树后慢慢探出来再爬出去
                float t = k * k * (3f - 2f * k);
                float u = 1f - t;
                Vector3 pos = p0 * (u * u) + p1 * (2f * u * t) + p2 * (t * t);
                go.transform.position = pos;
                yield return null;
            }

            if (go == null || !go.activeInHierarchy)
            {
                yield break;
            }

            go.transform.position = p2;

            BrainInstanceState state = go.GetComponent<BrainInstanceState>();
            if (state != null)
            {
                state.RestoreLook();
                state.SetCollidersEnabled(true);
            }
            AIComponent ai = go.GetComponent<AIComponent>();
            if (ai != null)
            {
                ai.frozen = false;
            }
        }
    }

    // 池化脑怪的原始状态记录：
    //   - 第一次拿到池对象时记下原版 tag、各 SpriteRenderer 的排序层/顺序、各 Collider2D 的启用状态；
    //   - 每次钻出前由导演改为“树后隐藏态”，钻出结束由 RestoreLook 原样还原。
    // 该组件只挂在池对象上，不改预制体资产；对象跨局复用时 Capture 只执行一次。
    internal sealed class BrainInstanceState : MonoBehaviour
    {
        private bool _captured;
        private string _originalTag;
        private SpriteRenderer[] _renderers;
        private int[] _originalSortingOrders;
        private int[] _originalSortingLayerIds;
        private Collider2D[] _colliders;
        private bool[] _originalColliderEnabled;

        internal void Capture()
        {
            if (_captured)
            {
                return;
            }
            _originalTag = gameObject.tag;
            _renderers = GetComponentsInChildren<SpriteRenderer>(true);
            _originalSortingOrders = new int[_renderers.Length];
            _originalSortingLayerIds = new int[_renderers.Length];
            for (int i = 0; i < _renderers.Length; i++)
            {
                _originalSortingOrders[i] = _renderers[i].sortingOrder;
                _originalSortingLayerIds[i] = _renderers[i].sortingLayerID;
            }
            _colliders = GetComponentsInChildren<Collider2D>(true);
            _originalColliderEnabled = new bool[_colliders.Length];
            for (int i = 0; i < _colliders.Length; i++)
            {
                _originalColliderEnabled[i] = _colliders[i].enabled;
            }
            _captured = true;
        }

        // 把所有渲染器压到树的排序层级下面（比树低一级），这样整只脑怪会完全藏在树冠后面
        internal void HideBehind(SpriteRenderer treeRenderer)
        {
            if (!_captured)
            {
                Capture();
            }
            for (int i = 0; i < _renderers.Length; i++)
            {
                if (_renderers[i] == null)
                {
                    continue;
                }
                if (treeRenderer != null)
                {
                    _renderers[i].sortingLayerID = treeRenderer.sortingLayerID;
                    _renderers[i].sortingOrder = treeRenderer.sortingOrder - 1;
                }
                else
                {
                    _renderers[i].sortingOrder = _originalSortingOrders[i] - 1;
                }
            }
        }

        // 钻出期间改成 Untagged：避免自动索敌 / 随机索敌在它还没露头时把它当目标
        internal void TagUntagged()
        {
            if (!_captured)
            {
                Capture();
            }
            gameObject.tag = "Untagged";
        }

        internal void SetCollidersEnabled(bool enabled)
        {
            if (!_captured)
            {
                return;
            }
            for (int i = 0; i < _colliders.Length; i++)
            {
                if (_colliders[i] != null)
                {
                    // 启用时严格恢复每个碰撞体原本的启用状态
                    _colliders[i].enabled = enabled && _originalColliderEnabled[i];
                }
            }
        }

        internal void RestoreLook()
        {
            if (!_captured)
            {
                return;
            }
            gameObject.tag = _originalTag;
            for (int i = 0; i < _renderers.Length; i++)
            {
                if (_renderers[i] == null)
                {
                    continue;
                }
                _renderers[i].sortingOrder = _originalSortingOrders[i];
                _renderers[i].sortingLayerID = _originalSortingLayerIds[i];
            }
        }
    }
}