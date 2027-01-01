using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using flanne;
using flanne.UI;
using flanne.TitleScreen;
using flanne.UIExtensions;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using UnityEngine.SceneManagement;

namespace LMaxLanCoop
{
    // 0.4.0 多人游戏入口与原版风格大厅界面。
    // 设计原则：所有面板/按钮/文字/底色都克隆原版 TitleScreen 的 UGUI 控件（保持原版字体、配色、按钮美术），
    // 只在运行时改文字、改布局、重绑点击事件，绝不使用黑底白字自绘界面。
    internal sealed class CoopLobbyUi : MonoBehaviour
    {
        public static CoopLobbyUi Instance;

        private TitleScreenController _tsc;
        private bool _built;
        private float _nextCheckAt;

        // 第 1 页（原版 ConfirmModePanel）注入物
        private RectTransform _page1Root;
        private GameObject _multiplayerButtonGo;
        private TMP_Text _multiplayerButtonText;
        private Color _multiplayerTextBaseColor;
        private bool _multiSelected;
        private readonly List<RawImage> _frameLinesRaw = new List<RawImage>();
        private GameObject _soloLabelGo;
        // 退出房间后在新加载的 TitleScreen 上落到选枪界面（跨场景保留）
        private bool _pendingGunSelect;

        // 第 2 页（多人模式选择）与第 3 页（多人地图选择）：原版面板克隆
        private GameObject _page2Go;
        private GameObject _page3Go;
        private GameModeMenu _page2Menu;
        private GameModeMenu _page3Menu;
        private int _page2SelectedMode = 0;
        private int _page3SelectedMap = 0;
        private TMP_Text _page2StatusText;
        private TMP_Text _page3StatusText;
        private readonly List<Toggle> _page2Toggles = new List<Toggle>();
        private readonly List<Toggle> _page3Toggles = new List<Toggle>();
        private readonly List<GameObject> _page3LockObjects = new List<GameObject>();

        // 大厅页
        private GameObject _lobbyGo;
        private bool _lobbyOpen;
        // 0.4.8：大厅打开期间若底层 TitleScreen 停在 TitleMainMenuState（战后重玩直接回房等场景），
        // 标记已停掉主菜单入场协程并把原版主菜单各层立即收起，避免返回选枪时与选枪界面重叠
        private bool _lobbyTitleSuppressed;
        private CanvasGroup _lobbyCanvasGroup;
        private TMP_Text _titleText;
        private TMP_Text _endpointText;
        private TMP_Text _modeMapText;
        private TMP_Text _statusText;
        private TMP_Text _roomEmptyText;
        private Button _startButton;
        private Button _backButton;
        private ScrollRect _playerScroll;
        private RectTransform _playerContent;
        private ScrollRect _roomScroll;
        private RectTransform _roomContent;
        private GameObject _renameModal;
        private TMP_InputField _renameInput;
        private string _playerListSignature = "";
        private string _roomListSignature = "";
        private float _nextLobbyRefreshAt;
        private readonly List<GameObject> _playerRows = new List<GameObject>();
        private readonly List<GameObject> _roomRows = new List<GameObject>();

        // 原版模板引用
        private GameObject _panelBgTemplate;
        private TMP_Text _textTemplate;
        private GameObject _startButtonTemplate;
        private GameObject _backButtonTemplate;
        private RawImage _lineTemplate;

        private static Texture2D s_whiteTex;

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        // Harmony 拦截原版 ModeSelectState.OnClickPlay：多人按钮被选中时改走我们自己的第 2 页
        public static bool TryInterceptModePlay()
        {
            CoopLobbyUi ui = Instance;
            if (ui == null || !ui._built || !ui._multiSelected) return false;
            if (ui._tsc == null) return false;
            if (SceneManager.GetActiveScene().name != "TitleScreen") return false;
            ui.ShowPage2();
            return true;
        }

        // 退出联机房间后请求标题界面直接落到选枪界面（TitleScreen 可能还在加载/初始化，由 Update 在进入主菜单状态前接住）
        public static void RequestGunSelectOnTitle()
        {
            if (Instance != null) Instance._pendingGunSelect = true;
        }

        private void Update()
        {
            if (SceneManager.GetActiveScene().name != "TitleScreen")
            {
                if (_built && _tsc == null)
                {
                    // 场景已切走，清理旧引用；下次回到标题界面重新注入
                    ResetBuiltState();
                }
                return;
            }
            // 直接重载 TitleScreen（例如联机结算后返回房间）时旧控制器已被销毁：
            // 先清理旧的注入引用，否则 BuildAll 不会重新克隆原版面板。
            if (_built && _tsc == null) ResetBuiltState();
            // 退出房间回选枪界面：必须等 TitleScreen 走完 InitState（其 0.5 秒协程结束后会切主菜单状态），
            // 在进入主菜单状态的第一时间、WaitToShowMenuCR 的 0.3 秒协程显示主菜单之前切到 GunSelectState
            if (_pendingGunSelect)
            {
                TitleScreenController tscPending = _tsc != null ? _tsc : FindObjectOfType<TitleScreenController>();
                if (tscPending != null && tscPending.CurrentState != null && !(tscPending.CurrentState is InitState))
                {
                    _pendingGunSelect = false;
                    ReturnToGunSelectScreen(tscPending);
                }
            }
            if (_tsc == null || _built == false)
            {
                if (Time.unscaledTime < _nextCheckAt) return;
                _nextCheckAt = Time.unscaledTime + 0.2f;
                TitleScreenController tsc = FindObjectOfType<TitleScreenController>();
                if (tsc == null) return;
                if (tsc.CurrentState == null) return;
                if (tsc.modeSelectPanel == null || tsc.mapSelectPanel == null || tsc.modeSelectMenu == null || tsc.mapSelectMenu == null) return;
                // 等到玩家进入模式选择状态（原版面板已经走完 Start、CanvasGroup 已初始化）再注入
                if (!(tsc.CurrentState is ModeSelectState))
                {
                    // 如果已经有人在多人大厅（例如自动测试直接调用 API），仍然需要构建大厅面板
                    CoopSession sEarly = CoopSession.Instance;
                    if (sEarly == null || (!sEarly.IsInLobby && !sEarly.IsClientConnecting)) return;
                }
                BuildAll(tsc);
            }
            if (!_built) return;

            UpdateVisibilityAndPages();
            // 0.4.8：大厅全屏页打开时，如果底层还在 TitleMainMenuState（主菜单入场协程可能在 0.3 秒后重新 Show 主菜单层），
            // 立即停掉主菜单入场协程并瞬时收起原版主菜单各层；否则点“返回”切到选枪界面时这些层会淡出并与其交叉重叠
            if (_lobbyOpen && _tsc != null && _tsc.CurrentState is TitleMainMenuState && !_lobbyTitleSuppressed)
            {
                _lobbyTitleSuppressed = true;
                TitleMainMenuState mainStateInLobby = _tsc.GetComponent<TitleMainMenuState>();
                if (mainStateInLobby != null) mainStateInLobby.StopAllCoroutines();
                HideMenuInstant(_tsc.mainMenu);
                HidePanelInstant(_tsc.logoPanel);
                HidePanelInstant(_tsc.leavesPanel);
                HidePanelInstant(_tsc.emberpathPanel);
                if (_tsc.eyes != null)
                {
                    // 与 WaitToShowMenuCR 的 SetTrigger("Open") 对称：还没真正进入主菜单前就把眼睛收回关闭态
                    _tsc.eyes.ResetTrigger("Open");
                    _tsc.eyes.SetTrigger("Close");
                }
            }
            else if (!_lobbyOpen && _lobbyTitleSuppressed)
            {
                _lobbyTitleSuppressed = false;
            }
            UpdateLobbyPanel();
            UpdatePage3UnlockOverrides();
            RefreshPage1InjectionVisibility();
        }

        private void ResetBuiltState()
        {
            // 切场景前若原版模式面板还在，恢复显示状态，避免下次进入标题界面时面板不可见
            if (_tsc != null)
            {
                try
                {
                    if (_tsc.modeSelectPanel != null) _tsc.modeSelectPanel.Show();
                }
                catch { }
            }
            _built = false;
            _tsc = null;
            _page1Root = null;
            _multiplayerButtonGo = null;
            _multiplayerButtonText = null;
            _frameLinesRaw.Clear();
            _soloLabelGo = null;
            _page2Go = null;
            _page3Go = null;
            _page2Menu = null;
            _page3Menu = null;
            _page2StatusText = null;
            _page3StatusText = null;
            _page2Toggles.Clear();
            _page3Toggles.Clear();
            _page3LockObjects.Clear();
            _lobbyGo = null;
            _lobbyOpen = false;
            _lobbyTitleSuppressed = false;
            _lobbyCanvasGroup = null;
            _titleText = null; _endpointText = null; _modeMapText = null; _statusText = null; _roomEmptyText = null;
            _startButton = null; _backButton = null;
            _playerScroll = null; _playerContent = null; _roomScroll = null; _roomContent = null;
            _renameModal = null; _renameInput = null;
            _playerRows.Clear(); _roomRows.Clear();
            _playerListSignature = ""; _roomListSignature = "";
            _multiSelected = false;
            _panelBgTemplate = null; _textTemplate = null; _startButtonTemplate = null; _backButtonTemplate = null; _lineTemplate = null;
        }

        // 供自动测试脚本在未真正点击进入模式选择页时强制构建并显示第 1 页（仅调试用）
        internal bool DebugForceBuildForTest()
        {
            if (_built) return true;
            TitleScreenController tsc = FindObjectOfType<TitleScreenController>();
            if (tsc == null || tsc.modeSelectPanel == null || tsc.mapSelectPanel == null
                || tsc.modeSelectMenu == null || tsc.mapSelectMenu == null
                || tsc.modeSelectStartButton == null || tsc.modeSelectBackButton == null) return false;
            BuildAll(tsc);
            // 模拟进入模式选择页时原版状态已收起的元素：标题、Logo、树叶、主菜单、开场遮罩
            if (tsc.mainMenu != null) tsc.mainMenu.Hide();
            if (tsc.logoPanel != null) tsc.logoPanel.Hide();
            if (tsc.leavesPanel != null) tsc.leavesPanel.Hide();
            if (tsc.emberpathPanel != null) tsc.emberpathPanel.Hide();
            if (tsc.screenCover != null) tsc.screenCover.enabled = false;
            if (tsc.selectPanel != null) tsc.selectPanel.Show();
            GameObject panelGo = tsc.modeSelectPanel.gameObject;
            panelGo.SetActive(true);
            tsc.modeSelectPanel.Show();
            CanvasGroup cg = panelGo.GetComponent<CanvasGroup>();
            if (cg != null) { cg.alpha = 1f; cg.interactable = true; cg.blocksRaycasts = true; }
            if (tsc.mapSelectPanel != null) tsc.mapSelectPanel.Hide();
            return true;
        }

        // 供自动测试脚本直接展示第 2/3 页并输出布局诊断信息（不依赖鼠标点击）
        internal void DebugShowPage2ForTest()
        {
            if (!_built) return;
            _multiSelected = true;
            ShowPage2();
        }

        internal void DebugShowPage3ForTest()
        {
            if (!_built) return;
            if (_page2Go != null) _page2Go.SetActive(false);
            ShowPage3();
        }

        // 供自动测试脚本打开改名弹窗用于截图检查输入框外观
        internal void DebugOpenRenameModalForTest()
        {
            if (_built && _renameModal != null) OpenRenameModal();
        }

