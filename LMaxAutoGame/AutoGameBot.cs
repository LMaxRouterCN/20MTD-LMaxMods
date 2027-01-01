using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.Core;
using flanne.Pickups;
using flanne.Player;
using HarmonyLib;
using LMaxBotCore;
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

        // 自动选升级：记录当前这次升级菜单是否已经确认过，离开 PowerupMenuState 后复位。
        private bool _autoUpgradeSelected;
        // 是否由托管临时把系统鼠标指针恢复为可见；关闭托管/离开战斗时按原版状态还原。
        private bool _cursorShownByAutoGame;

        // 跨模组只读目标桥（可选）：通过反射接入 LMaxLanCoop 客户端同步到的敌人木偶，
        // 让联机客户端上的自动托管也能看到敌人并开火；未安装联机模组时保持为 null，不影响单机。
        private delegate int CollectCoopTargetsDelegate(List<Vector3> centers, List<float> radii);
        private static CollectCoopTargetsDelegate _collectCoopTargets;
        private static float _nextCoopBridgeResolveTime;
        private readonly List<Vector3> _coopTargetCenters = new List<Vector3>(64);
        private readonly List<float> _coopTargetRadii = new List<float>(64);

        // 复用的数据缓冲，避免每帧分配（1.2.0 起改用共享求解器数据类型，额外支持障碍物与爆炸危险区）
        private readonly List<BotEnemyInfo> _threats = new List<BotEnemyInfo>(64);
        private readonly List<BotProjectileInfo> _projectiles = new List<BotProjectileInfo>(32);
        private readonly List<BotObstacleInfo> _obstacles = new List<BotObstacleInfo>(16);
        private readonly List<BotHazardInfo> _hazards = new List<BotHazardInfo>(16);
        private readonly HashSet<int> _hazardSeenIds = new HashSet<int>();
        private readonly Collider2D[] _projectileColliders = new Collider2D[32];
        private float _nextHazardScanTime;
        // EnemyAreaProjectile 的落点预警是私有字段 _indicator；反射缓存失败时直接广播落点位置兜底
        private static readonly FieldInfo EnemyAreaIndicatorField = AccessTools.Field(typeof(EnemyAreaProjectile), "_indicator");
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
            _autoUpgradeSelected = false;
            _cursorShownByAutoGame = false;
            _threats.Clear();
            _projectiles.Clear();
            _obstacles.Clear();
            _hazards.Clear();
            _hazardSeenIds.Clear();
            _nextHazardScanTime = 0f;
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

                // 托管期间把系统鼠标指针保持可见且不锁定：玩家在另一个窗口/桌面上仍能自由移动鼠标。
                UpdateCursorFreedom();

                if (!_enabled || !alive) return;
                if (_sc != null) _sc.autoAim = false;

                // 升级菜单出现时游戏会暂停，自动托管需要在这里直接确认升级，否则会一直卡住。
                HandleAutoSelectUpgrade();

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

        // 托管开启时显示系统鼠标并解除任何锁定；关闭托管后若仍在战斗场景，则还原原版隐藏鼠标的行为。
        private void UpdateCursorFreedom()
        {
            if (_enabled)
            {
                if (!Cursor.visible)
                {
                    Cursor.visible = true;
                    _cursorShownByAutoGame = true;
                }
                if (Cursor.lockState != CursorLockMode.None)
                {
                    Cursor.lockState = CursorLockMode.None;
                }
                return;
            }
            if (_cursorShownByAutoGame)
            {
                _cursorShownByAutoGame = false;
                // 原版 ShootingCursor.OnEnable 在战斗场景固定 Cursor.visible=false；仅在这里还原战斗内的状态。
                if (SceneManager.GetActiveScene().name == "Battle") Cursor.visible = false;
            }
        }

        // 自动选升级：等待原版 PowerupMenuState 真正把选项生成并显示后，直接触发原版确认事件。
        // 全程不注入虚拟键鼠、不移动系统鼠标指针，避免托管抢玩家鼠标。
        private void HandleAutoSelectUpgrade()
        {
            if (!AutoGameSettings.AutoSelectUpgrade)
            {
                _autoUpgradeSelected = false;
                return;
            }
            GameController gc = _gc;
            if (gc == null) return;
            if (!(gc.CurrentState is PowerupMenuState))
            {
                _autoUpgradeSelected = false;
                return;
            }
            if (_autoUpgradeSelected) return;
            // panel.interactable 只有在 PlayLevelUpAnimationCR 调完 Show() 后才为 true，
            // 此时选项已生成、ConfirmEvent 也已订阅，属于可以安全确认的时机。
            if (gc.powerupMenuPanel == null || !gc.powerupMenuPanel.interactable) return;
            if (gc.powerupMenu == null) return;
            var choice = gc.powerupMenu.toggledData;
            if (choice == null) return;
            _autoUpgradeSelected = true; // 先置位，避免异常时每帧重复触发确认
            try
            {
                string choiceName = choice.name;
                gc.powerupMenu.OnConfirmClicked();
                AutoGamePlugin.Log.LogInfo("[LMaxAutoGame] 自动选择升级: " + choiceName);
            }
            catch (Exception e)
            {
                AutoGamePlugin.Log.LogWarning("[LMaxAutoGame] 自动选择升级失败: " + e);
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
            _autoUpgradeSelected = false;
            _cursorShownByAutoGame = false;
            _threats.Clear();
            _projectiles.Clear();
            _obstacles.Clear();
            _hazards.Clear();
            _hazardSeenIds.Clear();
            _nextHazardScanTime = 0f;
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

            // 1) 采集敌人、被动障碍物（树）、选最近目标、维护形状缓存
            if (_aiList == null && AiComponentsField != null)
            {
                _aiList = AiComponentsField.GetValue(null) as List<AIComponent>;
            }
            _threats.Clear();
            _obstacles.Clear();
            bool hasTarget = false;
            string targetName = null;
            Vector2 targetCenter = Vector2.zero;
            Vector2 targetVelocity = Vector2.zero;
            float nearestSurface = float.PositiveInfinity;
            int activeAiCount = 0; // 统计当前活跃 AI 数量：用于判断是否还需要走旧版联机木偶目标桥

            if (_aiList != null)
            {
                PruneShapeCacheIfNeeded();
                for (int i = 0; i < _aiList.Count; i++)
                {
                    AIComponent e = _aiList[i];
                    if (ReferenceEquals(e, null)) continue;
                    GameObject go = e.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    Health health = e.GetComponentInParent<Health>();
                    if (health != null && health.isDead) continue;

                    string tag = go.tag;
                    bool passive = !string.IsNullOrEmpty(tag) && tag.IndexOf("Passive", StringComparison.OrdinalIgnoreCase) >= 0;
                    GetEnemyCenterAndRadius(e, out Vector2 center, out float radius);
                    activeAiCount++;

                    if (passive)
                    {
                        // 1.2.0：被动单位（行走的树等）不再跳过，登记为静态障碍物，走位时主动绕开
                        _obstacles.Add(new BotObstacleInfo { Position = center, Radius = radius });
                        continue;
                    }

                    Vector2 vel = e.moveComponent != null ? e.moveComponent.vector : Vector2.zero;
                    Vector2 delta = center - playerPos;
                    float centerDist = delta.magnitude;
                    float surface = centerDist - radius;

                    _threats.Add(new BotEnemyInfo
                    {
                        Position = center,
                        Velocity = vel,
                        Radius = radius,
                    });

                    if (surface < nearestSurface)
                    {
                        nearestSurface = surface;
                        hasTarget = true;
                        targetName = e.name;
                        targetCenter = center;
                        targetVelocity = vel;
                    }
                }
            }

            // 联机客户端目标桥只作为旧版兼容兜底：0.7.1 起影子敌人（包括影子树）已在 aiComponents 里，
            // 只要本帧看见任意活跃 AI（含障碍树），就以 AI 列表为准，避免把影子树当成敌人重复加入。
            if (activeAiCount == 0)
            {
                AppendCoopTargets(playerPos, ref nearestSurface, ref hasTarget, ref targetName, ref targetCenter, ref targetVelocity);
            }

            // 2) 采集敌方弹幕（EnemyProjectile 层），并带上碰撞半径供弹幕闪避使用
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
                    float prRadius = Mathf.Clamp(Mathf.Max(col.bounds.extents.x, col.bounds.extents.y), 0.08f, 2f);
                    _projectiles.Add(new BotProjectileInfo { Position = pos, Velocity = vel, Radius = prRadius });
                }
            }

            // 2.5) 定期扫描静态危险区：Harmful / HarmfulToPlayer 标签（爆炸、火圈等）以及敌人范围落点预警
            if (Time.time >= _nextHazardScanTime)
            {
                _nextHazardScanTime = Time.time + AutoGameSettings.HazardScanInterval;
                RefreshHazards();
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

            // 5) 走位：共享纯函数求解器（敌人/稀疏区/射程带/弹幕/树木/爆炸区）→ 平滑 → 写回原版 moveVec
            Vector2 desired = BotSteering.Solve(_threats, _projectiles, _obstacles, _hazards, playerPos, _anchor,
                pickup != null, pickup != null ? (Vector2)pickup.transform.position : Vector2.zero,
                false, Vector2.zero, AutoGameSettings.OrbitDirection, AutoGameSteering.BuildParams());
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
            if (hasTarget && _sc != null && _cam != null)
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
                DebugTargetName = targetName;
            }
            else if (!hasTarget)
            {
                DebugTargetName = null;
            }

            // 7) 开火：只用原版状态机 IdleState ↔ ShootingState 切换来开始/停止射击
            bool canShoot = pc.gun != null && pc.gun.gunData != null && pc.ammo != null && !pc.ammo.outOfAmmo
                && pc.gun.shooters != null && pc.gun.shooters.Count > 0;
            bool retreatAllowShoot = !_retreating || !AutoGameSettings.StopFireWhenRetreating || _retreatTime >= AutoGameSettings.MaxRetreatTime;
            // 1.2.0：最近目标超出开火距离时不空放子弹，先由走位靠近到 FireRange 内再开火
            bool inFireRange = hasTarget && nearestSurface <= AutoGameSettings.FireRange;
            bool wantShoot = inFireRange && canShoot && retreatAllowShoot;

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
                AutoGamePlugin.Log.LogInfo("[LMaxAutoGame] enemies=" + _threats.Count + " obstacles=" + _obstacles.Count
                    + " hazards=" + _hazards.Count + " proj=" + _projectiles.Count
                    + " nearest=" + nearestSurface.ToString("F2") + " retreat=" + _retreating
                    + " inRange=" + inFireRange + " target=" + (hasTarget ? targetName : "null")
                    + " move=" + _smoothedDir.ToString("F2") + " state=" + (pc.CurrentState != null ? pc.CurrentState.GetType().Name : "null"));
            }
        }

        // 1.2.0：扫描场上会伤害玩家的静态危险区（爆炸、火圈、敌人范围投掷落点预警），统一成 BotHazardInfo。
        private void RefreshHazards()
        {
            _hazards.Clear();
            _hazardSeenIds.Clear();
            if (AutoGameSettings.HazardAvoidStrength <= 0f) return;

            // ① 原版/模组所有能伤到玩家的物体都带 HarmfulToPlayer 标签（PlayerHealth.vulnerableTags 规则）
            try
            {
                GameObject[] tagged = GameObject.FindGameObjectsWithTag("HarmfulToPlayer");
                for (int i = 0; i < tagged.Length; i++)
                {
                    AddHazardFromGameObject(tagged[i], 1f);
                }
            }
            catch (Exception)
            {
                // 标签缺失时忽略，后续 Harmful 组件扫描仍可兜底
            }

            // ② 挂着 Harmful 组件的物体（含自定义爆炸伤害），只取确实带玩家伤害标签的对象
            try
            {
                Harmful[] harmfuls = FindObjectsOfType<Harmful>();
                for (int i = 0; i < harmfuls.Length; i++)
                {
                    Harmful h = harmfuls[i];
                    if (ReferenceEquals(h, null) || h.damageAmount <= 0) continue;
                    GameObject go = h.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    string tag = go.tag;
                    if (string.IsNullOrEmpty(tag) || tag.IndexOf("HarmfulToPlayer", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    AddHazardFromGameObject(go, 1f);
                }
            }
            catch (Exception)
            {
                // 忽略：单个对象异常不影响其他危险区扫描
            }

            // ③ 敌人范围投掷物：刚出手还没落地时只有落点预警（_indicator），提前避开它的落点
            try
            {
                EnemyAreaProjectile[] areas = FindObjectsOfType<EnemyAreaProjectile>();
                for (int i = 0; i < areas.Length; i++)
                {
                    EnemyAreaProjectile area = areas[i];
                    if (ReferenceEquals(area, null) || !area.gameObject.activeInHierarchy) continue;
                    GameObject indicator = EnemyAreaIndicatorField != null ? EnemyAreaIndicatorField.GetValue(area) as GameObject : null;
                    if (indicator != null && indicator.activeInHierarchy)
                    {
                        Vector2 center;
                        float radius;
                        if (TryGetDangerBounds(indicator, out center, out radius))
                        {
                            AddHazard(center, radius, 0.85f, indicator.GetInstanceID());
                        }
                    }
                    else
                    {
                        AddHazardFromGameObject(area.gameObject, 0.85f);
                    }
                }
            }
            catch (Exception)
            {
                // 忽略：范围投掷物组件可能已被销毁
            }
        }

        private void AddHazardFromGameObject(GameObject go, float weight)
        {
            if (go == null || !go.activeInHierarchy) return;
            if (_pc != null && (go.transform.IsChildOf(_pc.transform) || _pc.transform.IsChildOf(go.transform))) return;
            Vector2 center;
            float radius;
            if (!TryGetDangerBounds(go, out center, out radius)) return;
            AddHazard(center, radius, weight, go.GetInstanceID());
        }

        private void AddHazard(Vector2 center, float radius, float weight, int instanceId)
        {
            if (!_hazardSeenIds.Add(instanceId)) return;
            _hazards.Add(new BotHazardInfo
            {
                Position = center,
                Radius = Mathf.Clamp(radius, 0.2f, 4f),
                Weight = weight,
            });
        }

        private static bool TryGetDangerBounds(GameObject go, out Vector2 center, out float radius)
        {
            center = go.transform.position;
            radius = 0.8f;
            bool has = false;
            Bounds combined = new Bounds(go.transform.position, Vector3.zero);
            Collider2D[] cols = go.GetComponentsInChildren<Collider2D>();
            for (int i = 0; i < cols.Length; i++)
            {
                Collider2D c = cols[i];
                if (c == null || !c.enabled) continue;
                if (!has)
                {
                    combined = c.bounds;
                    has = true;
                }
                else
                {
                    combined.Encapsulate(c.bounds);
                }
            }
            if (!has)
            {
                SpriteRenderer[] renderers = go.GetComponentsInChildren<SpriteRenderer>();
                for (int i = 0; i < renderers.Length; i++)
                {
                    SpriteRenderer r = renderers[i];
                    if (r == null || !r.enabled) continue;
                    if (!has)
                    {
                        combined = r.bounds;
                        has = true;
                    }
                    else
                    {
                        combined.Encapsulate(r.bounds);
                    }
                }
            }
            if (!has) return false;
            center = combined.center;
            radius = Mathf.Max(0.2f, Mathf.Max(combined.extents.x, combined.extents.y));
            return true;
        }

        // 追加联机客户端同步到的敌人木偶：只通过反射查找可选的 LMaxLanCoop.CoopTargetFeed，
        // 不引用 LMaxLanCoop 程序集，未装联机模组时这个桥保持未解析状态即可。
        private bool AppendCoopTargets(Vector2 playerPos, ref float nearestSurface, ref bool hasTarget,
            ref string targetName, ref Vector2 targetCenter, ref Vector2 targetVelocity)
        {
            EnsureCoopTargetBridge();
            if (_collectCoopTargets == null) return false;
            _coopTargetCenters.Clear();
            _coopTargetRadii.Clear();
            int count;
            try
            {
                count = _collectCoopTargets(_coopTargetCenters, _coopTargetRadii);
            }
            catch (Exception e)
            {
                // 联机模组卸载/异常时断开桥，避免每帧报错
                _collectCoopTargets = null;
                _nextCoopBridgeResolveTime = Time.unscaledTime + 5f;
                AutoGamePlugin.Log.LogWarning("[LMaxAutoGame] 联机目标桥调用失败，已暂时断开: " + e.Message);
                return false;
            }
            int n = Mathf.Min(count, Mathf.Min(_coopTargetCenters.Count, _coopTargetRadii.Count));
            for (int i = 0; i < n; i++)
            {
                Vector2 center = _coopTargetCenters[i];
                float radius = Mathf.Clamp(_coopTargetRadii[i], 0.12f, 8f);
                float surface = (center - playerPos).magnitude - radius;
                _threats.Add(new BotEnemyInfo
                {
                    Position = center,
                    Velocity = Vector2.zero,
                    Radius = radius,
                });
                if (surface < nearestSurface)
                {
                    nearestSurface = surface;
                    hasTarget = true;
                    targetName = "CoopEnemy";
                    targetCenter = center;
                    targetVelocity = Vector2.zero;
                }
            }
            return count > 0;
        }

        private static void EnsureCoopTargetBridge()
        {
            if (_collectCoopTargets != null) return;
            if (Time.unscaledTime < _nextCoopBridgeResolveTime) return;
            _nextCoopBridgeResolveTime = Time.unscaledTime + 2f;
            try
            {
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length; i++)
                {
                    Type feedType = assemblies[i].GetType("LMaxLanCoop.CoopTargetFeed", false);
                    if (feedType == null) continue;
                    MethodInfo method = feedType.GetMethod("CollectClientEnemyTargets",
                        BindingFlags.Public | BindingFlags.Static);
                    if (method == null) continue;
                    _collectCoopTargets = (CollectCoopTargetsDelegate)Delegate.CreateDelegate(
                        typeof(CollectCoopTargetsDelegate), method);
                    AutoGamePlugin.Log.LogInfo("[LMaxAutoGame] 已接入 LMaxLanCoop 客户端目标桥");
                    return;
                }
            }
            catch (Exception e)
            {
                AutoGamePlugin.Log.LogWarning("[LMaxAutoGame] 解析联机目标桥失败: " + e.Message);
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
