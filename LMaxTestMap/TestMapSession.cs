using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.Core;
using flanne.TitleScreen;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.InputSystem;

namespace LMaxTestMap
{
    internal sealed class StatRowUi
    {
        internal StatType Stat;
        internal bool IsFlat;
        internal float Step;
        internal TMP_Text ValueText;
    }

    // 自选升级列表里的一行：记录条目与按钮，选完后刷新“×次数”显示。
    internal sealed class UpgradeButtonUi
    {
        internal TestUpgradeInfo Info;
        internal UiButton Button;
    }

    // 测试地图常驻会话：跨场景对象。
    // 负责：
    //   1. 标题选模式页面的「进入测试地图」悬停按钮与 13323 键盘序列；
    //   2. 进入测试地图后左侧面板的开关与全部交互；
    //   3. 作弊开关、属性修正、自选升级、对局时间、召唤怪物（带/不带 AI）的运行时逻辑。
    // UI 构建拆分在 TestMapSession.Ui.cs，保持逻辑与布局分离。
    internal sealed partial class TestMapSession : MonoBehaviour
    {
        private const float TimerSafetyLimit = 99999f;

        // ---------- 标题页面入口 ----------
        private MapData _testMap;
        private TitleScreenController _titleController;
        private int _keyProgress;
        private bool _entryVisible;

        // ---------- 战斗场景运行时 ----------
        private bool _inTestBattle;
        private bool _panelOpen;
        private GameTimer _time;
        private PlayerController _player;
        private FieldInfo _timerField;
        private FieldInfo _warnField;
        private bool _timerFieldsResolved;
        private float _nextUiRefresh;
        private bool _panelAutoPaused;

        // ---------- 作弊状态 ----------
        private readonly Dictionary<StatType, int> _flatApplied = new Dictionary<StatType, int>();
        private readonly Dictionary<StatType, float> _multApplied = new Dictionary<StatType, float>();
        private bool _invincibleOn;
        private bool _instantReloadOn;

        // ---------- 召唤状态 ----------
        private bool _summonWithAI = true;
        private int _summonSequence;
        private readonly List<GameObject> _summoned = new List<GameObject>();

        // ---------- 自选升级状态 ----------
        // 本局通过“自选升级”点到每个词条的次数，只用于按钮显示“×N”和状态统计；实际叠层由原版 PlayerPerks.Equip 处理。
        private readonly Dictionary<Powerup, int> _upgradePickCounts = new Dictionary<Powerup, int>();
        private TestUpgradeInfo _lastPickedUpgrade;
        private int _lastPickedCount;
        private int _upgradePickTotal;

        private void Awake()
        {
            SceneManager.sceneLoaded += OnSceneLoaded;
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoaded;
            if (_titleCanvasGo != null)
            {
                Destroy(_titleCanvasGo);
            }
            TearDownBattleUi();
        }

        private void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            // 标题页面的入口画布只在选模式状态显示，进战斗后先隐藏。
            if (_titleCanvasGo != null)
            {
                _titleCanvasGo.SetActive(false);
            }
            _entryVisible = false;

            if (scene.name == "Battle")
            {
                _inTestBattle = IsTestMapSelected();
                if (_inTestBattle)
                {
                    StartTestBattle();
                }
                else
                {
                    TearDownBattleUi();
                }
            }
            else
            {
                _inTestBattle = false;
                TearDownBattleUi();
            }
        }

        private static bool IsTestMapSelected()
        {
            try
            {
                MapData map = SelectedMap.MapData;
                return map != null && map.name == TestMapSettings.TestMapName;
            }
            catch (Exception)
            {
                return false;
            }
        }

        private void Update()
        {
            Scene active = SceneManager.GetActiveScene();
            if (active.name == "Battle")
            {
                if (_inTestBattle)
                {
                    UpdateTestBattle();
                }
                return;
            }
            UpdateTitleEntry();
        }

        // ============================================================
        // 标题页面入口
        // ============================================================

        private void UpdateTitleEntry()
        {
            if (_titleController == null)
            {
                _titleController = FindObjectOfType<TitleScreenController>();
            }
            TitleScreenController ctl = _titleController;
            bool inModeSelect = ctl != null && ctl.CurrentState is ModeSelectState;
            if (!inModeSelect)
            {
                SetEntryVisible(false);
                _keyProgress = 0;
                return;
            }

            // 标题阶段顺手预热一次怪物模板目录，保证进入测试地图前模板已经常驻。
            if (!TestMonsterCatalog.HasAny && Time.unscaledTime >= _nextCatalogScan)
            {
                _nextCatalogScan = Time.unscaledTime + 1f;
                TestMonsterCatalog.Rebuild();
            }

            if (HandleTitleKeySequence())
            {
                return;
            }
            bool hover = IsMouseInEntryHotZone();
            SetEntryVisible(hover);
        }