        // 供自动测试脚本模拟点击大厅“返回”并读取当前标题状态（验证退出房间干净回到选枪界面）
        internal void DebugClickLobbyBackForTest()
        {
            if (_lobbyOpen) OnClickLobbyBack();
        }

        internal string DebugDescribeTitleStateForTest()
        {
            if (_tsc == null) return "tsc=null";
            string st = _tsc.CurrentState != null ? _tsc.CurrentState.GetType().Name : "null";
            return "state=" + st + " lobbyOpen=" + _lobbyOpen + " pendingGunSelect=" + _pendingGunSelect
                + " gunMenu=" + (_tsc.gunMenu != null && _tsc.gunMenu.gameObject.activeInHierarchy)
                + " mainMenu=" + (_tsc.mainMenu != null && _tsc.mainMenu.gameObject.activeInHierarchy)
                + " modePanel=" + (_tsc.modeSelectPanel != null && _tsc.modeSelectPanel.gameObject.activeInHierarchy);
        }

        // 调试：检测“多人游戏”按钮中心点的 UI 射线命中情况，以及按钮可点击状态
        internal string DebugProbeMultiplayerButton()
        {
            if (_multiplayerButtonGo == null) return "button=null";
            RectTransform rt = _multiplayerButtonGo.GetComponent<RectTransform>();
            Vector3[] corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            Vector3 worldCenter = (corners[0] + corners[2]) * 0.5f;
            Canvas canvas = _multiplayerButtonGo.GetComponentInParent<Canvas>();
            Camera uiCam = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
            Vector2 screenCenter = RectTransformUtility.WorldToScreenPoint(uiCam, worldCenter);
            PointerEventData ped = new PointerEventData(EventSystem.current) { position = screenCenter };
            List<RaycastResult> hits = new List<RaycastResult>();
            if (EventSystem.current != null) EventSystem.current.RaycastAll(ped, hits);
            StringBuilder sb = new StringBuilder();
            sb.Append("buttonCenter=").Append(screenCenter.x.ToString("F0")).Append(",").Append(screenCenter.y.ToString("F0"));
            sb.Append(" screen=").Append(Screen.width).Append("x").Append(Screen.height);
            Button btn = _multiplayerButtonGo.GetComponent<Button>();
            sb.Append(" btn=").Append(btn != null ? (btn.interactable ? "interactable" : "disabled") : "null");
            Graphic rootGraphic = _multiplayerButtonGo.GetComponent<Graphic>();
            sb.Append(" rootGraphic=").Append(rootGraphic != null ? (rootGraphic.GetType().Name + (rootGraphic.raycastTarget ? "+ray" : "+NO_RAY")) : "null");
            sb.Append(" hits=").Append(hits.Count);
            for (int i = 0; i < hits.Count && i < 4; i++)
            {
                GameObject hgo = hits[i].gameObject;
                sb.Append(" | ").Append(i).Append(":").Append(hgo != null ? hgo.name : "null");
            }
            return sb.ToString();
        }

        // 调试：模拟点击“多人游戏”按钮与随后原版“开始游戏”按钮，验证多人页切换链路（仅测试脚本调用）
        internal string DebugSimulateClickChainForTest()
        {
            StringBuilder sb = new StringBuilder();
            if (_multiplayerButtonGo == null) return "no multiplayer button";
            Button btn = _multiplayerButtonGo.GetComponent<Button>();
            if (btn != null) btn.onClick.Invoke();
            sb.Append("afterMultiClick=").Append(_multiSelected ? "selected" : "not_selected");
            sb.Append(" text=").Append(_multiplayerButtonText != null ? _multiplayerButtonText.text : "null");
            if (_tsc != null && _tsc.modeSelectStartButton != null)
            {
                _tsc.modeSelectStartButton.onClick.Invoke();
                sb.Append(" page2ActiveAfterStart=").Append(_page2Go != null && _page2Go.activeInHierarchy);
            }
            // 调试强展时 TitleScreenController 不一定真的处于 ModeSelectState（原版开始按钮的监听是进入该状态时才绑定的），
            // 所以再直接调用一次 Harmony 前缀会走的入口，验证拦截与第 2 页展示逻辑本身
            bool intercepted = TryInterceptModePlay();
            sb.Append(" intercept=").Append(intercepted);
            sb.Append(" page2ActiveAfterIntercept=").Append(_page2Go != null && _page2Go.activeInHierarchy);
            return sb.ToString();
        }

        // 调试：输出指定页模式/地图按钮的交互与着色状态
        internal string DebugDescribeToggles(bool page3)
        {
            List<Toggle> list = page3 ? _page3Toggles : _page2Toggles;
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                Toggle tg = list[i];
                if (tg == null) { sb.Append("null;"); continue; }
                TMP_Text label = tg.GetComponentInChildren<TMP_Text>(true);
                CanvasGroup cg = tg.GetComponent<CanvasGroup>();
                sb.Append("[").Append(i).Append("] on=").Append(tg.isOn).Append(" inter=").Append(tg.interactable)
                  .Append(" cg=").Append(cg != null ? cg.alpha.ToString("F2") : "-")
                  .Append(" grp=").Append(tg.group != null ? tg.group.name : "null");
                if (label != null)
                {
                    CanvasRenderer lcr = label.GetComponent<CanvasRenderer>();
                    sb.Append(" txt=").Append(label.color.ToString()).Append(" alpha=").Append(label.alpha.ToString("F2"))
                      .Append(" crA=").Append(lcr != null ? lcr.GetAlpha().ToString("F2") : "-")
                      .Append(" crC=").Append(lcr != null ? lcr.GetColor().ToString() : "-")
                      .Append(" active=").Append(tg.gameObject.activeInHierarchy);
                    // 向上检查祖先 CanvasGroup 的 alpha，定位半透明遮罩来源
                    Transform p = tg.transform.parent;
                    sb.Append(" anc=");
                    while (p != null)
                    {
                        CanvasGroup pcg = p.GetComponent<CanvasGroup>();
                        if (pcg != null) sb.Append(p.name).Append(":").Append(pcg.alpha.ToString("F2")).Append(",");
                        p = p.parent;
                    }
                }
                if (tg.targetGraphic != null)
                {
                    CanvasRenderer icr = tg.targetGraphic.GetComponent<CanvasRenderer>();
                    sb.Append(" img=").Append(tg.targetGraphic.color.ToString())
                      .Append(" iA=").Append(icr != null ? icr.GetAlpha().ToString("F2") : "-");
                }
                if (i == 0)
                {
                    TMP_Text[] allTmp = tg.GetComponentsInChildren<TMP_Text>(true);
                    sb.Append(" tmps=").Append(allTmp.Length).Append("{");
                    for (int k = 0; k < allTmp.Length; k++)
                    {
                        TMP_Text t = allTmp[k];
                        CanvasRenderer tcr = t.GetComponent<CanvasRenderer>();
                        sb.Append(k).Append(":").Append(t.name).Append("='").Append(t.text).Append("'")
                          .Append(" c=").Append(t.color.ToString())
                          .Append(" enabled=").Append(t.enabled)
                          .Append(" goActive=").Append(t.gameObject.activeInHierarchy)
                          .Append(" crA=").Append(tcr != null ? tcr.GetAlpha().ToString("F2") : "-")
                          .Append(" crC=").Append(tcr != null ? tcr.GetColor().ToString() : "-").Append("; ");
                    }
                    sb.Append("}");
                }
                sb.Append("; ");
            }
            return sb.ToString();
        }

        internal string DebugDescribePage1()
        {
            if (!_built || _tsc == null) return "not-built";
            GameObject panelGo = _tsc.modeSelectPanel.gameObject;
            RectTransform panelRt = panelGo.GetComponent<RectTransform>();
            string res = "panel=" + panelRt.rect.width + "x" + panelRt.rect.height;
            string[] names = { "StandardMode", "QuickPlayMode", "EndlessMode", "CoopMultiplayerButton", "CoopSoloLabel" };
            for (int i = 0; i < names.Length; i++)
            {
                Transform t = FindDeep(panelGo.transform, names[i]);
                if (t == null) { res += " " + names[i] + "=null"; continue; }
                RectTransform rt = t.GetComponent<RectTransform>();
                Vector3[] c = new Vector3[4];
                rt.GetWorldCorners(c);
                Vector3 bl = panelRt.InverseTransformPoint(c[0]);
                Vector3 tr = panelRt.InverseTransformPoint(c[2]);
                res += " " + names[i] + "=[" + bl.x.ToString("F1") + "," + bl.y.ToString("F1") + " -> " + tr.x.ToString("F1") + "," + tr.y.ToString("F1") + "]";
            }
            return res;
        }

        // ---------------- 构建入口 ----------------

