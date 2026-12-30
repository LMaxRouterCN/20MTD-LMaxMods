using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.Core;
using flanne.Pickups;
using flanne.Player;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace LMaxAutoGame
{
    // 自动托管主控制器（DontDestroyOnLoad 常驻，跨场景自动绑定新一局的玩家）。
    // 设计原则：
    //   - 不注入虚拟键鼠，直接驱动原版已有的状态机与瞄准接口：
    //       * 走位：写 PlayerController.moveVec 的 backing field（与原版 OnMove 写入的是同一个字段）
    //       * 瞄准：写 ShootingCursor.cursorPosition 并调用 AnchorCursor，让原版 PointAtMouse / Gun 读它
    //       * 开火：直接切换原版 PlayerController 状态机 IdleState ↔ ShootingState（自动获得射击/换弹/移速惩罚/动画）
    //   - 只读 AIController 的静态敌人列表和 Physics2D 层查询，不接管物理，不创建任何子弹。
    //   - 执行顺序设为 -10000：保证在 PlayerController.Update / PointAtMouse.Update / Gun.Update 之前写入本帧输入。
    [DefaultExecutionOrder(-10000)]
    internal sealed class AutoGameBot : MonoBehaviour
    {
        internal static AutoGameBot Instance;

        // 反射缓存：PlayerController.moveVec 的自动属性 backing field
        private static AccessTools.FieldRef<PlayerController, Vector3> _moveVecRef;
        // 反射缓存：ShootingCursor.cursorPosition 的自动属性 backing field
        private static AccessTools.FieldRef<ShootingCursor, Vector2> _cursorPosRef;
        // 反射缓存：AIController 的私有静态敌人列表
        private static readonly FieldInfo AiComponentsField =
            typeof(AIController).GetField("aiComponents", BindingFlags.Static | BindingFlags.NonPublic);
        // 反射缓存：ShootingCursor.AnchorCursor(Vector2) 的委托（失败时退回缓存参数的 MethodInfo.Invoke）
        private static Action<ShootingCursor, Vector2> _anchorCursorAction;
        private static MethodInfo _anchorCursorMethod;
        private static object[] _anchorCursorArgs;
        private static bool _anchorResolved;
        private static bool _anchorBrokenLogged;

        // 当前战斗绑定
        private PlayerController _pc;
        private GameController _gc;
        private ShootingCursor _sc;
        private Camera _cam;
        private bool _bound;
        private bool _enabled;
        private bool _savedAutoAim;
        private int _enemyProjectileMask;

        // 战斗内运行状态
        private List<AIComponent> _aiList;
        private Vector3 _anchor;                 // 开局点，缰绳以此为中心
        private bool _anchorSet;
        private Vector3 _smoothedDir;            // 平滑后的走位方向
        private bool _retreating;
        private float _retreatTime;
        private int _shootStateEnterFrame = -100; // 最近一次切入 ShootingState 的帧号，用于避开 Gun.StartShooting 的延迟置位竞态
        private XPPickup _pickupTarget;
        private float _nextPickupScanTime;

        // 复用的数据缓冲，避免每帧分配
        private readonly List<AutoGameEnemyInfo> _threats = new List<AutoGameEnemyInfo>(64);
        private readonly List<AutoGameProjectileInfo> _projectiles = new List<AutoGameProjectileInfo>(32);
        private readonly Collider2D[] _projectileColliders = new Collider2D[32];
        private readonly Dictionary<AIComponent, EnemyShape> _shapeCache = new Dictionary<AIComponent, EnemyShape>(128);
        private readonly List<AIComponent> _shapePruneBuffer = new List<AIComponent>(16);

        private struct EnemyShape
        {
            public Vector2 LocalCenter; // 碰撞体中心在本体局部空间的位置
            public float LocalRadius;   // 本体局部空间下的最大半长
        }

        // 调试快照：最近一次瞄准写入的目标点/目标中心/目标名（只读，供排查瞄准偏差时使用）
        internal Vector2 DebugAimWorldPoint { get; private set; }
        internal Vector2 DebugTargetCenter { get; private set; }
        internal string DebugTargetName { get; private set; }

        // 给 HUD 判断是否显示「正在托管中」：仅在托管开启、战斗中、玩家存活且未被暂停时显示
        internal bool IsHudVisible()
        {
            if (!_enabled || !_bound || _pc == null) return false;
            if (SceneManager.GetActiveScene().name != "Battle") return false;
            if (_pc.playerHealth == null || _pc.playerHealth.hp <= 0) return false;
            if (_gc == null || !(_gc.CurrentState is CombatState)) return false;
            if (PauseController.isPaused) return false;
            return true;
        }

        // 给 Harmony 前缀判断：托管开启且身处一场存活战斗时，压制原版空格自动瞄准
        internal bool SuppressesAutoAimInput
        {
            get
            {
                if (!_enabled || !_bound || _pc == null) return false;
                if (SceneManager.GetActiveScene().name != "Battle") return false;
                return _pc.playerHealth != null && _pc.playerHealth.hp > 0;
            }
        }

        private void Awake()
        {
            Instance = this;
            SceneManager.sceneLoaded += HandleSceneLoaded;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            SceneManager.sceneLoaded -= HandleSceneLoaded;
        }

        // 切场景时清空所有场景对象引用与状态；新场景是 Battle 时会在下一次 Update 里重新绑定。
        private void HandleSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            ResetBattleState();
        }

        private void ResetBattleState()
        {
            _pc = null;
            _boundPc = null;
            _gc = null;
            _sc = null;
            _cam = null;
            _bound = false;
            _enabled = false;
            _savedAutoAim = false;
            _aiList = null;
            _anchorSet = false;
            _smoothedDir = Vector3.zero;
            _retreating = false;
            _retreatTime = 0f;
            _shootStateEnterFrame = -100;
            _pickupTarget = null;
            _nextPickupScanTime = 0f;
            _threats.Clear();
            _projectiles.Clear();
            _shapeCache.Clear();
            _enemyProjectileMask = 0;
        }

        // 记录当前绑定的 PlayerController，用来检测换局（同一场景也可能重建玩家）
        private PlayerController _boundPc;

        private void Update()
        {
            try
            {
                if (SceneManager.GetActiveScene().name != "Battle")
                {
                    if (_bound) ResetBattleState();
                    return;
                }

                if (_pc == null)
                {
                    _pc = PlayerController.Instance;
                    if (_pc == null) return;
                }
                if (!_bound || !ReferenceEquals(_pc, _boundPc)) Bind(_pc);

                if (_gc == null) _gc = FindObjectOfType<GameController>();
                if (_sc == null)
                {
                    _sc = ShootingCursor.Instance;
                    if (_sc != null && _enabled)
                    {
                        _savedAutoAim = _sc.autoAim;
                        _sc.autoAim = false;
                    }
                }
                if (_cam == null || !_cam) _cam = Camera.main;
                if (!_anchorSet)
                {
                    _anchor = _pc.transform.position;
                    _anchorSet = true;
                }

                bool alive = _pc.playerHealth != null && _pc.playerHealth.hp > 0;

                // 清理“幽灵开火”：Gun.StartShooting() 是等一帧再把 isShooting 置 true 的协程，
                // 如果我们在那一帧内就切回 IdleState，StopShooting() 会因为 isShooting 还是 false 直接返回，
                // 下一帧协程仍会把 isShooting 置 true 导致 IdleState 里凭空射出子弹。这里在非射击态强制收回。
                if (alive && _pc.gun != null && _pc.gun.isShooting && !(_pc.CurrentState is ShootingState))
                {
                    _pc.gun.StopShooting();
                }

                HandleHotkey();

                if (!_enabled || !alive) return;
                if (_sc != null) _sc.autoAim = false;

                bool combat = _gc != null && _gc.CurrentState is CombatState && !PauseController.isPaused;
                if (!combat) return;
                if (Time.deltaTime <= 0f) return;

                TickControl();
            }
            catch (Exception e)
            {
                // 任何异常都不能让游戏主循环炸掉；限频打印方便排查
                if (Time.frameCount % 300 < 2)
                {
                    AutoGamePlugin.Log.LogWarning("[LMaxAutoGame] Update failed: " + e);
                }
            }
        }

        // 绑定一局的 PlayerController：初始化状态，并按 DefaultEnabled 决定是否立即接管与压制原版 autoAim。
        private void Bind(PlayerController pc)
        {
            _bound = true;
            _boundPc = pc;
            _pc = pc;
            _gc = FindObjectOfType<GameController>();
            _sc = ShootingCursor.Instance;
            _cam = Camera.main;

            _aiList = null;
            _anchor = pc.transform.position;
            _anchorSet = true;
            _smoothedDir = Vector3.zero;
            _retreating = false;
            _retreatTime = 0f;
            _shootStateEnterFrame = -100;
            _pickupTarget = null;
            _nextPickupScanTime = 0f;
            _threats.Clear();
            _projectiles.Clear();
            _shapeCache.Clear();
            _enemyProjectileMask = ResolveEnemyProjectileMask();

            _savedAutoAim = _sc != null && _sc.autoAim;
            _enabled = AutoGameSettings.DefaultEnabled;
            if (_enabled && _sc != null)
            {
                _savedAutoAim = _sc.autoAim;
                _sc.autoAim = false;
            }

            AutoGamePlugin.Log.LogInfo("[LMaxAutoGame] 绑定新战斗：enabled=" + _enabled
                + " autoAimSaved=" + _savedAutoAim
                + " enemyProjectileMask=" + _enemyProjectileMask);
        }

        private static int ResolveEnemyProjectileMask()
        {
            int layer = (int)TagLayerUtil.EnemyProjectile;
            if (layer < 0) layer = LayerMask.NameToLayer("EnemyProjectile");
            return layer >= 0 ? (1 << layer) : 0;
        }

        // 热键：Ctrl+Alt+Space 翻转本局托管开关（左右 Ctrl / Alt 都算）
        private void HandleHotkey()
        {
            Keyboard kb = Keyboard.current;
            if (kb == null) return;
            bool ctrl = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed;
            bool alt = kb.leftAltKey.isPressed || kb.rightAltKey.isPressed;
            if (ctrl && alt && kb.spaceKey.wasPressedThisFrame)
            {
                SetEnabled(!_enabled, true);
            }
        }

        // 开关托管。关闭时把移动权交还玩家输入、停止托管触发的射击状态、恢复原版 autoAim。
        private void SetEnabled(bool on, bool announce)
        {
            if (_enabled == on) return;
            _enabled = on;

            if (on)
            {
                if (_sc != null)
                {
                    _savedAutoAim = _sc.autoAim;
                    _sc.autoAim = false;
                }
                if (_pc != null)
                {
                    _anchor = _pc.transform.position;
                    _anchorSet = true;
                }
                _smoothedDir = Vector3.zero;
                _retreating = false;
                _retreatTime = 0f;
                _shootStateEnterFrame = -100;
                _pickupTarget = null;
                _nextPickupScanTime = 0f;
            }
            else
            {
                if (_pc != null)
                {
                    ReleaseMovementToPlayerInput(_pc);
                    if (_pc.CurrentState is ShootingState)
                    {
                        _pc.ChangeState<IdleState>();
                    }
                }
                if (_sc != null) _sc.autoAim = _savedAutoAim;
                _smoothedDir = Vector3.zero;
                _retreating = false;
                _retreatTime = 0f;
            }

            if (announce)
            {
                AutoGamePlugin.Log.LogInfo("[LMaxAutoGame] Ctrl+Alt+Space 切换：托管 " + (_enabled ? "ON" : "OFF"));
            }
        }

        // 把 moveVec 还原为玩家当前真实输入方向（读取原版 Move 动作；没按键就是零向量）
        private static void ReleaseMovementToPlayerInput(PlayerController pc)
        {
            Vector3 vec = Vector3.zero;
            try
            {
                if (pc.playerInput != null && pc.playerInput.actions != null)
                {
                    InputAction move = pc.playerInput.actions.FindAction("Move", false);
                    if (move != null)
                    {
                        Vector2 v = move.ReadValue<Vector2>();
                        vec = new Vector3(v.x, v.y, 0f);
                        if (vec.sqrMagnitude > 1e-6f) vec.Normalize();
                    }
                }
            }
            catch (Exception e)
            {
                AutoGamePlugin.Log.LogWarning("[LMaxAutoGame] 读取 Move 动作恢复玩家输入失败：" + e.Message);
            }
            WriteMoveVec(pc, vec);
        }

        // ---------- 每帧托管控制 ----------
        private void TickControl()
        {
            PlayerController pc = _pc;
            if (pc == null) return;
            Vector2 playerPos = pc.transform.position;

            // 1) 采集敌人、选最近目标、维护形状缓存
            if (_aiList == null && AiComponentsField != null)
            {
                _aiList = AiComponentsField.GetValue(null) as List<AIComponent>;
            }
            _threats.Clear();
            AIComponent target = null;
            Vector2 targetCenter = Vector2.zero;
            Vector2 targetVelocity = Vector2.zero;
            float nearestSurface = float.PositiveInfinity;

            if (_aiList != null)
            {
                PruneShapeCacheIfNeeded();
                for (int i = 0; i < _aiList.Count; i++)
                {
                    AIComponent e = _aiList[i];
                    if (ReferenceEquals(e, null)) continue;
                    GameObject go = e.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    // 跳过被动单位（与 AIController.GetClosestAIPos 相同的过滤条件）
                    string tag = go.tag;
                    if (!string.IsNullOrEmpty(tag) && tag.IndexOf("Passive", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    Health health = e.GetComponentInParent<Health>();
                    if (health != null && health.isDead) continue;

                    GetEnemyCenterAndRadius(e, out Vector2 center, out float radius);
                    Vector2 vel = e.moveComponent != null ? e.moveComponent.vector : Vector2.zero;
                    Vector2 delta = center - playerPos;
                    float centerDist = delta.magnitude;
                    float surface = centerDist - radius;

                    AutoGameEnemyInfo info = new AutoGameEnemyInfo
                    {
                        Position = center,
                        Velocity = vel,
                        Radius = radius,
                        SurfaceDistance = surface,
                        CenterDistance = centerDist,
                    };
                    _threats.Add(info);

                    if (surface < nearestSurface)
                    {
                        nearestSurface = surface;
                        target = e;
                        targetCenter = center;
                        targetVelocity = vel;
                    }
                }
            }

            // 2) 采集敌方弹幕（EnemyProjectile 层）
            _projectiles.Clear();
            if (_enemyProjectileMask != 0 && AutoGameSettings.ProjectileAvoidStrength > 0f)
            {
                int count = Physics2D.OverlapCircleNonAlloc(playerPos, AutoGameSettings.ProjectileAvoidRadius,
                    _projectileColliders, _enemyProjectileMask);
                for (int i = 0; i < count; i++)
                {
                    Collider2D col = _projectileColliders[i];
                    if (col == null) continue;
                    Vector2 pos = col.bounds.center;
                    Vector2 vel = Vector2.zero;
                    MoveComponent2D mc = col.GetComponentInParent<MoveComponent2D>();
                    if (mc != null) vel = mc.vector;
                    if (vel.sqrMagnitude < 0.01f)
                    {
                        Rigidbody2D rb = col.attachedRigidbody;
                        if (rb != null) vel = rb.velocity;
                    }
                    _projectiles.Add(new AutoGameProjectileInfo { Position = pos, Velocity = vel });
                }
            }

            // 3) 定期扫描经验球（不每帧 FindObjectsOfType），玩家安全时才会去捡
            XPPickup pickup = ValidatePickupTarget(playerPos);
            if (Time.time >= _nextPickupScanTime)
            {
                _nextPickupScanTime = Time.time + AutoGameSettings.PickupScanInterval;
                _pickupTarget = FindNearestPickup(playerPos);
                pickup = _pickupTarget;
            }

            // 4) 撤退滞回：靠近到 RetreatStartDistance 以下开始撤，拉开到 ResumeFireDistance 以上恢复射击
            if (float.IsPositiveInfinity(nearestSurface))
            {
                _retreating = false;
                _retreatTime = 0f;
            }
            else if (nearestSurface < AutoGameSettings.RetreatStartDistance)
            {
                if (!_retreating)
                {
                    _retreating = true;
                    _retreatTime = 0f;
                }
            }
            else if (nearestSurface > AutoGameSettings.ResumeFireDistance)
            {
                _retreating = false;
                _retreatTime = 0f;
            }
            if (_retreating)
            {
                _retreatTime += Time.deltaTime;
            }

            // 5) 走位：纯函数求解方向 → 平滑 → 写回原版 moveVec
            Vector2 desired = AutoGameSteering.Solve(_threats, _projectiles, playerPos, _anchor,
                pickup != null, pickup != null ? (Vector2)pickup.transform.position : Vector2.zero,
                AutoGameSettings.OrbitDirection);
            Vector3 desired3 = new Vector3(desired.x, desired.y, 0f);
            if (desired3.sqrMagnitude < 1e-5f)
            {
                // 没有走位意图时平滑刹停
                _smoothedDir = Vector3.MoveTowards(_smoothedDir, Vector3.zero, AutoGameSettings.StopDeceleration * Time.deltaTime);
            }
            else
            {
                float smoothT = 1f - Mathf.Exp(-AutoGameSettings.TurnSharpness * Time.deltaTime);
                _smoothedDir = Vector3.Lerp(_smoothedDir, desired3, smoothT);
                if (_smoothedDir.sqrMagnitude > 1e-5f) _smoothedDir.Normalize();
            }
            WriteMoveVec(pc, _smoothedDir);

            // 6) 瞄准：向最近敌人（带提前量）写准星位置
            if (target != null && _sc != null && _cam != null)
            {
                Vector2 aimPoint = targetCenter;
                if (AutoGameSettings.EnableTargetLead && pc.gun != null && pc.gun.gunData != null)
                {
                    float projectileSpeed = ReadProjectileSpeed(pc);
                    if (projectileSpeed > 0.5f)
                    {
                        float travel = Vector2.Distance(playerPos, targetCenter) / projectileSpeed;
                        travel = Mathf.Clamp(travel * AutoGameSettings.LeadFactor, 0f, AutoGameSettings.MaxLeadTime);
                        aimPoint += targetVelocity * travel;
                    }
                }
                Vector3 screen = _cam.WorldToScreenPoint(new Vector3(aimPoint.x, aimPoint.y, 0f));
                WriteCursor(_sc, new Vector2(screen.x, screen.y));
                DebugAimWorldPoint = aimPoint;
                DebugTargetCenter = targetCenter;
                DebugTargetName = target.name;
            }
            else if (target == null)
            {
                DebugTargetName = null;
            }

            // 7) 开火：只用原版状态机 IdleState ↔ ShootingState 切换来开始/停止射击
            bool canShoot = pc.gun != null && pc.gun.gunData != null && pc.ammo != null && !pc.ammo.outOfAmmo
                && pc.gun.shooters != null && pc.gun.shooters.Count > 0;
            bool retreatAllowShoot = !_retreating || !AutoGameSettings.StopFireWhenRetreating || _retreatTime >= AutoGameSettings.MaxRetreatTime;
            bool wantShoot = target != null && canShoot && retreatAllowShoot;

            if (pc.CurrentState is IdleState)
            {
                if (wantShoot)
                {
                    pc.ChangeState<ShootingState>();
                    _shootStateEnterFrame = Time.frameCount;
                }
            }
            else if (pc.CurrentState is ShootingState)
            {
                if (!wantShoot && !(pc.ammo != null && pc.ammo.outOfAmmo))
                {
                    // 等 Gun.StartShooting 的延迟协程把 isShooting 置 true 后再退出（详见 Update 里的幽灵开火说明）
                    if (Time.frameCount > _shootStateEnterFrame + 1)
                    {
                        pc.ChangeState<IdleState>();
                    }
                }
                // 弹匣打空时由原版 ShootingState → ReloadState 自行处理，不抢状态
            }

            if (AutoGameSettings.VerboseLog && Time.frameCount % 30 == 0)
            {
                AutoGamePlugin.Log.LogInfo("[LMaxAutoGame] enemies=" + _threats.Count + " proj=" + _projectiles.Count
                    + " nearest=" + nearestSurface.ToString("F2") + " retreat=" + _retreating
                    + " target=" + (target != null ? target.name : "null")
                    + " move=" + _smoothedDir.ToString("F2") + " state=" + (pc.CurrentState != null ? pc.CurrentState.GetType().Name : "null"));
            }
        }

        private static float ReadProjectileSpeed(PlayerController pc)
        {
            try
            {
                if (pc.stats != null && pc.gun != null && pc.gun.gunData != null)
                {
                    return pc.stats[StatType.ProjectileSpeed].Modify(pc.gun.gunData.projectileSpeed);
                }
                if (pc.gun != null && pc.gun.gunData != null) return pc.gun.gunData.projectileSpeed;
            }
            catch (Exception)
            {
                // 忽略：退回兜底值
            }
            return AutoGameSettings.ProjectileSpeedFallback;
        }

        private XPPickup ValidatePickupTarget(Vector2 playerPos)
        {
            if (_pickupTarget == null) return null;
            GameObject go = _pickupTarget.gameObject;
            if (go == null || !go.activeInHierarchy || go.transform.IsChildOf(_pc.transform))
            {
                _pickupTarget = null;
                return null;
            }
            float maxDist = AutoGameSettings.PickupSeekRadius * 1.35f;
            if (((Vector2)go.transform.position - playerPos).sqrMagnitude > maxDist * maxDist)
            {
                _pickupTarget = null;
                return null;
            }
            return _pickupTarget;
        }

        private XPPickup FindNearestPickup(Vector2 playerPos)
        {
            if (AutoGameSettings.PickupWeight <= 0f || AutoGameSettings.PickupSeekRadius <= 0f) return null;
            XPPickup[] pickups = FindObjectsOfType<XPPickup>();
            XPPickup best = null;
            float bestSq = AutoGameSettings.PickupSeekRadius * AutoGameSettings.PickupSeekRadius;
            for (int i = 0; i < pickups.Length; i++)
            {
                XPPickup p = pickups[i];
                if (ReferenceEquals(p, null)) continue;
                GameObject go = p.gameObject;
                if (go == null || !go.activeInHierarchy) continue;
                if (_pc != null && go.transform.IsChildOf(_pc.transform)) continue; // 已经被吸走
                float sq = ((Vector2)go.transform.position - playerPos).sqrMagnitude;
                if (sq < bestSq)
                {
                    bestSq = sq;
                    best = p;
                }
            }
            return best;
        }

        // 取敌人碰撞体中心/半径：每个敌人只解析一次局部形状，之后按当前 transform 的缩放/旋转换算到世界空间。
        private void GetEnemyCenterAndRadius(AIComponent e, out Vector2 center, out float radius)
        {
            Transform t = e.transform;
            if (!_shapeCache.TryGetValue(e, out EnemyShape shape))
            {
                Vector2 localCenter = Vector2.zero;
                float localRadius = 0.45f;
                float bestExtent = -1f;
                Collider2D[] cols = e.GetComponentsInChildren<Collider2D>();
                for (int i = 0; i < cols.Length; i++)
                {
                    Collider2D c = cols[i];
                    if (c == null || !c.enabled) continue;
                    Bounds b = c.bounds;
                    float extent = Mathf.Max(b.extents.x, b.extents.y);
                    Vector3 scale = t.lossyScale;
                    float maxScale = Mathf.Max(0.01f, Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y)));
                    float candidateLocal = extent / maxScale;
                    if (candidateLocal > bestExtent)
                    {
                        bestExtent = candidateLocal;
                        localRadius = candidateLocal;
                        localCenter = t.InverseTransformPoint(b.center);
                    }
                }
                shape = new EnemyShape { LocalCenter = localCenter, LocalRadius = Mathf.Clamp(localRadius, 0.15f, 8f) };
                _shapeCache[e] = shape;
            }

            Vector3 scaleNow = t.lossyScale;
            float scaleNowMax = Mathf.Max(0.01f, Mathf.Max(Mathf.Abs(scaleNow.x), Mathf.Abs(scaleNow.y)));
            center = t.TransformPoint(shape.LocalCenter);
            radius = shape.LocalRadius * scaleNowMax;
        }

        private void PruneShapeCacheIfNeeded()
        {
            if (_shapeCache.Count <= 512) return;
            _shapePruneBuffer.Clear();
            foreach (KeyValuePair<AIComponent, EnemyShape> kv in _shapeCache)
            {
                if (ReferenceEquals(kv.Key, null)) _shapePruneBuffer.Add(kv.Key);
            }
            for (int i = 0; i < _shapePruneBuffer.Count; i++) _shapeCache.Remove(_shapePruneBuffer[i]);
            _shapePruneBuffer.Clear();
        }

        // ---------- 原版接口写入 ----------
        private static void WriteMoveVec(PlayerController pc, Vector3 value)
        {
            if (pc == null) return;
            if (_moveVecRef == null)
            {
                _moveVecRef = AccessTools.FieldRefAccess<PlayerController, Vector3>("<moveVec>k__BackingField");
            }
            _moveVecRef(pc) = value;
        }

        private static void WriteCursor(ShootingCursor sc, Vector2 screenPos)
        {
            if (sc == null) return;
            if (_cursorPosRef == null)
            {
                _cursorPosRef = AccessTools.FieldRefAccess<ShootingCursor, Vector2>("<cursorPosition>k__BackingField");
            }
            _cursorPosRef(sc) = screenPos;

            // AnchorCursor 只负责挪准星贴图（RectTransform）；即使这里失败，cursorPosition 也已经写入，不影响瞄准与开火。
            if (!_anchorResolved)
            {
                _anchorResolved = true;
                _anchorCursorMethod = AccessTools.Method(typeof(ShootingCursor), "AnchorCursor", new[] { typeof(Vector2) });
                if (_anchorCursorMethod != null)
                {
                    try
                    {
                        _anchorCursorAction = (Action<ShootingCursor, Vector2>)Delegate.CreateDelegate(
                            typeof(Action<ShootingCursor, Vector2>), null, _anchorCursorMethod);
                    }
                    catch (Exception)
                    {
                        _anchorCursorAction = null;
                    }
                    if (_anchorCursorAction == null)
                    {
                        _anchorCursorArgs = new object[1];
                    }
                }
            }

            try
            {
                if (_anchorCursorAction != null)
                {
                    _anchorCursorAction(sc, screenPos);
                }
                else if (_anchorCursorMethod != null && _anchorCursorArgs != null)
                {
                    _anchorCursorArgs[0] = screenPos;
                    _anchorCursorMethod.Invoke(sc, _anchorCursorArgs);
                }
            }
            catch (Exception e)
            {
                if (!_anchorBrokenLogged)
                {
                    _anchorBrokenLogged = true;
                    AutoGamePlugin.Log.LogWarning("[LMaxAutoGame] AnchorCursor 调用失败（仅影响准星贴图位置）：" + e.Message);
                }
            }
        }
    }
}