        private bool HandleTitleKeySequence()
        {
            Keyboard kb = Keyboard.current;
            if (kb == null)
            {
                return false;
            }
            int digit = 0;
            if (kb.digit1Key.wasPressedThisFrame || kb.numpad1Key.wasPressedThisFrame)
            {
                digit = 1;
            }
            else if (kb.digit2Key.wasPressedThisFrame || kb.numpad2Key.wasPressedThisFrame)
            {
                digit = 2;
            }
            else if (kb.digit3Key.wasPressedThisFrame || kb.numpad3Key.wasPressedThisFrame)
            {
                digit = 3;
            }
            if (digit == 0)
            {
                return false;
            }

            string hotKey = TestMapSettings.TitleEntryHotKey;
            int expected = hotKey[_keyProgress] - '0';
            if (digit == expected)
            {
                _keyProgress++;
                if (_keyProgress >= hotKey.Length)
                {
                    _keyProgress = 0;
                    return TryEnterTestMap();
                }
            }
            else
            {
                // 按错后重置；如果按的是序列首位的 1，则直接当作新序列的开头。
                _keyProgress = digit == (hotKey[0] - '0') ? 1 : 0;
            }
            return false;
        }

        private bool IsMouseInEntryHotZone()
        {
            Mouse mouse = Mouse.current;
            if (mouse == null)
            {
                return false;
            }
            Vector2 p = mouse.position.ReadValue();
            float scale = 1f;
            if (_titleCanvasScaler != null)
            {
                scale = Mathf.Max(0.01f, _titleCanvasScaler.scaleFactor);
            }
            float hotW = TestMapSettings.EntryHotZoneWidth * scale;
            float hotH = TestMapSettings.EntryHotZoneHeight * scale;
            return p.x >= Screen.width - hotW && p.y <= hotH;
        }

        private void SetEntryVisible(bool visible)
        {
            if (visible && _titleCanvasGo == null)
            {
                BuildTitleUi();
            }
            if (_titleCanvasGo == null)
            {
                return;
            }
            if (_entryVisible != visible || _titleCanvasGo.activeSelf != visible)
            {
                _entryVisible = visible;
                _titleCanvasGo.SetActive(visible);
            }
        }

        private void OnEntryButtonClicked()
        {
            TryEnterTestMap();
        }

        private bool TryEnterTestMap()
        {
            TitleScreenController ctl = _titleController != null ? _titleController : FindObjectOfType<TitleScreenController>();
            if (ctl == null || !(ctl.CurrentState is ModeSelectState))
            {
                return false;
            }

            // 在标题场景仍然加载时重建一次目录：把还没有加载到的原版怪物预制体尽量补齐。
            TestMonsterCatalog.Rebuild();
            MapData map = TestMapFactory.CreateTestMap();
            if (map == null)
            {
                Debug.LogWarning("[LMax的测试地图] 创建测试地图失败：缺少 Endless_Forest 地图数据");
                return false;
            }

            _testMap = map;
            SelectedMap.MapData = map;

            // 走原版进入战斗的状态切换；隐藏角色 / 枪械选择界面，下一步 WaitToLoadIntoBattleState 会在 1 秒后加载 Battle。
            ctl.ChangeState<WaitToLoadIntoBattleState>();
            if (ctl.selectPanel != null)
            {
                ctl.selectPanel.Hide();
            }
            if (ctl.gunMenu != null)
            {
                ctl.gunMenu.Hide();
            }

            _keyProgress = 0;
            SetEntryVisible(false);
            Debug.Log("[LMax的测试地图] 进入测试地图：角色与枪械沿用当前选择，原版刷怪表已清空");
            return true;
        }

        // ============================================================
        // 战斗场景 & 作弊逻辑
        // ============================================================

        private void StartTestBattle()
        {
            TearDownBattleUi();
            _inTestBattle = true;
            _panelOpen = false;
            _panelAutoPaused = false;
            _summonWithAI = true;
            _summonSequence = 0;
            _summoned.Clear();
            ResetCheatTracking();

            if (!TestMonsterCatalog.HasAny)
            {
                TestMonsterCatalog.Rebuild();
            }
            BuildBattleUi();
            Debug.Log("[LMax的测试地图] 已进入测试地图战斗场景");
        }

