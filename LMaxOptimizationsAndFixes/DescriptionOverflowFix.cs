using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.UI;
using flanne.UIExtensions;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// 选枪界面（GunDescription）与选人界面（CharacterDescription）的描述溢出修复，两套界面共用同一套逻辑。
    ///
    /// 原版 GunDescription 的 Description 文本框固定为 480×40、overflow=Overflow，长描述会直接画到框外；
    /// 原版 CharacterDescription 的 Description TMP 高只有 17，同样不裁切，长人物描述也会溢出。
    /// 这里用 Harmony 只挂 GunDescription.SetProperties(GunData) 和 CharacterDescription.SetProperties(CharacterData)
    /// 的后置：首次设置描述后把原 TMP 文本包进一个统一 480×40 的裁切视口（RectMask2D），
    /// 原 TMP 组件和 descriptionTMP 引用保持不动，只改层级：
    ///   - 默认只显示 480×40 区域，超出的文字被裁掉（人物页两行描述约 29 高，40 足够完整显示）；
    ///   - 鼠标移入描述区域，或按住 Ctrl 时，视口顶部固定、向下展开到原高度的 HoverHeightMultiplier 倍（默认 3 倍）；
    ///   - 展开后仍装不下时，右侧显示纵向滚动条并给内容让出右侧宽度，支持滚轮（鼠标悬停或按住 Ctrl + 滚轮）和拖动；
    ///   - 深绿外扩边框在鼠标悬停或按住 Ctrl 时显示，普通收起状态不画框；
    ///   - 左下角固定显示深绿色小字提示「按住 Ctrl 展开，按 Alt 开关单独窗口」；
    ///   - 按 Alt 在画布顶层弹出大窗口，用比原描述大一号的字体完整显示当前描述，再按 Alt 或离开当前菜单关闭。
    ///
    /// 布局直接沿用父级（GunInfo / CharacterInfo 的 DescriptionBox）上的 VerticalLayoutGroup：视口 pivot 设为左上角后，
    /// 竖直布局计算 anchoredPosition 时使用 `-(pos + height * (1 - pivot.y))`，pivot.y = 1 时 y = -pos，
    /// 高度变化只向下延伸，NameTMP / Stats 等上方兄弟节点不会被顶动。
    ///
    /// 输入分层：
    ///   - 悬停 / 按住 Ctrl / Alt：在 DescriptionOverflowViewport.Update 里用 Keyboard.current 轮询；
    ///   - 普通滚轮（指针在描述区域上）：由视口实现 IScrollHandler 接管，ScrollRect 自身灵敏度设为 0；
    ///   - Ctrl + 滚轮（指针不必在描述区域上）：由绑定 <Mouse>/scroll 的 InputAction 捕获，再在 Update 里统一消费。
    /// </summary>
    internal static class DescriptionOverflowConfig
    {
        /// <summary>鼠标悬停或按住 Ctrl 时描述框向下展开到的总高度倍数（1 = 不展开，关闭本功能）。</summary>
        public const float DefaultHoverHeightMultiplier = 3f;

        /// <summary>滚轮一格滚动的画布单位数（悬停滚轮与 Ctrl+滚轮共用）。</summary>
        public const float DefaultScrollWheelStep = 24f;

        /// <summary>Alt 大窗口的字体比原描述字号大多少号（原版 descriptionTMP 字号为 9）。</summary>
        public const float DefaultLargeWindowFontSizeBonus = 1f;
    }

    internal static class DescriptionOverflowLayoutMath
    {
        // 右侧滚动条的几何参数（画布参考单位，CanvasScaler 会统一缩放到屏幕）
        public const float ScrollbarWidth = 4f;
        public const float ScrollbarRightInset = 2f;
        public const float ScrollbarGap = 3f;

        /// <summary>展开时内容需要给右侧滚动条让出的总宽度。</summary>
        public const float ScrollbarReserve = ScrollbarWidth + ScrollbarRightInset + ScrollbarGap;

        /// <summary>给 TMP 最后一行留 1 单位底部余量，避免字形下沿被 RectMask2D 切掉。</summary>
        public const float ContentBottomPadding = 1f;

        /// <summary>
        /// 描述框底部提示条高度（画布单位）：左下角显示「按住 Ctrl 展开，按 Alt 开关单独窗口」，
        /// 下方同色不透明底条同时盖住滚到这一带的正文，内容底部额外留出这块高度，滚到底时最后一行停在提示条上方。
        /// </summary>
        public const float HintFooterHeight = 11f;

        /// <summary>提示文字字号（比原版描述字号 9 小一号）。</summary>
        public const float HintFontSize = 7f;

        /// <summary>描述框左下角的操作提示文本。</summary>
        public const string HintText = "按住 Ctrl 展开，按 Alt 开关单独窗口";

        /// <summary>提示文字颜色：深绿色，比背景亮但比边框和正文暗，不抢描述正文。</summary>
        public static readonly Color HintTextColor = new Color32(79, 122, 99, 255);

        /// <summary>
        /// 收起时的统一最小显示高度（画布单位）：选枪界面的武器描述原本就是 480×40；
        /// 人物描述的 TMP 预制体高度只有 17，但人物信息框实际预留了 143.7 高度、原版就允许两行文字溢出显示
        /// （现状最长描述两行约 27.9），所以统一至少给 40，避免把现有两行人物描述裁掉。
        /// </summary>
        public const float DefaultCollapsedHeight = 40f;

        /// <summary>选枪面板底色（从游戏截图取样 #272030）：视口背景用同色，收起时不可见，展开时盖住下方武器/人物图标保证文字可读。</summary>
        public static readonly Color PanelBackgroundColor = new Color32(39, 32, 48, 255);

        /// <summary>描述范围的深绿色边框颜色：比面板底色（#272030）亮一点点，不抢文字；按反馈再压暗一档（#243D31）。</summary>
        public static readonly Color HighlightBorderColor = new Color32(36, 61, 49, 255);

        /// <summary>描述视口滚动条轨道底色：偏黑的深绿，替换原来的暗紫。</summary>
        public static readonly Color ScrollbarTrackColor = new Color(0.06f, 0.11f, 0.09f, 0.9f);

        /// <summary>描述视口滚动条滑块颜色：低饱和的灰绿，比轨道亮但不刺眼。</summary>
        public static readonly Color ScrollbarHandleColor = new Color(0.45f, 0.63f, 0.52f, 0.95f);

        /// <summary>描述视口边框厚度（画布单位）；边框悬在视口外侧边缘之外，不占用文字区域。</summary>
        public const float DescriptionBorderThickness = 1.5f;

        /// <summary>描述视口边框整体向外偏移的距离（画布单位）：边框内沿距视口边缘 0.5 单位，避免压到左侧第一个字。</summary>
        public const float DescriptionBorderOutset = 2f;

        // —— Alt 大窗口的几何参数（画布参考单位，参考分辨率 800×450） —— //
        public const float PopupBorderThickness = 2f;
        public const float PopupWidth = 640f;
        public const float PopupMaxHeight = 400f;
        public const float PopupMinHeight = 160f;
        public const float PopupScreenMargin = 24f;
        public const float PopupPaddingX = 20f;
        public const float PopupPaddingY = 16f;

        /// <summary>Alt 大窗口背后的半透明遮罩：压暗当前菜单界面，同时拦截点击避免误选武器/人物。</summary>
        public static readonly Color PopupBackdropColor = new Color(0f, 0f, 0f, 0.55f);

        /// <summary>Alt 大窗口面板底色：深绿（#16241E），和深绿边框同一色系，不再沿用游戏面板的紫色。</summary>
        public static readonly Color PopupPanelColor = new Color32(22, 36, 30, 255);

        /// <summary>是否超过显示范围；留 0.01 单位浮点误差，避免刚好贴边的文本闪出滚动条。</summary>
        public static bool NeedsScroll(float contentHeight, float viewportHeight)
        {
            return contentHeight > viewportHeight + 0.01f;
        }

        /// <summary>把 TMP 报告的期望高度向上取整并加上底部余量与提示条高度，得到内容矩形的实际高度。</summary>
        public static float NormalizeContentHeight(float preferredHeight)
        {
            float bottomReserve = ContentBottomPadding + HintFooterHeight;
            if (float.IsNaN(preferredHeight) || preferredHeight < 0f)
                return bottomReserve;
            return Mathf.Ceil(preferredHeight) + bottomReserve;
        }

        /// <summary>
        /// 把 Input System 鼠标原始滚动值换算成“滚轮格数”（正数 = 向上滚，负数 = 向下滚）。
        /// 不同平台/后端报的原始值量级不同：Windows 常见一格 ±120，也有 ±20 或已归一化到 ±1；
        /// 按量级分段识别，避免写死某一种导致滚不动或一下滚飞。
        /// </summary>
        public static float RawScrollToNotches(float rawY)
        {
            float abs = Mathf.Abs(rawY);
            if (abs < 0.0001f)
                return 0f;
            if (abs >= 10f)
                return rawY / 120f;
            if (abs >= 1.5f)
                return rawY / 20f;
            return rawY;
        }

        /// <summary>
        /// 把 uGUI PointerEventData.scrollDelta.y 换算成滚轮格数。
        /// InputSystemUIInputModule 会先把鼠标原始滚动值 ×0.05 再交给 ScrollRect：
        /// 原始 ±120 → ±6，原始 ±20 → ±1，原始 ±1 → ±0.05；同样按量级分段识别。
        /// </summary>
        public static float UiScrollToNotches(float uiY)
        {
            float abs = Mathf.Abs(uiY);
            if (abs < 0.0001f)
                return 0f;
            if (abs >= 3f)
                return uiY / 6f;
            if (abs >= 0.5f)
                return uiY;
            return uiY / 0.05f;
        }
    }

    /// <summary>
    /// 纯 UI 搭建积木：给任意 RectTransform 内部四边画一圈纯色边框。
    /// 视口边框和 Alt 大窗口边框共用，不涉及任何业务逻辑。
    /// </summary>
    internal static class DescriptionUiBuilder
    {
        /// <summary>
        /// 在 parent 内部边缘创建上/下/左/右四条 Image 边框；全部 raycastTarget=false，不拦截点击。
        /// 调用时机决定层级：后创建的子节点会画在上面，所以需要边框盖住滚动条/背景时最后调用。
        /// </summary>
        public static void CreateBorder(RectTransform parent, float thickness, Color color)
        {
            CreateBorder(parent, thickness, color, 0f);
        }

        /// <summary>
        /// 同 CreateBorder，但整圈边框向外扩 outset 个单位：边框内沿距 parent 边缘 outset - thickness。
        /// outset = 0 时贴着 parent 内边缘；outset = 2、thickness = 1.5 时边框落在 parent 外侧 0.5..2 单位处，
        /// 不会压住 parent 内从 x=0 开始排的第一个字。parent 不能再带 RectMask2D（否则外扩部分会被裁掉）。
        /// </summary>
        public static void CreateBorder(RectTransform parent, float thickness, Color color, float outset)
        {
            if (parent == null)
                return;

            float o = Mathf.Max(0f, outset);
            float horizontalSize = o * 2f;
            float verticalSize = o * 2f;

            // 上下条：水平方向左右各外扩 o，垂直方向整条贴在 parent 上/下边缘外 o 处。
            CreateBorderStrip(parent, "BorderTop",
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f),
                new Vector2(horizontalSize, thickness), new Vector2(0f, o), color);
            CreateBorderStrip(parent, "BorderBottom",
                new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f),
                new Vector2(horizontalSize, thickness), new Vector2(0f, -o), color);
            // 左右条：垂直方向上下各外扩 o，水平方向整条贴在 parent 左/右边缘外 o 处。
            CreateBorderStrip(parent, "BorderLeft",
                new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f),
                new Vector2(thickness, verticalSize), new Vector2(-o, 0f), color);
            CreateBorderStrip(parent, "BorderRight",
                new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f),
                new Vector2(thickness, verticalSize), new Vector2(o, 0f), color);
        }

        private static void CreateBorderStrip(
            RectTransform parent,
            string name,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 pivot,
            Vector2 sizeDelta,
            Vector2 anchoredPosition,
            Color color)
        {
            GameObject stripObject = new GameObject(name, typeof(RectTransform));
            RectTransform stripRect = stripObject.GetComponent<RectTransform>();
            stripRect.SetParent(parent, false);
            stripRect.anchorMin = anchorMin;
            stripRect.anchorMax = anchorMax;
            stripRect.pivot = pivot;
            stripRect.sizeDelta = sizeDelta;
            stripRect.anchoredPosition = anchoredPosition;

            Image image = stripObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
        }

        /// <summary>
        /// 在视口左下角创建深绿色小字提示条：底部同色不透明底条盖住滚到这里的正文，文字用原描述 TMP 的字体。
        /// 全部 raycastTarget=false，不改变视口根节点对 PointerEnter/Exit 与滚轮的命中。
        /// </summary>
        public static void CreateHintFooter(RectTransform viewportRect, TMP_Text sourceText)
        {
            if (viewportRect == null)
                return;

            GameObject footerObject = new GameObject("HintFooter", typeof(RectTransform));
            RectTransform footerRect = footerObject.GetComponent<RectTransform>();
            footerRect.SetParent(viewportRect, false);
            footerRect.anchorMin = new Vector2(0f, 0f);
            footerRect.anchorMax = new Vector2(1f, 0f);
            footerRect.pivot = new Vector2(0.5f, 0f);
            footerRect.sizeDelta = new Vector2(0f, DescriptionOverflowLayoutMath.HintFooterHeight);
            footerRect.anchoredPosition = Vector2.zero;

            Image footerImage = footerObject.AddComponent<Image>();
            footerImage.color = DescriptionOverflowLayoutMath.PanelBackgroundColor;
            footerImage.raycastTarget = false;

            GameObject hintObject = new GameObject("HintText", typeof(RectTransform));
            RectTransform hintRect = hintObject.GetComponent<RectTransform>();
            hintRect.SetParent(footerRect, false);
            hintRect.anchorMin = new Vector2(0f, 0f);
            hintRect.anchorMax = new Vector2(1f, 0f);
            hintRect.pivot = new Vector2(0f, 0f);
            hintRect.sizeDelta = new Vector2(-4f, DescriptionOverflowLayoutMath.HintFooterHeight - 1f);
            hintRect.anchoredPosition = new Vector2(2f, 0.5f);

            TextMeshProUGUI hint = hintObject.AddComponent<TextMeshProUGUI>();
            if (sourceText != null)
            {
                hint.font = sourceText.font;
                hint.fontSharedMaterial = sourceText.fontSharedMaterial;
            }
            hint.fontSize = DescriptionOverflowLayoutMath.HintFontSize;
            hint.fontStyle = FontStyles.Normal;
            hint.color = DescriptionOverflowLayoutMath.HintTextColor;
            hint.alignment = TextAlignmentOptions.BottomLeft;
            hint.enableWordWrapping = false;
            hint.overflowMode = TextOverflowModes.Overflow;
            hint.raycastTarget = false;
            hint.richText = false;
            hint.text = DescriptionOverflowLayoutMath.HintText;
        }
    }

    /// <summary>
    /// 挂在 DescriptionViewport 上的运行时组件：负责悬停/Ctrl/Alt 输入、视口尺寸、滚动条同步和 Alt 大窗口开关。
    /// 只读取所属菜单（GunMenu / CharacterMenu，共用 Panel.interactable）是否可交互，不改原版文本，也不碰数据对象。
    /// </summary>
    internal sealed class DescriptionOverflowViewport : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IScrollHandler
    {
        private RectTransform _viewportRect;
        private RectTransform _parentRect;
        private RectTransform _contentRect;
        private TMP_Text _text;
        private ScrollRect _scrollRect;
        private Scrollbar _scrollbar;
        private GameObject _borderRoot;
        // 选枪界面和人物选择界面的菜单都继承自 flanne.UIExtensions.Panel，用基类统一判断当前菜单是否可交互。
        private flanne.UIExtensions.Panel _menu;
        private DescriptionLargeWindow _largeWindow;

        private float _baseWidth;
        private float _baseHeight;
        private float _expandMultiplier = DescriptionOverflowConfig.DefaultHoverHeightMultiplier;
        private float _wheelStep = DescriptionOverflowConfig.DefaultScrollWheelStep;

        private bool _expanded;
        private bool _needsScrollbar;
        private bool _pointerInside;
        private bool _popupOpen;

        // Ctrl + 滚轮用的全局滚动动作；回调只负责把格数记下来，真正滚动放到 Update 里统一处理。
        private InputAction _wheelAction;
        private float _pendingWheelNotches;

        /// <summary>初始化引用并做第一次收起布局。</summary>
        public void Configure(
            RectTransform parentRect,
            RectTransform viewportRect,
            RectTransform contentRect,
            TMP_Text text,
            ScrollRect scrollRect,
            Scrollbar scrollbar,
            GameObject borderRoot,
            DescriptionLargeWindow largeWindow,
            float baseWidth,
            float baseHeight,
            float expandMultiplier,
            float wheelStep)
        {
            _parentRect = parentRect;
            _viewportRect = viewportRect;
            _contentRect = contentRect;
            _text = text;
            _scrollRect = scrollRect;
            _scrollbar = scrollbar;
            _borderRoot = borderRoot;
            _largeWindow = largeWindow;
            _menu = viewportRect != null ? viewportRect.GetComponentInParent<flanne.UIExtensions.Panel>() : null;
            _baseWidth = Mathf.Max(1f, baseWidth);
            _baseHeight = Mathf.Max(1f, baseHeight);
            _expandMultiplier = Mathf.Max(1f, expandMultiplier);
            _wheelStep = Mathf.Max(1f, wheelStep);

            // 滚轮全部由本组件接管（见 OnScroll / OnWheelActionPerformed），ScrollRect 自身不再响应滚轮，防止双重滚动。
            _scrollRect.scrollSensitivity = 0f;

            _expanded = false;
            _pointerInside = false;
            _popupOpen = false;
            _pendingWheelNotches = 0f;
            ApplyLayout(resetScroll: true);
            RefreshBorderVisibility();
            EnsureWheelAction();
        }

        private void OnEnable()
        {
            // AddComponent 时 OnEnable 会早于 Configure 调用（此时 _wheelAction 还是 null），Configure 里会创建并启用。
            if (_wheelAction != null)
                _wheelAction.Enable();
        }

        private void OnDisable()
        {
            if (_wheelAction != null)
                _wheelAction.Disable();

            if (_popupOpen)
            {
                _popupOpen = false;
                if (_largeWindow != null)
                    _largeWindow.Close();
            }

            // 菜单被隐藏/对象停用时（不会收到 PointerExit 的情况）把状态收回，避免下次打开仍保持展开。
            _pointerInside = false;
            _pendingWheelNotches = 0f;
            if (_borderRoot != null)
                _borderRoot.SetActive(false);
            if (!_expanded)
                return;
            _expanded = false;
            ApplyLayout(resetScroll: true);
        }

        private void OnDestroy()
        {
            if (_wheelAction != null)
            {
                _wheelAction.performed -= OnWheelActionPerformed;
                _wheelAction.Disable();
                _wheelAction.Dispose();
                _wheelAction = null;
            }
        }

        /// <summary>描述 SetProperties 之后调用：文本可能换了武器/人物，重新量高度并保持当前悬停状态；大窗口开着时同步刷新。</summary>
        public void RefreshFromSource()
        {
            ApplyLayout(resetScroll: true);
            if (_popupOpen && _largeWindow != null && _text != null)
                _largeWindow.Refresh(_text);
        }

        public void OnPointerEnter(PointerEventData eventData)
        {
            _pointerInside = true;
            RefreshExpandedState();
        }

        public void OnPointerExit(PointerEventData eventData)
        {
            _pointerInside = false;
            RefreshExpandedState();
        }

        /// <summary>
        /// 指针在描述区域上时由 EventSystem 派发滚轮事件。
        /// 不按 Ctrl 时在这里直接滚动；按住 Ctrl 时交给全局滚动动作统一处理（指针在不在描述框上都一样滚），避免滚两次。
        /// ScrollRect 的 scrollSensitivity 已设为 0，它自己收到事件也不会动。
        /// </summary>
        public void OnScroll(PointerEventData eventData)
        {
            if (eventData == null || !IsMenuActive() || _popupOpen || !_expanded || !_needsScrollbar)
                return;
            if (IsCtrlHeld())
                return;

            float notches = DescriptionOverflowLayoutMath.UiScrollToNotches(eventData.scrollDelta.y);
            ScrollByNotches(notches);
        }

        private void Update()
        {
            if (!IsMenuActive())
            {
                _pendingWheelNotches = 0f;
                if (_popupOpen)
                {
                    _popupOpen = false;
                    if (_largeWindow != null)
                        _largeWindow.Close();
                }
                _pointerInside = false;
                if (_borderRoot != null && _borderRoot.activeSelf)
                    _borderRoot.SetActive(false);
                if (_expanded)
                {
                    _expanded = false;
                    ApplyLayout(resetScroll: true);
                }
                return;
            }

            Keyboard keyboard = Keyboard.current;
            bool altPressed = keyboard != null
                && (keyboard.leftAltKey.wasPressedThisFrame || keyboard.rightAltKey.wasPressedThisFrame);
            if (altPressed)
            {
                if (_popupOpen)
                    ClosePopup();
                else
                    OpenPopup();
            }

            if (_popupOpen)
            {
                // 大窗口打开期间底层描述框保持收起，边框也隐藏，不响应滚轮。
                _pendingWheelNotches = 0f;
                RefreshBorderVisibility();
                return;
            }

            RefreshExpandedState();
            RefreshBorderVisibility();

            // Ctrl + 滚轮：动作回调在输入更新阶段记录了格数，这里等展开状态/布局更新完后再滚动。
            if (Mathf.Abs(_pendingWheelNotches) > 0.0001f)
            {
                float notches = _pendingWheelNotches;
                _pendingWheelNotches = 0f;
                if (_needsScrollbar)
                    ScrollByNotches(notches);
            }
        }

        /// <summary>创建只绑定鼠标滚轮的全局输入动作：Ctrl 按住时不管指针在哪都能滚描述。</summary>
        private void EnsureWheelAction()
        {
            if (_wheelAction != null)
                return;

            _wheelAction = new InputAction(
                "LMaxGunDescriptionWheel",
                InputActionType.PassThrough,
                "<Mouse>/scroll");
            _wheelAction.performed += OnWheelActionPerformed;
            _wheelAction.Enable();
        }

        /// <summary>Input System 回调：只在当前菜单可交互、按住 Ctrl、且大窗口没开时记下滚轮格数。</summary>
        private void OnWheelActionPerformed(InputAction.CallbackContext context)
        {
            if (!IsMenuActive() || _popupOpen || !IsCtrlHeld())
                return;

            float rawY = context.ReadValue<Vector2>().y;
            float notches = DescriptionOverflowLayoutMath.RawScrollToNotches(rawY);
            if (Mathf.Abs(notches) > 0.0001f)
                _pendingWheelNotches += notches;
        }

        private static bool IsCtrlHeld()
        {
            Keyboard keyboard = Keyboard.current;
            return keyboard != null && (keyboard.leftCtrlKey.isPressed || keyboard.rightCtrlKey.isPressed);
        }

        /// <summary>当前描述所属菜单是否处于可交互状态（选枪界面 / 选人界面隐藏时对应 Panel.interactable 为 false）。</summary>
        private bool IsMenuActive()
        {
            if (_menu != null)
                return _menu.interactable;
            return isActiveAndEnabled;
        }

        /// <summary>
        /// 深绿边框在鼠标悬停描述区域或按住 Ctrl 时显示，普通收起状态不画框；大窗口打开时底层边框也隐藏。
        /// 展开状态和边框显隐分离，悬停和按/松开 Ctrl 都只切换对应状态，不重复重排布局。
        /// </summary>
        private void RefreshBorderVisibility()
        {
            if (_borderRoot == null)
                return;
            bool show = isActiveAndEnabled && !_popupOpen && IsMenuActive() && (_pointerInside || IsCtrlHeld());
            if (_borderRoot.activeSelf != show)
                _borderRoot.SetActive(show);
        }

        /// <summary>根据「鼠标悬停或按住 Ctrl」和展开倍数计算是否应该展开，有变化才重建布局。</summary>
        private void RefreshExpandedState()
        {
            if (_popupOpen || !IsMenuActive())
                return;

            bool expandEnabled = _expandMultiplier > 1f + 0.0001f;
            bool shouldExpand = expandEnabled && (_pointerInside || IsCtrlHeld());
            // 即使展开状态没变，也要根据悬停 / Ctrl 当前状态刷新边框显隐（两者任一成立即显示）。
            RefreshBorderVisibility();
            if (shouldExpand == _expanded)
                return;

            _expanded = shouldExpand;
            ApplyLayout(resetScroll: true);
        }

        private void OpenPopup()
        {
            if (_largeWindow == null || _text == null)
                return;

            _popupOpen = true;
            _pendingWheelNotches = 0f;
            // 大窗口打开时底层描述框收回原高度并隐藏边框，避免画面里同时出现两个描述区域。
            RefreshBorderVisibility();
            if (_expanded)
            {
                _expanded = false;
                ApplyLayout(resetScroll: true);
            }
            _largeWindow.Open(_text);
        }

        private void ClosePopup()
        {
            _popupOpen = false;
            if (_largeWindow != null)
                _largeWindow.Close();
            RefreshBorderVisibility();
        }

        /// <summary>按给定格数滚动内容：正数向上、负数向下，一格格数对应 _wheelStep 个画布单位。</summary>
        private void ScrollByNotches(float notches)
        {
            if (!_needsScrollbar || _contentRect == null || _viewportRect == null)
                return;
            if (Mathf.Abs(notches) < 0.0001f)
                return;

            float maxScroll = GetMaxScroll();
            if (maxScroll <= 0.01f)
                return;

            // 内容顶对齐，anchoredPosition.y 表示从顶部向下卷了多少：0 = 顶部，maxScroll = 底部。
            // 滚轮向上（notches 正）应看向更靠上的内容，所以 y 减小；滚轮向下（notches 负）y 增大。
            float currentY = _contentRect.anchoredPosition.y;
            float nextY = Mathf.Clamp(currentY - notches * _wheelStep, 0f, maxScroll);
            _contentRect.anchoredPosition = new Vector2(0f, nextY);

            // 同步滚动条滑块位置（1 = 顶部，0 = 底部）；SetValueWithoutNotify 不会再触发 ScrollRect 的归一化位置回调。
            if (_scrollbar != null)
                _scrollbar.SetValueWithoutNotify(Mathf.Clamp01(1f - nextY / maxScroll));
        }

        /// <summary>当前内容比视口高出的可滚动距离。</summary>
        private float GetMaxScroll()
        {
            return Mathf.Max(0f, _contentRect.sizeDelta.y - _viewportRect.sizeDelta.y);
        }

        /// <summary>按当前展开状态刷新视口高度、内容宽度/高度、滚动条显隐和滚动位置。</summary>
        private void ApplyLayout(bool resetScroll)
        {
            if (_viewportRect == null || _contentRect == null || _text == null || _scrollRect == null || _scrollbar == null)
                return;

            bool expandEnabled = _expandMultiplier > 1f + 0.0001f;
            bool expanded = _expanded && expandEnabled;
            float viewportHeight = expanded ? _baseHeight * _expandMultiplier : _baseHeight;

            // 先按原始宽度量一次；如果展开后仍溢出，再给右侧滚动条让位并按新宽度重新量换行后的高度。
            // 收起状态即使文本超长也不显示滚动条（只裁切），符合“先把显示范围规定到原来那一块”。
            float fullWidthHeight = MeasureContentHeight(_baseWidth);
            bool needsBar = expanded && DescriptionOverflowLayoutMath.NeedsScroll(fullWidthHeight, viewportHeight);
            float contentWidth = _baseWidth;
            float contentHeight = fullWidthHeight;
            if (needsBar)
            {
                contentWidth = Mathf.Max(1f, _baseWidth - DescriptionOverflowLayoutMath.ScrollbarReserve);
                float narrowedHeight = MeasureContentHeight(contentWidth);
                contentHeight = Mathf.Max(fullWidthHeight, narrowedHeight);
            }

            bool heightChanged = !Mathf.Approximately(_viewportRect.sizeDelta.y, viewportHeight);
            _viewportRect.sizeDelta = new Vector2(_baseWidth, viewportHeight);
            _needsScrollbar = needsBar;

            // 内容顶对齐：手动设置 anchor/pivot，防止原 TMP 的 center/center 锚点留下偏移。
            _contentRect.anchorMin = new Vector2(0f, 1f);
            _contentRect.anchorMax = new Vector2(1f, 1f);
            _contentRect.pivot = new Vector2(0f, 1f);
            _contentRect.anchoredPosition = Vector2.zero;
            _contentRect.sizeDelta = new Vector2(
                needsBar ? -DescriptionOverflowLayoutMath.ScrollbarReserve : 0f,
                contentHeight);

            // ScrollRect 只在需要滚动时启用；否则它会参与 LateUpdate 并可能把内容夹回某个归一化位置。
            _scrollbar.gameObject.SetActive(needsBar);
            _scrollRect.verticalScrollbar = needsBar ? _scrollbar : null;
            _scrollRect.vertical = needsBar;
            _scrollRect.enabled = needsBar;
            if (needsBar)
            {
                _scrollRect.verticalNormalizedPosition = 1f;
                if (resetScroll)
                    _scrollbar.value = 1f;
            }
            else
            {
                _contentRect.anchoredPosition = Vector2.zero;
            }

            if (heightChanged && _parentRect != null)
                LayoutRebuilder.MarkLayoutForRebuild(_parentRect);
        }

        /// <summary>按给定宽度测量 TMP 换行后的期望高度（不依赖当前网格是否已重建）。</summary>
        private float MeasureContentHeight(float width)
        {
            string content = _text.text;
            if (string.IsNullOrEmpty(content))
                return DescriptionOverflowLayoutMath.NormalizeContentHeight(0f);
            Vector2 preferred = _text.GetPreferredValues(content, Mathf.Max(1f, width), 0f);
            return DescriptionOverflowLayoutMath.NormalizeContentHeight(preferred.y);
        }
    }

    /// <summary>
    /// 按 Alt 弹出的描述大窗口：挂在 Canvas 顶层，由视口组件负责开关和文本同步。
    /// 结构：全屏半透明遮罩（拦截点击）→ 居中深绿面板（深绿背景 + 深绿边框）→ 内边距文本区 → 克隆原描述样式的 TMP。
    /// 文本区宽度固定、高度按文本实测自适应并限制在屏幕边距内；字号 = 原描述字号 + fontSizeBonus。
    /// </summary>
    internal sealed class DescriptionLargeWindow : MonoBehaviour
    {
        private RectTransform _rootRect;
        private RectTransform _panelRect;
        private RectTransform _textAreaRect;
        private TMP_Text _source;
        private TMP_Text _text;
        private float _fontSizeBonus = DescriptionOverflowConfig.DefaultLargeWindowFontSizeBonus;
        private bool _warnedOverflow;

        /// <summary>在指定根画布下搭建大窗口（初始隐藏）。返回组件，失败返回 null。</summary>
        public static DescriptionLargeWindow Create(RectTransform canvasRect, float fontSizeBonus)
        {
            if (canvasRect == null)
                return null;

            // 根节点：铺满整个画布的半透明遮罩，raycastTarget=true 用来拦截底层当前菜单界面的点击/悬停。
            GameObject rootObject = new GameObject("DescriptionLargeWindow", typeof(RectTransform));
            RectTransform rootRect = rootObject.GetComponent<RectTransform>();
            rootRect.SetParent(canvasRect, false);
            rootRect.anchorMin = Vector2.zero;
            rootRect.anchorMax = Vector2.one;
            rootRect.pivot = new Vector2(0.5f, 0.5f);
            rootRect.offsetMin = Vector2.zero;
            rootRect.offsetMax = Vector2.zero;
            Image backdrop = rootObject.AddComponent<Image>();
            backdrop.color = DescriptionOverflowLayoutMath.PopupBackdropColor;
            backdrop.raycastTarget = true;

            // 居中面板：宽度在 Layout 里按画布宽度自适应，高度按文本实测高度自适应。
            GameObject panelObject = new GameObject("Panel", typeof(RectTransform));
            RectTransform panelRect = panelObject.GetComponent<RectTransform>();
            panelRect.SetParent(rootRect, false);
            panelRect.anchorMin = new Vector2(0.5f, 0.5f);
            panelRect.anchorMax = new Vector2(0.5f, 0.5f);
            panelRect.pivot = new Vector2(0.5f, 0.5f);
            panelRect.anchoredPosition = Vector2.zero;
            panelRect.sizeDelta = new Vector2(
                DescriptionOverflowLayoutMath.PopupWidth,
                DescriptionOverflowLayoutMath.PopupMinHeight);
            Image panelImage = panelObject.AddComponent<Image>();
            panelImage.color = DescriptionOverflowLayoutMath.PopupPanelColor;
            panelImage.raycastTarget = true;

            // 深绿边框画在面板内部边缘，放在文本区之前创建，不遮挡文字。
            DescriptionUiBuilder.CreateBorder(
                panelRect,
                DescriptionOverflowLayoutMath.PopupBorderThickness,
                DescriptionOverflowLayoutMath.HighlightBorderColor);

            // 文本区：四边按 边框厚度 + 内边距 内缩，克隆的 TMP 铺满它。
            GameObject textAreaObject = new GameObject("TextArea", typeof(RectTransform));
            RectTransform textAreaRect = textAreaObject.GetComponent<RectTransform>();
            textAreaRect.SetParent(panelRect, false);
            textAreaRect.anchorMin = Vector2.zero;
            textAreaRect.anchorMax = Vector2.one;
            textAreaRect.pivot = new Vector2(0.5f, 0.5f);
            textAreaRect.offsetMin = Vector2.zero;
            textAreaRect.offsetMax = Vector2.zero;

            DescriptionLargeWindow window = rootObject.AddComponent<DescriptionLargeWindow>();
            window.Configure(rootRect, panelRect, textAreaRect, fontSizeBonus);

            // 平时隐藏且排在同级最后：打开时 SetAsLastSibling 保证盖在整个当前界面之上。
            rootObject.SetActive(false);
            rootRect.SetAsLastSibling();
            return window;
        }

        private void Configure(RectTransform rootRect, RectTransform panelRect, RectTransform textAreaRect, float fontSizeBonus)
        {
            _rootRect = rootRect;
            _panelRect = panelRect;
            _textAreaRect = textAreaRect;
            _fontSizeBonus = Mathf.Max(0f, fontSizeBonus);
        }

        public bool IsOpen
        {
            get { return _rootRect != null && _rootRect.gameObject.activeSelf; }
        }

        /// <summary>打开窗口并显示指定描述文本；已打开时重复调用会同步文本后重排。</summary>
        public void Open(TMP_Text source)
        {
            if (_rootRect == null || _panelRect == null || _textAreaRect == null || source == null)
                return;

            _source = source;
            _rootRect.gameObject.SetActive(true);
            _rootRect.SetAsLastSibling();
            EnsureTextClone();
            if (_text == null)
                return;
            ApplySource(source);
            Layout();
        }

        /// <summary>窗口开着时描述换了内容（换枪）就同步文本并重排；关着时什么也不做。</summary>
        public void Refresh(TMP_Text source)
        {
            if (!IsOpen || source == null || _text == null)
                return;
            _source = source;
            ApplySource(source);
            Layout();
        }

        public void Close()
        {
            if (_rootRect != null)
                _rootRect.gameObject.SetActive(false);
        }

        /// <summary>首次打开时克隆原描述 TMP 作为样式模板（字体、材质、行距等全继承），之后每次打开复用同一个克隆。</summary>
        private void EnsureTextClone()
        {
            if (_text != null || _source == null)
                return;

            GameObject cloneObject = Instantiate(_source.gameObject, _textAreaRect, false);
            cloneObject.name = "LargeDescriptionText";
            _text = cloneObject.GetComponent<TMP_Text>();
            if (_text == null)
            {
                Destroy(cloneObject);
                return;
            }

            _text.raycastTarget = false;
            RectTransform cloneRect = _text.rectTransform;
            cloneRect.anchorMin = Vector2.zero;
            cloneRect.anchorMax = Vector2.one;
            cloneRect.pivot = new Vector2(0.5f, 0.5f);
            cloneRect.offsetMin = Vector2.zero;
            cloneRect.offsetMax = Vector2.zero;
            _text.alignment = TextAlignmentOptions.TopLeft;
            _text.enableWordWrapping = true;
            _text.overflowMode = TextOverflowModes.Overflow;
            _text.enableAutoSizing = false;
            _text.margin = Vector4.zero;
        }

        /// <summary>把原描述的当前文本和样式同步到克隆 TMP，字号统一加上 _fontSizeBonus。</summary>
        private void ApplySource(TMP_Text source)
        {
            if (_text == null || source == null)
                return;

            _text.font = source.font;
            _text.fontSharedMaterial = source.fontSharedMaterial;
            _text.fontStyle = source.fontStyle;
            _text.color = source.color;
            _text.richText = source.richText;
            _text.lineSpacing = source.lineSpacing;
            _text.paragraphSpacing = source.paragraphSpacing;
            _text.characterSpacing = source.characterSpacing;
            _text.wordSpacing = source.wordSpacing;
            _text.fontSize = Mathf.Max(1f, source.fontSize + _fontSizeBonus);
            _text.text = source.text;
        }

        /// <summary>按画布参考尺寸和文本实测高度计算面板大小与文本区内缩。</summary>
        private void Layout()
        {
            if (_rootRect == null || _panelRect == null || _textAreaRect == null || _text == null)
                return;

            // 参考分辨率 800×450；极端情况下画布 rect 还没算出来时退回这组参考值，避免算出 0 尺寸。
            float canvasWidth = _rootRect.rect.width;
            float canvasHeight = _rootRect.rect.height;
            if (float.IsNaN(canvasWidth) || canvasWidth < 1f)
                canvasWidth = 800f;
            if (float.IsNaN(canvasHeight) || canvasHeight < 1f)
                canvasHeight = 450f;

            float panelWidth = Mathf.Max(
                200f,
                Mathf.Min(
                    DescriptionOverflowLayoutMath.PopupWidth,
                    canvasWidth - DescriptionOverflowLayoutMath.PopupScreenMargin * 2f));

            float padX = DescriptionOverflowLayoutMath.PopupBorderThickness + DescriptionOverflowLayoutMath.PopupPaddingX;
            float padY = DescriptionOverflowLayoutMath.PopupBorderThickness + DescriptionOverflowLayoutMath.PopupPaddingY;
            float textWidth = Mathf.Max(32f, panelWidth - padX * 2f);

            string content = _text.text;
            float preferredHeight = string.IsNullOrEmpty(content)
                ? 0f
                : _text.GetPreferredValues(content, textWidth, 0f).y;
            // 和视口内容一致：向上取整 + 1 单位底部余量，避免最后一行字形下沿被裁。
            float textHeight = Mathf.Ceil(Mathf.Max(0f, preferredHeight)) + DescriptionOverflowLayoutMath.ContentBottomPadding;

            float maxPanelHeight = Mathf.Max(
                DescriptionOverflowLayoutMath.PopupMinHeight,
                Mathf.Min(
                    DescriptionOverflowLayoutMath.PopupMaxHeight,
                    canvasHeight - DescriptionOverflowLayoutMath.PopupScreenMargin * 2f));
            float panelHeight = Mathf.Clamp(
                textHeight + padY * 2f,
                DescriptionOverflowLayoutMath.PopupMinHeight,
                maxPanelHeight);

            _panelRect.sizeDelta = new Vector2(panelWidth, panelHeight);
            _textAreaRect.offsetMin = new Vector2(padX, padY);
            _textAreaRect.offsetMax = new Vector2(-padX, -padY);

            // 现有描述都远小于上限；万一以后出现超长描述，这里留一条日志方便定位，而不是悄悄裁掉。
            if (textHeight > maxPanelHeight - padY * 2f + 0.01f && !_warnedOverflow)
            {
                _warnedOverflow = true;
                Debug.LogWarning("[LMaxOptimizationsAndFixes] 描述过长，Alt 大窗口已到最大高度，底部可能有文字超出显示范围");
            }
        }
    }

    /// <summary>
    /// 运行时搭建视口、ScrollRect、滚动条、默认隐藏的深绿边框和 Alt 大窗口，并缓存组件引用；原 TMP 对象和字段引用不替换，只 reparent。
    /// </summary>
    internal static class DescriptionOverflowFactory
    {
        private static float _expandMultiplier = DescriptionOverflowConfig.DefaultHoverHeightMultiplier;
        private static float _wheelStep = DescriptionOverflowConfig.DefaultScrollWheelStep;
        private static float _largeWindowFontSizeBonus = DescriptionOverflowConfig.DefaultLargeWindowFontSizeBonus;
        // GunDescription 和 CharacterDescription 各自声明了私有字段 descriptionTMP，按组件具体类型分别缓存 FieldInfo。
        private static readonly Dictionary<Type, FieldInfo> _descriptionTmpFields = new Dictionary<Type, FieldInfo>();

        // 只记录一次结构异常，避免每次切换描述都刷日志。
        private static bool _warnedMissingField;
        private static bool _warnedUnexpectedLayout;
        private static bool _warnedMissingCanvas;

        public static void Configure(float expandMultiplier, float wheelStep, float largeWindowFontSizeBonus)
        {
            _expandMultiplier = Mathf.Max(1f, expandMultiplier);
            _wheelStep = Mathf.Max(1f, wheelStep);
            _largeWindowFontSizeBonus = Mathf.Max(0f, largeWindowFontSizeBonus);
        }

        public static void EnsureInstalled(Component descriptionComponent)
        {
            if (descriptionComponent == null)
                return;

            TMP_Text descriptionTMP = GetDescriptionTMP(descriptionComponent);
            if (descriptionTMP == null)
                return;

            // 已经包过视口：文本变了只需重新量高度，不重复创建 UI。
            DescriptionOverflowViewport existing = descriptionTMP.GetComponentInParent<DescriptionOverflowViewport>();
            if (existing != null)
            {
                existing.RefreshFromSource();
                return;
            }

            RectTransform textRect = descriptionTMP.rectTransform;
            RectTransform parentRect = textRect != null ? textRect.parent as RectTransform : null;
            if (textRect == null || parentRect == null)
            {
                WarnUnexpectedLayoutOnce(descriptionComponent.GetType().Name + " 的 Description TMP 或父节点不是 RectTransform，跳过描述视口");
                return;
            }

            // 原版 GunDescription.Description 的锚点是 (0,1)-(0,1)、pivot=(0.5,0.5)，sizeDelta 就是可见区域 480×40；
            // 原版 CharacterDescription.Description 的 TMP 高度只有 17，但父级 DescriptionBox 预留了 143.7 高度、
            // 原版就允许两行文字溢出显示，所以实际框高取 DefaultCollapsedHeight（40），不把两行人物描述裁掉。
            // 优先用 sizeDelta，避免第一次 SetProperties 时尚未跑过 layout 导致 rect 为 0。
            float originalWidth = textRect.sizeDelta.x > 0.01f ? textRect.sizeDelta.x : textRect.rect.width;
            float originalHeight = textRect.sizeDelta.y > 0.01f ? textRect.sizeDelta.y : textRect.rect.height;
            if (originalWidth <= 0.01f || originalHeight <= 0.01f)
            {
                WarnUnexpectedLayoutOnce(descriptionComponent.GetType().Name + " 的 Description 初始宽高无效，跳过描述视口");
                return;
            }

            float baseWidth = originalWidth;
            float baseHeight = Mathf.Max(originalHeight, DescriptionOverflowLayoutMath.DefaultCollapsedHeight);

            // 视口左上角相对父级（GunInfo / DescriptionBox）左上角的位置：严格按原 TMP 的真实宽高和 pivot 反推，
            // 这样人物描述从 17 扩成 40 时顶边保持原位、只向下延伸，不会整体上移。
            Vector2 originalSize = new Vector2(baseWidth, baseHeight);
            float leftInParent = textRect.localPosition.x - originalWidth * textRect.pivot.x;
            float topInParent = textRect.localPosition.y + originalHeight * (1f - textRect.pivot.y);
            int originalSiblingIndex = textRect.GetSiblingIndex();

            GameObject viewportObject = new GameObject("DescriptionViewport", typeof(RectTransform));
            RectTransform viewportRect = viewportObject.GetComponent<RectTransform>();
            viewportRect.SetParent(parentRect, false);
            viewportRect.SetSiblingIndex(originalSiblingIndex);
            viewportRect.anchorMin = new Vector2(0f, 1f);
            viewportRect.anchorMax = new Vector2(0f, 1f);
            viewportRect.pivot = new Vector2(0f, 1f);
            viewportRect.sizeDelta = originalSize;
            viewportRect.anchoredPosition = new Vector2(leftInParent, topInParent);

            // 面板同色不透明 Image：承接 PointerEnter/Exit、滚轮和拖动；展开时同时遮住下方武器图标，避免文字和图标叠在一起。
            Image hitArea = viewportObject.AddComponent<Image>();
            hitArea.color = DescriptionOverflowLayoutMath.PanelBackgroundColor;
            hitArea.raycastTarget = true;

            // 裁切节点放在视口内部的独立子节点 ContentClip 上，而不是直接挂在视口根节点：
            // 这样视口根节点只负责背景/命中/边框，深绿边框可以向外扩出视口边缘而不被 RectMask2D 裁掉。
            GameObject clipObject = new GameObject("ContentClip", typeof(RectTransform));
            RectTransform clipRect = clipObject.GetComponent<RectTransform>();
            clipRect.SetParent(viewportRect, false);
            clipRect.anchorMin = Vector2.zero;
            clipRect.anchorMax = Vector2.one;
            clipRect.pivot = new Vector2(0.5f, 0.5f);
            clipRect.offsetMin = Vector2.zero;
            clipRect.offsetMax = Vector2.zero;

            // RectMask2D 按 ContentClip 矩形裁切子级 TMP，不需要额外 Stencil 材质。
            RectMask2D rectMask = clipObject.AddComponent<RectMask2D>();
            rectMask.padding = Vector4.zero;
            rectMask.softness = Vector2Int.zero;

            // 把原 Description TMP 移入裁切节点，原 TMP 组件和 descriptionTMP 字段引用保持不变。
            textRect.SetParent(clipRect, false);
            textRect.anchorMin = new Vector2(0f, 1f);
            textRect.anchorMax = new Vector2(1f, 1f);
            textRect.pivot = new Vector2(0f, 1f);
            textRect.anchoredPosition = Vector2.zero;
            textRect.sizeDelta = new Vector2(0f, baseHeight);

            ScrollRect scrollRect = viewportObject.AddComponent<ScrollRect>();
            scrollRect.content = textRect;
            scrollRect.viewport = clipRect;
            scrollRect.horizontal = false;
            scrollRect.vertical = false;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.inertia = false;
            scrollRect.elasticity = 0f;
            scrollRect.decelerationRate = 0f;
            // 滚轮由 DescriptionOverflowViewport 自己接管（悬停由 IScrollHandler、Ctrl+滚轮由 InputAction），
            // ScrollRect 自身灵敏度保持 0，避免同一格滚轮被处理两遍。
            scrollRect.scrollSensitivity = 0f;

            // 左下角固定提示条（底条同面板色 + 深绿小字），创建在 ContentClip 之后、Scrollbar/边框之前，
            // 这样底条能盖住滚到这一带的文字，而滚动条和 Ctrl 边框仍画在它上方。
            DescriptionUiBuilder.CreateHintFooter(viewportRect, descriptionTMP);

            Scrollbar scrollbar = CreateScrollbar(viewportRect);
            scrollbar.gameObject.SetActive(false);

            // 深绿边框装进一个铺满视口的子节点 DescriptionBorder，默认隐藏，鼠标悬停或按住 Ctrl 时由组件打开；
            // 作为视口最后几个子节点画在背景/文字/滚动条之上，Raycast 关闭，不影响命中检测。
            // 整圈向外扩 DescriptionBorderOutset，边框内沿在视口外侧 0.5 单位处，不会压住左边第一个字。
            GameObject borderObject = new GameObject("DescriptionBorder", typeof(RectTransform));
            RectTransform borderRect = borderObject.GetComponent<RectTransform>();
            borderRect.SetParent(viewportRect, false);
            borderRect.anchorMin = Vector2.zero;
            borderRect.anchorMax = Vector2.one;
            borderRect.pivot = new Vector2(0.5f, 0.5f);
            borderRect.offsetMin = Vector2.zero;
            borderRect.offsetMax = Vector2.zero;
            DescriptionUiBuilder.CreateBorder(
                borderRect,
                DescriptionOverflowLayoutMath.DescriptionBorderThickness,
                DescriptionOverflowLayoutMath.HighlightBorderColor,
                DescriptionOverflowLayoutMath.DescriptionBorderOutset);
            borderObject.SetActive(false);

            DescriptionLargeWindow largeWindow = CreateLargeWindow(viewportRect);

            DescriptionOverflowViewport viewport = viewportObject.AddComponent<DescriptionOverflowViewport>();
            viewport.Configure(
                parentRect,
                viewportRect,
                textRect,
                descriptionTMP,
                scrollRect,
                scrollbar,
                borderObject,
                largeWindow,
                baseWidth,
                baseHeight,
                _expandMultiplier,
                _wheelStep);

            // 视口替换了原 Description 作为 GunInfo 的最后一个子节点，标记父布局重建一次，
            // 让 VerticalLayoutGroup 重新按 padding/上方兄弟尺寸定位它。
            LayoutRebuilder.MarkLayoutForRebuild(parentRect);
        }

        private static DescriptionLargeWindow CreateLargeWindow(RectTransform viewportRect)
        {
            Canvas canvas = viewportRect != null ? viewportRect.GetComponentInParent<Canvas>() : null;
            RectTransform canvasRect = canvas != null ? canvas.rootCanvas.transform as RectTransform : null;
            if (canvasRect == null)
            {
                if (!_warnedMissingCanvas)
                {
                    _warnedMissingCanvas = true;
                    Debug.LogWarning("[LMaxOptimizationsAndFixes] 找不到描述所在的 Canvas，Alt 大窗口未启用");
                }
                return null;
            }
            return DescriptionLargeWindow.Create(canvasRect, _largeWindowFontSizeBonus);
        }

        private static Scrollbar CreateScrollbar(RectTransform viewportRect)
        {
            GameObject scrollbarObject = new GameObject("Scrollbar", typeof(RectTransform));
            RectTransform barRect = scrollbarObject.GetComponent<RectTransform>();
            barRect.SetParent(viewportRect, false);
            barRect.anchorMin = new Vector2(1f, 0f);
            barRect.anchorMax = new Vector2(1f, 1f);
            barRect.pivot = new Vector2(1f, 0.5f);
            barRect.sizeDelta = new Vector2(
                DescriptionOverflowLayoutMath.ScrollbarWidth,
                -DescriptionOverflowLayoutMath.ScrollbarRightInset * 2f);
            barRect.anchoredPosition = new Vector2(-DescriptionOverflowLayoutMath.ScrollbarRightInset, 0f);

            Image trackImage = scrollbarObject.AddComponent<Image>();
            trackImage.color = DescriptionOverflowLayoutMath.ScrollbarTrackColor;
            trackImage.raycastTarget = true;

            GameObject handleObject = new GameObject("Handle", typeof(RectTransform));
            RectTransform handleRect = handleObject.GetComponent<RectTransform>();
            handleRect.SetParent(barRect, false);
            handleRect.anchorMin = new Vector2(0f, 0f);
            handleRect.anchorMax = new Vector2(1f, 1f);
            handleRect.pivot = new Vector2(0.5f, 0.5f);
            handleRect.anchoredPosition = Vector2.zero;
            handleRect.sizeDelta = Vector2.zero;

            Image handleImage = handleObject.AddComponent<Image>();
            handleImage.color = DescriptionOverflowLayoutMath.ScrollbarHandleColor;
            handleImage.raycastTarget = true;

            Scrollbar scrollbar = scrollbarObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handleRect;
            scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.size = 1f;
            scrollbar.value = 1f;
            return scrollbar;
        }

        private static TMP_Text GetDescriptionTMP(Component descriptionComponent)
        {
            if (descriptionComponent == null)
                return null;

            Type componentType = descriptionComponent.GetType();
            FieldInfo field;
            if (!_descriptionTmpFields.TryGetValue(componentType, out field))
            {
                field = AccessTools.Field(componentType, "descriptionTMP");
                if (field != null)
                    _descriptionTmpFields[componentType] = field;
            }

            if (field == null)
            {
                if (!_warnedMissingField)
                {
                    _warnedMissingField = true;
                    Debug.LogWarning("[LMaxOptimizationsAndFixes] " + componentType.Name + ".descriptionTMP 字段不存在，该界面的描述溢出修复未启用");
                }
                return null;
            }

            return field.GetValue(descriptionComponent) as TMP_Text;
        }

        private static void WarnUnexpectedLayoutOnce(string message)
        {
            if (_warnedUnexpectedLayout)
                return;
            _warnedUnexpectedLayout = true;
            Debug.LogWarning("[LMaxOptimizationsAndFixes] " + message);
        }
    }

    /// <summary>Harmony 挂点：挂 GunDescription.SetProperties(GunData) 和 CharacterDescription.SetProperties(CharacterData) 后置，不改原版方法体。</summary>
    internal static class DescriptionOverflowPatches
    {
        public static void Install(Harmony harmony)
        {
            MethodBase gunSetProperties = AccessTools.Method(
                typeof(GunDescription),
                nameof(GunDescription.SetProperties),
                new[] { typeof(GunData) });
            if (gunSetProperties == null)
                throw new MissingMethodException(typeof(GunDescription).FullName, nameof(GunDescription.SetProperties));

            harmony.Patch(
                gunSetProperties,
                postfix: new HarmonyMethod(typeof(DescriptionOverflowPatches), nameof(GunSetPropertiesPostfix)));

            MethodBase characterSetProperties = AccessTools.Method(
                typeof(CharacterDescription),
                nameof(CharacterDescription.SetProperties),
                new[] { typeof(CharacterData) });
            if (characterSetProperties == null)
                throw new MissingMethodException(typeof(CharacterDescription).FullName, nameof(CharacterDescription.SetProperties));

            harmony.Patch(
                characterSetProperties,
                postfix: new HarmonyMethod(typeof(DescriptionOverflowPatches), nameof(CharacterSetPropertiesPostfix)));
        }

        /// <summary>选枪界面：GunDescription.SetProperties(GunData) 后置，首次调用时把描述 TMP 包进视口。</summary>
        public static void GunSetPropertiesPostfix(GunDescription __instance)
        {
            DescriptionOverflowFactory.EnsureInstalled(__instance);
        }

        /// <summary>选人界面：CharacterDescription.SetProperties(CharacterData) 后置，复用同一套视口 / 展开 / 滚动 / 大窗口逻辑。</summary>
        public static void CharacterSetPropertiesPostfix(CharacterDescription __instance)
        {
            DescriptionOverflowFactory.EnsureInstalled(__instance);
        }
    }
}