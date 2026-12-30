using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 莎布「30:00 后半血以下远离玩家游走」扫描器：
    // 每 0.2 秒扫一次场上的 EnemyChampion；只对 ShubNiggurath 检查，一旦在 30:00 后
    // 出现 HP <= 50% 就挂上 ShubEscapeController 并永久锁存（之后回血也不退出）。
    public sealed class ShubEscapeSystem : MonoBehaviour
    {
        private float _nextScanUnscaled;

        internal void ResetRun()
        {
            _nextScanUnscaled = 0f;
        }

        internal void Tick(float now, PlayerController player)
        {
            if (player == null)
            {
                return;
            }
            if (Time.unscaledTime < _nextScanUnscaled)
            {
                return;
            }
            _nextScanUnscaled = Time.unscaledTime + 0.2f;

            // 原版 AI 动画修复改由 MonsterAnimationFixes.cs 的 AIController.Register 补丁在生成时全局挂载
            // 30:00 之前完全不触发；已经锁存的莎布由自身 Controller 继续工作，不依赖这里再判断
            if (now < 1800f)
            {
                return;
            }
            try
            {
                GameObject[] champions = GameObject.FindGameObjectsWithTag("EnemyChampion");
                for (int i = 0; i < champions.Length; i++)
                {
                    GameObject go = champions[i];
                    if (go == null || !go.activeInHierarchy)
                    {
                        continue;
                    }
                    if (!go.name.StartsWith("ShubNiggurath", StringComparison.Ordinal))
                    {
                        continue;
                    }
                    Health health = go.GetComponent<Health>();
                    if (health == null || health.HP <= 0 || health.maxHP <= 0)
                    {
                        continue;
                    }
                    if (health.HP > health.maxHP * SpawningSettings.ShubHalfThreshold)
                    {
                        continue;
                    }

                    ShubEscapeController controller = go.GetComponent<ShubEscapeController>();
                    if (controller == null)
                    {
                        controller = go.AddComponent<ShubEscapeController>();
                    }
                    controller.Latch(
                        player.transform,
                        SpawningSettings.ShubEscapeDistance,
                        SpawningSettings.ShubRoamSpeed,
                        SpawningSettings.ShubRoamViewMargin,
                        SpawningSettings.ShubBoomerKickRadius,
                        SpawningSettings.ShubBoomerKickSpeed,
                        SpawningSettings.ShubBoomerKickChargeFactor);
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 莎布逃逸扫描失败: " + e.Message);
            }
        }
    }

    // 挂在单只莎布实例上的半血逃逸控制器：
    // 不冻结 AI、不绕过 MoveSystem2D、不直接改刚体位置，而是：
    // 1. 让 AIController 不再抢方向盘/不再发动冲撞（把 maxMoveSpeed 压到极小、关闭特殊攻击与朝玩家翻面）；
    // 2. 每帧在 FixedUpdate 里按加速度平滑转向，把 MoveComponent2D.vector 调向“远离玩家 + 随机游走目标点”；
    // 3. 仍由原版 MoveSystem2D 应用拖拽与 Rb.MovePosition 移动，碰撞、击退、冻结效果都照常生效；
    // 4. 动画保持原版 Animator 自然播放 Walk 循环；身边出现自爆虫时完整播放原版 Windup -> Special 蓄力/冲锋动画和音效，
    //    按原版 AIRunAtSpecial 的数值计算半距离冲锋（初速减半、同拖拽同时长），只有冲锋途中实际撞到 Boomer / BigBoomer
    //    才把被撞到的那只踹向玩家。
    [DefaultExecutionOrder(10000)]
    internal sealed class ShubEscapeController : MonoBehaviour
    {
        // 踹自爆虫的阶段状态机；完全由 FixedUpdate 的 Time.time 时间戳推进，不写协程休眠/硬编码延迟
        private enum KickPhase
        {
            None,
            Windup,
            Charge
        }

        private bool _latched;
        private bool _logged;
        private Transform _player;
        private float _safeDistance = 5.5f;
        private float _speed = 7f;
        private float _viewMargin = 1.1f;
        private float _kickRadius = 3f;
        private float _kickSpeed = 18f;
        private float _kickChargeFactor = 0.5f;

        // AIController 不再驱动这只莎布期间需要备份 / 恢复的原版字段
        private bool _aiFieldsHijacked;
        private float _origMaxMoveSpeed;
        private float _origSpecialRangeSqr;
        private bool _origDontLookAtPlayer;

        // 从原版 ShubCharge（AIRunAtSpecial）读取的蓄力/冲锋配置；锁存时按当前实例缓存，避免把原版数值硬编码成玩法常量
        private float _originalRunSpeed = 20f;
        private float _originalWindupTime = 0.75f;
        private float _originalSpecialCooldown = 3f;
        private SoundEffectSO _windupSfx;
        private SoundEffectSO _runningSfx;

        // 游走目标点：在屏幕可视范围内随机挑选，并且始终选在玩家安全距离之外
        private bool _hasRoamTarget;
        private Vector2 _roamTarget;
        private float _nextRoamTargetTime;

        // 最近一次 FixedUpdate 算出的实际移动速度（已按 MoveSystem2D 拖拽换算），用于翻转朝向
        private Vector2 _lastMoveVelocity;
        private float _nextFlipTime;

        // 自爆虫踹击状态机（按游戏时间推进，暂停/慢动作与游戏同步）
        private KickPhase _kickPhase = KickPhase.None;
        private AIComponent _kickTarget;
        private Vector2 _kickAimDir;
        private float _kickPhaseEndTime;
        private readonly HashSet<AIComponent> _kickedThisCharge = new HashSet<AIComponent>();
        // 莎布自己的碰撞半径（含缩放），冲锋碰撞判定用真实圆形碰撞体半径相加
        private float _selfColliderRadius = 1f;

        private AIComponent _ai;
        private MoveComponent2D _move;
        private Rigidbody2D _rb;
        private Camera _camera;
        // AC_Monster 的行走状态哈希；AC_Shub 只覆盖动画片段，状态名不变
        private static readonly int WalkStateHash = Animator.StringToHash("A_MonsterWalk");
        // AIController 的私有静态敌人列表只读反射缓存：避免每帧通过 enemies 属性 new List 造成 GC
        private static FieldInfo _aiComponentsField;
        private static bool _aiComponentsFieldLookedUp;

        private void OnEnable()
        {
            // 池对象被 BossSpawner 再次激活时重置锁存，避免上一轮的状态带到新一只莎布身上
            RestoreAIState();
            _latched = false;
            _logged = false;
            _hasRoamTarget = false;
            _nextRoamTargetTime = 0f;
            _lastMoveVelocity = Vector2.zero;
            _nextFlipTime = 0f;
            _kickPhase = KickPhase.None;
            _kickTarget = null;
            _kickAimDir = Vector2.zero;
            _kickPhaseEndTime = 0f;
            _kickedThisCharge.Clear();
            _ai = GetComponent<AIComponent>();
            _move = GetComponent<MoveComponent2D>();
            _rb = GetComponent<Rigidbody2D>();
        }

        private void OnDisable()
        {
            // 回到对象池 / 被销毁前恢复原版 AI 字段，保证同一只对象下次以普通敌人身份复用时行为正常
            _kickPhase = KickPhase.None;
            _kickTarget = null;
            _kickedThisCharge.Clear();
            RestoreAIState();
        }

        internal void Latch(
            Transform player,
            float safeDistance,
            float speed,
            float viewMargin,
            float kickRadius,
            float kickSpeed,
            float kickChargeFactor)
        {
            if (player == null)
            {
                return;
            }
            // 已锁存就直接返回，保证回血后不退出、多次扫描也不重置游走目标
            if (_latched)
            {
                return;
            }

            _latched = true;
            _player = player;
            _safeDistance = Mathf.Max(0.3f, safeDistance);
            _speed = Mathf.Max(0.1f, speed);
            _viewMargin = Mathf.Max(0.05f, viewMargin);
            _kickRadius = Mathf.Max(0.1f, kickRadius);
            _kickSpeed = Mathf.Max(0.1f, kickSpeed);
            _kickChargeFactor = Mathf.Max(0.01f, kickChargeFactor);
            _hasRoamTarget = false;
            _nextRoamTargetTime = 0f;
            _lastMoveVelocity = Vector2.zero;
            _kickPhase = KickPhase.None;
            _kickTarget = null;
            _kickAimDir = Vector2.zero;
            _kickPhaseEndTime = 0f;
            _kickedThisCharge.Clear();

            _ai = GetComponent<AIComponent>();
            _move = GetComponent<MoveComponent2D>();
            _rb = GetComponent<Rigidbody2D>();
            _selfColliderRadius = GetWorldColliderRadius(gameObject, 1f);
            CaptureOriginalChargeProfile();

            if (_ai != null)
            {
                // 备份原版 AI 字段，只接管这一只莎布的方向盘，不冻结它，也不影响其它敌人
                if (!_aiFieldsHijacked)
                {
                    _origMaxMoveSpeed = _ai.maxMoveSpeed;
                    _origSpecialRangeSqr = _ai.specialRangeSqr;
                    _origDontLookAtPlayer = _ai.dontLookAtPlayer;
                    _aiFieldsHijacked = true;
                }
                // AIController 的追击条件 Dot(move, toPlayer) < maxMoveSpeed；把 maxMoveSpeed 压到极小让它永远不成立，
                // 同时把特殊攻击范围设为负、清空冷却计时，避免玩家靠近时触发 Windup + 冲撞玩家
                _ai.maxMoveSpeed = float.MinValue;
                _ai.specialRangeSqr = -1f;
                _ai.specialTimer = 0f;
                _ai.dontLookAtPlayer = true;

                // 锁存当帧把可能残留的蓄力协程、触发器和特殊动画清干净，之后完全交给 Animator 自然循环 Walk
                try
                {
                    // 只停 AIComponent 自己的协程；ShubCharge 的 RunAtCR 就启动在这里
                    _ai.StopAllCoroutines();
                }
                catch (Exception)
                {
                    // 忽略
                }
                Animator animator = _ai.animator;
                if (animator != null)
                {
                    animator.ResetTrigger("Windup");
                    animator.ResetTrigger("Special");
                    animator.Play(WalkStateHash, 0, 0f);
                    animator.Update(0f);
                }
            }
            if (_move != null)
            {
                // 清掉锁存瞬间残留的冲刺向量，从 0 平滑加速进入游走
                _move.vector = Vector2.zero;
            }

            if (!_logged)
            {
                _logged = true;
                Debug.Log("[LMax的怪物和出怪] 莎布锁存逃逸游走：安全距离=" + _safeDistance + "，游走速度=" + _speed
                    + "，屏幕留边=" + _viewMargin + "，踹虫索敌半径=" + _kickRadius + "，踹击速度=" + _kickSpeed
                    + "，冲锋蓄力=" + _originalWindupTime + "秒，冲锋初速=" + (_originalRunSpeed * _kickChargeFactor)
                    + "（原版" + _originalRunSpeed + "×" + _kickChargeFactor + "），冲锋时长="
                    + Mathf.Max(0.05f, _originalSpecialCooldown - _originalWindupTime) + "秒");
            }
        }

        // 从莎布原版 specialSO（AIRunAtSpecial / ShubCharge）反射读取蓄力时长、冲锋初速和两个音效。
        // 这样“完整蓄力 + 音效 + 半距离冲锋”直接与游戏资产同步，资产数值变化时不需要改模组常量。
        private void CaptureOriginalChargeProfile()
        {
            _originalRunSpeed = 20f;
            _originalWindupTime = 0.75f;
            _originalSpecialCooldown = _ai != null && _ai.specialCooldown > 0.01f ? _ai.specialCooldown : 3f;
            _windupSfx = null;
            _runningSfx = null;
            AISpecial special = _ai != null ? _ai.specialSO : null;
            if (special == null)
            {
                return;
            }
            try
            {
                Type type = special.GetType();
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                FieldInfo runSpeedField = type.GetField("runSpeed", flags);
                FieldInfo windupTimeField = type.GetField("windupTime", flags);
                FieldInfo runningSfxField = type.GetField("runningSFX", flags);
                FieldInfo windupSfxField = type.GetField("windupSFX", flags);
                if (runSpeedField != null)
                {
                    float value = (float)runSpeedField.GetValue(special);
                    if (value > 0.01f)
                    {
                        _originalRunSpeed = value;
                    }
                }
                if (windupTimeField != null)
                {
                    float value = (float)windupTimeField.GetValue(special);
                    if (value >= 0f)
                    {
                        _originalWindupTime = value;
                    }
                }
                _runningSfx = runningSfxField != null ? runningSfxField.GetValue(special) as SoundEffectSO : null;
                _windupSfx = windupSfxField != null ? windupSfxField.GetValue(special) as SoundEffectSO : null;
                if (runSpeedField == null || windupTimeField == null || runningSfxField == null || windupSfxField == null)
                {
                    Debug.LogWarning("[LMax的怪物和出怪] 莎布 specialSO 字段不完整（" + type.FullName + "），部分冲锋参数使用原版默认值");
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 读取莎布 specialSO 失败，使用原版默认蓄力/冲锋参数: " + e.Message);
            }
        }

        // 恢复原版 AI 字段（对象禁用 / 回到对象池 / 销毁时调用）
        private void RestoreAIState()
        {
            if (!_aiFieldsHijacked)
            {
                return;
            }
            _aiFieldsHijacked = false;
            if (_ai == null)
            {
                return;
            }
            _ai.maxMoveSpeed = _origMaxMoveSpeed;
            _ai.specialRangeSqr = _origSpecialRangeSqr;
            _ai.dontLookAtPlayer = _origDontLookAtPlayer;
            _ai.specialTimer = 0f;
        }

        private void FixedUpdate()
        {
            if (!_latched || _player == null || !gameObject.activeInHierarchy)
            {
                return;
            }
            if (_ai == null || _move == null)
            {
                return;
            }
            try
            {
                Vector2 playerPos = _player.position;
                Vector2 pos = _rb != null ? _rb.position : (Vector2)transform.position;

                // 被玩家冻结时原版会把 AIComponent.frozen 置 true 并停住动画；此时不驱动移动，等解冻后自然恢复
                if (_ai.frozen)
                {
                    _move.vector = Vector2.zero;
                    _lastMoveVelocity = Vector2.zero;
                    return;
                }

                // 踹自爆虫的蓄力 / 冲锋阶段：不再执行游走转向，按原版时序推进
                if (_kickPhase != KickPhase.None)
                {
                    UpdateKickPhase(playerPos, pos);
                    return;
                }

                // FixedUpdate 本来就 50Hz；直接遍历只读敌人列表（无 List 拷贝），发现索敌半径内的自爆虫就发动踹击
                AIComponent kickTarget = FindKickTarget(pos);
                if (kickTarget != null)
                {
                    BeginKick(kickTarget, pos);
                    UpdateKickPhase(playerPos, pos);
                    return;
                }

                float playerDist = Vector2.Distance(playerPos, pos);
                Vector2 actualVelocity = _move.vector;
                Vector2 desiredVelocity = ComputeDesiredVelocity(playerPos, pos, playerDist, actualVelocity, out float urgency);

                // MoveSystem2D 会在自己的 FixedUpdate 里先按 drag 衰减 vector 再 MovePosition。
                // 本组件执行顺序在其之后，所以这里读到的 _move.vector 就是这一帧实际移动速度；
                // 转向加速度作用在实际速度上，再把结果除以衰减系数写回去，下一帧经拖拽后正好得到目标速度。
                float accel = _speed * (3.5f + 3f * urgency);
                Vector2 steered = Vector2.MoveTowards(actualVelocity, desiredVelocity, accel * Time.fixedDeltaTime);
                float decay = Mathf.Exp(-_move.drag * Time.fixedDeltaTime);
                if (decay < 0.05f)
                {
                    decay = 0.05f;
                }
                _move.vector = steered / decay;
                _lastMoveVelocity = steered;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 莎布逃逸游走失败: " + e.Message);
            }
        }

        // 计算期望的实际移动速度：随机目标点游走 + 玩家安全距离斥力（带切向绕行）+ 屏幕边界回拉
        private Vector2 ComputeDesiredVelocity(Vector2 playerPos, Vector2 pos, float playerDist, Vector2 actualVelocity, out float urgency)
        {
            Camera cam = _camera != null ? _camera : Camera.main;
            _camera = cam;
            Rect bounds = GetRoamBounds(cam, playerPos);

            // 目标点：到达 / 超时 / 玩家贴近目标 / 目标跑出边界时重新随机挑一个
            if (!_hasRoamTarget
                || Time.time >= _nextRoamTargetTime
                || (pos - _roamTarget).sqrMagnitude < 0.16f
                || Vector2.Distance(_roamTarget, playerPos) < _safeDistance - 0.2f
                || !bounds.Contains(_roamTarget))
            {
                _roamTarget = PickRoamTarget(bounds, playerPos, pos);
                _hasRoamTarget = true;
                _nextRoamTargetTime = Time.time + UnityEngine.Random.Range(2.0f, 4.2f);
            }

            // 1. 游走：朝随机目标点走，接近目标点略减速，避免硬刹车
            Vector2 toTarget = _roamTarget - pos;
            float targetDist = toTarget.magnitude;
            Vector2 roamDir = targetDist > 0.001f ? toTarget / targetDist : Vector2.zero;
            float arrival = Mathf.Lerp(0.65f, 0.85f, Mathf.Clamp01(targetDist / 1.2f));
            Vector2 desired = roamDir * (_speed * arrival);

            // 2. 远离玩家：玩家进入安全距离后平滑加力，越近越急；
            //    同时逐渐放弃目标点方向并叠加上与目标同侧的切向分量，让它从玩家侧面绕过去，而不是直穿玩家或硬刹
            urgency = 0f;
            if (playerDist < _safeDistance)
            {
                float t = Mathf.Clamp01(1f - playerDist / _safeDistance);
                urgency = t;
                Vector2 away = playerDist > 0.001f ? (pos - playerPos) / playerDist : Vector2.right;
                Vector2 tangent = new Vector2(-away.y, away.x);
                if (Vector2.Dot(tangent, toTarget) < 0f)
                {
                    tangent = -tangent;
                }
                // 朝玩家靠近时逃逸更急（1 = 正对玩家冲过来，0 = 本来就在往外走）
                float approach = 0f;
                if (actualVelocity.sqrMagnitude > 0.01f)
                {
                    approach = Mathf.Clamp01(Vector2.Dot(-actualVelocity.normalized, away) * 0.5f + 0.5f);
                }
                float fleeWeight = (1.15f * t + 1.25f * t * t) * (1f + 0.5f * approach);
                float nearCore = _safeDistance * 0.3f;
                float roamScale = Mathf.Clamp01((playerDist - nearCore) / Mathf.Max(0.1f, _safeDistance - nearCore));
                desired = roamDir * (_speed * arrival * roamScale);
                desired += away * (_speed * fleeWeight);
                desired += tangent * (_speed * (0.9f * t));
            }

            // 3. 屏幕边界：靠近可游走区域内侧缓冲带时平滑往内拉，防止钻出画面
            float edgeSoft = Mathf.Max(0.35f, _viewMargin);
            float pushLeft = Mathf.Clamp01((bounds.xMin + edgeSoft - pos.x) / edgeSoft);
            float pushRight = Mathf.Clamp01((pos.x - (bounds.xMax - edgeSoft)) / edgeSoft);
            float pushDown = Mathf.Clamp01((bounds.yMin + edgeSoft - pos.y) / edgeSoft);
            float pushUp = Mathf.Clamp01((pos.y - (bounds.yMax - edgeSoft)) / edgeSoft);
            if (pushLeft > 0f) desired.x += pushLeft * _speed * 1.5f;
            if (pushRight > 0f) desired.x -= pushRight * _speed * 1.5f;
            if (pushDown > 0f) desired.y += pushDown * _speed * 1.5f;
            if (pushUp > 0f) desired.y -= pushUp * _speed * 1.5f;

            // 最终速度不超过设定上限（正常游走约 0.65–0.85 倍速，逃命时接近满速）
            float maxSpeed = _speed;
            if (desired.sqrMagnitude > maxSpeed * maxSpeed)
            {
                desired = desired.normalized * maxSpeed;
            }
            return desired;
        }

        // 当前镜头能看到的世界矩形，往内收 _viewMargin；相机失联时退化为玩家周围的方形区域
        private Rect GetRoamBounds(Camera cam, Vector2 playerPos)
        {
            float xMin, xMax, yMin, yMax;
            if (cam != null)
            {
                Vector3 bl = cam.ViewportToWorldPoint(new Vector3(0f, 0f, 0f));
                Vector3 tr = cam.ViewportToWorldPoint(new Vector3(1f, 1f, 0f));
                xMin = Mathf.Min(bl.x, tr.x) + _viewMargin;
                xMax = Mathf.Max(bl.x, tr.x) - _viewMargin;
                yMin = Mathf.Min(bl.y, tr.y) + _viewMargin;
                yMax = Mathf.Max(bl.y, tr.y) - _viewMargin;
            }
            else
            {
                float halfX = _safeDistance * 1.6f;
                float halfY = _safeDistance * 1.15f;
                xMin = playerPos.x - halfX;
                xMax = playerPos.x + halfX;
                yMin = playerPos.y - halfY;
                yMax = playerPos.y + halfY;
            }
            // 极端小视野兜底，确保矩形有效
            if (xMax <= xMin + 0.2f)
            {
                float mid = (xMin + xMax) * 0.5f;
                xMin = mid - 0.1f;
                xMax = mid + 0.1f;
            }
            if (yMax <= yMin + 0.2f)
            {
                float mid = (yMin + yMax) * 0.5f;
                yMin = mid - 0.1f;
                yMax = mid + 0.1f;
            }
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        // 在可视区域内随机挑一个离玩家足够远、离当前位置也有一定距离、且直线路径不会贴着玩家穿过去的目标点
        private Vector2 PickRoamTarget(Rect bounds, Vector2 playerPos, Vector2 pos)
        {
            float minPlayerDist = _safeDistance + 0.35f;
            // 路径最小净空：避免挑到玩家正对面的点，导致直走时从玩家身上穿过
            float minClearance = _safeDistance * 0.85f;
            Vector2 bestSafe = bounds.center;
            float bestSafeScore = -1f;
            Vector2 bestAny = bounds.center;
            float bestAnyScore = -1f;
            for (int attempt = 0; attempt < 24; attempt++)
            {
                Vector2 candidate = new Vector2(
                    UnityEngine.Random.Range(bounds.xMin, bounds.xMax),
                    UnityEngine.Random.Range(bounds.yMin, bounds.yMax));
                float dp = Vector2.Distance(candidate, playerPos);
                float dc = Vector2.Distance(candidate, pos);
                float score = dp + dc * 0.35f;
                if (dp >= minPlayerDist && score > bestSafeScore)
                {
                    bestSafeScore = score;
                    bestSafe = candidate;
                }
                if (score > bestAnyScore)
                {
                    bestAnyScore = score;
                    bestAny = candidate;
                }
                // 前几次要求离当前位置至少 1.0，避免原地打转；之后放宽到 0.5
                float minMove = attempt < 12 ? 1.0f : 0.5f;
                if (dp >= minPlayerDist
                    && dc >= minMove
                    && DistancePointToSegment(playerPos, pos, candidate) >= minClearance)
                {
                    return candidate;
                }
            }
            // 没抽到理想点：优先用离玩家够远的候选
            return bestSafeScore >= 0f ? bestSafe : bestAny;
        }

        // 点到线段的最短距离（用于检查游走路径会不会贴着玩家穿过去）
        private static float DistancePointToSegment(Vector2 point, Vector2 segA, Vector2 segB)
        {
            Vector2 ab = segB - segA;
            float lenSqr = ab.sqrMagnitude;
            if (lenSqr < 0.0001f)
            {
                return Vector2.Distance(point, segA);
            }
            float t = Mathf.Clamp01(Vector2.Dot(point - segA, ab) / lenSqr);
            Vector2 closest = segA + ab * t;
            return Vector2.Distance(point, closest);
        }

        private void LateUpdate()
        {
            if (!_latched || _player == null || !gameObject.activeInHierarchy)
            {
                return;
            }
            try
            {
                if (_ai != null && _ai.frozen)
                {
                    return;
                }
                // 原版朝玩家翻面已关闭，改为朝实际移动 / 蓄力目标方向翻面，避免倒着走
                if (_ai == null || !_ai.rotateTowardsPlayer)
                {
                    float vx = _lastMoveVelocity.x;
                    if (Mathf.Abs(vx) > 0.25f && Time.time >= _nextFlipTime)
                    {
                        Vector3 scale = transform.localScale;
                        float absX = Mathf.Abs(scale.x);
                        float targetX = vx < 0f ? -absX : absX;
                        if (!Mathf.Approximately(scale.x, targetX))
                        {
                            scale.x = targetX;
                            transform.localScale = scale;
                            _nextFlipTime = Time.time + 0.12f;
                        }
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 莎布朝向更新失败: " + e.Message);
            }
        }

        // 从 AIController 取敌人列表：优先只读反射它的私有静态 List，避免原版 public enemies 属性每次 new List 造成 GC；
        // 反射失败时退化为原版 public enemies 快照，保证功能不受影响。
        private static List<AIComponent> GetEnemyList()
        {
            if (AIController.SharedInstance == null)
            {
                return null;
            }
            if (!_aiComponentsFieldLookedUp)
            {
                _aiComponentsFieldLookedUp = true;
                try
                {
                    _aiComponentsField = typeof(AIController).GetField("aiComponents", BindingFlags.Static | BindingFlags.NonPublic);
                }
                catch (Exception)
                {
                    _aiComponentsField = null;
                }
            }
            if (_aiComponentsField != null)
            {
                List<AIComponent> list = _aiComponentsField.GetValue(null) as List<AIComponent>;
                if (list != null)
                {
                    return list;
                }
            }
            return AIController.SharedInstance.enemies;
        }

        private static bool IsBoomer(AIComponent ai)
        {
            if (ai == null)
            {
                return false;
            }
            string name = ai.gameObject.name;
            return name.StartsWith("Boomer", StringComparison.Ordinal)
                || name.StartsWith("BigBoomer", StringComparison.Ordinal);
        }

        private static Vector2 GetAIPosition(AIComponent ai)
        {
            if (ai == null)
            {
                return Vector2.zero;
            }
            MoveComponent2D move = ai.moveComponent;
            Rigidbody2D rb = move != null ? move.Rb : null;
            if (rb == null)
            {
                rb = ai.GetComponent<Rigidbody2D>();
            }
            return rb != null ? rb.position : (Vector2)ai.transform.position;
        }

        // 计算 GameObject 上圆形碰撞体的世界半径（考虑缩放），用于“冲锋实际撞到自爆虫”的判定
        private static float GetWorldColliderRadius(GameObject go, float fallback)
        {
            if (go == null)
            {
                return fallback;
            }
            CircleCollider2D circle = go.GetComponent<CircleCollider2D>();
            if (circle == null)
            {
                return fallback;
            }
            Vector3 scale = go.transform.lossyScale;
            return circle.radius * Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y));
        }

        // 找索敌半径内最近的一只 Boomer / BigBoomer，作为蓄力瞄准目标（只瞄准，不在这里踹）
        private AIComponent FindKickTarget(Vector2 shubPos)
        {
            List<AIComponent> enemies = GetEnemyList();
            if (enemies == null)
            {
                return null;
            }
            float bestSqr = _kickRadius * _kickRadius;
            AIComponent best = null;
            for (int i = 0; i < enemies.Count; i++)
            {
                AIComponent ai = enemies[i];
                if (ai == null || ai == _ai || !ai.gameObject.activeInHierarchy || !IsBoomer(ai))
                {
                    continue;
                }
                Vector2 p = GetAIPosition(ai);
                float d = (p - shubPos).sqrMagnitude;
                if (d <= bestSqr)
                {
                    bestSqr = d;
                    best = ai;
                }
            }
            return best;
        }

        // 开始踹自爆虫：播放完整 Windup 动画与蓄力音效，期间锁定并持续跟踪目标方向
        private void BeginKick(AIComponent target, Vector2 shubPos)
        {
            _kickTarget = target;
            Vector2 dir = GetAIPosition(target) - shubPos;
            if (dir.sqrMagnitude < 0.0001f)
            {
                dir = Vector2.right;
            }
            _kickAimDir = dir.normalized;
            _kickPhase = KickPhase.Windup;
            _kickPhaseEndTime = Time.time + _originalWindupTime;
            _kickedThisCharge.Clear();
            _lastMoveVelocity = _kickAimDir * _originalRunSpeed;
            _nextFlipTime = 0f;
            Animator animator = _ai != null ? _ai.animator : null;
            if (animator != null && animator.enabled && animator.isActiveAndEnabled)
            {
                animator.ResetTrigger("Special");
                animator.SetTrigger("Windup");
            }
            if (_windupSfx != null)
            {
                _windupSfx.Play();
            }
        }

        // 蓄力/冲锋阶段推进：蓄力阶段刹车并跟踪目标；时间到后播放 Special + 冲锋音效，
        // 以原版 runSpeed 的一半作为初速（同样 drag/时长下积分距离正好是战斗冲锋的一半），由 MoveSystem2D 自然衰减移动。
        private void UpdateKickPhase(Vector2 playerPos, Vector2 shubPos)
        {
            if (_kickPhase == KickPhase.Windup)
            {
                UpdateKickAim(shubPos);
                _lastMoveVelocity = _kickAimDir * _originalRunSpeed;
                BrakeToStop();
                if (Time.time >= _kickPhaseEndTime)
                {
                    LaunchKickCharge(shubPos);
                }
                return;
            }
            if (_kickPhase == KickPhase.Charge)
            {
                Vector2 actualVelocity = _move.vector;
                _lastMoveVelocity = actualVelocity.sqrMagnitude > 0.0001f ? actualVelocity : _kickAimDir;
                CheckChargeCollisions(shubPos, playerPos);
                if (Time.time >= _kickPhaseEndTime)
                {
                    EndKick();
                }
            }
        }

        private void UpdateKickAim(Vector2 shubPos)
        {
            if (_kickTarget == null)
            {
                return;
            }
            GameObject go = _kickTarget.gameObject;
            if (go == null || !go.activeInHierarchy)
            {
                return;
            }
            Vector2 dir = GetAIPosition(_kickTarget) - shubPos;
            if (dir.sqrMagnitude > 0.0001f)
            {
                _kickAimDir = dir.normalized;
            }
        }

        // 蓄力开始时快速但平滑地把游走速度刹停，避免急停；仍用 MoveSystem2D 的 drag 折算矢量
        private void BrakeToStop()
        {
            float decay = Mathf.Exp(-_move.drag * Time.fixedDeltaTime);
            if (decay < 0.05f)
            {
                decay = 0.05f;
            }
            Vector2 actual = _move.vector;
            Vector2 braked = Vector2.MoveTowards(actual, Vector2.zero, _speed * 8f * Time.fixedDeltaTime);
            _move.vector = braked / decay;
        }

        private void LaunchKickCharge(Vector2 shubPos)
        {
            UpdateKickAim(shubPos);
            _kickPhase = KickPhase.Charge;
            float remaining = Mathf.Max(0.05f, _originalSpecialCooldown - _originalWindupTime);
            _kickPhaseEndTime = Time.time + remaining;
            _kickedThisCharge.Clear();
            Animator animator = _ai != null ? _ai.animator : null;
            if (animator != null && animator.enabled && animator.isActiveAndEnabled)
            {
                animator.ResetTrigger("Windup");
                animator.SetTrigger("Special");
            }
            Vector2 launchVelocity = _kickAimDir * (_originalRunSpeed * _kickChargeFactor);
            _move.vector = launchVelocity;
            _lastMoveVelocity = launchVelocity;
            if (_runningSfx != null)
            {
                _runningSfx.Play();
            }
        }

        // 只有冲锋途中莎布与自爆虫的圆形碰撞体真正重叠时才把它踹向玩家；每只每次冲锋只踹一次
        private void CheckChargeCollisions(Vector2 shubPos, Vector2 playerPos)
        {
            List<AIComponent> enemies = GetEnemyList();
            if (enemies == null)
            {
                return;
            }
            for (int i = 0; i < enemies.Count; i++)
            {
                AIComponent ai = enemies[i];
                if (ai == null || ai == _ai || !ai.gameObject.activeInHierarchy || !IsBoomer(ai))
                {
                    continue;
                }
                if (_kickedThisCharge.Contains(ai))
                {
                    continue;
                }
                Vector2 boomerPos = GetAIPosition(ai);
                float combined = _selfColliderRadius + GetWorldColliderRadius(ai.gameObject, 0.45f);
                if ((boomerPos - shubPos).sqrMagnitude > combined * combined)
                {
                    continue;
                }
                Vector2 dir = playerPos - boomerPos;
                if (dir.sqrMagnitude < 0.0001f)
                {
                    continue;
                }
                MoveComponent2D move = ai.moveComponent;
                if (move == null)
                {
                    continue;
                }
                move.vector = dir.normalized * _kickSpeed;
                _kickedThisCharge.Add(ai);
            }
        }

        private void EndKick()
        {
            _kickPhase = KickPhase.None;
            _kickTarget = null;
            _kickAimDir = Vector2.zero;
            _kickPhaseEndTime = 0f;
            _kickedThisCharge.Clear();
            // 冲锋结束后立刻重新挑选游走目标点，避免惯性冲着旧目标继续走
            _hasRoamTarget = false;
        }
    }
}
