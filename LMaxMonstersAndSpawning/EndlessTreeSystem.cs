using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 森林·无尽的树系统（4 Tile × 9 槽位 = 36 棵树的无限刷新、行走的树、罗戈格）。
    //
    // 事实基准（UnityPy 核对）：
    //   - Endless_Forest 预制体 root → Tile0..Tile3，每块 Tile 下 9 棵 PF_TreeMonster，共 36 棵；
    //   - 原版 WorldScroller 不会生成/销毁树，只在玩家跨 Tile 边界时把其余 3 个 Tile transform 重新摆位；
    //   - 原版无尽地图没有 ForestMapRhogogSpawner，所以树事件由本系统自己接管。
    public sealed class EndlessTreeSystem : MonoBehaviour
    {
        internal static EndlessTreeSystem Instance;

        private sealed class TreeSlot
        {
            internal Transform Tile;
            internal Vector3 LocalPosition;
            internal Quaternion LocalRotation;
            internal Vector3 LocalScale;
            internal GameObject StaticRoot;      // 场景原始树对象（死亡/被转化后留作补种复用）
            internal GameObject CurrentStatic;   // 当前活着并占位的静态树
            internal bool HasStatic;
            internal GameObject Walking;         // 当前占位的行走的树（独立根节点，不挂 Tile 下，避免被 WorldScroller 搬运）
        }

        private struct PendingBrainRelease
        {
            internal GameObject Tree;
            internal float DueTime;
            internal int Retries;
        }

        private readonly List<TreeSlot> _slots = new List<TreeSlot>();
        private readonly Dictionary<Transform, Vector3> _lastTilePositions = new Dictionary<Transform, Vector3>();
        private readonly Queue<PendingBrainRelease> _brainReleaseQueue = new Queue<PendingBrainRelease>();

        private bool _initialized;
        private bool _walkingPhase;
        private WorldScroller _scroller;
        private FieldInfo _currentTileField;
        private Transform _lastCurrentTile;
        private int _treeKillsSinceTrigger;
        private float _pendingRhogogTime = -1f;
        private GameObject _activeRhogog;
        private Health _activeRhogogHealth;
        private float _lastBrainScheduleTime;
        private int _pendingSporeFlowers;
        private bool _loggedInit;

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this)
            {
                Instance = null;
            }
        }

        // 换局 / 离开无尽时由 EndlessForestDirector 调用
        internal void ResetRun()
        {
            _slots.Clear();
            _lastTilePositions.Clear();
            _brainReleaseQueue.Clear();
            _initialized = false;
            _walkingPhase = false;
            _scroller = null;
            _currentTileField = null;
            _lastCurrentTile = null;
            _treeKillsSinceTrigger = 0;
            _pendingRhogogTime = -1f;
            _activeRhogog = null;
            _activeRhogogHealth = null;
            _lastBrainScheduleTime = 0f;
            _pendingSporeFlowers = 0;
        }

        // 供 BrainTreeSpawnDirector 读取所有活着且占位的静态树（不会返回行走的树）
        internal bool FillActiveStaticTrees(List<Health> output)
        {
            output.Clear();
            if (!_initialized)
            {
                return false;
            }
            for (int i = 0; i < _slots.Count; i++)
            {
                TreeSlot slot = _slots[i];
                if (slot.HasStatic && IsAlive(slot.CurrentStatic))
                {
                    Health h = slot.CurrentStatic.GetComponent<Health>();
                    if (h != null)
                    {
                        output.Add(h);
                    }
                }
            }
            return true;
        }

        // 每帧由 EndlessForestDirector 在主线程调用（已经处理了暂停判断）
        internal void Tick(float gameTime)
        {
            try
            {
                if (!_initialized && !TryInitialize())
                {
                    return;
                }

                PollTreeDeaths(gameTime);
                PollWalkingPhase();
                ProcessBrainReleaseQueue(gameTime);
                PollRhogog(gameTime);
                PollTileMovement(gameTime);
                TryGrantPendingSporeFlowers();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] EndlessTreeSystem.Tick 失败: " + e);
            }
        }

        private bool TryInitialize()
        {
            WorldScroller scroller = UnityEngine.Object.FindObjectOfType<WorldScroller>();
            if (scroller == null)
            {
                return false;
            }
            List<Transform> tiles = GetScrollerTiles(scroller);
            if (tiles == null || tiles.Count == 0)
            {
                return false;
            }

            _scroller = scroller;
            // WorldScroller 会按玩家在当前 Tile 内所处的象限微调周围 3 块 Tile 的位置；
            // 只有「玩家真正进入了另一块 Tile」（_currentTile 引用变化）才算一次轮转补种，
            // 防止玩家站在 Tile 中心附近小幅晃动时不断刷新新树。
            _currentTileField = typeof(WorldScroller).GetField(
                "_currentTile", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            _lastCurrentTile = ReadCurrentTile();

            _slots.Clear();
            _lastTilePositions.Clear();
            GameObject firstTree = null;
            for (int i = 0; i < tiles.Count; i++)
            {
                Transform tile = tiles[i];
                if (tile == null)
                {
                    continue;
                }
                _lastTilePositions[tile] = tile.position;

                // 只收集每块 Tile 下的静态树（9 棵 × 4 块 = 36），按 Tile 排序保证槽位稳定
                Health[] healths = tile.GetComponentsInChildren<Health>(true);
                for (int j = 0; j < healths.Length; j++)
                {
                    Health h = healths[j];
                    if (h == null)
                    {
                        continue;
                    }
                    GameObject go = h.gameObject;
                    if (!go.name.StartsWith("PF_TreeMonster", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    Transform tr = go.transform;
                    // 统一存成「相对 Tile」的变换，避免树原本挂在 Tile 的子节点/带缩放父级下时补种位置错位
                    Vector3 tileScale = tile.lossyScale;
                    Vector3 treeScale = tr.lossyScale;
                    TreeSlot slot = new TreeSlot
                    {
                        Tile = tile,
                        LocalPosition = tile.InverseTransformPoint(tr.position),
                        LocalRotation = Quaternion.Inverse(tile.rotation) * tr.rotation,
                        LocalScale = new Vector3(
                            tileScale.x != 0f ? treeScale.x / tileScale.x : tr.localScale.x,
                            tileScale.y != 0f ? treeScale.y / tileScale.y : tr.localScale.y,
                            tileScale.z != 0f ? treeScale.z / tileScale.z : tr.localScale.z),
                        StaticRoot = go,
                        CurrentStatic = go,
                        HasStatic = true,
                    };
                    _slots.Add(slot);
                    if (firstTree == null)
                    {
                        firstTree = go;
                    }
                }
            }

            if (_slots.Count == 0)
            {
                return false;
            }

            // 用第一棵场景树克隆出静态树模板，供原对象丢失后补种
            if (firstTree != null)
            {
                EndlessForestCatalog.RegisterTemplateFromInstance("PF_TreeMonster", firstTree);
            }

            _initialized = true;
            if (!_loggedInit)
            {
                _loggedInit = true;
                Debug.Log("[LMax的怪物和出怪] 无尽森林树系统已接管：槽位=" + _slots.Count + "（期望 4 Tile × 9 = 36）");
            }
            return true;
        }

        private static List<Transform> GetScrollerTiles(WorldScroller scroller)
        {
            try
            {
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                FieldInfo field = typeof(WorldScroller).GetField("tiles", flags);
                if (field != null)
                {
                    List<Transform> list = field.GetValue(scroller) as List<Transform>;
                    if (list != null && list.Count > 0)
                    {
                        return list;
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 读取 WorldScroller.tiles 失败，退回按子物体名扫描: " + e.Message);
            }

            // 兜底：直接找名为 Tile 的子物体（按名字排序，保证顺序稳定）
            List<Transform> fallback = new List<Transform>();
            Transform root = scroller.transform;
            for (int i = 0; i < root.childCount; i++)
            {
                Transform child = root.GetChild(i);
                if (child != null && child.name.StartsWith("Tile", StringComparison.Ordinal))
                {
                    fallback.Add(child);
                }
            }
            fallback.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
            return fallback;
        }

        // 轮询：静态树死亡计数；行走的树死亡登记
        private void PollTreeDeaths(float now)
        {
            for (int i = 0; i < _slots.Count; i++)
            {
                TreeSlot slot = _slots[i];

                if (slot.Walking != null && !IsAlive(slot.Walking))
                {
                    slot.Walking = null;
                }

                if (slot.HasStatic && !IsAlive(slot.CurrentStatic))
                {
                    slot.CurrentStatic = null;
                    slot.HasStatic = false;
                    _treeKillsSinceTrigger++;
                    if (_treeKillsSinceTrigger >= Mathf.Max(1, SpawningSettings.TreeKillThreshold))
                    {
                        TriggerWalkingEvent(now);
                    }
                }
            }
        }

        private void PollWalkingPhase()
        {
            if (!_walkingPhase)
            {
                return;
            }
            if (!AnyWalkingAlive())
            {
                _walkingPhase = false;
                Debug.Log("[LMax的怪物和出怪] 所有行走的树已被清除，树槽恢复为普通树；再次累计砍满 "
                    + SpawningSettings.TreeKillThreshold + " 棵可再次触发");
            }
        }

        private bool AnyWalkingAlive()
        {
            for (int i = 0; i < _slots.Count; i++)
            {
                if (_slots[i].Walking != null && IsAlive(_slots[i].Walking))
                {
                    return true;
                }
            }
            return false;
        }

        // 累计砍满阈值：所有活着的静态树变成行走的树，并预约罗戈格登场时间
        private void TriggerWalkingEvent(float now)
        {
            _treeKillsSinceTrigger = 0;

            int converted = 0;
            for (int i = 0; i < _slots.Count; i++)
            {
                TreeSlot slot = _slots[i];
                if (slot.Walking != null || !IsAlive(slot.CurrentStatic))
                {
                    continue;
                }

                GameObject staticTree = slot.CurrentStatic;
                Vector3 worldPos = staticTree.transform.position;
                Quaternion worldRot = staticTree.transform.rotation;
                Vector3 worldScale = staticTree.transform.lossyScale;

                // 先生成行走的树，成功后再静默停用静态树；模板未就绪时不丢树
                GameObject walking = SpawnWalkingTree(worldPos, worldRot, worldScale);
                if (walking == null)
                {
                    continue;
                }

                // 静默停用静态树（不触发击杀 / 死亡事件，也不计入击杀数）
                staticTree.SetActive(false);
                slot.CurrentStatic = null;
                slot.HasStatic = false;

                slot.Walking = walking;
                QueueWalkingBrains(walking, now);
                converted++;
            }

            if (converted <= 0)
            {
                // 0.8.1：没有任何活着的静态树可转化时不预约罗戈格：
                // 正常流程中砍满阈值时必然还有剩余静态树；若全部树已被外部禁用/清空（例如联机房客场景），
                // 只重置计数，绝不能凭空排出一只罗戈格。
                Debug.LogWarning("[LMax的怪物和出怪] 累计砍满 " + SpawningSettings.TreeKillThreshold
                    + " 棵，但没有可转化为行走的树的存活静态树，忽略本次罗戈格预约（当前 " + now.ToString("0.0") + "s）");
                return;
            }

            // 第 12 棵树死亡起等 RhogogDelaySeconds，再对齐到下一个整分钟边界（GameTimer 的整分钟）
            float delay = Mathf.Max(0f, SpawningSettings.RhogogDelaySeconds);
            float aligned = Mathf.Ceil((now + delay) / 60f) * 60f;
            if (_pendingRhogogTime < 0f)
            {
                _pendingRhogogTime = aligned;
            }
            else
            {
                // 已经排了一次但还没出：保留更早的时间，罗戈格同场最多 1 只由 PollRhogog 控制
                _pendingRhogogTime = Mathf.Min(_pendingRhogogTime, aligned);
            }

            _walkingPhase = true;

            Debug.Log("[LMax的怪物和出怪] 砍满 " + SpawningSettings.TreeKillThreshold + " 棵树：已将 " + converted
                + " 棵剩余静态树转化为行走的树（每棵释放 " + SpawningSettings.WalkingTreeBrainCount
                + " 只脑怪）；罗戈格预约时间=" + aligned.ToString("0") + "s（当前 " + now.ToString("0.0") + "s）");
        }

        private GameObject SpawnWalkingTree(Vector3 worldPos, Quaternion worldRot, Vector3 worldScale)
        {
            GameObject template = EndlessForestCatalog.GetTemplate("PF_WalkingTree");
            if (template == null)
            {
                EndlessForestCatalog.TryAcquireCore();
                template = EndlessForestCatalog.GetTemplate("PF_WalkingTree");
            }
            if (template == null)
            {
                EndlessForestCatalog.WarnMissingOnce("PF_WalkingTree");
                return null;
            }
            ObjectPooler pooler = ObjectPooler.SharedInstance;
            if (pooler == null)
            {
                return null;
            }
            pooler.AddObject("PF_WalkingTree", template, 2, true);
            GameObject go = pooler.GetPooledObject("PF_WalkingTree");
            if (go == null)
            {
                return null;
            }

            ConfigureFreshEnemy(go, template, worldPos, worldRot, worldScale, false);
            return go;
        }

        // 统一的池对象激活前复位（行走的树 / 静态补种 / 罗戈格都会经过）
        private static void ConfigureFreshEnemy(GameObject go, GameObject template, Vector3 pos, Quaternion rot, Vector3 scale, bool zeroSpecialCooldown)
        {
            go.SetActive(false);
            go.transform.position = pos;
            go.transform.rotation = rot;
            go.transform.localScale = scale;

            Health templateHealth = template.GetComponent<Health>();
            Health health = go.GetComponent<Health>();
            if (health != null && templateHealth != null && templateHealth.maxHP > 0)
            {
                health.maxHP = templateHealth.maxHP;
            }

            AIComponent ai = go.GetComponent<AIComponent>();
            if (ai != null)
            {
                ai.frozen = false;
                if (zeroSpecialCooldown)
                {
                    ai.specialCooldown = template.GetComponent<AIComponent>().specialCooldown;
                }
            }
            MoveComponent2D move = go.GetComponent<MoveComponent2D>();
            if (move != null)
            {
                move.vector = Vector2.zero;
            }
            Rigidbody2D rb = go.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                rb.position = pos;
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }
            go.SetActive(true);

            // 首次激活时原版 Awake/OnEnable 可能重置状态，激活后再压一次速度/冻结
            ai = go.GetComponent<AIComponent>();
            if (ai != null)
            {
                ai.frozen = false;
            }
            move = go.GetComponent<MoveComponent2D>();
            if (move != null)
            {
                move.vector = Vector2.zero;
            }
            if (rb != null)
            {
                rb.velocity = Vector2.zero;
                rb.angularVelocity = 0f;
            }
        }

        // 行走的树出现时一次性释放配置数量的脑怪（默认 15 只，不随时间成长）；所有树共享一条顺序队列，避免多棵树同时出现时同帧爆出上百只
        private void QueueWalkingBrains(GameObject walkingTree, float now)
        {
            int count = Mathf.Max(0, SpawningSettings.WalkingTreeBrainCount);
            float interval = Mathf.Max(0.02f, SpawningSettings.WalkingTreeBrainReleaseIntervalSeconds);
            float due = Mathf.Max(now, _lastBrainScheduleTime);
            for (int i = 0; i < count; i++)
            {
                _brainReleaseQueue.Enqueue(new PendingBrainRelease
                {
                    Tree = walkingTree,
                    DueTime = due,
                    Retries = 0,
                });
                due += interval;
            }
            _lastBrainScheduleTime = due;
        }

        private void ProcessBrainReleaseQueue(float now)
        {
            BrainTreeSpawnDirector brainDirector = FindBrainDirector();
            while (_brainReleaseQueue.Count > 0)
            {
                PendingBrainRelease entry = _brainReleaseQueue.Peek();
                if (now < entry.DueTime)
                {
                    break;
                }
                _brainReleaseQueue.Dequeue();

                if (entry.Tree == null || !IsAlive(entry.Tree))
                {
                    continue; // 树已经没了，剩余预约作废
                }
                if (brainDirector == null)
                {
                    RequeueBrainRelease(entry, now);
                    continue;
                }
                bool ok = brainDirector.TrySpawnFromWalkingTree(entry.Tree.transform);
                if (!ok)
                {
                    RequeueBrainRelease(entry, now);
                }
            }
        }

        private void RequeueBrainRelease(PendingBrainRelease entry, float now)
        {
            if (entry.Retries >= 8)
            {
                return;
            }
            entry.Retries++;
            entry.DueTime = now + 0.25f;
            _brainReleaseQueue.Enqueue(entry);
        }

        private BrainTreeSpawnDirector FindBrainDirector()
        {
            EndlessForestDirector director = EndlessForestDirector.Instance;
            if (director != null)
            {
                return director.BrainDirector;
            }
            return UnityEngine.Object.FindObjectOfType<BrainTreeSpawnDirector>();
        }

        // 仅在玩家真正跨入另一块 Tile（WorldScroller._currentTile 引用变化）时，为被 WorldScroller
// 重新环绕到玩家四周的其余 3 块 Tile 补种空槽。玩家原地不动、或同一块 Tile 内小幅转圈引发象限微调，
// 都不会触发补种；刚进入的当前 Tile 不补，等之后离开再被轮转时才补。
        private void PollTileMovement(float now)
        {
            if (_scroller == null || _lastTilePositions.Count == 0)
            {
                return;
            }
            Transform currentTile = ReadCurrentTile();
            bool tileChanged = currentTile != null && _lastCurrentTile != null && !ReferenceEquals(currentTile, _lastCurrentTile);
            if (currentTile != null)
            {
                _lastCurrentTile = currentTile;
            }

            // 同步 Tile 最新位置（包括象限微调），补种只跟 Tile 引用切换走
            List<Transform> tiles = new List<Transform>(_lastTilePositions.Keys);
            for (int t = 0; t < tiles.Count; t++)
            {
                Transform tile = tiles[t];
                if (tile != null)
                {
                    _lastTilePositions[tile] = tile.position;
                }
            }

            if (!tileChanged)
            {
                return;
            }
            for (int t = 0; t < tiles.Count; t++)
            {
                Transform tile = tiles[t];
                if (tile == null || ReferenceEquals(tile, currentTile))
                {
                    continue;
                }
                RefillTile(tile, now);
            }
        }

        private Transform ReadCurrentTile()
        {
            if (_scroller == null || _currentTileField == null)
            {
                return null;
            }
            try
            {
                return _currentTileField.GetValue(_scroller) as Transform;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private void RefillTile(Transform tile, float now)
        {
            bool walkingPhase = _walkingPhase && AnyWalkingAlive();
            for (int i = 0; i < _slots.Count; i++)
            {
                TreeSlot slot = _slots[i];
                if (slot.Tile != tile)
                {
                    continue;
                }
                if (slot.Walking != null || slot.CurrentStatic != null)
                {
                    continue;
                }

                if (walkingPhase)
                {
                    Vector3 worldPos = tile.TransformPoint(slot.LocalPosition);
                    Quaternion worldRot = tile.rotation * slot.LocalRotation;
                    Vector3 worldScale = new Vector3(
                        tile.lossyScale.x * slot.LocalScale.x,
                        tile.lossyScale.y * slot.LocalScale.y,
                        tile.lossyScale.z * slot.LocalScale.z);
                    GameObject walking = SpawnWalkingTree(worldPos, worldRot, worldScale);
                    if (walking != null)
                    {
                        slot.Walking = walking;
                        QueueWalkingBrains(walking, now);
                    }
                }
                else
                {
                    SpawnStaticTree(slot, tile);
                }
            }
        }

        private void SpawnStaticTree(TreeSlot slot, Transform tile)
        {
            if (slot.StaticRoot != null)
            {
                GameObject root = slot.StaticRoot;
                root.transform.SetParent(tile, false);
                root.transform.localPosition = slot.LocalPosition;
                root.transform.localRotation = slot.LocalRotation;
                root.transform.localScale = slot.LocalScale;
                // 先关再开，让 Health.OnEnable 把血量重置回 maxHP，并恢复被死亡流程关掉的对象
                root.SetActive(false);
                root.SetActive(true);
                if (IsAlive(root))
                {
                    slot.CurrentStatic = root;
                    slot.HasStatic = true;
                    return;
                }
            }

            GameObject template = EndlessForestCatalog.GetTemplate("PF_TreeMonster");
            if (template == null)
            {
                EndlessForestCatalog.WarnMissingOnce("PF_TreeMonster");
                return;
            }
            GameObject go = UnityEngine.Object.Instantiate(template, tile);
            go.name = "PF_TreeMonster";
            go.transform.localPosition = slot.LocalPosition;
            go.transform.localRotation = slot.LocalRotation;
            go.transform.localScale = slot.LocalScale;
            go.SetActive(true);
            if (IsAlive(go))
            {
                slot.StaticRoot = go;
                slot.CurrentStatic = go;
                slot.HasStatic = true;
            }
        }

        // 罗戈格被击败时调用：把所有还活着的行走的树就地换成普通静止树，
        // 复用槽位原本的静态树对象（保留行走树当时的世界位置 / 旋转 / 缩放），缺失时用 PF_TreeMonster 模板新建；
        // 换完立即退出行走阶段，之后 Tile 轮转补种恢复普通树，避免「打死一棵又补一棵」的漫长拉锯。
        private int ConvertWalkingTreesToStatic()
        {
            int converted = 0;
            for (int i = 0; i < _slots.Count; i++)
            {
                TreeSlot slot = _slots[i];
                GameObject walking = slot.Walking;
                if (walking == null)
                {
                    continue;
                }
                if (!IsAlive(walking))
                {
                    slot.Walking = null;
                    continue;
                }

                Vector3 worldPos = walking.transform.position;
                Quaternion worldRot = walking.transform.rotation;
                Vector3 worldScale = walking.transform.lossyScale;

                GameObject staticTree = slot.StaticRoot;
                if (staticTree == null)
                {
                    GameObject template = EndlessForestCatalog.GetTemplate("PF_TreeMonster");
                    if (template == null)
                    {
                        EndlessForestCatalog.TryAcquireCore();
                        template = EndlessForestCatalog.GetTemplate("PF_TreeMonster");
                    }
                    if (template == null)
                    {
                        EndlessForestCatalog.WarnMissingOnce("PF_TreeMonster");
                        continue; // 模板还没就绪：保留这只行走的树，避免树位凭空消失
                    }
                    staticTree = UnityEngine.Object.Instantiate(template, slot.Tile);
                    staticTree.name = "PF_TreeMonster";
                    slot.StaticRoot = staticTree;
                }

                // 先关再调变换、最后再开，让 Health.OnEnable 把血量重置回满并清掉死亡状态
                staticTree.SetActive(false);
                staticTree.transform.SetParent(slot.Tile, true);
                staticTree.transform.position = worldPos;
                staticTree.transform.rotation = worldRot;
                Vector3 tileScale = slot.Tile.lossyScale;
                staticTree.transform.localScale = new Vector3(
                    tileScale.x != 0f ? worldScale.x / tileScale.x : worldScale.x,
                    tileScale.y != 0f ? worldScale.y / tileScale.y : worldScale.y,
                    tileScale.z != 0f ? worldScale.z / tileScale.z : worldScale.z);
                staticTree.SetActive(true);
                if (!IsAlive(staticTree))
                {
                    // 激活失败则回滚，保持行走的树原状
                    staticTree.SetActive(false);
                    continue;
                }

                walking.SetActive(false);
                slot.Walking = null;
                slot.CurrentStatic = staticTree;
                slot.HasStatic = true;
                converted++;
            }

            if (converted > 0)
            {
                _walkingPhase = false;
            }
            return converted;
        }

        private void PollRhogog(float now)
        {
            // 先结算上一只罗戈格的死亡与奖励，再处理「延迟到点」队列，
            // 避免旧的刚死、新的立刻顶替时把旧的孢子花奖励吞掉。
            if (_activeRhogog != null && !IsRhogogAlive())
            {
                _activeRhogog = null;
                _activeRhogogHealth = null;
                // 罗戈格死亡立刻终止行走树阶段：所有活着的行走树原地恢复普通树，
                // 之后再轮转补种也只会出普通树，玩家不会陷入无限拉锯。
                int convertedTrees = ConvertWalkingTreesToStatic();
                if (convertedTrees > 0)
                {
                    Debug.Log("[LMax的怪物和出怪] 罗戈格被击败：已将 " + convertedTrees
                        + " 棵行走的树原地恢复为普通树，行走阶段结束");
                }
                _pendingSporeFlowers++;
                Debug.Log("[LMax的怪物和出怪] 罗戈格被击败，发放孢子花奖励（待发放=" + _pendingSporeFlowers + "）");
                TryGrantPendingSporeFlowers();
            }

            if (_pendingRhogogTime >= 0f && now >= _pendingRhogogTime)
            {
                if (!IsRhogogAlive())
                {
                    SpawnRhogog(now);
                }
                // 场上已有罗戈格（同场唯一）时保持预约，等它死后下一帧再出
            }
        }

        private bool IsRhogogAlive()
        {
            return _activeRhogog != null
                && _activeRhogog.activeInHierarchy
                && _activeRhogogHealth != null
                && _activeRhogogHealth.HP > 0;
        }

        private void SpawnRhogog(float now)
        {
            _pendingRhogogTime = -1f;

            GameObject template = EndlessForestCatalog.GetTemplate("Rhogog");
            if (template == null)
            {
                EndlessForestCatalog.TryAcquireCore();
                template = EndlessForestCatalog.GetTemplate("Rhogog");
            }
            if (template == null)
            {
                EndlessForestCatalog.WarnMissingOnce("Rhogog");
                _pendingRhogogTime = now + 1f; // 模板还没就绪，1 秒后再试
                return;
            }
            ObjectPooler pooler = ObjectPooler.SharedInstance;
            PlayerController player = PlayerController.Instance;
            if (pooler == null || player == null)
            {
                _pendingRhogogTime = now + 0.5f;
                return;
            }

            pooler.AddObject("Rhogog", template, 2, true);
            GameObject go = pooler.GetPooledObject("Rhogog");
            if (go == null)
            {
                _pendingRhogogTime = now + 0.5f;
                return;
            }

            Vector3 pos = player.transform.position + new Vector3(20f, 0f, 0f);
            ConfigureFreshEnemy(go, template, pos, Quaternion.identity, Vector3.one, true);
            _activeRhogog = go;
            _activeRhogogHealth = go.GetComponent<Health>();
            Debug.Log("[LMax的怪物和出怪] 罗戈格登场（玩家右侧 20 格），HP="
                + (_activeRhogogHealth != null ? _activeRhogogHealth.maxHP.ToString() : "?"));
        }

        private void TryGrantPendingSporeFlowers()
        {
            if (_pendingSporeFlowers <= 0)
            {
                return;
            }
            PlayerController player = PlayerController.Instance;
            if (player == null)
            {
                return;
            }
            GameObject template = EndlessForestCatalog.GetSporeFlowerTemplate();
            if (template == null)
            {
                return; // 模板尚未加载，留给下一帧 / 下次 tick 重试
            }
            while (_pendingSporeFlowers > 0)
            {
                AttachSporeFlower(player, template);
                _pendingSporeFlowers--;
            }
        }

        // 2.0.4：挂上一朵孢子花并修正轨道圆心。
        // 原版 PF_SporeFlower 模板的 Orbital.center 序列化指向自身子物体 Firepoint，
        // Orbital 会把它当成固定世界圆心，玩家移动后花不会跟随、越落越远；
        // 激活前统一把同种花的 center 改回玩家，并按轨道半径均匀摆在玩家周围。
        private static void AttachSporeFlower(PlayerController player, GameObject template)
        {
            GameObject flower = UnityEngine.Object.Instantiate(template, player.transform);
            flower.name = template.name;
            flower.transform.localPosition = Vector3.zero;
            flower.transform.localRotation = Quaternion.identity;
            ArrangeSporeFlowers(player);
            flower.SetActive(true);
        }

        private static void ArrangeSporeFlowers(PlayerController player)
        {
            SporeFlower[] flowers = player.GetComponentsInChildren<SporeFlower>(true);
            List<Orbital> orbiters = new List<Orbital>(flowers.Length);
            for (int i = 0; i < flowers.Length; i++)
            {
                SporeFlower flower = flowers[i];
                if (flower == null)
                {
                    continue;
                }
                Orbital orbital = flower.GetComponent<Orbital>();
                if (orbital == null)
                {
                    continue;
                }
                orbital.center = player.transform;
                orbiters.Add(orbital);
            }
            int count = orbiters.Count;
            if (count == 0)
            {
                return;
            }
            for (int i = 0; i < count; i++)
            {
                Orbital orbital = orbiters[i];
                float radius = orbital.radius > 0.01f ? orbital.radius : 1.5f;
                float angle = i * (360f / count);
                // 以正下方为起点均匀排布；随后 Orbital.Start 会按 radius 归一化到轨道上
                orbital.transform.localPosition = Quaternion.Euler(0f, 0f, angle) * new Vector3(0f, -radius, 0f);
                if (!orbital.dontRotate)
                {
                    orbital.transform.localRotation = Quaternion.Euler(0f, 0f, angle);
                }
            }
        }

        private static bool IsAlive(GameObject go)
        {
            if (go == null || !go.activeInHierarchy)
            {
                return false;
            }
            Health h = go.GetComponent<Health>();
            return h != null && h.HP > 0 && !h.isDead;
        }
    }
}