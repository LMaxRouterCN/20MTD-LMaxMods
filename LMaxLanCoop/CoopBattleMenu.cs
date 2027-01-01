using System;
using System.Collections;
using System.Collections.Generic;
using flanne;
using flanne.Core;
using flanne.Player;
using flanne.UI;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.4.7：联机战斗内的非暂停菜单管家（升级选择 / 暂停菜单）。
    /// 设计目标：
    /// 1. 选升级与按 ESC 都不调用 PauseController.Pause()，不冻结世界、不影响队友，只锁住本地玩家自己的移动/射击并放开鼠标；
    /// 2. 升级不再立刻弹出选择框，而是进入待选队列，屏幕中下方提示“选择n个升级(F)”，按 F 或 ESC 才打开原版升级界面；
    /// 3. 一次只选一个升级：确认后播完原版收尾动画即关面板，若队列里还有剩余升级则重新显示提示，必须再次按 F/ESC 才开下一次；
    /// 4. 全程留在 CombatState 内，不切 PowerupMenuState / PauseState，保证世界继续运行期间 CombatState 的升级、受击、拾取、死亡监听都不丢；
    /// 5. 升级动画与原版 PowerupMenuState 保持一致；0.8.6 起把“升级瞬间的角色演出”（第一次闪白、levelupAnimator、迷雾圈扩散）与“打开选择面板”（第二次闪白、面板音效、面板 Show）拆开：
    ///    升级瞬间立即播角色演出，按 F/ESC 只负责闪白/音效/打开面板，避免升级发生时看不到人物升级特效。
    /// 仅当联机会话 Active（房主或房客本地战斗）时启用；单机流程完全走原版。
    /// </summary>
    internal sealed class CoopBattleMenu : MonoBehaviour
    {
        public static CoopBattleMenu Instance { get; private set; }

        private enum Mode
        {
            None,
            Pause,
            Options,
            Synergies,
            UpgradeOpening,
            UpgradeChoosing,
            UpgradeClosing,
            GunEvoOpening,
            GunEvoChoosing,
            GunEvoClosing,
        }

        private enum ChoiceKind
        {
            Powerup,
            GunEvolution,
        }

        private GameController _gc;

        // 待选升级队列：每级一次（20 级为枪械进化）；列表头部就是下一次 F/ESC 要处理的类型。
        private readonly Queue<ChoiceKind> _pending = new Queue<ChoiceKind>();

        private Mode _mode = Mode.None;

        // 本地玩家是否已被本菜单锁住（与 BoolToggle 的 Flip/UnFlip 严格配对）。
        private bool _locked;
        private ShootingCursor _cursor;
        private bool _hasSavedAutoAim;
        private bool _savedAutoAim;

        // 协程取消令牌：任何强制清理递增它，旧协程醒来发现不匹配就静默退出。
        private int _token;
        private Coroutine _routine;

        // 0.8.6：升级瞬间的角色演出独立于菜单模式运行（协程令牌与菜单令牌分开，开/关面板不会打断角色特效）。
        private int _fxToken;
        private Coroutine _fxRoutine;
        private int _levelUpFogTweenId = -1;
        // 演出协程（含雾圈收回）是否仍在跑；离开战斗/重开/打断时需要强制中止。
        private bool _levelUpPresentationActive;
        // 是否处在升级演出开场 0.6 秒内；按 F/ESC 打开面板时若为真，先等角色演出播完再弹面板。
        private bool _levelUpPreludeActive;

        // 记录枪械进化的原版视觉动画是否正在进行，外部打断时需要把枪械动画恢复原状。
        private bool _gunEvoVisualActive;

        // 子菜单通过 ESC 由 UI Cancel 事件返回暂停层时记录帧号，避免同一次 ESC 又被 OnPauseAction 当成“关闭暂停菜单”。
        private int _submenuEscConsumedFrame = -1;

        public int PendingCount => _pending.Count;

        /// <summary>屏幕中下方提示是否显示（有待选升级、当前在战斗且没有打开任何菜单/动画/倒地/全局暂停）。</summary>
        public bool ShouldShowUpgradePrompt
        {
            get
            {
                if (_mode != Mode.None) return false;
                if (_pending.Count <= 0) return false;
                if (!IsCoopBattleActive()) return false;
                if (_gc == null || !(_gc.CurrentState is CombatState)) return false;
                if (IsGlobalPaused()) return false;
                if (IsLocalPlayerDowned()) return false;
                return true;
            }
        }

        /// <summary>本地玩家的移动/射击是否被菜单占用（Gun/Shooter 补丁也会读这个兜底阻止开火）。</summary>
        public static bool IsLocalCombatBlocked
        {
            get
            {
                CoopBattleMenu m = Instance;
                return m != null && m._locked;
            }
        }

        public static bool IsCoopBattleActive()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !(s.IsHostActive || s.IsClientActive)) return false;
            return SceneManager.GetActiveScene().name == "Battle";
        }

        // 当前覆盖层是否属于升级/枪械进化选择流程（区别于暂停菜单，用于倒地时决定是否强制收起）。
        private static bool IsChoiceOverlayMode(Mode mode)
        {
            return mode == Mode.UpgradeOpening || mode == Mode.UpgradeChoosing || mode == Mode.UpgradeClosing
                || mode == Mode.GunEvoOpening || mode == Mode.GunEvoChoosing || mode == Mode.GunEvoClosing;
        }

        // 区分“全局暂停”和原版 Pause(float) 的本地顿帧（受击闪白等 Minipause）：
        // 顿帧期间 PauseController.isPaused 也会短暂为 true，但 CoopPause.MiniPauseActive 会标出来，
        // 这不是暂停菜单/队友造成的冻结，不能因此把本地升级/暂停覆盖层误收起。
        private static bool IsGlobalPaused()
        {
            return PauseController.isPaused && !CoopPause.MiniPauseActive && !CoopPause.MiniPauseArmed;
        }

        // CoopSession.IsLocalDowned 是实例方法（房主看 _hostDowned，房客看 _localDowned），这里统一封装给菜单逻辑用。
        private static bool IsLocalPlayerDowned()
        {
            CoopSession s = CoopSession.Instance;
            return s != null && s.IsLocalDowned();
        }

        /// <summary>取得（必要时挂到 GameController 上）本地菜单管家。</summary>
        public static CoopBattleMenu Ensure(GameController gc)
        {
            if (gc == null) gc = FindObjectOfType<GameController>();
            if (gc == null) return null;
            CoopBattleMenu m = gc.GetComponent<CoopBattleMenu>();
            if (m == null) m = gc.gameObject.AddComponent<CoopBattleMenu>();
            if (m._gc == null) m._gc = gc;
            return m;
        }

        private void Awake()
        {
            _gc = GetComponent<GameController>();
            Instance = this;
        }

        private void OnDestroy()
        {
            // 场景卸载兜底：尽量把本地输入锁与鼠标自动瞄准还原，避免残留到别的场景。
            // 不触碰 UI 面板（随场景销毁）与音频低通（新场景状态会自己接管）。
            InvalidateRoutine();
            StopLevelUpPresentation(false);
            UnlockLocalPlayer(false);
            if (!ReferenceEquals(Instance, this)) return;
            Instance = null;
        }

        // ---------------- 外部补丁入口 ----------------

        /// <summary>
        /// 原版 CombatState.OnLevelUP 的联机接管：不切 PowerupMenuState / GunEvoMenuState，只入队并立即播放原版升级瞬间的音画反馈。
        /// </summary>
        public void HandleLevelUp(int level)
        {
            if (!IsCoopBattleActive()) return;
            bool gunEvo = level == 20;
            _pending.Enqueue(gunEvo ? ChoiceKind.GunEvolution : ChoiceKind.Powerup);
            // 原版非 20 级升级会在 CombatState.OnLevelUP 立刻播 levelUpSFX，接着进入 PowerupMenuState 播 PlayLevelUpAnimationCR 前半段；
            // 0.8.6 起把这段“升级瞬间”的音画反馈放回升级瞬间：角色 LevelupFX、闪白、迷雾圈扩散都立即出现。
            // 20 级枪械进化的枪械动画需要随选择面板常驻，仍延后到按 F/ESC 打开面板时播。
            if (!gunEvo && _gc != null)
            {
                if (_gc.levelUpSFX != null) _gc.levelUpSFX.Play();
                StartLevelUpPresentation();
            }
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 升级暂存 level=" + level + " kind=" + (gunEvo ? "GunEvo" : "Powerup")
                + " pending=" + _pending.Count + " mode=" + _mode);
        }

        /// <summary>
        /// 原版 CombatState.OnPauseAction（ESC）的联机接管。返回值恒为 true：联机战斗中永远跳过原版 PauseState 的暂停流程。
        /// 有待选升级时开升级界面；否则开/关不暂停世界的暂停菜单；子菜单里 ESC 逐层返回。
        /// </summary>
        public bool HandlePauseAction()
        {
            if (!IsCoopBattleActive() || _gc == null) return false;
            if (!(_gc.CurrentState is CombatState)) return true;

            switch (_mode)
            {
                case Mode.None:
                    // 被其他玩家/原版事件全局暂停时（例如队友开箱），ESC 不叠加个人菜单。
                    if (IsGlobalPaused()) return true;
                    if (_pending.Count > 0 && !IsLocalPlayerDowned())
                    {
                        TryOpenNextChoice();
                    }
                    else
                    {
                        OpenPauseOverlay();
                    }
                    return true;

                case Mode.Pause:
                    // 同一次 ESC 已经先被 Options Menu 的 Cancel 事件用来返回暂停层时，不再顺手把暂停层也关掉。
                    if (_submenuEscConsumedFrame == Time.frameCount) return true;
                    ClosePauseOverlay();
                    return true;

                case Mode.Options:
                    ReturnToPauseFromSubmenu();
                    return true;

                case Mode.Synergies:
                    ReturnToPauseFromSubmenu();
                    return true;

                case Mode.UpgradeChoosing:
                    // 升级面板已打开但还没选：ESC 相当于先不选，退回战斗，升级仍在队列里，可再按 F/ESC 重开。
                    CancelUpgradeChoice();
                    return true;

                case Mode.GunEvoChoosing:
                    // 枪械进化面板打开但未选时，ESC 同样只收起面板不消耗队列。
                    CancelGunEvoChoice();
                    return true;

                case Mode.UpgradeOpening:
                case Mode.UpgradeClosing:
                case Mode.GunEvoOpening:
                case Mode.GunEvoClosing:
                    // 动画过渡中吞掉 ESC，避免把正在演出/收尾的面板打断成半截状态。
                    return true;

                default:
                    return true;
            }
        }

        /// <summary>原版状态机即将离开战斗状态（开箱、恶魔交易、重开、结算、切标题等）时由 Transition Prefix 调用，立刻收尾个人菜单。</summary>
        public void OnBeforeLeavingCombatState()
        {
            // 0.8.6：升级瞬间的角色演出独立于菜单模式，即使没开菜单也可能正在播（例如升级后马上触发开箱 / 死亡）。
            if (_mode == Mode.None && !_levelUpPresentationActive) return;
            // 外部状态切换会自行接管低通与 HUD；这里只藏掉个人菜单、恢复本地输入锁与升级视觉。
            TeardownOverlay(true, false, false);
        }

        /// <summary>新一局开始或重连进战斗：清空上一局残留的待选升级。</summary>
        public void ResetForNewBattle()
        {
            TeardownOverlay(false, _gc != null && _gc.CurrentState is CombatState, false);
            _pending.Clear();
        }

        /// <summary>供 CoopSession 在新一局战斗/重连成功时调用：清空本地菜单队列。</summary>
        public static void ResetLocalPendingForNewBattle()
        {
            if (Instance != null) Instance.ResetForNewBattle();
        }

        /// <summary>供 CoopUpgradeReset 在复活清空升级时调用：待选升级也随该次惩罚一起作废，避免复活后凭空多出升级。</summary>
        public static void ClearLocalPendingForRevive()
        {
            if (Instance != null) Instance.ClearPendingForReviveInternal();
        }

        private void ClearPendingForReviveInternal()
        {
            _pending.Clear();
            if (_mode != Mode.None)
            {
                TeardownOverlay(false, _gc != null && _gc.CurrentState is CombatState, true);
            }
        }

        // ---------------- Unity 主循环 ----------------

        private void Update()
        {
            if (!IsCoopBattleActive())
            {
                if (_mode != Mode.None || _pending.Count > 0 || _levelUpPresentationActive)
                {
                    bool inCombat = _gc != null && _gc.CurrentState is CombatState;
                    TeardownOverlay(false, inCombat, inCombat);
                }
                return;
            }
            if (_gc == null || !(_gc.playerHealth != null)) return;

            // 菜单打开期间强制保持鼠标自由：每帧压住 autoAim，防止 AutoFire 等模组把它重新打开导致准星被吸到敌人身上。
            if (_locked && _cursor != null) _cursor.autoAim = false;

            if (_mode != Mode.None)
            {
                // 离开 CombatState（原版强制事件）、本地倒地、或被别的全局暂停冻结时，自动收起个人面板：
                // 不消耗待选升级，等恢复战斗后提示还在，可重新按 F/ESC 打开。
                if (!(_gc.CurrentState is CombatState))
                {
                    TeardownOverlay(true, false, false);
                    return;
                }
                if (IsGlobalPaused())
                {
                    TeardownOverlay(true, true, true);
                    return;
                }
                if (IsLocalPlayerDowned() && IsChoiceOverlayMode(_mode))
                {
                    // 升级/进化选择期间倒地：收起选择面板但保留待选队列（随后复活惩罚会把它清空）；暂停菜单允许在倒地时打开（用于放弃）。
                    TeardownOverlay(true, true, true);
                }
                return;
            }

            if (_pending.Count <= 0) return;
            if (!(_gc.CurrentState is CombatState)) return;
            if (IsGlobalPaused()) return;
            if (IsLocalPlayerDowned()) return;

            // F 键：呼出下一次升级选择（ESC 走原版 Pause Action 回调 → HandlePauseAction，行为一致）。
            Keyboard kb = Keyboard.current;
            if (kb != null && kb.fKey.wasPressedThisFrame)
            {
                TryOpenNextChoice();
            }
        }

        // ---------------- 本地玩家锁与鼠标 ----------------

        private void LockLocalPlayer()
        {
            if (_locked) return;
            _locked = true;

            // 只耽误自己：用原版自带的 BoolToggle 锁住本地角色的移动与操作；世界、怪物、队友完全照常运行。
            PlayerController p = PlayerController.Instance;
            if (p != null)
            {
                try
                {
                    if (p.disableMove != null) p.disableMove.Flip();
                    if (p.disableAction != null) p.disableAction.Flip();
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 锁定本地玩家失败: " + ex.Message);
                }
            }

            // 自由鼠标：保存原 autoAim 值并在菜单期间强制关闭，让准星/鼠标可以自由点到原版 UI 按钮上。
            _cursor = _gc != null && _gc.shootingCursor != null ? _gc.shootingCursor : ShootingCursor.Instance;
            if (_cursor != null)
            {
                _savedAutoAim = _cursor.autoAim;
                _hasSavedAutoAim = true;
                _cursor.autoAim = false;
            }

            // 原版进暂停/升级菜单时 CombatState.Exit 会隐藏弹药操作提示，这里保持同样观感。
            if (_gc != null && _gc.mouseAmmoUI != null) _gc.mouseAmmoUI.Hide();
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        private void UnlockLocalPlayer(bool restoreCombatUi)
        {
            if (!_locked) return;
            _locked = false;

            PlayerController p = PlayerController.Instance;
            if (p != null)
            {
                try
                {
                    // 与 LockLocalPlayer 的 Flip 严格一一配对，保证不会污染其他系统对同一 BoolToggle 的占用。
                    if (p.disableAction != null) p.disableAction.UnFlip();
                    if (p.disableMove != null) p.disableMove.UnFlip();
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 解锁本地玩家失败: " + ex.Message);
                }
            }

            if (_cursor != null && _hasSavedAutoAim)
            {
                _cursor.autoAim = _savedAutoAim;
            }
            _hasSavedAutoAim = false;

            if (restoreCombatUi && _gc != null)
            {
                if (_gc.CurrentState is CombatState && _gc.mouseAmmoUI != null) _gc.mouseAmmoUI.Show();
                if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            }
        }

        private static void SetLowPass(bool on)
        {
            try
            {
                if (AudioManager.Instance != null) AudioManager.Instance.SetLowPassFilter(on);
            }
            catch { }
        }

        // ---------------- 暂停菜单覆盖层 ----------------

        private void OpenPauseOverlay()
        {
            if (_mode != Mode.None || _gc == null) return;
            _mode = Mode.Pause;
            LockLocalPlayer();
            SetLowPass(true);

            if (_gc.pauseMenu != null) _gc.pauseMenu.Show();
            if (_gc.powerupListUI != null) _gc.powerupListUI.Show();

            if (_gc.pauseResumeButton != null) _gc.pauseResumeButton.onClick.AddListener(OnPauseResumeClicked);
            if (_gc.optionsButton != null) _gc.optionsButton.onClick.AddListener(OnOptionsClicked);
            if (_gc.synergiesButton != null) _gc.synergiesButton.onClick.AddListener(OnSynergiesClicked);
            if (_gc.giveupButton != null) _gc.giveupButton.onClick.AddListener(OnGiveUpClicked);
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 打开不暂停暂停菜单");
        }

        private void ClosePauseOverlay()
        {
            if (_mode != Mode.Pause && _mode != Mode.Options && _mode != Mode.Synergies) return;

            // 逐层收起所有暂停系面板并移除监听
            if (_mode == Mode.Options)
            {
                DetachOptionsMenu();
                if (_gc.optionsMenu != null) _gc.optionsMenu.Hide();
            }
            else if (_mode == Mode.Synergies)
            {
                if (_gc.synergiesUIBackButton != null) _gc.synergiesUIBackButton.onClick.RemoveListener(OnSynergiesBackClicked);
                if (_gc.synergiesUIPanel != null) _gc.synergiesUIPanel.Hide();
            }

            if (_gc != null)
            {
                if (_gc.pauseResumeButton != null) _gc.pauseResumeButton.onClick.RemoveListener(OnPauseResumeClicked);
                if (_gc.optionsButton != null) _gc.optionsButton.onClick.RemoveListener(OnOptionsClicked);
                if (_gc.synergiesButton != null) _gc.synergiesButton.onClick.RemoveListener(OnSynergiesClicked);
                if (_gc.giveupButton != null) _gc.giveupButton.onClick.RemoveListener(OnGiveUpClicked);
                if (_gc.pauseMenu != null) _gc.pauseMenu.Hide();
                if (_gc.powerupListUI != null) _gc.powerupListUI.Hide();
            }

            _mode = Mode.None;
            UnlockLocalPlayer(true);
            SetLowPass(false);
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 关闭不暂停暂停菜单 pending=" + _pending.Count);
        }

        private void OnPauseResumeClicked()
        {
            ClosePauseOverlay();
            // 关掉暂停层后若还有待选升级，提示会自然重新出现；这里不自动开升级，保持“再选就再点/再按”。
        }

        private void OnOptionsClicked()
        {
            if (_mode != Mode.Pause || _gc == null) return;
            _mode = Mode.Options;
            if (_gc.pauseMenu != null) _gc.pauseMenu.Hide();
            if (_gc.optionsMenu != null)
            {
                _gc.optionsMenu.Show();
                _gc.optionsMenu.onClick.AddListener(OnOptionsMenuClick);
                _gc.optionsMenu.onCancel.AddListener(OnOptionsMenuCancel);
            }
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        private void OnOptionsMenuClick(int index)
        {
            // 原版 OptionsState：索引 0 为返回暂停菜单。
            if (index == 0) ReturnToPauseFromSubmenu();
        }

        private void OnOptionsMenuCancel()
        {
            // UI Cancel（ESC/手柄 B）返回暂停菜单；本帧的 ESC 已被这里消费，HandlePauseAction 不再重复关闭。
            ReturnToPauseFromSubmenu();
            _submenuEscConsumedFrame = Time.frameCount;
        }

        private void DetachOptionsMenu()
        {
            if (_gc == null || _gc.optionsMenu == null) return;
            _gc.optionsMenu.onClick.RemoveListener(OnOptionsMenuClick);
            _gc.optionsMenu.onCancel.RemoveListener(OnOptionsMenuCancel);
        }

        private void OnSynergiesClicked()
        {
            if (_mode != Mode.Pause || _gc == null) return;
            _mode = Mode.Synergies;
            if (_gc.pauseMenu != null) _gc.pauseMenu.Hide();
            if (_gc.synergiesUIPanel != null) _gc.synergiesUIPanel.Show();
            if (_gc.synergiesUIBackButton != null) _gc.synergiesUIBackButton.onClick.AddListener(OnSynergiesBackClicked);
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        private void OnSynergiesBackClicked()
        {
            ReturnToPauseFromSubmenu();
        }

        private void ReturnToPauseFromSubmenu()
        {
            if (_mode != Mode.Options && _mode != Mode.Synergies) return;
            if (_mode == Mode.Options)
            {
                DetachOptionsMenu();
                if (_gc.optionsMenu != null) _gc.optionsMenu.Hide();
            }
            else
            {
                if (_gc.synergiesUIBackButton != null) _gc.synergiesUIBackButton.onClick.RemoveListener(OnSynergiesBackClicked);
                if (_gc.synergiesUIPanel != null) _gc.synergiesUIPanel.Hide();
            }
            _mode = Mode.Pause;
            if (_gc.pauseMenu != null) _gc.pauseMenu.Show();
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
        }

        private void OnGiveUpClicked()
        {
            if (_mode != Mode.Pause && _mode != Mode.Options && _mode != Mode.Synergies) return;
            CoopSession s = CoopSession.Instance;
            // 先还原本地覆盖层与输入锁，再走既有联机放弃逻辑（房主结束整局 / 房客退回选枪界面），不触碰 AutoKill。
            TeardownOverlay(false, true, true);
            if (s != null) s.TryHandlePauseGiveUp();
        }

        // ---------------- 升级 / 枪械进化选择覆盖层 ----------------

        private void TryOpenNextChoice()
        {
            if (_mode != Mode.None || _gc == null || _pending.Count == 0) return;
            ChoiceKind kind = _pending.Peek();
            if (kind == ChoiceKind.GunEvolution)
            {
                _mode = Mode.GunEvoOpening;
                LockLocalPlayer();
                SetLowPass(true);
                StartTrackedRoutine(OpenGunEvoChoiceRoutine());
            }
            else
            {
                _mode = Mode.UpgradeOpening;
                LockLocalPlayer();
                SetLowPass(true);
                StartTrackedRoutine(OpenUpgradeChoiceRoutine());
            }
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 打开升级选择 kind=" + kind + " pending=" + _pending.Count);
        }

        private void StartTrackedRoutine(IEnumerator routine)
        {
            InvalidateRoutine();
            int token = _token;
            _routine = StartCoroutine(RoutineWrapper(routine, token));
        }

        private IEnumerator RoutineWrapper(IEnumerator inner, int token)
        {
            // 不能直接 yield return inner 后再判断 token 启动，因为 StartTrackedRoutine 会先 InvalidateRoutine 再 ++？这里由调用方在 StartTrackedRoutine 前已设定模式，
            // 实际令牌在同一次调用链内保持一致；包装层仅负责让子协程按 token 被统一停止。
            yield return inner;
            if (token == _token) _routine = null;
        }

        private void InvalidateRoutine()
        {
            _token++;
            if (_routine != null)
            {
                try { StopCoroutine(_routine); } catch { }
                _routine = null;
            }
        }

        // ---- 升级瞬间的角色演出与普通升级面板 ----

        /// <summary>
        /// 0.8.6：在升级瞬间启动原版 PlayLevelUpAnimationCR 的前半段（第一次闪白、人物 LevelupFX Start、迷雾圈 0.7 秒放大到 2 倍）。
        /// 不碰菜单模式/输入锁；0.6 秒后放开“可显示面板”闸门，0.7 秒后自动播 End 并把迷雾圈收回 1 倍，避免等 F 期间常驻双倍视野。
        /// </summary>
        private void StartLevelUpPresentation()
        {
            if (_gc == null) return;
            InvalidateFxRoutine();
            _levelUpPresentationActive = true;
            _levelUpPreludeActive = true;
            int token = _fxToken;
            _fxRoutine = StartCoroutine(LevelUpPresentationRoutine(token));
        }

        private IEnumerator LevelUpPresentationRoutine(int token)
        {
            // 连续升级/连续触发时先取消上一轮残留的迷雾圈缩放 tween，避免多个 scale tween 同时写同一个 Transform。
            CancelLevelUpFogTween();
            if (_gc.screenFlash != null) _gc.screenFlash.Flash(1);
            if (_gc.levelupAnimator != null)
            {
                _gc.levelupAnimator.gameObject.SetActive(true);
                _gc.levelupAnimator.SetTrigger("Start");
            }
            TweenLevelUpFog(new Vector3(2f, 2f, 1f), 0.7f, LeanTweenType.easeOutBack);

            // 原版 0.6 秒后是第二次闪白 + 面板音效 + 0.1 秒后显示面板；
            // 联机面板要按 F/ESC 才打开，这里只释放闸门，第二次闪白/菜单音效/面板 Show 由 OpenUpgradeChoiceRoutine 紧接着按原版顺序播。
            yield return new WaitForSecondsRealtime(0.6f);
            if (token != _fxToken) yield break;
            _levelUpPreludeActive = false;

            // 再等 0.1 秒凑满原版 0.7 秒的角色演出，然后自动把迷雾圈收回 1 倍、触发 LevelupFX End。
            yield return new WaitForSecondsRealtime(0.1f);
            if (token != _fxToken) yield break;
            EndLevelUpVisual(0.5f);
            yield return new WaitForSecondsRealtime(0.5f);
            if (token != _fxToken) yield break;
            _levelUpFogTweenId = -1;
            _fxRoutine = null;
            _levelUpPresentationActive = false;
        }

        /// <summary>启动一次玩家迷雾圈的缩放 tween 并记录 id，方便新演出/强制收尾时精确取消。</summary>
        private void TweenLevelUpFog(Vector3 target, float duration, LeanTweenType ease)
        {
            if (_gc == null || _gc.playerFogRevealer == null) return;
            CancelLevelUpFogTween();
            _levelUpFogTweenId = LeanTween.scale(_gc.playerFogRevealer, target, duration)
                .setEase(ease).setIgnoreTimeScale(true).id;
        }

        private void CancelLevelUpFogTween()
        {
            if (_levelUpFogTweenId < 0) return;
            int id = _levelUpFogTweenId;
            _levelUpFogTweenId = -1;
            try { LeanTween.cancel(id); } catch { }
        }

        /// <summary>原版 EndLevelUpAnimationCR 的视觉收尾：触发 LevelupFX End 并把迷雾圈收回 1 倍。</summary>
        private void EndLevelUpVisual(float fogDuration)
        {
            if (_gc == null) return;
            if (_gc.levelupAnimator != null) _gc.levelupAnimator.SetTrigger("End");
            if (_gc.playerFogRevealer == null) return;
            if (fogDuration > 0f)
            {
                TweenLevelUpFog(Vector3.one, fogDuration, LeanTweenType.easeOutCubic);
            }
            else
            {
                CancelLevelUpFogTween();
                _gc.playerFogRevealer.transform.localScale = Vector3.one;
            }
        }

        /// <summary>
        /// 强制中止升级瞬间的角色演出并还原雾圈。
        /// restoreVisual=true：触发 LevelupFX End 并把被本轮演出改过缩放的迷雾圈恢复为 1 倍（离开战斗/重开/打断时用）；
        /// false：仅对象销毁兜底，只停协程与 tween，不碰场景视觉。
        /// </summary>
        private void StopLevelUpPresentation(bool restoreVisual)
        {
            bool wasActive = _levelUpPresentationActive;
            bool hadFogTween = _levelUpFogTweenId >= 0;
            InvalidateFxRoutine();
            _levelUpPreludeActive = false;
            _levelUpPresentationActive = false;
            CancelLevelUpFogTween();
            if (!restoreVisual || _gc == null) return;
            if (wasActive && _gc.levelupAnimator != null) _gc.levelupAnimator.SetTrigger("End");
            // 只有本轮演出确实控制过雾圈缩放时才把它写回 1 倍，避免干扰原版 InitState/死亡状态自己的雾圈 tween。
            if ((wasActive || hadFogTween) && _gc.playerFogRevealer != null)
            {
                _gc.playerFogRevealer.transform.localScale = Vector3.one;
            }
        }

        private void InvalidateFxRoutine()
        {
            _fxToken++;
            if (_fxRoutine != null)
            {
                try { StopCoroutine(_fxRoutine); } catch { }
                _fxRoutine = null;
            }
        }

        private void GeneratePowerups()
        {
            int maxSlots = 5; // 原版 PowerupMenuState.GeneratePowerups 固定 5 个槽位
            List<Powerup> choices = _gc.powerupGenerator.GetRandom(_gc.numPowerupChoices);
            for (int i = 0; i < _gc.numPowerupChoices; i++)
            {
                _gc.powerupMenu.SetData(i, choices[i]);
                _gc.powerupMenu.SetActive(i, true);
            }
            for (int j = _gc.numPowerupChoices; j < maxSlots; j++)
            {
                _gc.powerupMenu.SetActive(j, false);
            }
        }

        private IEnumerator OpenUpgradeChoiceRoutine()
        {
            int token = _token;

            // 0.8.6：第一次闪白、人物 LevelupFX、迷雾圈扩散已经在 HandleLevelUp 的升级瞬间播过；
            // 如果玩家在开场 0.6 秒内就按了 F/ESC，先等这一刻过去再弹面板，保持原版“先角色演出、后选择面板”的顺序。
            while (_levelUpPreludeActive)
            {
                yield return null;
                if (token != _token) yield break;
            }

            // 原版 PlayLevelUpAnimationCR 0.6 秒后的阶段：第二次闪白 + 面板音效 + 等 0.1 秒后显示面板。
            if (_gc.screenFlash != null) _gc.screenFlash.Flash(1);
            if (_gc.powerupMenuSFX != null) _gc.powerupMenuSFX.Play();
            yield return new WaitForSecondsRealtime(0.1f);
            if (token != _token) yield break;

            GeneratePowerups();
            if (_gc.powerupMenuPanel != null) _gc.powerupMenuPanel.Show();
            if (_gc.powerupMenu != null) _gc.powerupMenu.ConfirmEvent += OnPowerupConfirm;
            if (_gc.powerupRerollButton != null)
            {
                _gc.powerupRerollButton.onClick.AddListener(OnRerollClicked);
                _gc.powerupRerollButton.gameObject.SetActive(PowerupGenerator.CanReroll);
            }
            _mode = Mode.UpgradeChoosing;
            _routine = null;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 升级选择界面已打开 pending=" + _pending.Count);
        }

        private void OnRerollClicked()
        {
            if (_mode != Mode.UpgradeChoosing) return;
            GeneratePowerups();
            if (_gc.powerupRerollButton != null) _gc.powerupRerollButton.gameObject.SetActive(false);
            if (_gc.powerupMenuPanel != null) _gc.powerupMenuPanel.SelectDefault();
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 升级重随");
        }

        private void OnPowerupConfirm(object sender, Powerup e)
        {
            if (_mode != Mode.UpgradeChoosing || _gc == null) return;
            if (e == null) return; // 没有有效选项时保持面板打开，避免原版空引用
            _mode = Mode.UpgradeClosing;

            // 原版 OnConfirm：立刻结算一个升级并移除池中项目；队列同步出队（只选一次，剩余升级必须再次按 F/ESC）。
            PlayerController p = PlayerController.Instance;
            if (p != null && p.playerPerks != null) p.playerPerks.Equip(e);
            if (_gc.powerupGenerator != null) _gc.powerupGenerator.RemoveFromPool(e);
            if (_pending.Count > 0) _pending.Dequeue();
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 选择升级完成 perk=" + e.name + " 剩余pending=" + _pending.Count);

            StartTrackedRoutine(CloseUpgradeChoiceRoutine(false));
        }

        private void CancelUpgradeChoice()
        {
            if (_mode != Mode.UpgradeChoosing || _gc == null) return;
            _mode = Mode.UpgradeClosing;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 取消打开升级界面（不消耗队列） pending=" + _pending.Count);
            StartTrackedRoutine(CloseUpgradeChoiceRoutine(true));
        }

        /// <summary>面板关闭收尾：隐藏面板并等 1 秒；不切换状态机、不调用 PauseController.UnPause。</summary>
        private IEnumerator CloseUpgradeChoiceRoutine(bool cancelled)
        {
            int token = _token;
            // 0.8.6：LevelupFX 的 End 与迷雾圈缩回已经由升级瞬间演出在 0.7 秒自行收尾；
            // 这里不再重复触发 End/雾圈 tween，避免和玩家在面板打开期间新触发的下一轮升级演出互相覆盖。
            if (_gc.powerupMenu != null) _gc.powerupMenu.ConfirmEvent -= OnPowerupConfirm;
            if (_gc.powerupRerollButton != null)
            {
                _gc.powerupRerollButton.onClick.RemoveListener(OnRerollClicked);
                _gc.powerupRerollButton.gameObject.SetActive(false);
            }
            if (_gc.powerupMenuPanel != null) _gc.powerupMenuPanel.Hide();

            // 与原版一致的 1 秒收尾；只是期间不再冻结世界，本地玩家仍由本菜单锁住，收尾结束立刻恢复操作。
            yield return new WaitForSecondsRealtime(1f);
            if (token != _token) yield break;
            FinishChoiceClosed(cancelled);
        }

        private void FinishChoiceClosed(bool cancelled)
        {
            _routine = null;
            _mode = Mode.None;
            UnlockLocalPlayer(true);
            SetLowPass(false);
            if (EventSystem.current != null) EventSystem.current.SetSelectedGameObject(null);
            if (cancelled && _gc.powerupMenuPanel != null) _gc.powerupMenuPanel.Hide();
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 升级收尾完成 剩余pending=" + _pending.Count + " 可再次按F/ESC=" + (_pending.Count > 0));
        }

        // ---- 20 级枪械进化：复刻原版 GunEvoMenuState 动画与逻辑，但同样不暂停世界 ----

        private void GenerateEvolutions()
        {
            int num = 3; // 原版 GunEvoMenuState.GenerateEvolutions 固定生成 3 个候选
            List<GunEvolution> picked = new List<GunEvolution>();
            GunData gunData = PlayerController.Instance != null && PlayerController.Instance.gun != null ? PlayerController.Instance.gun.gunData : null;
            List<GunEvolution> pool = Loadout.GunSelection != null ? Loadout.GunSelection.gunEvolutions : (gunData != null ? gunData.gunEvolutions : null);
            if (pool == null || pool.Count == 0 || _gc.gunEvoMenu == null) return;
            for (int i = 0; i < num; i++)
            {
                GunEvolution evo = null;
                // 与原始实现同款去重随机；若池子不足 3 个则直接复用剩余候选避免死循环。
                int guard = 0;
                while (evo == null && guard++ < 256)
                {
                    GunEvolution candidate = pool[UnityEngine.Random.Range(0, pool.Count)];
                    if (!picked.Contains(candidate)) evo = candidate;
                }
                if (evo == null) evo = pool[UnityEngine.Random.Range(0, pool.Count)];
                GunEvoUI ui = _gc.gunEvoMenu.GetEntry(i).GetComponent<GunEvoUI>();
                if (ui != null) ui.Set(evo);
                picked.Add(evo);
            }
        }

        private IEnumerator OpenGunEvoChoiceRoutine()
        {
            int token = _token;
            _gunEvoVisualActive = true;

            // ↓↓↓ 以下顺序与原版 GunEvoMenuState.PlayGunEvoAnimationCR 一致（仅省去 Pause）
            if (_gc.screenFlash != null) _gc.screenFlash.Flash(1);
            PlayerController p = PlayerController.Instance;
            if (p != null && p.gun != null) p.gun.PlayGunEvoAnimation();
            if (_gc.gunEvoStartSFX != null) _gc.gunEvoStartSFX.Play();
            yield return new WaitForSecondsRealtime(0.5f);
            if (token != _token) yield break;
            if (_gc.screenFlash != null) _gc.screenFlash.Flash(1);
            GenerateEvolutions();
            if (_gc.gunEvoPanel != null) _gc.gunEvoPanel.Show();
            if (_gc.gunEvoMenuSFX != null) _gc.gunEvoMenuSFX.Play();
            yield return new WaitForSecondsRealtime(0.2f);
            if (token != _token) yield break;
            if (_gc.gunEvoMenu != null) _gc.gunEvoMenu.ClickEvent += OnGunEvoClicked;
            _mode = Mode.GunEvoChoosing;
            _routine = null;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 枪械进化选择界面已打开 pending=" + _pending.Count);
        }

        private void OnGunEvoClicked(object sender, InfoEventArgs<int> e)
        {
            if (_mode != Mode.GunEvoChoosing || _gc == null || _gc.gunEvoMenu == null) return;
            GunEvoUI ui = _gc.gunEvoMenu.GetEntry(e.info).GetComponent<GunEvoUI>();
            GunEvolution evo = ui != null ? ui.data : null;
            if (evo == null) return;
            if (_gc.gunEvoMenu != null) _gc.gunEvoMenu.ClickEvent -= OnGunEvoClicked;
            _mode = Mode.GunEvoClosing;
            StartTrackedRoutine(CloseGunEvoChoiceRoutine(evo, false));
        }

        private void CancelGunEvoChoice()
        {
            if (_mode != Mode.GunEvoChoosing || _gc == null) return;
            if (_gc.gunEvoMenu != null) _gc.gunEvoMenu.ClickEvent -= OnGunEvoClicked;
            _mode = Mode.GunEvoClosing;
            StartTrackedRoutine(CloseGunEvoChoiceRoutine(null, true));
        }

        private IEnumerator CloseGunEvoChoiceRoutine(GunEvolution evo, bool cancelled)
        {
            int token = _token;
            if (_gc.gunEvoPanel != null) _gc.gunEvoPanel.Hide();
            yield return new WaitForSecondsRealtime(0.2f);
            if (token != _token) yield break;
            PlayerController p = PlayerController.Instance;
            if (p != null && p.gun != null) p.gun.EndGunEvoAnimation();
            if (_gc.gunEvoEndSFX != null) _gc.gunEvoEndSFX.Play();
            yield return null;
            if (token != _token) yield break;
            if (!cancelled)
            {
                if (p != null && p.playerPerks != null && evo != null) p.playerPerks.Equip(evo);
                if (_pending.Count > 0) _pending.Dequeue();
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 选择枪械进化完成 evo=" + (evo != null ? evo.name : "null") + " 剩余pending=" + _pending.Count);
            }
            else
            {
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 取消打开枪械进化（不消耗队列） pending=" + _pending.Count);
            }
            _gunEvoVisualActive = false;
            yield return new WaitForSecondsRealtime(1f);
            if (token != _token) yield break;
            FinishChoiceClosed(cancelled);
        }

        // ---------------- 统一收尾 ----------------

        /// <summary>
        /// 收起所有个人菜单与动画、还原输入锁/鼠标。
        /// keepPending=true：保留待选升级队列（外部打断/取消）；false：清空队列（退出战斗/放弃/新一局）。
        /// restoreCombatUi=true：若仍在 CombatState 则恢复 mouseAmmoUI 显示；离开战斗状态交由新状态自己管理 HUD。
        /// resetLowPass=true：关闭本菜单设置的音频低通；外部状态切换/结算状态自己管音频时传 false。
        /// </summary>
        private void TeardownOverlay(bool keepPending, bool restoreCombatUi, bool resetLowPass)
        {
            InvalidateRoutine();

            if (_gc != null)
            {
                // 1. 还原可能正在播放的升级/枪械进化视觉：升级瞬间演出独立于菜单，可能没开菜单也在播；
                //    强制收尾会停协程、取消雾圈 tween 并把雾圈直接恢复 1 倍，避免离开战斗后残留半截缩放或与新状态 tween 打架。
                StopLevelUpPresentation(true);
                if (_gunEvoVisualActive)
                {
                    _gunEvoVisualActive = false;
                    PlayerController p = PlayerController.Instance;
                    if (p != null && p.gun != null) p.gun.EndGunEvoAnimation();
                }

                // 2. 解绑并隐藏所有归本菜单管理的原版面板与 UI 监听
                if (_gc.powerupMenu != null) _gc.powerupMenu.ConfirmEvent -= OnPowerupConfirm;
                if (_gc.powerupRerollButton != null)
                {
                    _gc.powerupRerollButton.onClick.RemoveListener(OnRerollClicked);
                    _gc.powerupRerollButton.gameObject.SetActive(false);
                }
                if (_gc.powerupMenuPanel != null) _gc.powerupMenuPanel.Hide();
                if (_gc.gunEvoMenu != null) _gc.gunEvoMenu.ClickEvent -= OnGunEvoClicked;
                if (_gc.gunEvoPanel != null) _gc.gunEvoPanel.Hide();

                if (_gc.pauseResumeButton != null) _gc.pauseResumeButton.onClick.RemoveListener(OnPauseResumeClicked);
                if (_gc.optionsButton != null) _gc.optionsButton.onClick.RemoveListener(OnOptionsClicked);
                if (_gc.synergiesButton != null) _gc.synergiesButton.onClick.RemoveListener(OnSynergiesClicked);
                if (_gc.giveupButton != null) _gc.giveupButton.onClick.RemoveListener(OnGiveUpClicked);
                DetachOptionsMenu();
                if (_gc.synergiesUIBackButton != null) _gc.synergiesUIBackButton.onClick.RemoveListener(OnSynergiesBackClicked);
                if (_gc.optionsMenu != null) _gc.optionsMenu.Hide();
                if (_gc.synergiesUIPanel != null) _gc.synergiesUIPanel.Hide();
                if (_gc.pauseMenu != null) _gc.pauseMenu.Hide();
                if (_gc.powerupListUI != null) _gc.powerupListUI.Hide();
            }

            _mode = Mode.None;
            UnlockLocalPlayer(restoreCombatUi);
            if (resetLowPass) SetLowPass(false);
            if (!keepPending) _pending.Clear();
        }
    }
}