        private void UpdateTestBattle()
        {
            // 玩家死亡后原版进入死亡结算界面；测试地图的左侧按钮和面板不该留在结算界面上。
            if (_player != null && _player.playerHealth != null && _player.playerHealth.hp <= 0)
            {
                HideBattleUiOnDeath();
                return;
            }
            if (_time == null)
            {
                GameTimer timer = GameTimer.SharedInstance;
                if (timer != null)
                {
                    _time = timer;
                    BootstrapTimer(timer);
                }
            }
            if (_player == null)
            {
                PlayerController player = PlayerController.Instance;
                if (player != null)
                {
                    _player = player;
                    ResetCheatTrackingForNewPlayer();
                }
            }

            if (_panelOpen && Time.unscaledTime >= _nextUiRefresh)
            {
                _nextUiRefresh = Time.unscaledTime + 0.15f;
                RefreshTimeText();
                RefreshSummonCount();
            }
        }

        private void HideBattleUiOnDeath()
        {
            if (_panelOpen)
            {
                ClosePanel();
            }
            RestorePanelAutoPause();
            if (_battleCanvasGo != null && _battleCanvasGo.activeSelf)
            {
                _battleCanvasGo.SetActive(false);
            }
        }

        private void BootstrapTimer(GameTimer timer)
        {
            ResolveTimerFields();
            // 原版无尽地图里 GameTimer.timeLimit 保持 -1，会在第一次 Update 把计时夹成 -2。
            // 测试地图统一给一个很大的安全上限，并把计时清零，保证随意跳时间不会触发结束流程。
            timer.timeLimit = TimerSafetyLimit;
            if (_warnField != null)
            {
                _warnField.SetValue(timer, true);
            }
            if (_timerField != null)
            {
                _timerField.SetValue(timer, 0f);
            }
        }

        private void ResolveTimerFields()
        {
            if (_timerFieldsResolved)
            {
                return;
            }
            _timerFieldsResolved = true;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            _timerField = typeof(GameTimer).GetField("<timer>k__BackingField", flags);
            _warnField = typeof(GameTimer).GetField("oneSecondWarningSent", flags);
            if (_timerField == null || _warnField == null)
            {
                Debug.LogWarning("[LMax的测试地图] GameTimer 私有字段反射失败：timerField=" + (_timerField != null)
                    + " warnField=" + (_warnField != null));
            }
        }

        private void SetTimerSeconds(float seconds)
        {
            if (_time == null)
            {
                return;
            }
            ResolveTimerFields();
            if (_timerField == null)
            {
                return;
            }
            _time.timeLimit = TimerSafetyLimit;
            if (_warnField != null)
            {
                _warnField.SetValue(_time, true);
            }
            _timerField.SetValue(_time, Mathf.Max(0f, seconds));
            RefreshTimeText();
        }

        private void AddTime(float seconds)
        {
            if (_time == null)
            {
                return;
            }
            SetTimerSeconds(_time.timer + seconds);
        }

        private void TogglePanel()
        {
            if (_panelOpen)
            {
                ClosePanel();
            }
            else
            {
                OpenPanel();
            }
        }

        private void OpenPanel()
        {
            if (_panelRoot == null)
            {
                return;
            }
            // 如果玩家没先按 ESC，而是直接点左侧按钮，也自动暂停这一局；
            // 已经处于原版 ESC 暂停状态时不重复调用 Pause（Pause() 是 Flip，会反相取消暂停）。
            if (!PauseController.isPaused && PauseController.SharedInstance != null)
            {
                PauseController.SharedInstance.Pause();
                _panelAutoPaused = true;
            }
            _panelOpen = true;
            _panelRoot.SetActive(true);
            RefreshPanelRefreshTexts();
            if (_leftButton != null)
            {
                UiKit.SetButtonState(_leftButton, "收起测试面板", true);
            }
        }

        private void ClosePanel()
        {
            // 面板里的“自选升级”浮层也一起收起，下次展开测试面板时回到主界面。
            CloseUpgradeOverlay();
            _panelOpen = false;
            if (_panelRoot != null)
            {
                _panelRoot.SetActive(false);
            }
            if (_leftButton != null)
            {
                UiKit.SetButtonState(_leftButton, "展开测试面板", false);
            }
            // 只恢复由本面板自动暂停的这一局；原版 ESC 暂停菜单仍保留，交给玩家点「继续」。
            RestorePanelAutoPause();
        }