        private void BuildAll(TitleScreenController tsc)
        {
            _tsc = tsc;
            GameObject originalPanelGo = tsc.modeSelectPanel.gameObject;
            GameObject originalMapPanelGo = tsc.mapSelectPanel.gameObject;
            Transform canvasParent = originalPanelGo.transform.parent;

            // 抓取原版模板：面板背景、文字、开始按钮、返回按钮
            Transform bgTr = originalPanelGo.transform.Find("BG");
            if (bgTr != null && bgTr.GetComponent<Image>() != null)
            {
                _panelBgTemplate = bgTr.gameObject;
            }
            else
            {
                Transform mapBg = originalMapPanelGo.transform.Find("BG");
                if (mapBg != null) _panelBgTemplate = mapBg.gameObject;
            }
            _textTemplate = tsc.modeSelectStartButton.GetComponentInChildren<TMP_Text>(true);
            _startButtonTemplate = tsc.modeSelectStartButton.gameObject;
            _backButtonTemplate = tsc.modeSelectBackButton.gameObject;
            _page1Root = originalPanelGo.GetComponent<RectTransform>();

            // 先克隆原版面（第 2/3 页），再往原版第 1 页注入线框/“多人游戏”，避免克隆体把注入物一起复制过去
            BuildPage2(canvasParent, originalPanelGo);
            BuildPage3(canvasParent, originalMapPanelGo);
            BuildPage1Injection(originalPanelGo);
            BuildLobby(canvasParent);

            _built = true;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] lobby UI built under TitleScreen");
        }

        // ---------------- 通用克隆工具 ----------------

        private static void SetAnchored(RectTransform rt, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 anchoredPos, Vector2 size)
        {
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.pivot = pivot;
            rt.anchoredPosition = anchoredPos;
            rt.sizeDelta = size;
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;
        }

        private static void SetStretch(RectTransform rt, float left = 0f, float right = 0f, float top = 0f, float bottom = 0f)
        {
            rt.anchorMin = new Vector2(0f, 0f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.offsetMin = new Vector2(left, bottom);
            rt.offsetMax = new Vector2(-right, -top);
        }

        private static void StripTweenerAndPanel(GameObject root)
        {
            // 克隆体会带原版 Panel 与 UITweener：去掉它们，由我们的显隐逻辑接管，避免原版协程把面板自动关掉
            flanne.UIExtensions.Panel p = root.GetComponent<flanne.UIExtensions.Panel>();
            if (p != null) DestroyImmediateSafe(p);
            UITweener[] tweens = root.GetComponentsInChildren<UITweener>(true);
            for (int i = 0; i < tweens.Length; i++)
            {
                if (tweens[i] != null) DestroyImmediateSafe(tweens[i]);
            }
            CanvasGroup[] groups = root.GetComponentsInChildren<CanvasGroup>(true);
            for (int i = 0; i < groups.Length; i++)
            {
                if (groups[i] != null) groups[i].alpha = 1f;
            }
            // 原版 UITweener 隐藏时会把各个 CanvasRenderer 的 alpha 压到 0：
            // 克隆体删掉 tweener 后必须手动恢复，否则整块按钮/文字会一直灰暗半透明
            CanvasRenderer[] renderers = root.GetComponentsInChildren<CanvasRenderer>(true);
            for (int i = 0; i < renderers.Length; i++)
            {
                if (renderers[i] != null)
                {
                    renderers[i].SetAlpha(1f);
                    renderers[i].SetColor(Color.white);
                }
            }
        }

        private static void DestroyImmediateSafe(UnityEngine.Object obj)
        {
            if (obj == null) return;
            try { UnityEngine.Object.DestroyImmediate(obj); }
            catch { UnityEngine.Object.Destroy(obj); }
        }

        private static void StripNonTmpTextComponents(GameObject go)
        {
            // 克隆来的文字可能带本地化脚本，会在语言切换/启动时覆盖我们的文本；只保留 TMP 文本本体
            MonoBehaviour[] comps = go.GetComponents<MonoBehaviour>();
            for (int i = 0; i < comps.Length; i++)
            {
                MonoBehaviour mb = comps[i];
                if (mb == null) continue;
                if (mb is TMP_Text) continue;
                DestroyImmediateSafe(mb);
            }
        }

        private TMP_Text CreateText(Transform parent, string name, string text, float fontSize, TextAlignmentOptions alignment, Color? color = null)
        {
            if (_textTemplate == null) return null;
            GameObject go = Instantiate(_textTemplate.gameObject, parent, false);
            go.name = name;
            StripNonTmpTextComponents(go);
            TMP_Text tmp = go.GetComponent<TMP_Text>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.alignment = alignment;
            tmp.raycastTarget = false;
            tmp.enableWordWrapping = false;
            tmp.overflowMode = TextOverflowModes.Overflow;
            tmp.richText = true;
            if (color.HasValue) tmp.color = color.Value;
            return tmp;
        }

        private Button CreateButton(Transform parent, string name, string text, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 pos, Vector2 size, Action onClick, bool backStyle = false)
        {
            GameObject template = backStyle ? _backButtonTemplate : _startButtonTemplate;
            GameObject go = Instantiate(template, parent, false);
            go.name = name;
            RectTransform rt = go.GetComponent<RectTransform>();
            SetAnchored(rt, anchorMin, anchorMax, pivot, pos, size);
            Button btn = go.GetComponent<Button>();
            if (btn != null)
            {
                btn.interactable = true;
                btn.enabled = true;
                btn.onClick.RemoveAllListeners();
                if (onClick != null) btn.onClick.AddListener(() => onClick());
            }
            // 保险：克隆按钮的所有图形都打开 raycastTarget，避免模板按钮的 Image 被关掉后点不到
            CanvasGroup btnCg = go.GetComponent<CanvasGroup>();
            if (btnCg != null) { btnCg.alpha = 1f; btnCg.interactable = true; btnCg.blocksRaycasts = true; }
            // 保险：克隆按钮必须有覆盖整个按钮 RectTransform 的点击接收面；
            // 原版按钮的 Image 可能被模板隐藏/移除，只靠文字做 raycast 会出现“看得见但点不到”
            Graphic rootGraphic = go.GetComponent<Graphic>();
            if (rootGraphic == null)
            {
                Image hit = go.AddComponent<Image>();
                hit.color = new Color(0f, 0f, 0f, 0f);
                hit.raycastTarget = true;
            }
            else
            {
                rootGraphic.enabled = true;
                rootGraphic.raycastTarget = true;
            }
            TMP_Text tmp = go.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null)
            {
                // 原版按钮文字可能带本地化脚本，启用时会按 key 把文本覆盖回“返回/开始游戏”，先剥掉只保留 TMP 本体
                StripNonTmpTextComponents(tmp.gameObject);
                tmp.text = text;
                tmp.raycastTarget = false;
                tmp.enableWordWrapping = false;
                tmp.overflowMode = TextOverflowModes.Overflow;
            }
            // 克隆体的悬停/点击音效保留，便于保持原版手感
            return btn;
        }

        private void EnsureWhiteTexture()
        {
            if (s_whiteTex == null)
            {
                s_whiteTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                s_whiteTex.SetPixel(0, 0, Color.white);
                s_whiteTex.Apply();
            }
        }

        private RawImage CreateRawImage(Transform parent, string name, Color color)
        {
            EnsureWhiteTexture();
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            RawImage ri = go.AddComponent<RawImage>();
            ri.texture = s_whiteTex;
            ri.color = color;
            ri.raycastTarget = false;
            return ri;
        }

        private Image CreateSpriteImage(Transform parent, string name, Sprite sprite, Color color)
        {
            GameObject go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            Image img = go.AddComponent<Image>();
            img.sprite = sprite;
            img.color = color;
            img.preserveAspect = true;
            img.raycastTarget = false;
            return img;
        }

        private GameObject CreatePanelBackground(Transform parent, string name)
        {
            if (_panelBgTemplate == null) return null;
            GameObject bg = Instantiate(_panelBgTemplate, parent, false);
            bg.name = name;
            RectTransform rt = bg.GetComponent<RectTransform>();
            if (rt != null) SetStretch(rt);
            bg.SetActive(true);
            return bg;
        }

        private static void SetButtonFontSize(Button btn, float size)
        {
            if (btn == null) return;
            TMP_Text tmp = btn.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null) tmp.fontSize = size;
        }

        // ---------------- 第 1 页：单人游戏框 + 多人游戏按钮 ----------------

        private static void SetLayoutSize(RectTransform rt, float width, float height)
        {
            // 用 LayoutElement 锁定尺寸，避免 HorizontalLayoutGroup 按原预设宽度布局把按钮撑出屏幕
            LayoutElement le = rt.GetComponent<LayoutElement>();
            if (le == null) le = rt.gameObject.AddComponent<LayoutElement>();
            le.preferredWidth = width;
            le.minWidth = width;
            le.flexibleWidth = 0f;
            le.preferredHeight = height;
            le.minHeight = height;
            le.flexibleHeight = 0f;
            rt.sizeDelta = new Vector2(width, height);
        }

        private void BuildPage1Injection(GameObject panelGo)
        {
            // 画布参考分辨率约 800x450（原版 ConfirmModePanel 为 700x340），不能把面板加宽出屏幕；
            // 改为把原版三个模式按钮适度收窄，在框右侧腾出“多人游戏”按钮的位置（总宽仍保持在 700 面板内）。
            RectTransform panelRt = panelGo.GetComponent<RectTransform>();
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(panelRt);

            Transform toggleGroupTr = panelGo.transform.Find("ToggleGroup");
            RectTransform groupRt = toggleGroupTr != null ? toggleGroupTr.GetComponent<RectTransform>() : null;
            string[] modeNames = { "StandardMode", "QuickPlayMode", "EndlessMode" };
            const float toggleW = 138f;
            const float toggleH = 70f;
            for (int i = 0; i < modeNames.Length; i++)
            {
                Transform t = panelGo.transform.Find("ToggleGroup/" + modeNames[i]);
                if (t == null) t = FindDeep(panelGo.transform, modeNames[i]);
                if (t == null) continue;
                RectTransform trt = t.GetComponent<RectTransform>();
                SetLayoutSize(trt, toggleW, toggleH);
                // 点任意单人模式按钮即取消“多人游戏”选中态，避免误进多人流程
                Toggle singleTg = t.GetComponent<Toggle>();
                if (singleTg != null)
                {
                    singleTg.onValueChanged.AddListener(isOn => { if (isOn) SetMultiSelected(false); });
                }
            }
            if (groupRt != null)
            {
                // 三个模式整体左移，给右侧“多人游戏”按钮留出间距；左移量受面板左边界约束，框不能溢出面板
                groupRt.anchoredPosition = groupRt.anchoredPosition + new Vector2(-75f, 0f);
                LayoutRebuilder.ForceRebuildLayoutImmediate(groupRt);
            }
            Canvas.ForceUpdateCanvases();

            // 计算三个模式按钮的紧包围框（转到面板本地坐标）
            bool hasBounds = false;
            Vector2 bMin = Vector2.zero, bMax = Vector2.zero;
            for (int i = 0; i < modeNames.Length; i++)
            {
                Transform t = FindDeep(panelGo.transform, modeNames[i]);
                if (t == null) continue;
                RectTransform rt = t.GetComponent<RectTransform>();
                Vector3[] corners = new Vector3[4];
                rt.GetWorldCorners(corners);
                for (int c = 0; c < 4; c++)
                {
                    Vector3 lp = panelRt.InverseTransformPoint(corners[c]);
                    if (!hasBounds) { bMin = new Vector2(lp.x, lp.y); bMax = bMin; hasBounds = true; }
                    else
                    {
                        bMin = Vector2.Min(bMin, new Vector2(lp.x, lp.y));
                        bMax = Vector2.Max(bMax, new Vector2(lp.x, lp.y));
                    }
                }
            }
            if (!hasBounds)
            {
                // 兜底：使用收窄后的近似范围
                bMin = new Vector2(-250f, 66f);
                bMax = new Vector2(250f, 136f);
            }
            float pad = 10f;
            Vector2 fMin = bMin - new Vector2(pad, pad);
            Vector2 fMax = bMax + new Vector2(pad, pad);

            float buttonW = 130f, buttonH = 34f, buttonGap = 12f, margin = 10f;
            // 若框仍然过宽（布局间距较大），继续收窄三个模式按钮保证按钮不出面板边界
            int guard = 0;
            while ((fMax.x + buttonGap + buttonW + margin) > panelRt.rect.xMax && guard++ < 8)
            {
                const float shrink = 12f;
                for (int i = 0; i < modeNames.Length; i++)
                {
                    Transform t = FindDeep(panelGo.transform, modeNames[i]);
                    if (t == null) continue;
                    RectTransform trt = t.GetComponent<RectTransform>();
                    SetLayoutSize(trt, Mathf.Max(90f, trt.rect.width - shrink), toggleH);
                }
                if (groupRt != null) LayoutRebuilder.ForceRebuildLayoutImmediate(groupRt);
                Canvas.ForceUpdateCanvases();
                hasBounds = false;
                for (int i = 0; i < modeNames.Length; i++)
                {
                    Transform t = FindDeep(panelGo.transform, modeNames[i]);
                    if (t == null) continue;
                    RectTransform rt = t.GetComponent<RectTransform>();
                    Vector3[] corners = new Vector3[4];
                    rt.GetWorldCorners(corners);
                    for (int c = 0; c < 4; c++)
                    {
                        Vector3 lp = panelRt.InverseTransformPoint(corners[c]);
                        if (!hasBounds) { bMin = new Vector2(lp.x, lp.y); bMax = bMin; hasBounds = true; }
                        else
                        {
                            bMin = Vector2.Min(bMin, new Vector2(lp.x, lp.y));
                            bMax = Vector2.Max(bMax, new Vector2(lp.x, lp.y));
                        }
                    }
                }
                if (hasBounds)
                {
                    fMin = bMin - new Vector2(pad, pad);
                    fMax = bMax + new Vector2(pad, pad);
                }
            }

            // 以面板左下角为 (0,0) 建立本地偏移
            Vector2 origin = new Vector2(panelRt.rect.xMin, panelRt.rect.yMin);
            float lineW = 2f;
            Color warm = new Color(0.93f, 0.86f, 0.70f, 0.95f);
            float frameW = fMax.x - fMin.x;
            float frameH = fMax.y - fMin.y;

            // 四条线（上/下/左/右）
            AddFrameLine(panelGo.transform, "CoopFrameTop", origin, new Vector2(fMin.x, fMax.y - lineW), new Vector2(frameW, lineW), warm);
            AddFrameLine(panelGo.transform, "CoopFrameBottom", origin, new Vector2(fMin.x, fMin.y), new Vector2(frameW, lineW), warm);
            AddFrameLine(panelGo.transform, "CoopFrameLeft", origin, new Vector2(fMin.x, fMin.y), new Vector2(lineW, frameH), warm);
            AddFrameLine(panelGo.transform, "CoopFrameRight", origin, new Vector2(fMax.x - lineW, fMin.y), new Vector2(lineW, frameH), warm);

            // “单人游戏”标签：贴在框上边线居中（经典分组框图例样式，不越出面板）
            TMP_Text soloLabel = CreateText(panelGo.transform, "CoopSoloLabel", "单人游戏", 16f, TextAlignmentOptions.Center, new Color(0.96f, 0.90f, 0.74f, 1f));
            if (soloLabel != null)
            {
                _soloLabelGo = soloLabel.gameObject;
                RectTransform rt = soloLabel.rectTransform;
                // 标签整体放到框线上方，避免文字盖住顶部线框
                rt.anchorMin = rt.anchorMax = Vector2.zero;
                rt.pivot = new Vector2(0.5f, 0.5f);
                rt.anchoredPosition = new Vector2((fMin.x + fMax.x) * 0.5f - origin.x, fMax.y + 14f - origin.y);
                rt.sizeDelta = new Vector2(110f, 20f);
                soloLabel.gameObject.SetActive(true);
            }

            // 多人游戏按钮：固定在面板右侧区域，模式组左移后与框拉开距离
            float rightSlotX = panelRt.rect.xMax - 26f - buttonW * 0.5f;
            float minSlotX = fMax.x + buttonGap + buttonW * 0.5f;
            float btnCenterX = Mathf.Max(minSlotX, Mathf.Min(rightSlotX, panelRt.rect.xMax - margin - buttonW * 0.5f));
            Vector2 btnLocal = new Vector2(btnCenterX, (fMin.y + fMax.y) * 0.5f);
            Button multiBtn = CreateButton(panelGo.transform, "CoopMultiplayerButton", "多人游戏",
                Vector2.zero, Vector2.zero, new Vector2(0.5f, 0.5f), btnLocal - origin, new Vector2(buttonW, buttonH),
                OnClickMultiplayerButton);
            if (multiBtn != null)
            {
                _multiplayerButtonGo = multiBtn.gameObject;
                _multiplayerButtonText = multiBtn.GetComponentInChildren<TMP_Text>(true);
                if (_multiplayerButtonText != null)
                {
                    _multiplayerButtonText.fontSize = 20f;
                    _multiplayerTextBaseColor = _multiplayerButtonText.color;
                }
            }
        }

        private void AddFrameLine(Transform parent, string name, Vector2 origin, Vector2 localMin, Vector2 size, Color color)
        {
            RawImage line = CreateRawImage(parent, name, color);
            RectTransform rt = line.rectTransform;
            rt.anchorMin = rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
            rt.anchoredPosition = localMin - origin;
            rt.sizeDelta = size;
            rt.SetAsLastSibling();
            // 保存为 RawImage（Image 列表只存放占位？实际用 RawImage 更直接；这里改用 RawImage 管理）
            _frameLinesRaw.Add(line);
            line.gameObject.SetActive(true);
        }

        // 第 1 页注入物（四条线框/“单人游戏”标签/“多人游戏”按钮）是自建 RawImage/TMP，没有 UITweener，
        // 原版 Panel.Hide() 只淡出带 tween 的子物体，管不到它们；进入第 2/3 页/大厅/离开房间时必须显式隐藏
        private void SetPage1InjectedVisible(bool visible)
        {
            for (int i = 0; i < _frameLinesRaw.Count; i++)
            {
                RawImage line = _frameLinesRaw[i];
                if (line != null && line.gameObject.activeSelf != visible) line.gameObject.SetActive(visible);
            }
            if (_soloLabelGo != null && _soloLabelGo.activeSelf != visible) _soloLabelGo.SetActive(visible);
            if (_multiplayerButtonGo != null && _multiplayerButtonGo.activeSelf != visible) _multiplayerButtonGo.SetActive(visible);
        }

        // 只在模式选择状态重新显示注入物；多人大厅/第 2、3 页或选枪/选人/主菜单状态一律隐藏。
        // 注意：保留“调试直接强制显示第 1 页”时主菜单状态下的原状设置（DebugForceBuildForTest 会自行显示原版面板）
        private void RefreshPage1InjectionVisibility()
        {
            if (_tsc == null) return;
            bool anyCoopPage = _lobbyOpen
                || (_lobbyGo != null && _lobbyGo.activeSelf)
                || (_page2Go != null && _page2Go.activeSelf)
                || (_page3Go != null && _page3Go.activeSelf);
            if (anyCoopPage)
            {
                SetPage1InjectedVisible(false);
                return;
            }
            if (_tsc.CurrentState is ModeSelectState)
            {
                SetPage1InjectedVisible(true);
            }
            else if (_tsc.CurrentState is GunSelectState || _tsc.CurrentState is CharacterSelectState)
            {
                SetPage1InjectedVisible(false);
            }
        }

        // 0.4.8：原版 Panel/Menu 的 Hide() 只会启动约 0.35 秒的淡出/位移 LeanTween，并不会当场隐藏。
        // 从大厅直接切回选枪界面时，主菜单 Logo/树叶/开始游戏/EmberPath 横幅会一边淡出/滑出、一边盖在刚显示的选枪背景上，
        // 这正是“点返回又出现重叠”的过渡画面。这里统一先取消相关 LeanTween（防止下一帧把瞬时隐藏值又写回去），
        // 再对每个原版 UITweener 调 SetOff() 落到隐藏终态；ScaleTween 的 SetOff 原版仍会启动缩放动画，单独补一次直接落位。
        private static readonly FieldInfo s_scaleTweenStartX = typeof(ScaleTween).GetField("startScaleX", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo s_scaleTweenStartY = typeof(ScaleTween).GetField("startScaleY", BindingFlags.Instance | BindingFlags.NonPublic);

        private static void HideInstant(GameObject root, Action hideAction)
        {
            if (root == null) return;
            if (hideAction != null)
            {
                try { hideAction(); } catch { }
            }
            UITweener[] tweens = root.GetComponentsInChildren<UITweener>(true);
            for (int i = 0; i < tweens.Length; i++)
            {
                UITweener tw = tweens[i];
                if (tw == null) continue;
                LeanTween.cancel(tw.gameObject);
                tw.SetOff();
                if (tw is ScaleTween)
                {
                    // ScaleTween.SetOff() 内部调用的是 Hide()，会再启动一次缩放动画；取消并把隐藏缩放值直接写入
                    LeanTween.cancel(tw.gameObject);
                    if (s_scaleTweenStartX != null && s_scaleTweenStartY != null)
                    {
                        float sx = (float)s_scaleTweenStartX.GetValue(tw);
                        float sy = (float)s_scaleTweenStartY.GetValue(tw);
                        tw.transform.localScale = new Vector3(sx, sy, 1f);
                    }
                }
            }
        }

        private static void HidePanelInstant(flanne.UIExtensions.Panel panel)
        {
            if (panel == null) return;
            HideInstant(panel.gameObject, panel.Hide);
        }

        private static void HideMenuInstant(flanne.UIExtensions.Menu menu)
        {
            if (menu == null) return;
            HideInstant(menu.gameObject, menu.Hide);
        }

        // 退出房间/房间关闭后把标题界面干净地落到选枪界面：隐藏多人大厅与所有注入物、停掉主菜单入场协程、
        // 收起标题/Logo/树叶/主菜单，再切 GunSelectState（原版 GunSelectState 会自己显示选枪菜单并绑定监听）
        private void ReturnToGunSelectScreen(TitleScreenController tsc)
        {
            _lobbyOpen = false;
            _lobbyTitleSuppressed = false;
            if (_lobbyGo != null) _lobbyGo.SetActive(false);
            if (_page2Go != null) _page2Go.SetActive(false);
            if (_page3Go != null) _page3Go.SetActive(false);
            SetPage1InjectedVisible(false);
            SetMultiSelected(false);
            CloseRenameModal();
            _nextLobbyRefreshAt = 0f;
            _playerListSignature = "";
            _roomListSignature = "";
            if (tsc == null) return;
            if (tsc.CurrentState == null || tsc.CurrentState is InitState)
            {
                // InitState 0.5 秒后会强制切 TitleMainMenuState，不能现在切；保留标记等主菜单状态出现前再处理
                _pendingGunSelect = true;
                return;
            }
            // 停掉主菜单/选人/模式选择旧状态上的协程：TitleMainMenuState 的 WaitToShowMenuCR 会在 0.3 秒后
            // 把 logo/树叶/主菜单重新 Show 出来，必须在切走前停掉，否则又会盖回选枪界面
            TitleMainMenuState mainState = tsc.GetComponent<TitleMainMenuState>();
            if (mainState != null) mainState.StopAllCoroutines();
            CharacterSelectState charState = tsc.GetComponent<CharacterSelectState>();
            if (charState != null) charState.StopAllCoroutines();
            ModeSelectState modeState = tsc.GetComponent<ModeSelectState>();
            if (modeState != null) modeState.StopAllCoroutines();

            // 显式收起所有原版标题层：0.4.8 起用 HideInstant 当场落到隐藏终态，不再让原版 0.35 秒淡出与选枪界面交叉重叠
            HideMenuInstant(tsc.mainMenu);
            HidePanelInstant(tsc.logoPanel);
            HidePanelInstant(tsc.leavesPanel);
            HidePanelInstant(tsc.emberpathPanel);
            HidePanelInstant(tsc.modeSelectPanel);
            HidePanelInstant(tsc.mapSelectPanel);
            HideMenuInstant(tsc.characterMenu);
            HidePanelInstant(tsc.runeMenuPanel);
            // 离开标题主菜单时按原版 TransitionToLoadoutSelect 的做法收回眼睛动画（WaitToShowMenuCR 会 SetTrigger("Open")）
            if (tsc.CurrentState is TitleMainMenuState && tsc.eyes != null)
            {
                tsc.eyes.ResetTrigger("Open");
                tsc.eyes.SetTrigger("Close");
            }
            if (tsc.screenCover != null) tsc.screenCover.enabled = false;
            if (tsc.selectPanel != null) tsc.selectPanel.Show();
            if (!(tsc.CurrentState is GunSelectState))
            {
                try
                {
                    tsc.ChangeState<GunSelectState>();
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 切到选枪界面失败: " + ex.Message);
                }
            }
            else if (tsc.gunMenu != null)
            {
                // 已经在选枪状态：确保枪菜单可见
                tsc.gunMenu.Show();
            }
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 已干净返回选枪界面 state=" + (tsc.CurrentState != null ? tsc.CurrentState.GetType().Name : "null"));
        }

        private static Transform FindDeep(Transform root, string name)
        {
            if (root == null) return null;
            Transform[] all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].name == name) return all[i];
            }
            return null;
        }

        private void OnClickMultiplayerButton()
        {
            // 点“多人游戏”直接进入多人模式选择菜单（与原版点击即切菜单一致，不再要求先选再点开始游戏）
            SetMultiSelected(false);
            ShowPage2();
        }

        private void SetMultiSelected(bool selected)
        {
            _multiSelected = selected;
            if (_multiplayerButtonText != null)
            {
                // 按钮只显示纯文字“多人游戏”，不带任何勾号前缀
                _multiplayerButtonText.color = _multiplayerTextBaseColor;
                _multiplayerButtonText.text = "多人游戏";
            }
        }

        // ---------------- 第 2 页：多人模式选择 ----------------

        private void BuildPage2(Transform canvasParent, GameObject originalPanelGo)
        {
            GameObject clone = Instantiate(originalPanelGo, canvasParent, false);
            clone.name = "CoopModeSelectPanel";
            clone.transform.SetAsLastSibling();
            RectTransform rt = clone.GetComponent<RectTransform>();
            RectTransform origRt = originalPanelGo.GetComponent<RectTransform>();
            if (rt != null && origRt != null)
            {
                rt.anchorMin = origRt.anchorMin; rt.anchorMax = origRt.anchorMax; rt.pivot = origRt.pivot;
                rt.anchoredPosition = origRt.anchoredPosition;
                rt.sizeDelta = origRt.sizeDelta;
                rt.localScale = Vector3.one; // 克隆时原版面板可能正处于入场缩放动画中，强制归一到设计尺寸
            }
            StripTweenerAndPanel(clone);
            _page2Go = clone;

            Transform asc = clone.transform.Find("AscensionMode");
            if (asc != null) asc.gameObject.SetActive(false);
            // 隐藏“困难/飞升”相关状态文字也可以保留描述；模式按钮沿用原版三选一

            _page2Menu = clone.GetComponentInChildren<GameModeMenu>(true);
            _page2Toggles.Clear();
            string[] names = { "StandardMode", "QuickPlayMode", "EndlessMode" };
            for (int i = 0; i < names.Length; i++)
            {
                Transform t = FindDeep(clone.transform, names[i]);
                if (t == null) continue;
                Toggle tg = t.GetComponent<Toggle>();
                if (tg == null) continue;
                int idx = i;
                tg.onValueChanged.AddListener(isOn => { if (isOn) _page2SelectedMode = idx; });
                _page2Toggles.Add(tg);
            }

            Button start = FindDeep(clone.transform, "StartButton")?.GetComponent<Button>();
            if (start != null)
            {
                start.onClick.RemoveAllListeners();
                start.onClick.AddListener(OnClickPage2Start);
            }
            Button back = FindDeep(clone.transform, "BackButton")?.GetComponent<Button>();
            if (back != null)
            {
                back.onClick.RemoveAllListeners();
                back.onClick.AddListener(OnClickPage2Back);
            }

            _page2StatusText = CreateText(clone.transform, "CoopPage2Status", "", 18f, TextAlignmentOptions.Center, new Color(1f, 0.55f, 0.45f, 1f));
            if (_page2StatusText != null)
            {
                RectTransform srt = _page2StatusText.rectTransform;
                // 状态字幕放在面板下沿之外，避免贴着/压住底部按钮
                SetAnchored(srt, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, -24f), new Vector2(600f, 26f));
                _page2StatusText.gameObject.SetActive(false);
            }

            clone.SetActive(false);
        }

        private void ShowPage2()
        {
            if (_tsc == null) return;
            _lobbyOpen = false;
            if (_lobbyGo != null) _lobbyGo.SetActive(false);
            _tsc.modeSelectPanel.Hide();
            SetPage1InjectedVisible(false);
            if (_page3Go != null) _page3Go.SetActive(false);
            if (_page2Go != null)
            {
                _page2Go.SetActive(true);
                _page2Go.transform.SetAsLastSibling();
                CanvasGroup cg = _page2Go.GetComponent<CanvasGroup>();
                if (cg != null) { cg.alpha = 1f; cg.interactable = true; cg.blocksRaycasts = true; }
                if (_page2Menu != null)
                {
                    try { _page2Menu.RefreshDescription(); _page2Menu.RefreshToggleData(); } catch { }
                }
                EnsureToggleVisuals(_page2Toggles);
            }
            if (_page2StatusText != null) _page2StatusText.gameObject.SetActive(false);
        }

        // 克隆体激活后强制刷新模式/地图按钮的文字颜色与 TMP 网格，
        // 避免原版隐藏时缓存下来的顶点颜色让文字保持在灰暗状态
        private void EnsureToggleVisuals(List<Toggle> list)
        {
            Color red = new Color(0.992f, 0.318f, 0.380f, 1f);
            for (int i = 0; i < list.Count; i++)
            {
                Toggle tg = list[i];
                if (tg == null) continue;
                tg.interactable = true;
                TMP_Text[] labels = tg.GetComponentsInChildren<TMP_Text>(true);
                for (int k = 0; k < labels.Length; k++)
                {
                    TMP_Text label = labels[k];
                    if (label == null) continue;
                    label.color = red;
                    CanvasRenderer cr = label.GetComponent<CanvasRenderer>();
                    if (cr != null) { cr.SetAlpha(1f); cr.SetColor(Color.white); }
                    try { label.ForceMeshUpdate(true, true); } catch { }
                }
            }
        }

        private void OnClickPage2Start()
        {
            // 读取克隆模式菜单当前选中项（toggledData 名称判断最稳，退化用监听维护的索引）
            int mode = _page2SelectedMode;
            try
            {
                if (_page2Menu != null && _page2Menu.toggledData != null)
                {
                    string n = _page2Menu.toggledData.name ?? "";
                    if (n.StartsWith("10M", StringComparison.OrdinalIgnoreCase)) mode = CoopBattleMap.ModeQuick;
                    else if (n.IndexOf("Endless", StringComparison.OrdinalIgnoreCase) >= 0) mode = CoopBattleMap.ModeEndless;
                    else if (n.IndexOf("20M", StringComparison.OrdinalIgnoreCase) >= 0) mode = CoopBattleMap.ModeStandard;
                }
                else if (_page2Menu != null && _page2Menu.currIndex >= 0 && _page2Menu.currIndex <= 2)
                {
                    mode = _page2Menu.currIndex;
                }
            }
            catch { }
            _page2SelectedMode = Mathf.Clamp(mode, 0, 2);
            ShowPage3();
        }

        private void OnClickPage2Back()
        {
            if (_page2Go != null) _page2Go.SetActive(false);
            if (_tsc != null && _tsc.modeSelectPanel != null) _tsc.modeSelectPanel.Show();
            SetMultiSelected(false);
            SetPage1InjectedVisible(true);
        }

        // ---------------- 第 3 页：多人地图选择 ----------------

        private void BuildPage3(Transform canvasParent, GameObject originalMapPanelGo)
        {
            GameObject clone = Instantiate(originalMapPanelGo, canvasParent, false);
            clone.name = "CoopMapSelectPanel";
            clone.transform.SetAsLastSibling();
            RectTransform rt = clone.GetComponent<RectTransform>();
            RectTransform origRt = originalMapPanelGo.GetComponent<RectTransform>();
            if (rt != null && origRt != null)
            {
                rt.anchorMin = origRt.anchorMin; rt.anchorMax = origRt.anchorMax; rt.pivot = origRt.pivot;
                rt.anchoredPosition = origRt.anchoredPosition;
                rt.sizeDelta = origRt.sizeDelta;
                rt.localScale = Vector3.one; // 同上：避免克隆到正在动画中的缩放值
            }
            StripTweenerAndPanel(clone);
            _page3Go = clone;

            _page3Menu = clone.GetComponentInChildren<GameModeMenu>(true);
            _page3Toggles.Clear();
            _page3LockObjects.Clear();
            string[] names = { "Forest", "Temple", "PumkinPatch" };
            for (int i = 0; i < names.Length; i++)
            {
                Transform t = FindDeep(clone.transform, names[i]);
                if (t == null) continue;
                Toggle tg = t.GetComponent<Toggle>();
                if (tg == null) continue;
                int idx = i;
                tg.onValueChanged.AddListener(isOn => { if (isOn) _page3SelectedMap = idx; });
                _page3Toggles.Add(tg);
                Transform lockSprite = t.Find("LockSprite");
                if (lockSprite != null) _page3LockObjects.Add(lockSprite.gameObject);
                Transform unlockCond = t.Find("UnlockConditions");
                if (unlockCond != null) _page3LockObjects.Add(unlockCond.gameObject);
            }
            // 立刻隐藏锁定图标（之后每帧还会兜底一次，防止克隆的解锁脚本重新启用）
            for (int i = 0; i < _page3LockObjects.Count; i++) if (_page3LockObjects[i] != null) _page3LockObjects[i].SetActive(false);

            Button start = FindDeep(clone.transform, "StartButton")?.GetComponent<Button>();
            if (start != null)
            {
                start.onClick.RemoveAllListeners();
                start.onClick.AddListener(OnClickPage3Start);
            }
            Button back = FindDeep(clone.transform, "BackButton")?.GetComponent<Button>();
            if (back != null)
            {
                back.onClick.RemoveAllListeners();
                back.onClick.AddListener(OnClickPage3Back);
            }

            _page3StatusText = CreateText(clone.transform, "CoopPage3Status", "", 18f, TextAlignmentOptions.Center, new Color(1f, 0.55f, 0.45f, 1f));
            if (_page3StatusText != null)
            {
                RectTransform srt = _page3StatusText.rectTransform;
                // 状态字幕放在面板下沿之外，避免贴着/压住底部按钮
                SetAnchored(srt, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, -24f), new Vector2(600f, 26f));
                _page3StatusText.gameObject.SetActive(false);
            }

            clone.SetActive(false);
        }

        private void ShowPage3()
        {
            if (_tsc == null) return;
            if (_page2Go != null) _page2Go.SetActive(false);
            _tsc.modeSelectPanel.Hide();
            SetPage1InjectedVisible(false);
            if (_lobbyGo != null) _lobbyGo.SetActive(false);
            if (_page3Go != null)
            {
                _page3Go.SetActive(true);
                _page3Go.transform.SetAsLastSibling();
                CanvasGroup cg = _page3Go.GetComponent<CanvasGroup>();
                if (cg != null) { cg.alpha = 1f; cg.interactable = true; cg.blocksRaycasts = true; }
                if (_page3Menu != null)
                {
                    try { _page3Menu.RefreshDescription(); _page3Menu.RefreshToggleData(); } catch { }
                }
                EnsureToggleVisuals(_page3Toggles);
            }
            if (_page3StatusText != null) _page3StatusText.gameObject.SetActive(false);
            UpdatePage3UnlockOverrides();
        }

        private void OnClickPage3Back()
        {
            if (_page3Go != null) _page3Go.SetActive(false);
            ShowPage2();
        }

        private void OnClickPage3Start()
        {
            int map = _page3SelectedMap;
            try
            {
                if (_page3Menu != null && _page3Menu.toggledData != null)
                {
                    string n = _page3Menu.toggledData.name ?? "";
                    if (n.IndexOf("Temple", StringComparison.OrdinalIgnoreCase) >= 0) map = CoopBattleMap.MapTemple;
                    else if (n.IndexOf("Pumpkin", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Pumkin", StringComparison.OrdinalIgnoreCase) >= 0) map = CoopBattleMap.MapPumpkin;
                    else if (n.IndexOf("Forest", StringComparison.OrdinalIgnoreCase) >= 0) map = CoopBattleMap.MapForest;
                }
                else if (_page3Menu != null && _page3Menu.currIndex >= 0 && _page3Menu.currIndex <= 2)
                {
                    map = _page3Menu.currIndex;
                }
            }
            catch { }
            _page3SelectedMap = Mathf.Clamp(map, 0, 2);

            CoopSession session = CoopSession.Instance;
            if (session == null) return;
            if (session.EnterLobbyAsHost(_page2SelectedMode, _page3SelectedMap))
            {
                if (_page3StatusText != null) _page3StatusText.gameObject.SetActive(false);
                OpenLobbyPage();
            }
            else if (_page3StatusText != null)
            {
                _page3StatusText.text = session.LastError ?? "进入大厅失败";
                _page3StatusText.gameObject.SetActive(true);
            }
        }

        private void UpdatePage3UnlockOverrides()
        {
            if (_page3Go == null || !_page3Go.activeSelf) return;
            for (int i = 0; i < _page3Toggles.Count; i++)
            {
                if (_page3Toggles[i] != null) _page3Toggles[i].interactable = true;
            }
            for (int i = 0; i < _page3LockObjects.Count; i++)
            {
                if (_page3LockObjects[i] != null && _page3LockObjects[i].activeSelf) _page3LockObjects[i].SetActive(false);
            }
        }

        // ---------------- 大厅页构建 ----------------

        private void OpenLobbyPage()
        {
            _lobbyOpen = true;
            if (_page2Go != null) _page2Go.SetActive(false);
            if (_page3Go != null) _page3Go.SetActive(false);
            if (_tsc != null && _tsc.modeSelectPanel != null) _tsc.modeSelectPanel.Hide();
            SetPage1InjectedVisible(false);
            if (_lobbyGo != null)
            {
                _lobbyGo.SetActive(true);
                _lobbyGo.transform.SetAsLastSibling();
            }
            _playerListSignature = "";
            _roomListSignature = "";
            _nextLobbyRefreshAt = 0f;
            CloseRenameModal();
        }

        private void BuildLobby(Transform canvasParent)
        {
            GameObject root = new GameObject("CoopLobbyPanel", typeof(RectTransform), typeof(CanvasGroup));
            root.transform.SetParent(canvasParent, false);
            _lobbyGo = root;
            RectTransform rootRt = root.GetComponent<RectTransform>();
            // 大厅是占满整个画布的独立界面，不再是一个居中的小窗口
            rootRt.anchorMin = Vector2.zero;
            rootRt.anchorMax = Vector2.one;
            rootRt.pivot = new Vector2(0.5f, 0.5f);
            rootRt.offsetMin = Vector2.zero;
            rootRt.offsetMax = Vector2.zero;
            _lobbyCanvasGroup = root.GetComponent<CanvasGroup>();
            _lobbyCanvasGroup.alpha = 1f;
            _lobbyCanvasGroup.interactable = true;
            _lobbyCanvasGroup.blocksRaycasts = true;

            // 最底层先铺一层不透明深色底，确保完全盖住标题界面背后的元素
            RawImage opaqueBase = CreateRawImage(root.transform, "OpaqueBase", new Color(0.145f, 0.137f, 0.184f, 1f));
            SetStretch(opaqueBase.rectTransform);
            opaqueBase.raycastTarget = true;

            // 原版面板底图（沿用主程序美术）拉伸铺满整屏作为大厅背景
            GameObject bg = CreatePanelBackground(root.transform, "BG");
            if (bg == null)
            {
                RawImage fallbackBg = CreateRawImage(root.transform, "BG_Fallback", new Color(0.18f, 0.14f, 0.11f, 0.96f));
                SetStretch(fallbackBg.rectTransform);
                fallbackBg.raycastTarget = true;
            }
            else
            {
                Image bgImg = bg.GetComponent<Image>();
                if (bgImg != null)
                {
                    bgImg.raycastTarget = true;
                    // 背景必须不透明，避免露出下面的标题界面
                    Color c = bgImg.color; c.a = 1f; bgImg.color = c;
                }
            }

            // 标题（左上）
            _titleText = CreateText(root.transform, "Title", "多人游戏大厅", 30f, TextAlignmentOptions.Left, new Color(0.97f, 0.93f, 0.82f, 1f));
            if (_titleText != null)
            {
                SetAnchored(_titleText.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -10f), new Vector2(300f, 40f));
            }

            // 右上角 IP:端口（绿色）
            _endpointText = CreateText(root.transform, "Endpoint", "", 18f, TextAlignmentOptions.Right, new Color(0.45f, 0.95f, 0.55f, 1f));
            if (_endpointText != null)
            {
                SetAnchored(_endpointText.rectTransform, new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(1f, 1f), new Vector2(-20f, -16f), new Vector2(300f, 28f));
            }

            // 分隔线
            RawImage divider = CreateRawImage(root.transform, "Divider", new Color(0.93f, 0.86f, 0.70f, 0.55f));
            SetAnchored(divider.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -50f), new Vector2(-40f, 2f));

            // 左侧：只读模式/地图
            _modeMapText = CreateText(root.transform, "ModeMap", "模式：-    地图：-", 16f, TextAlignmentOptions.Left, new Color(0.95f, 0.90f, 0.78f, 1f));
            if (_modeMapText != null)
            {
                SetAnchored(_modeMapText.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(20f, -56f), new Vector2(440f, 24f));
            }

            // 左侧玩家列表滚动区
            BuildScrollView(root.transform, "PlayerListScroll", new Vector2(18f, -84f), new Vector2(430f, 300f), out _playerScroll, out _playerContent);

            // 左右两栏之间的细分隔线
            RawImage columnDivider = CreateRawImage(root.transform, "ColumnDivider", new Color(0.93f, 0.86f, 0.70f, 0.22f));
            SetAnchored(columnDivider.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0.5f, 1f), new Vector2(458f, -84f), new Vector2(1.5f, 300f));

            // 右侧标题
            TMP_Text roomTitle = CreateText(root.transform, "RoomListTitle", "局域网中的房间", 17f, TextAlignmentOptions.Left, new Color(0.98f, 0.93f, 0.80f, 1f));
            if (roomTitle != null)
            {
                SetAnchored(roomTitle.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(470f, -56f), new Vector2(310f, 24f));
            }
            _roomEmptyText = CreateText(root.transform, "RoomEmpty", "未发现房间（请确认在同一局域网）", 14f, TextAlignmentOptions.Center, new Color(0.85f, 0.80f, 0.70f, 0.8f));
            if (_roomEmptyText != null)
            {
                SetAnchored(_roomEmptyText.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(470f, -160f), new Vector2(310f, 24f));
            }
            BuildScrollView(root.transform, "RoomListScroll", new Vector2(470f, -84f), new Vector2(310f, 300f), out _roomScroll, out _roomContent);

            // 底部：返回（左）、状态（中）、开始游戏（右，仅房主）
            _backButton = CreateButton(root.transform, "BackButton", "返回",
                new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(0f, 0f), new Vector2(18f, 16f), new Vector2(100f, 30f),
                OnClickLobbyBack, backStyle: true);
            SetButtonFontSize(_backButton, 18f);
            _startButton = CreateButton(root.transform, "StartButton", "开始游戏",
                new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(1f, 0f), new Vector2(-18f, 14f), new Vector2(140f, 34f),
                OnClickLobbyStart, backStyle: false);
            SetButtonFontSize(_startButton, 20f);
            // 开始游戏按钮只给房主：初始先隐藏，由 UpdateLobbyPanel 在房主大厅里打开，避免客户端重进大厅时闪一帧
            _startButton.gameObject.SetActive(false);

            _statusText = CreateText(root.transform, "StatusText", "", 14f, TextAlignmentOptions.Center, new Color(0.95f, 0.88f, 0.72f, 1f));
            if (_statusText != null)
            {
                SetAnchored(_statusText.rectTransform, new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 16f), new Vector2(400f, 24f));
            }

            BuildRenameModal(root.transform);

            root.SetActive(false);
        }

        private void BuildScrollView(Transform parent, string name, Vector2 topLeft, Vector2 size, out ScrollRect scroll, out RectTransform content)
        {
            GameObject scrollGo = new GameObject(name, typeof(RectTransform), typeof(ScrollRect));
            scrollGo.transform.SetParent(parent, false);
            RectTransform srt = scrollGo.GetComponent<RectTransform>();
            SetAnchored(srt, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), topLeft, size);

            GameObject viewportGo = new GameObject("Viewport", typeof(RectTransform), typeof(RectMask2D));
            viewportGo.transform.SetParent(scrollGo.transform, false);
            RectTransform vrt = viewportGo.GetComponent<RectTransform>();
            SetStretch(vrt);

            GameObject contentGo = new GameObject("Content", typeof(RectTransform));
            contentGo.transform.SetParent(viewportGo.transform, false);
            content = contentGo.GetComponent<RectTransform>();
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = new Vector2(0f, 0f);

            scroll = scrollGo.GetComponent<ScrollRect>();
            scroll.viewport = vrt;
            scroll.content = content;
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.inertia = false;
            scroll.scrollSensitivity = 40f; // 约等于一行高度，滚轮一格滚一条
        }

        // ---------------- 大厅刷新 ----------------

        private void UpdateVisibilityAndPages()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;

            // 会话已进入战斗 / 结束 / 空闲：若大厅还开着就收起并回到地图选择页
            bool sessionInLobby = s.IsInLobby || s.IsClientConnecting;
            if (_lobbyOpen && !sessionInLobby)
            {
                if (s.Phase == CoopPhase.Failed)
                {
                    // 加入失败且没有回退到自己房间：回地图页显示错误
                    _lobbyOpen = false;
                    if (_lobbyGo != null) _lobbyGo.SetActive(false);
                    ShowPage3();
                    if (_page3StatusText != null)
                    {
                        _page3StatusText.text = s.LastError ?? "连接失败";
                        _page3StatusText.gameObject.SetActive(true);
                    }
                }
                else if (s.Phase == CoopPhase.Idle || s.Phase == CoopPhase.Ended)
                {
                    // 房间被关闭/房主退出：不再回到地图选择页，直接干净返回选枪界面
                    _lobbyOpen = false;
                    if (_lobbyGo != null) _lobbyGo.SetActive(false);
                    ReturnToGunSelectScreen(_tsc);
                }
                else
                {
                    // LoadingBattle / Active：直接收起所有面板，等待加载战斗
                    _lobbyOpen = false;
                    if (_lobbyGo != null) _lobbyGo.SetActive(false);
                }
            }

            // 如果通过自动测试直接调用 API 进入了大厅，需要自动打开大厅页
            if (!_lobbyOpen && sessionInLobby && SceneManager.GetActiveScene().name == "TitleScreen" && _lobbyGo != null)
            {
                OpenLobbyPage();
            }

            if (_lobbyGo != null)
            {
                bool shouldShow = _lobbyOpen && sessionInLobby;
                if (_lobbyGo.activeSelf != shouldShow) _lobbyGo.SetActive(shouldShow);
                if (shouldShow && _lobbyGo.activeSelf)
                {
                    _lobbyGo.transform.SetAsLastSibling();
                }
            }
        }

        private void UpdateLobbyPanel()
        {
            if (!_lobbyOpen || _lobbyGo == null || !_lobbyGo.activeSelf) return;
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            float now = Time.unscaledTime;
            if (now < _nextLobbyRefreshAt) return;
            _nextLobbyRefreshAt = now + 0.2f;

            if (_endpointText != null) _endpointText.text = s.CurrentEndpointText;
            if (_modeMapText != null)
            {
                string mode = string.IsNullOrEmpty(s.LobbyModeName) ? "等待房主..." : s.LobbyModeName;
                string map = string.IsNullOrEmpty(s.LobbyMapName) ? "-" : s.LobbyMapName;
                _modeMapText.text = "模式：" + mode + "    地图：" + map;
            }

            if (s.IsClientConnecting)
            {
                if (_statusText != null) _statusText.text = "正在加入房间 " + s.ConnectIp + ":" + s.Port + " ...";
                ClearPlayerRows();
                ClearRoomRows();
                if (_roomEmptyText != null) _roomEmptyText.gameObject.SetActive(false);
                if (_startButton != null) _startButton.gameObject.SetActive(false);
                if (_backButton != null) _backButton.gameObject.SetActive(true);
                return;
            }

            // 状态文字
            if (_statusText != null)
            {
                string err = string.IsNullOrEmpty(s.LastError) ? "" : ("  " + s.LastError);
                _statusText.text = (s.StatusText ?? "") + err;
            }

            // 准备 / 开始按钮
            bool isHost = s.IsHostInLobby;
            if (_startButton != null)
            {
                _startButton.gameObject.SetActive(isHost);
                _startButton.interactable = isHost && s.CanStartLobby;
            }

            RefreshPlayerRows(s);
            RefreshRoomRows(s);
        }

        private void ClearPlayerRows()
        {
            for (int i = 0; i < _playerRows.Count; i++) if (_playerRows[i] != null) Destroy(_playerRows[i]);
            _playerRows.Clear();
            _playerListSignature = "";
        }

        private void ClearRoomRows()
        {
            for (int i = 0; i < _roomRows.Count; i++) if (_roomRows[i] != null) Destroy(_roomRows[i]);
            _roomRows.Clear();
            _roomListSignature = "";
        }

        private void RefreshPlayerRows(CoopSession s)
        {
            if (_playerContent == null) return;
            IReadOnlyList<LobbyPlayerView> players = s.LobbyPlayers;
            StringBuilder sb = new StringBuilder();
            // 0.8.0：签名包含“是否房主大厅”与 IsBot，保证人机按钮/移除按钮随身份与行类型正确重建
            sb.Append(s.IsHostInLobby ? 'H' : 'C').Append(';');
            for (int i = 0; i < players.Count; i++)
            {
                LobbyPlayerView p = players[i];
                sb.Append(p.PlayerId).Append('|').Append(p.Name).Append('|').Append(p.CharName).Append('|')
                  .Append(p.GunName).Append('|').Append(p.Ready ? '1' : '0').Append('|').Append(p.IsHost ? '1' : '0')
                  .Append('|').Append(p.IsBot ? '1' : '0').Append(';');
            }
            string sig = sb.ToString();
            if (sig == _playerListSignature) return;
            _playerListSignature = sig;

            float scrollPos = _playerScroll != null ? _playerScroll.verticalNormalizedPosition : 1f;
            ClearPlayerRows();
            _playerListSignature = sig;

            const float rowH = 62f;
            const float addBotRowH = 44f;
            bool isHost = s.IsHostInLobby;
            float width = _playerContent.rect.width;
            if (width <= 1f) width = 430f;
            float contentHeight = Mathf.Max(rowH, players.Count * rowH + (isHost ? addBotRowH : 0f));
            _playerContent.sizeDelta = new Vector2(0f, contentHeight);
            for (int i = 0; i < players.Count; i++)
            {
                LobbyPlayerView p = players[i];
                GameObject row = new GameObject("PlayerRow_" + i, typeof(RectTransform));
                row.transform.SetParent(_playerContent, false);
                RectTransform rt = row.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(1f, 1f);
                rt.pivot = new Vector2(0.5f, 1f);
                rt.anchoredPosition = new Vector2(0f, -i * rowH);
                rt.sizeDelta = new Vector2(0f, rowH - 4f);
                _playerRows.Add(row);

                // 行底纹（很淡，便于区分行）
                RawImage rowBg = CreateRawImage(row.transform, "RowBg", new Color(1f, 0.95f, 0.82f, 0.08f));
                SetStretch(rowBg.rectTransform);

                // 第一行：名字 + 房主/人机标记，自己的行旁边有改名按钮
                string nameText = (p.IsHost ? "[主] " : (p.IsBot ? "[人机] " : "")) + (p.Name ?? "玩家");
                TMP_Text nameTmp = CreateText(row.transform, "Name", nameText, 15f, TextAlignmentOptions.Left, new Color(0.97f, 0.93f, 0.82f, 1f));
                if (nameTmp != null)
                {
                    nameTmp.enableWordWrapping = false;
                    nameTmp.overflowMode = TextOverflowModes.Ellipsis;
                    SetAnchored(nameTmp.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(8f, -3f), new Vector2(170f, 22f));
                }

                // 铅笔（改名）按钮：仅自己可见
                if (p.PlayerId == CoopSession.LocalPlayerId)
                {
                    Button renameBtn = CreateButton(row.transform, "RenameButton", "改名",
                        new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(182f, -2f), new Vector2(44f, 24f),
                        OpenRenameModal, backStyle: true);
                    SetButtonFontSize(renameBtn, 12f);
                }

                // 第二行：头像、人物、武器另起一行，不再和名字挤在一起
                Sprite portrait = CoopSession.FindCharacterPortrait(p.CharName);
                Image avatar = CreateSpriteImage(row.transform, "Avatar", portrait, Color.white);
                SetAnchored(avatar.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(8f, -30f), new Vector2(26f, 26f));
                avatar.enabled = portrait != null;

                TMP_Text charTmp = CreateText(row.transform, "CharName", p.CharName ?? "-", 14f, TextAlignmentOptions.Left, new Color(0.95f, 0.90f, 0.78f, 1f));
                if (charTmp != null)
                {
                    charTmp.enableWordWrapping = false;
                    charTmp.overflowMode = TextOverflowModes.Ellipsis;
                    SetAnchored(charTmp.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(40f, -31f), new Vector2(120f, 24f));
                }

                TMP_Text gunTmp = CreateText(row.transform, "GunName", p.GunName ?? "-", 14f, TextAlignmentOptions.Left, new Color(0.95f, 0.90f, 0.78f, 1f));
                if (gunTmp != null)
                {
                    gunTmp.enableWordWrapping = false;
                    gunTmp.overflowMode = TextOverflowModes.Ellipsis;
                    SetAnchored(gunTmp.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(162f, -31f), new Vector2(190f, 24f));
                }

                // 0.8.0：人机行在准备框左侧加“移除”按钮（仅房主可见/可点）
                if (p.IsBot && isHost)
                {
                    uint botPid = p.PlayerId;
                    Button removeBtn = CreateButton(row.transform, "RemoveBotButton", "移除",
                        new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-54f, 0f), new Vector2(48f, 26f),
                        () => OnClickRemoveBot(botPid), backStyle: true);
                    SetButtonFontSize(removeBtn, 12f);
                }

                // 准备框：默认已准备显示带框的绿色 ✓；点自己的框可取消/恢复，别人的框只读
                bool ready = p.Ready;
                bool ownRow = p.PlayerId == CoopSession.LocalPlayerId;
                bool newReady = !ready;
                CreateReadyBox(row.transform, ready, ownRow, ownRow ? (Action)(() => OnClickReadyToggle(newReady)) : null);
            }

            // 0.8.0：在左侧玩家列表末尾追加“添加人机”按钮（仅房主大厅显示）
            if (isHost)
            {
                GameObject addRow = new GameObject("AddBotRow", typeof(RectTransform));
                addRow.transform.SetParent(_playerContent, false);
                RectTransform addRt = addRow.GetComponent<RectTransform>();
                addRt.anchorMin = new Vector2(0f, 1f);
                addRt.anchorMax = new Vector2(1f, 1f);
                addRt.pivot = new Vector2(0.5f, 1f);
                addRt.anchoredPosition = new Vector2(0f, -players.Count * rowH);
                addRt.sizeDelta = new Vector2(0f, addBotRowH - 4f);
                _playerRows.Add(addRow);
                Button addBtn = CreateButton(addRow.transform, "AddBotButton", "添加人机",
                    new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(8f, 0f), new Vector2(150f, 30f),
                    OnClickAddBot, backStyle: true);
                SetButtonFontSize(addBtn, 15f);
            }

            if (_playerScroll != null) _playerScroll.verticalNormalizedPosition = contentHeight > 1f ? Mathf.Clamp01(scrollPos) : 1f;
        }

        // 0.8.0：大厅“添加人机”/“移除”按钮回调
        private void OnClickAddBot()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            s.AddBotToLobby();
            _playerListSignature = "";
            _nextLobbyRefreshAt = 0f;
        }

        private void OnClickRemoveBot(uint botPid)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            s.RemoveBotFromLobby(botPid);
            _playerListSignature = "";
            _nextLobbyRefreshAt = 0f;
        }

        // 准备框：有可见边框 + 深色底，已准备时画一个绿色矢量对勾（不依赖字体里有没有 √/✓ 字符）
        private void CreateReadyBox(Transform parent, bool ready, bool interactive, Action onClick)
        {
            GameObject box = new GameObject("ReadyBox", typeof(RectTransform), typeof(Image));
            box.transform.SetParent(parent, false);
            RectTransform rt = box.GetComponent<RectTransform>();
            SetAnchored(rt, new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(1f, 0.5f), new Vector2(-8f, 0f), new Vector2(36f, 32f));
            Image bg = box.GetComponent<Image>();
            bg.color = new Color(0.10f, 0.09f, 0.13f, 0.92f);
            bg.raycastTarget = interactive;

            Color green = new Color(0.55f, 0.95f, 0.60f, 1f);
            Color borderCol = ready ? green : new Color(0.72f, 0.66f, 0.54f, 0.95f);
            AddReadyBoxBorder(box.transform, borderCol, 2f);

            if (ready)
            {
                // 用两根细条拼出 ✓：短笔向右下、长笔向右上
                GameObject check = new GameObject("Check", typeof(RectTransform));
                check.transform.SetParent(box.transform, false);
                RectTransform crt = check.GetComponent<RectTransform>();
                SetAnchored(crt, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), Vector2.zero, new Vector2(36f, 32f));
                RawImage shortBar = CreateRawImage(check.transform, "ShortBar", green);
                SetAnchored(shortBar.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-3.5f, -2.5f), new Vector2(2.6f, 10f));
                shortBar.rectTransform.localRotation = Quaternion.Euler(0f, 0f, 45f);
                RawImage longBar = CreateRawImage(check.transform, "LongBar", green);
                SetAnchored(longBar.rectTransform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(4.5f, 0.5f), new Vector2(2.6f, 16f));
                longBar.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -35f);
            }

            if (interactive)
            {
                Button btn = box.AddComponent<Button>();
                btn.targetGraphic = bg;
                btn.transition = Selectable.Transition.None;
                btn.interactable = true;
                btn.onClick.AddListener(() => onClick?.Invoke());
            }
        }

        private void AddReadyBoxBorder(Transform parent, Color color, float t)
        {
            RawImage top = CreateRawImage(parent, "BorderTop", color);
            SetAnchored(top.rectTransform, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), Vector2.zero, new Vector2(0f, t));
            RawImage bottom = CreateRawImage(parent, "BorderBottom", color);
            SetAnchored(bottom.rectTransform, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), Vector2.zero, new Vector2(0f, t));
            RawImage left = CreateRawImage(parent, "BorderLeft", color);
            SetAnchored(left.rectTransform, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), Vector2.zero, new Vector2(t, 0f));
            RawImage right = CreateRawImage(parent, "BorderRight", color);
            SetAnchored(right.rectTransform, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), Vector2.zero, new Vector2(t, 0f));
        }

        private void OnClickReadyToggle(bool ready)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            s.SetLocalReady(ready);
            _nextLobbyRefreshAt = 0f;
            _playerListSignature = "";
        }

        private void RefreshRoomRows(CoopSession s)
        {
            if (_roomContent == null) return;
            IReadOnlyList<RoomInfo> rooms = s.Rooms;
            // 过滤自己开的房间，并按端点排序稳定展示
            List<RoomInfo> visible = new List<RoomInfo>();
            for (int i = 0; i < rooms.Count; i++)
            {
                RoomInfo r = rooms[i];
                if (r == null || r.HostEndPoint == null) continue;
                if (s.IsOwnRoom(r)) continue;
                visible.Add(r);
            }
            visible.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
            StringBuilder sb = new StringBuilder();
            for (int i = 0; i < visible.Count; i++)
            {
                RoomInfo r = visible[i];
                sb.Append(r.Key).Append('|').Append(r.HostName).Append('|').Append(r.ModeName).Append('|').Append(r.MapName).Append('|')
                  .Append(r.PlayerCount).Append('|').Append(r.IsPlaying ? '1' : '0').Append(';');
            }
            string sig = sb.ToString();
            if (sig == _roomListSignature) return;
            float scrollPos = _roomScroll != null ? _roomScroll.verticalNormalizedPosition : 1f;
            ClearRoomRows();
            _roomListSignature = sig;
            if (_roomEmptyText != null) _roomEmptyText.gameObject.SetActive(visible.Count == 0);

            const float rowH = 54f;
            _roomContent.sizeDelta = new Vector2(0f, Mathf.Max(rowH, visible.Count * rowH));
            for (int i = 0; i < visible.Count; i++)
            {
                RoomInfo room = visible[i];
                GameObject row = new GameObject("RoomRow_" + i, typeof(RectTransform), typeof(Image));
                row.transform.SetParent(_roomContent, false);
                RectTransform rt = row.GetComponent<RectTransform>();
                rt.anchorMin = new Vector2(0f, 1f);
                rt.anchorMax = new Vector2(1f, 1f);
                rt.pivot = new Vector2(0.5f, 1f);
                rt.anchoredPosition = new Vector2(0f, -i * rowH);
                rt.sizeDelta = new Vector2(0f, rowH - 6f);
                _roomRows.Add(row);
                // 透明接收点击的底图（必须 raycastTarget=true 才能收到双击）
                Image hit = row.GetComponent<Image>();
                hit.color = new Color(1f, 0.95f, 0.82f, 0.10f);
                hit.raycastTarget = true;
                CoopUiClickRelay relay = row.AddComponent<CoopUiClickRelay>();
                RoomInfo roomRef = room;
                relay.OnDoubleClick = () => OnDoubleClickRoom(roomRef);

                // 头像
                Sprite portrait = CoopSession.FindCharacterPortrait(room.HostCharName);
                Image avatar = CreateSpriteImage(row.transform, "Avatar", portrait, Color.white);
                SetAnchored(avatar.rectTransform, new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(6f, 0f), new Vector2(32f, 32f));
                avatar.enabled = portrait != null;

                string line1 = (room.HostName ?? "房主") + "  " + (room.HostCharName ?? "-") + " · " + (room.HostGunName ?? "-");
                TMP_Text l1 = CreateText(row.transform, "Line1", line1, 13f, TextAlignmentOptions.Left, new Color(0.98f, 0.93f, 0.80f, 1f));
                if (l1 != null)
                {
                    l1.overflowMode = TextOverflowModes.Ellipsis;
                    SetAnchored(l1.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(44f, -3f), new Vector2(226f, 22f));
                    l1.raycastTarget = false;
                    // 让点击穿透到行底图：TMP 文本 raycastTarget 已为 false
                }
                string line2 = (room.ModeName ?? "-") + " / " + (room.MapName ?? "-") + "  " + room.PlayerCount + "人" + (room.IsPlaying ? " [对局中]" : "");
                TMP_Text l2 = CreateText(row.transform, "Line2", line2, 12f, TextAlignmentOptions.Left, new Color(0.88f, 0.84f, 0.72f, 0.95f));
                if (l2 != null)
                {
                    SetAnchored(l2.rectTransform, new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(0f, 1f), new Vector2(44f, -24f), new Vector2(226f, 20f));
                    l2.raycastTarget = false;
                }
            }
            if (_roomScroll != null) _roomScroll.verticalNormalizedPosition = visible.Count > 0 ? Mathf.Clamp01(scrollPos) : 1f;
        }

        private void OnDoubleClickRoom(RoomInfo room)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || room == null) return;
            if (s.JoinRoom(room))
            {
                _nextLobbyRefreshAt = 0f;
                _playerListSignature = "";
                _roomListSignature = "";
                if (_statusText != null) _statusText.text = "正在加入房间 " + room.Key + " ...";
            }
        }

        private void OnClickLobbyStart()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            if (s.StartBattleFromLobby())
            {
                _lobbyOpen = false;
                if (_lobbyGo != null) _lobbyGo.SetActive(false);
            }
            else
            {
                _nextLobbyRefreshAt = 0f;
            }
        }

        private void OnClickLobbyBack()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            if (s.IsHostInLobby) s.LeaveLobby();
            else if (s.Role == CoopRole.Client) s.LeaveLobbyOrBattle();
            // 离开房间后返回选枪界面（不是原版主菜单，也不保留第 1 页注入框）
            ReturnToGunSelectScreen(_tsc);
        }

        // ---------------- 改名弹窗 ----------------

        private void BuildRenameModal(Transform lobbyRoot)
        {
            GameObject modal = new GameObject("RenameModal", typeof(RectTransform));
            modal.transform.SetParent(lobbyRoot, false);
            RectTransform mrt = modal.GetComponent<RectTransform>();
            SetStretch(mrt);
            _renameModal = modal;

            // 全屏遮罩（拦截后面的点击）
            RawImage dim = CreateRawImage(modal.transform, "Dim", new Color(0f, 0f, 0f, 0.45f));
            SetStretch(dim.rectTransform);
            dim.raycastTarget = true;

            // 小面板
            GameObject box = new GameObject("Box", typeof(RectTransform), typeof(CanvasGroup));
            box.transform.SetParent(modal.transform, false);
            RectTransform brt = box.GetComponent<RectTransform>();
            brt.anchorMin = brt.anchorMax = new Vector2(0.5f, 0.5f);
            brt.pivot = new Vector2(0.5f, 0.5f);
            brt.anchoredPosition = Vector2.zero;
            brt.sizeDelta = new Vector2(380f, 190f);
            GameObject bg = CreatePanelBackground(box.transform, "BG");
            if (bg != null)
            {
                Image img = bg.GetComponent<Image>();
                if (img != null) img.raycastTarget = true;
            }
            else
            {
                RawImage fallback = CreateRawImage(box.transform, "BG_Fallback", new Color(0.18f, 0.14f, 0.11f, 0.98f));
                SetStretch(fallback.rectTransform);
                fallback.raycastTarget = true;
            }

            TMP_Text title = CreateText(box.transform, "Title", "修改玩家名", 20f, TextAlignmentOptions.Center, new Color(0.97f, 0.93f, 0.82f, 1f));
            if (title != null)
            {
                SetAnchored(title.rectTransform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, -12f), new Vector2(260f, 28f));
            }

            // 输入框：新建 Image 承接原版按钮的底图外观（不能克隆带 Button 的对象再加 TMP_InputField，
            // 同一 GameObject 只能有一个 Selectable；ButtonExtension 依赖 Button 也无法单独移除）
            GameObject inputGo = new GameObject("NameInput", typeof(RectTransform), typeof(Image));
            inputGo.transform.SetParent(box.transform, false);
            RectTransform inrt = inputGo.GetComponent<RectTransform>();
            SetAnchored(inrt, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0f, 10f), new Vector2(280f, 34f));
            Image inputBg = inputGo.GetComponent<Image>();
            Image srcBtnImg = _startButtonTemplate != null ? _startButtonTemplate.GetComponent<Image>() : null;
            if (srcBtnImg != null)
            {
                inputBg.sprite = srcBtnImg.sprite;
                inputBg.type = srcBtnImg.type;
                inputBg.color = srcBtnImg.color;
                inputBg.pixelsPerUnitMultiplier = srcBtnImg.pixelsPerUnitMultiplier;
            }
            else
            {
                inputBg.color = new Color(0.95f, 0.90f, 0.78f, 0.35f);
            }
            inputBg.raycastTarget = true;

            GameObject textAreaGo = new GameObject("Text Area", typeof(RectTransform), typeof(RectMask2D));
            textAreaGo.transform.SetParent(inputGo.transform, false);
            RectTransform textArea = textAreaGo.GetComponent<RectTransform>();
            SetStretch(textArea, 12f, 12f, 4f, 4f);

            TMP_Text inputText = CreateText(textAreaGo.transform, "Text", "", 17f, TextAlignmentOptions.Left, new Color(0.97f, 0.93f, 0.82f, 1f));
            inputText.raycastTarget = false;
            inputText.enableWordWrapping = false;
            inputText.alignment = TextAlignmentOptions.Left;
            inputText.fontSize = 17f;
            RectTransform textRt = inputText.rectTransform;
            SetStretch(textRt);

            TMP_Text placeholder = CreateText(textAreaGo.transform, "Placeholder", "输入新名字…", 15f, TextAlignmentOptions.Left, new Color(0.8f, 0.75f, 0.65f, 0.55f));
            SetStretch(placeholder.rectTransform);
            placeholder.gameObject.SetActive(true);

            TMP_InputField inputField = inputGo.AddComponent<TMP_InputField>();
            inputField.targetGraphic = inputBg;
            inputField.textViewport = textArea;
            inputField.textComponent = inputText;
            inputField.placeholder = placeholder;
            inputField.characterLimit = 16;
            inputField.lineType = TMP_InputField.LineType.SingleLine;
            inputField.pointSize = 17f;
            inputField.richText = false;
            inputField.restoreOriginalTextOnEscape = false;
            _renameInput = inputField;

            Button ok = CreateButton(box.transform, "OkButton", "确定",
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(-62f, 16f), new Vector2(104f, 28f),
                OnClickRenameConfirm, backStyle: false);
            SetButtonFontSize(ok, 16f);
            Button cancel = CreateButton(box.transform, "CancelButton", "取消",
                new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(0.5f, 0f), new Vector2(62f, 16f), new Vector2(104f, 28f),
                CloseRenameModal, backStyle: true);
            SetButtonFontSize(cancel, 16f);

            modal.SetActive(false);
        }

        private void OpenRenameModal()
        {
            if (_renameModal == null) return;
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            _renameModal.SetActive(true);
            _renameModal.transform.SetAsLastSibling();
            if (_renameInput != null)
            {
                _renameInput.SetTextWithoutNotify(s.LocalName ?? "");
                _renameInput.ActivateInputField();
            }
        }

        private void CloseRenameModal()
        {
            if (_renameModal == null) return;
            if (_renameModal.activeSelf) _renameModal.SetActive(false);
        }

        private void OnClickRenameConfirm()
        {
            CoopSession s = CoopSession.Instance;
            if (s != null && _renameInput != null)
            {
                s.SetLocalName(_renameInput.text);
                _nextLobbyRefreshAt = 0f;
                _playerListSignature = "";
            }
            CloseRenameModal();
        }
    }

    // 双击事件中继（房间列表行用）：同时兼容 InputModule 的 clickCount 与手动 0.35 秒双击判定
    internal sealed class CoopUiClickRelay : MonoBehaviour, IPointerClickHandler
    {
        public Action OnDoubleClick;
        public Action OnSingleClick;
        private float _lastClickAt = -10f;

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData == null || eventData.button != PointerEventData.InputButton.Left) return;
            float now = Time.unscaledTime;
            if (eventData.clickCount >= 2)
            {
                _lastClickAt = -10f;
                OnDoubleClick?.Invoke();
                return;
            }
            if (now - _lastClickAt <= 0.35f)
            {
                _lastClickAt = -10f;
                OnDoubleClick?.Invoke();
                return;
            }
            _lastClickAt = now;
            OnSingleClick?.Invoke();
        }
    }
}