        private void RestorePanelAutoPause()
        {
            if (!_panelAutoPaused)
            {
                return;
            }
            _panelAutoPaused = false;
            if (PauseController.isPaused && PauseController.SharedInstance != null)
            {
                PauseController.SharedInstance.UnPause();
            }
        }

        private void RefreshPanelRefreshTexts()
        {
            RefreshTimeText();
            RefreshToggleLabels();
            RefreshStatRows();
            RefreshSummonCount();
            _nextUiRefresh = Time.unscaledTime + 0.15f;
        }

        private void ResetCheatTracking()
        {
            _flatApplied.Clear();
            _multApplied.Clear();
            _invincibleOn = false;
            _instantReloadOn = false;
            _player = null;
            _time = null;
            _timerFieldsResolved = false;
            _timerField = null;
            _warnField = null;
        }

        private void ResetCheatTrackingForNewPlayer()
        {
            // 新一局的 StatsHolder 是全新的，上一局加过的属性不会带过来；只清空本地记账和开关状态。
            _flatApplied.Clear();
            _multApplied.Clear();
            _invincibleOn = false;
            _instantReloadOn = false;
            RefreshToggleLabels();
            RefreshStatRows();
        }

        private void ToggleInvincible()
        {
            if (_player == null || _player.playerHealth == null || _player.playerHealth.isInvincible == null)
            {
                return;
            }
            _invincibleOn = !_invincibleOn;
            if (_invincibleOn)
            {
                _player.playerHealth.isInvincible.Flip();
            }
            else
            {
                _player.playerHealth.isInvincible.UnFlip();
            }
            RefreshToggleLabels();
        }

        private void ToggleInstantReload()
        {
            if (_player == null || _player.stats == null)
            {
                return;
            }
            _instantReloadOn = !_instantReloadOn;
            // ReloadRate 走 ModifyInverse：+999 倍之后换弹时长约为原来的 1/1000，等效秒换弹；
            // 关闭时精确扣回同一个数值，不碰其他升级/符文已经加上的倍率。
            _player.stats[StatType.ReloadRate].AddMultiplierBonus(_instantReloadOn ? 999f : -999f);
            RefreshToggleLabels();
        }

        private void ToggleSummonAi()
        {
            _summonWithAI = !_summonWithAI;
            RefreshToggleLabels();
        }

        private void RefreshToggleLabels()
        {
            if (_invincibleButton != null)
            {
                UiKit.SetButtonState(_invincibleButton, "无敌 [" + (_invincibleOn ? "开" : "关") + "]", _invincibleOn);
            }
            if (_instantReloadButton != null)
            {
                UiKit.SetButtonState(_instantReloadButton, "秒换弹 [" + (_instantReloadOn ? "开" : "关") + "]", _instantReloadOn);
            }
            if (_summonAiButton != null)
            {
                UiKit.SetButtonState(_summonAiButton, "带 AI [" + (_summonWithAI ? "开" : "关") + "]", _summonWithAI);
            }
        }

        private void RefreshTimeText()
        {
            if (_timeLabel != null)
            {
                _timeLabel.text = _time != null ? _time.TimeToString() : "--:--";
            }
        }

        private int GetFlat(StatType stat)
        {
            int v;
            return _flatApplied.TryGetValue(stat, out v) ? v : 0;
        }

        private float GetMult(StatType stat)
        {
            float v;
            return _multApplied.TryGetValue(stat, out v) ? v : 0f;
        }

        private void AdjustStatRow(StatRowUi row, int direction)
        {
            if (row == null || _player == null || _player.stats == null)
            {
                return;
            }
            StatsHolder stats = _player.stats;
            if (row.IsFlat)
            {
                int cur = GetFlat(row.Stat);
                int next = Mathf.Clamp(cur + direction, -9, 30);
                int delta = next - cur;
                if (delta == 0)
                {
                    return;
                }
                stats[row.Stat].AddFlatBonus(delta);
                if (next == 0)
                {
                    _flatApplied.Remove(row.Stat);
                }
                else
                {
                    _flatApplied[row.Stat] = next;
                }
            }
            else
            {
                float cur = GetMult(row.Stat);
                float next = Mathf.Clamp(cur + direction * row.Step, -0.75f, 10f);
                next = Mathf.Round(next * 100f) / 100f;
                float delta = next - cur;
                if (Mathf.Abs(delta) < 0.0001f)
                {
                    return;
                }
                stats[row.Stat].AddMultiplierBonus(delta);
                if (Mathf.Abs(next) < 0.0001f)
                {
                    _multApplied.Remove(row.Stat);
                }
                else
                {
                    _multApplied[row.Stat] = next;
                }
            }
            RefreshStatRows();
        }

        private void ResetStatRow(StatRowUi row)
        {
            if (row == null || _player == null || _player.stats == null)
            {
                return;
            }
            StatsHolder stats = _player.stats;
            if (row.IsFlat)
            {
                int cur = GetFlat(row.Stat);
                if (cur != 0)
                {
                    stats[row.Stat].AddFlatBonus(-cur);
                }
                _flatApplied.Remove(row.Stat);
            }
            else
            {
                float cur = GetMult(row.Stat);
                if (Mathf.Abs(cur) > 0.0001f)
                {
                    stats[row.Stat].AddMultiplierBonus(-cur);
                }
                _multApplied.Remove(row.Stat);
            }
            RefreshStatRows();
        }

        private void RefreshStatRows()
        {
            StatsHolder stats = _player != null ? _player.stats : null;
            Gun gun = _player != null ? _player.gun : null;
            for (int i = 0; i < _statRows.Count; i++)
            {
                StatRowUi row = _statRows[i];
                if (row == null || row.ValueText == null)
                {
                    continue;
                }
                if (row.IsFlat)
                {
                    int v = GetFlat(row.Stat);
                    string text = (v >= 0 ? "+" : "") + v;
                    if (row.Stat == StatType.Projectiles && stats != null && gun != null)
                    {
                        text += " (共 " + gun.numOfProjectiles + ")";
                    }
                    else if (row.Stat == StatType.MaxAmmo && stats != null && gun != null)
                    {
                        text += " (共 " + gun.maxAmmo + ")";
                    }
                    row.ValueText.text = text;
                }
                else
                {
                    int pct = Mathf.RoundToInt(GetMult(row.Stat) * 100f);
                    row.ValueText.text = (pct >= 0 ? "+" : "") + pct + "%";
                }
            }
        }

        // ============================================================
        // 自选升级
        // ============================================================

        // 点击自选升级列表里的某一项：走原版 PlayerPerks.Equip(Powerup)，和正常升级三选一 / 宝箱 / 恶魔交易共用同一获得路径，
        // 因此会正常触发生效、装备特效、叠层表现与 LMaxCodex 的本局选择统计。
        private void PickUpgrade(TestUpgradeInfo info)
        {
            if (info == null || info.Powerup == null)
            {
                return;
            }
            PlayerController player = PlayerController.Instance != null ? PlayerController.Instance : _player;
            if (player == null || player.playerPerks == null)
            {
                Debug.LogWarning("[LMax的测试地图] 当前没有玩家或 PlayerPerks，无法自选升级 " + info.AssetName);
                return;
            }

            try
            {
                player.playerPerks.Equip(info.Powerup);
                // 同步原版升级选择的副作用：消耗普通池次数并把词条记入 takenPowerups（影响后续自然升级的前置判定）。
                // 自选升级列表不受池次数影响，仍保留全部词条，所以同一项可以继续点击来测试叠层。
                if (PowerupGenerator.Instance != null)
                {
                    PowerupGenerator.Instance.RemoveFromPool(info.Powerup);
                }

                int count;
                _upgradePickCounts.TryGetValue(info.Powerup, out count);
                count++;
                _upgradePickCounts[info.Powerup] = count;
                _lastPickedUpgrade = info;
                _lastPickedCount = count;
                _upgradePickTotal++;

                RefreshUpgradeButtons();
                RefreshUpgradeStatus();
                // 部分升级会直接改枪械弹丸/弹药等并显示在属性行里，这里同步刷新一次。
                RefreshStatRows();
                Debug.Log("[LMax的测试地图] 自选升级：" + info.DisplayName + "（第 " + count + " 次）");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的测试地图] 自选升级失败 " + info.AssetName + ": " + e);
            }
        }

        // ============================================================
        // 召唤
        // ============================================================

        private void PruneSummoned()
        {
            for (int i = _summoned.Count - 1; i >= 0; i--)
            {
                GameObject go = _summoned[i];
                if (go == null || !go.activeInHierarchy)
                {
                    _summoned.RemoveAt(i);
                    continue;
                }
                Health h = go.GetComponent<Health>();
                if (h != null && h.HP <= 0)
                {
                    _summoned.RemoveAt(i);
                }
            }
        }

        private void RefreshSummonCount()
        {
            if (_summonCountText == null)
            {
                return;
            }
            PruneSummoned();
            _summonCountText.text = "场上召唤物 " + _summoned.Count;
        }

        private void SummonMonster(TestMonsterInfo info)
        {
            if (info == null || info.Template == null)
            {
                return;
            }
            PlayerController player = PlayerController.Instance;
            if (player == null)
            {
                Debug.LogWarning("[LMax的测试地图] 当前没有玩家，无法召唤 " + info.PrefabName);
                return;
            }

            float radius = info.IsBoss ? TestMapSettings.BossSummonRadius : TestMapSettings.SummonRadius;
            // 黄金角散布，连续点击同一按钮不会叠在同一点。
            float angle = _summonSequence * 2.39996323f;
            _summonSequence++;
            Vector3 playerPos = player.transform.position;
            Vector2 pos = (Vector2)playerPos + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;

            try
            {
                GameObject go = Instantiate(info.Template, new Vector3(pos.x, pos.y, playerPos.z), Quaternion.identity);
                go.name = info.PrefabName;
                go.SetActive(true);

                Health health = go.GetComponent<Health>();
                AIComponent ai = go.GetComponent<AIComponent>();
                MoveComponent2D move = go.GetComponent<MoveComponent2D>();
                Rigidbody2D rb = go.GetComponent<Rigidbody2D>();

                if (ai != null)
                {
                    ai.frozen = !_summonWithAI;
                    ai.specialTimer = 0f;
                    if (!_summonWithAI)
                    {
                        // 不带 AI = 原地木桩：冻结 AI 移动/特殊技，并把速度清零。
                        try
                        {
                            ai.StopAllCoroutines();
                        }
                        catch (Exception)
                        {
                            // 忽略
                        }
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
                }

                _summoned.Add(go);
                RefreshSummonCount();
                Debug.Log("[LMax的测试地图] 召唤 " + info.PrefabName + "，带AI=" + _summonWithAI
                    + "，HP=" + (health != null ? health.maxHP : 0) + "，位置=" + pos);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的测试地图] 召唤 " + info.PrefabName + " 失败: " + e);
            }
        }

        private void ClearSummoned()
        {
            PruneSummoned();
            for (int i = 0; i < _summoned.Count; i++)
            {
                GameObject go = _summoned[i];
                if (go != null)
                {
                    Destroy(go);
                }
            }
            int count = _summoned.Count;
            _summoned.Clear();
            _summonSequence = 0;
            RefreshSummonCount();
            Debug.Log("[LMax的测试地图] 已清空召唤物 " + count + " 个");
        }

        // ============================================================
        // UI 清理
        // ============================================================

        private void TearDownBattleUi()
        {
            // 离场/重开时如果面板还开着并且由面板自动暂停过，先恢复 timeScale，避免带到下一个场景。
            RestorePanelAutoPause();
            if (_battleCanvasGo != null)
            {
                Destroy(_battleCanvasGo);
                _battleCanvasGo = null;
            }
            _battleCanvas = null;
            _battleCanvasScaler = null;
            _panelRoot = null;
            _leftButton = null;
            _panelOpen = false;
            _timeLabel = null;
            _invincibleButton = null;
            _instantReloadButton = null;
            _summonAiButton = null;
            _summonCountText = null;
            _summonGridContent = null;
            _summonViewport = null;
            _summonScroll = null;
            _statRows.Clear();
            _upgradePickerButton = null;
            _upgradeOverlay = null;
            _upgradeGridContent = null;
            _upgradeViewport = null;
            _upgradeScroll = null;
            _upgradeStatusText = null;
            _upgradeEmptyNote = null;
            _upgradeButtons.Clear();
            _upgradePickCounts.Clear();
            _lastPickedUpgrade = null;
            _lastPickedCount = 0;
            _upgradePickTotal = 0;
            _builtUpgradeVersion = -1;
            TestUpgradeCatalog.Reset();
            _flatApplied.Clear();
            _multApplied.Clear();
            _invincibleOn = false;
            _instantReloadOn = false;
            _player = null;
            _time = null;
            _timerFieldsResolved = false;
            _timerField = null;
            _warnField = null;
            _summoned.Clear();
        }
    }
}