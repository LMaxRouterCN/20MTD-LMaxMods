using TMPro;
using flanne;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LMaxTestMap
{
    // 测试地图全部 UGUI 布局构建（标题入口按钮 + 战斗内左侧按钮 + 测试面板 + 自选升级浮层）。
    // 逻辑部分在 TestMapSession.cs；本文件只负责创建控件并把回调接到会话上。
    internal sealed partial class TestMapSession
    {
        private float _nextCatalogScan;

        private GameObject _titleCanvasGo;
        private CanvasScaler _titleCanvasScaler;
        private UiButton _entryButton;
        private TMP_FontAsset _font;

        private GameObject _battleCanvasGo;
        private Canvas _battleCanvas;
        private CanvasScaler _battleCanvasScaler;
        private GameObject _panelRoot;
        private UiButton _leftButton;
        private TMP_Text _timeLabel;
        private UiButton _invincibleButton;
        private UiButton _instantReloadButton;
        private UiButton _summonAiButton;
        private TMP_Text _summonCountText;
        private RectTransform _summonGridContent;
        private RectTransform _summonViewport;
        private TestPanelScroll _summonScroll;
        private readonly System.Collections.Generic.List<StatRowUi> _statRows = new System.Collections.Generic.List<StatRowUi>();

        // ---------- 自选升级 UI ----------
        private UiButton _upgradePickerButton;
        private GameObject _upgradeOverlay;
        private RectTransform _upgradeGridContent;
        private RectTransform _upgradeViewport;
        private TestPanelScroll _upgradeScroll;
        private TMP_Text _upgradeStatusText;
        private TMP_Text _upgradeEmptyNote;
        private readonly System.Collections.Generic.List<UpgradeButtonUi> _upgradeButtons = new System.Collections.Generic.List<UpgradeButtonUi>();
        private int _builtUpgradeVersion = -1;

        // 32755 是 LMaxLevelBoosts 的 ESC 暂停信息框（它会在暂停时显示在屏幕左侧/中间），
        // 测试面板必须压在它上面，否则信息框会透出来盖住属性行和左侧按钮；
        // 32760 是 LMaxCodex，保持图鉴在最上层不被本面板遮挡。
        private const int OverlaySortingOrder = 32756;
        private const float TitleButtonW = 264f;
        private const float TitleButtonH = 56f;
        private const float LeftColumnW = 430f;
        private const float RightColumnX = 466f;
        private const float RightColumnW = 694f;

        // ============================================================
        // 标题页面入口 UI
        // ============================================================

        private void BuildTitleUi()
        {
            if (_titleCanvasGo != null)
            {
                return;
            }
            _font = UiKit.GetSceneFont();
            _titleCanvasGo = UiKit.MakeOverlayCanvas("LMaxTestMapEntryCanvas", OverlaySortingOrder);
            _titleCanvasScaler = _titleCanvasGo.GetComponent<CanvasScaler>();

            _entryButton = UiKit.MakeButton("entryButton", _titleCanvasGo.transform, new Rect(0f, 0f, TitleButtonW, TitleButtonH),
                "进入测试地图", _font, 24, OnEntryButtonClicked,
                new Color(0.11f, 0.24f, 0.14f, 0.96f), new Color(0.95f, 1f, 0.84f, 1f));
            RectTransform rt = _entryButton.Rect;
            // 右下角按钮：右下锚点，距右边/底边各 24 像素。
            rt.anchorMin = new Vector2(1f, 0f);
            rt.anchorMax = new Vector2(1f, 0f);
            rt.pivot = new Vector2(1f, 0f);
            rt.anchoredPosition = new Vector2(-24f, 24f);
            rt.sizeDelta = new Vector2(TitleButtonW, TitleButtonH);
            UiKit.AddFrame(rt, 0f, 0f, TitleButtonW, TitleButtonH, new Color(0.55f, 0.8f, 0.46f, 1f), 2f);

            _titleCanvasGo.SetActive(false);
        }

        // ============================================================
        // 战斗内 UI
        // ============================================================

        private void BuildBattleUi()
        {
            _font = UiKit.GetSceneFont();
            _battleCanvasGo = UiKit.MakeOverlayCanvas("LMaxTestMapCanvas", OverlaySortingOrder);
            _battleCanvas = _battleCanvasGo.GetComponent<Canvas>();
            _battleCanvasScaler = _battleCanvasGo.GetComponent<CanvasScaler>();

            // 左侧常驻按钮（屏幕左侧居中偏左）
            _leftButton = UiKit.MakeButton("togglePanelButton", _battleCanvasGo.transform, new Rect(0f, 0f, 180f, 50f),
                "展开测试面板", _font, 22, TogglePanel,
                new Color(0.12f, 0.24f, 0.15f, 0.97f), new Color(0.93f, 1f, 0.86f, 1f));
            RectTransform btnRt = _leftButton.Rect;
            btnRt.anchorMin = new Vector2(0f, 0.5f);
            btnRt.anchorMax = new Vector2(0f, 0.5f);
            btnRt.pivot = new Vector2(0f, 0.5f);
            btnRt.anchoredPosition = new Vector2(16f, 0f);
            btnRt.sizeDelta = new Vector2(180f, 50f);
            UiKit.AddFrame(btnRt, 0f, 0f, 180f, 50f, new Color(0.5f, 0.74f, 0.42f, 1f), 2f);

            BuildTestPanel();

            // 面板默认收起，只留左侧按钮。
            if (_panelRoot != null)
            {
                _panelRoot.SetActive(false);
            }
        }

        private void BuildTestPanel()
        {
            float W = TestMapSettings.PanelWidth;
            float H = TestMapSettings.PanelHeight;

            RectTransform panel = UiKit.NewRect("testPanelRoot", _battleCanvasGo.transform, new Rect(196f, 70f, W, H));
            _panelRoot = panel.gameObject;
            Image panelImg = panel.gameObject.AddComponent<Image>();
            panelImg.color = UiKit.PanelBg;
            panelImg.raycastTarget = true;
            UiKit.AddFrame(panel, 0f, 0f, W, H, UiKit.PanelBorder, 2f);

            // 顶栏
            UiKit.MakeText("panelTitle", panel, _font, 30, new Rect(20f, 8f, 360f, 44f),
                "LMax 测试地图", TextAlignmentOptions.Left, UiKit.TextNormal, true);
            UiKit.MakeText("panelHint", panel, _font, 18, new Rect(360f, 16f, Mathf.Max(80f, W - 360f - 320f), 30f),
                "ESC 暂停后操作 · 左侧按钮可收起/展开", TextAlignmentOptions.Left, UiKit.TextMuted);
            UiButton closeBtn = UiKit.MakeButton("panelClose", panel, new Rect(W - 122f, 10f, 102f, 38f),
                "关闭", _font, 21, ClosePanel);
            UiKit.AddFrame(closeBtn.Rect, 0f, 0f, 102f, 38f, UiKit.SectionLine, 1f);
            // 顶栏右侧“自选升级”入口：打开覆盖两栏的升级选择浮层；不挤压原有两栏布局。
            _upgradePickerButton = UiKit.MakeButton("openUpgradePicker", panel, new Rect(W - 304f, 10f, 170f, 38f),
                "自选升级", _font, 21, OpenUpgradeOverlay,
                new Color(0.16f, 0.36f, 0.18f, 0.98f), UiKit.TextActive);
            UiKit.AddFrame(_upgradePickerButton.Rect, 0f, 0f, 170f, 38f, UiKit.SectionLine, 1f);
            UiKit.MakeLine(panel, 0f, 56f, W, 2f, UiKit.SectionLine);

            // 两栏
            float columnH = H - 80f;
            RectTransform left = UiKit.NewRect("leftColumn", panel, new Rect(20f, 68f, LeftColumnW, columnH));
            RectTransform right = UiKit.NewRect("rightColumn", panel, new Rect(RightColumnX, 68f, RightColumnW, columnH));
            UiKit.MakeLine(panel, 458f, 68f, 2f, columnH - 8f, UiKit.SectionLine);

            BuildLeftColumn(left, columnH);
            BuildRightColumn(right, columnH);
            BuildUpgradeOverlay(panel, W, H);
        }

        // ============================================================
        // 自选升级浮层 UI
        // ============================================================

        private void BuildUpgradeOverlay(RectTransform panel, float W, float H)
        {
            const float top = 58f;
            float overlayH = H - top;
            RectTransform overlay = UiKit.NewRect("upgradeOverlay", panel, new Rect(0f, top, W, overlayH));
            _upgradeOverlay = overlay.gameObject;
            Image bg = overlay.gameObject.AddComponent<Image>();
            bg.color = new Color(0.055f, 0.07f, 0.05f, 0.995f);
            bg.raycastTarget = true;

            UiKit.MakeText("upgradeTitle", overlay, _font, 22, new Rect(20f, 8f, 560f, 38f),
                "自选升级（点击直接获得 · 可重复叠加 · 滚轮滚动）", TextAlignmentOptions.Left, UiKit.TextActive, true);
            _upgradeStatusText = UiKit.MakeText("upgradeStatus", overlay, _font, 18,
                new Rect(590f, 12f, Mathf.Max(80f, W - 590f - 190f), 30f),
                "共 0 项", TextAlignmentOptions.Right, UiKit.TextMuted);
            // 状态行内容会随最近选择的词条变长，开启自动缩字号避免超出按钮区域。
            _upgradeStatusText.enableAutoSizing = true;
            _upgradeStatusText.fontSizeMin = 12f;
            _upgradeStatusText.fontSizeMax = 18f;

            UiButton backBtn = UiKit.MakeButton("upgradeBack", overlay, new Rect(W - 172f, 8f, 152f, 38f),
                "返回测试面板", _font, 19, CloseUpgradeOverlay);
            UiKit.AddFrame(backBtn.Rect, 0f, 0f, 152f, 38f, UiKit.SectionLine, 1f);
            UiKit.MakeLine(overlay, 0f, 52f, W, 1f, UiKit.SectionLine);

            float viewX = 16f;
            float viewY = 60f;
            float viewW = Mathf.Max(200f, W - 32f);
            float viewH = Mathf.Max(120f, overlayH - viewY - 14f);
            RectTransform viewport = UiKit.NewRect("upgradeViewport", overlay, new Rect(viewX, viewY, viewW, viewH));
            _upgradeViewport = viewport;
            Image vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = UiKit.ViewportBg;
            vpImg.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();

            RectTransform content = UiKit.NewRect("content", viewport, new Rect(0f, 0f, viewW, 10f));
            _upgradeGridContent = content;
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = new Vector2(0f, 10f);

            // 4 列自适应网格：按钮宽度按面板实际宽度算，面板尺寸改配置后也能铺满。
            float cellW = Mathf.Floor((viewW - 12f - 18f) / 4f);
            if (cellW < 140f)
            {
                cellW = 140f;
            }
            GridLayoutGroup grid = content.gameObject.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(cellW, 36f);
            grid.spacing = new Vector2(6f, 6f);
            grid.padding = new RectOffset(6, 6, 6, 6);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 4;
            grid.childAlignment = TextAnchor.UpperLeft;
            ContentSizeFitter fitter = content.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _upgradeScroll = viewport.gameObject.AddComponent<TestPanelScroll>();
            _upgradeScroll.Content = content;
            _upgradeScroll.Viewport = viewport;
            _upgradeScroll.Step = 84f;

            UiKit.AddFrame(overlay, viewX, viewY, viewW, viewH, UiKit.SectionLine, 1f);

            // 目录为空时的提示放在 viewport 下，重建按钮网格时无需反复销毁。
            _upgradeEmptyNote = UiKit.MakeText("upgradeEmptyNote", viewport, _font, 20,
                new Rect(16f, 16f, viewW - 32f, 80f),
                "没有找到可用的升级资产；请确认已进入战斗场景并加载完成。",
                TextAlignmentOptions.TopLeft, UiKit.TextMuted);
            _upgradeEmptyNote.enableWordWrapping = true;
            _upgradeEmptyNote.gameObject.SetActive(false);

            _upgradeOverlay.SetActive(false);
        }

        private void OpenUpgradeOverlay()
        {
            if (_upgradeOverlay == null)
            {
                return;
            }
            _upgradeOverlay.SetActive(true);
            RebuildUpgradeButtonsIfNeeded();
            RefreshUpgradeStatus();
        }

        private void CloseUpgradeOverlay()
        {
            if (_upgradeOverlay != null && _upgradeOverlay.activeSelf)
            {
                _upgradeOverlay.SetActive(false);
            }
        }

        // 每次打开浮层时重新扫一遍目录：如果某个升级效果在运行期动态往池里加了新条目（例如夏娜光环碎片），
        // 新条目也能立刻出现在列表里；集合没变时只刷新按钮上的“×N”，不重建控件。
        private void RebuildUpgradeButtonsIfNeeded()
        {
            PlayerController player = PlayerController.Instance != null ? PlayerController.Instance : _player;
            bool changed = TestUpgradeCatalog.Rebuild(player);
            bool needBuild = changed || _builtUpgradeVersion != TestUpgradeCatalog.Version || _upgradeButtons.Count == 0;
            if (!needBuild)
            {
                RefreshUpgradeButtons();
                return;
            }

            _builtUpgradeVersion = TestUpgradeCatalog.Version;
            for (int i = 0; i < _upgradeButtons.Count; i++)
            {
                UpgradeButtonUi old = _upgradeButtons[i];
                if (old != null && old.Button != null && old.Button.Rect != null)
                {
                    // 先隐藏再销毁，避免同一帧_grid布局把旧按钮也算进去。
                    old.Button.Rect.gameObject.SetActive(false);
                    Destroy(old.Button.Rect.gameObject);
                }
            }
            _upgradeButtons.Clear();

            if (_upgradeGridContent != null)
            {
                _upgradeGridContent.anchoredPosition = Vector2.zero;
            }

            System.Collections.Generic.IReadOnlyList<TestUpgradeInfo> entries = TestUpgradeCatalog.Entries;
            if (_upgradeEmptyNote != null)
            {
                _upgradeEmptyNote.gameObject.SetActive(entries.Count == 0);
            }
            if (_upgradeGridContent == null)
            {
                return;
            }

            GridLayoutGroup grid = _upgradeGridContent.GetComponent<GridLayoutGroup>();
            float cellW = grid != null ? grid.cellSize.x : 220f;
            float cellH = grid != null ? grid.cellSize.y : 36f;
            for (int i = 0; i < entries.Count; i++)
            {
                TestUpgradeInfo info = entries[i];
                UiButton btn = UiKit.MakeButton("upgrade_" + info.AssetName, _upgradeGridContent,
                    new Rect(0f, 0f, cellW, cellH), info.DisplayName, _font, 17,
                    () => PickUpgrade(info));
                if (btn.Label != null)
                {
                    btn.Label.enableAutoSizing = true;
                    btn.Label.fontSizeMin = 11f;
                    btn.Label.fontSizeMax = 17f;
                }
                UiKit.AddFrame(btn.Rect, 0f, 0f, cellW, cellH, UiKit.SectionLine, 1f);
                _upgradeButtons.Add(new UpgradeButtonUi { Info = info, Button = btn });
            }
            RefreshUpgradeButtons();
        }

        private void RefreshUpgradeButtons()
        {
            for (int i = 0; i < _upgradeButtons.Count; i++)
            {
                UpgradeButtonUi row = _upgradeButtons[i];
                if (row == null || row.Button == null || row.Info == null || row.Info.Powerup == null)
                {
                    continue;
                }
                int count;
                _upgradePickCounts.TryGetValue(row.Info.Powerup, out count);
                if (row.Button.Label != null)
                {
                    row.Button.Label.text = count > 0 ? row.Info.DisplayName + "  ×" + count : row.Info.DisplayName;
                }
                if (count > 0)
                {
                    UiKit.SetButtonColor(row.Button, UiKit.ButtonBgActive, UiKit.TextActive);
                }
                else
                {
                    UiKit.SetButtonColor(row.Button, UiKit.ButtonBg, UiKit.TextNormal);
                }
            }
        }

        private void RefreshUpgradeStatus()
        {
            if (_upgradeStatusText == null)
            {
                return;
            }
            string text = "共 " + TestUpgradeCatalog.Entries.Count + " 项 · 已选 " + _upgradePickTotal + " 次";
            if (_lastPickedUpgrade != null && _lastPickedCount > 0)
            {
                text += " · 最近：" + _lastPickedUpgrade.DisplayName;
                if (_lastPickedCount > 1)
                {
                    text += " ×" + _lastPickedCount;
                }
            }
            _upgradeStatusText.text = text;
        }

        private void BuildLeftColumn(RectTransform left, float columnH)
        {
            // ----- 对局时间 -----
            UiKit.MakeText("timeHeader", left, _font, 23, new Rect(0f, 0f, 220f, 32f),
                "对局时间", TextAlignmentOptions.Left, UiKit.TextActive, true);
            _timeLabel = UiKit.MakeText("timeValue", left, _font, 30, new Rect(0f, 30f, 150f, 40f),
                "--:--", TextAlignmentOptions.Left, UiKit.TextNormal, true);

            AddSmallButton(left, 160f, 33f, 78f, 34f, "-1分", () => AddTime(-60f), 20);
            AddSmallButton(left, 244f, 33f, 78f, 34f, "+1分", () => AddTime(60f), 20);
            AddSmallButton(left, 328f, 33f, 96f, 34f, "+10分", () => AddTime(600f), 20);
            AddSmallButton(left, 0f, 74f, 134f, 34f, "跳到30分", () => SetTimerSeconds(1800.5f), 20);
            AddSmallButton(left, 140f, 74f, 134f, 34f, "跳到40分", () => SetTimerSeconds(2400.5f), 20);
            AddSmallButton(left, 280f, 74f, 144f, 34f, "时间清零", () => SetTimerSeconds(0f), 20);
            UiKit.MakeLine(left, 0f, 118f, LeftColumnW, 1f, UiKit.SectionLine);

            // ----- 作弊开关 -----
            UiKit.MakeText("cheatHeader", left, _font, 23, new Rect(0f, 128f, 220f, 32f),
                "作弊开关", TextAlignmentOptions.Left, UiKit.TextActive, true);
            _invincibleButton = AddSmallButton(left, 0f, 164f, 205f, 40f, "无敌 [关]", ToggleInvincible, 21);
            _instantReloadButton = AddSmallButton(left, 215f, 164f, 205f, 40f, "秒换弹 [关]", ToggleInstantReload, 21);
            UiKit.MakeLine(left, 0f, 216f, LeftColumnW, 1f, UiKit.SectionLine);

            // ----- 属性调整 -----
            UiKit.MakeText("statHeader", left, _font, 23, new Rect(0f, 226f, 240f, 32f),
                "属性调整", TextAlignmentOptions.Left, UiKit.TextActive, true);
            UiKit.MakeText("statHeaderHint", left, _font, 16, new Rect(150f, 232f, 280f, 26f),
                "只改本局，重开自动复原", TextAlignmentOptions.Right, UiKit.TextMuted);

            float y = 262f;
            AddStatRow(left, "攻速", StatType.FireRate, false, 0.25f, y); y += 42f;
            AddStatRow(left, "移速", StatType.MoveSpeed, false, 0.25f, y); y += 42f;
            AddStatRow(left, "子弹伤害", StatType.BulletDamage, false, 0.25f, y); y += 42f;
            AddStatRow(left, "弹速", StatType.ProjectileSpeed, false, 0.25f, y); y += 42f;
            AddStatRow(left, "换弹速度", StatType.ReloadRate, false, 0.5f, y); y += 42f;
            AddStatRow(left, "子弹大小", StatType.ProjectileSize, false, 0.1f, y); y += 42f;
            AddStatRow(left, "弹丸数量", StatType.Projectiles, true, 1f, y); y += 42f;
            AddStatRow(left, "最大弹药", StatType.MaxAmmo, true, 1f, y); y += 42f;

            // ----- 测试提示 -----
            TMP_Text note = UiKit.MakeText("testNote", left, _font, 18,
                new Rect(0f, y + 16f, LeftColumnW, 96f),
                "莎布测试流程：\n1. 点「跳到30分」\n2. 带 AI 召唤「莎布」「自爆虫」\n3. 把莎布打到半血以下，观察远离游走与撞虫",
                TextAlignmentOptions.TopLeft, UiKit.TextMuted);
            note.enableWordWrapping = true;
            note.lineSpacing = 2f;

            TMP_Text footer = UiKit.MakeText("footerNote", left, _font, 17,
                new Rect(0f, columnH - 54f, LeftColumnW, 46f),
                "面板打开时自动暂停（ESC 暂停后也能操作），所有改动暂停期间也能生效。",
                TextAlignmentOptions.BottomLeft, UiKit.TextMuted);
            footer.enableWordWrapping = true;
        }

        private UiButton AddSmallButton(Transform parent, float x, float y, float w, float h, string label,
            System.Action onClick, int fontSize, Color? bg = null, Color? textColor = null)
        {
            UiButton btn = UiKit.MakeButton("btn_" + label, parent, new Rect(x, y, w, h), label, _font, fontSize, onClick, bg, textColor);
            UiKit.AddFrame(btn.Rect, 0f, 0f, w, h, UiKit.SectionLine, 1f);
            return btn;
        }

        private void AddStatRow(Transform parent, string label, StatType stat, bool isFlat, float step, float y)
        {
            UiKit.MakeText("statLabel_" + stat, parent, _font, 21, new Rect(0f, y + 2f, 136f, 34f),
                label, TextAlignmentOptions.Left, UiKit.TextNormal);
            TMP_Text value = UiKit.MakeText("statValue_" + stat, parent, _font, 20, new Rect(136f, y + 2f, 122f, 34f),
                isFlat ? "+0" : "+0%", TextAlignmentOptions.Left, UiKit.TextActive);

            StatRowUi row = new StatRowUi
            {
                Stat = stat,
                IsFlat = isFlat,
                Step = step,
                ValueText = value,
            };
            _statRows.Add(row);

            UiButton minus = UiKit.MakeButton("minus_" + stat, parent, new Rect(260f, y + 1f, 36f, 32f), "-", _font, 24,
                () => AdjustStatRow(row, -1));
            UiButton plus = UiKit.MakeButton("plus_" + stat, parent, new Rect(300f, y + 1f, 36f, 32f), "+", _font, 24,
                () => AdjustStatRow(row, 1));
            UiButton reset = UiKit.MakeButton("reset_" + stat, parent, new Rect(340f, y + 1f, 84f, 32f), "归零", _font, 17,
                () => ResetStatRow(row));
            UiKit.AddFrame(minus.Rect, 0f, 0f, 36f, 32f, UiKit.SectionLine, 1f);
            UiKit.AddFrame(plus.Rect, 0f, 0f, 36f, 32f, UiKit.SectionLine, 1f);
            UiKit.AddFrame(reset.Rect, 0f, 0f, 84f, 32f, UiKit.SectionLine, 1f);
        }

        private void BuildRightColumn(RectTransform right, float columnH)
        {
            UiKit.MakeText("summonHeader", right, _font, 24, new Rect(0f, 0f, 300f, 34f),
                "召唤怪物", TextAlignmentOptions.Left, UiKit.TextActive, true);
            UiKit.MakeText("summonScrollHint", right, _font, 16, new Rect(RightColumnW - 210f, 4f, 210f, 28f),
                "滚轮滚动列表", TextAlignmentOptions.Right, UiKit.TextMuted);

            _summonAiButton = AddSmallButton(right, 0f, 38f, 190f, 38f, "带 AI [开]", ToggleSummonAi, 20);
            UiButton clearBtn = AddSmallButton(right, 200f, 38f, 170f, 38f, "清空召唤物", ClearSummoned, 20, UiKit.ButtonBgDanger);
            _summonCountText = UiKit.MakeText("summonCount", right, _font, 19, new Rect(382f, 42f, 290f, 30f),
                "场上召唤物 0", TextAlignmentOptions.Left, UiKit.TextMuted);

            UiKit.MakeText("summonModeHint", right, _font, 17, new Rect(0f, 80f, RightColumnW, 26f),
                "带 AI = 正常移动/攻击；不带 AI = 原地木桩，不移动不攻击。",
                TextAlignmentOptions.Left, UiKit.TextMuted);

            float viewY = 110f;
            float viewH = Mathf.Max(200f, columnH - viewY - 14f);
            RectTransform viewport = UiKit.NewRect("summonViewport", right, new Rect(0f, viewY, RightColumnW, viewH));
            _summonViewport = viewport;
            Image vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = UiKit.ViewportBg;
            vpImg.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();

            RectTransform content = UiKit.NewRect("content", viewport, new Rect(0f, 0f, RightColumnW, 10f));
            _summonGridContent = content;
            content.anchorMin = new Vector2(0f, 1f);
            content.anchorMax = new Vector2(1f, 1f);
            content.pivot = new Vector2(0.5f, 1f);
            content.anchoredPosition = Vector2.zero;
            content.sizeDelta = new Vector2(0f, 10f);

            GridLayoutGroup grid = content.gameObject.AddComponent<GridLayoutGroup>();
            grid.cellSize = new Vector2(220f, 34f);
            grid.spacing = new Vector2(6f, 6f);
            grid.padding = new RectOffset(6, 6, 6, 6);
            grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
            grid.constraintCount = 3;
            grid.childAlignment = TextAnchor.UpperLeft;
            ContentSizeFitter fitter = content.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            _summonScroll = viewport.gameObject.AddComponent<TestPanelScroll>();
            _summonScroll.Content = content;
            _summonScroll.Viewport = viewport;
            _summonScroll.Step = 84f;

            UiKit.AddFrame(right, 0f, viewY, RightColumnW, viewH, UiKit.SectionLine, 1f);

            System.Collections.Generic.IReadOnlyList<TestMonsterInfo> entries = TestMonsterCatalog.Entries;
            if (entries.Count == 0)
            {
                TMP_Text empty = UiKit.MakeText("emptyCatalog", viewport, _font, 20,
                    new Rect(16f, 16f, RightColumnW - 32f, 60f),
                    "未找到任何怪物预制体；请确认已在标题页面进入过选枪/选模式界面。",
                    TextAlignmentOptions.TopLeft, UiKit.TextMuted);
                empty.enableWordWrapping = true;
                return;
            }

            for (int i = 0; i < entries.Count; i++)
            {
                TestMonsterInfo info = entries[i];
                UiButton btn = UiKit.MakeButton("monster_" + info.PrefabName, content,
                    new Rect(0f, 0f, 220f, 34f), info.DisplayName, _font, 16,
                    () => SummonMonster(info));
                // 「中文名 + 代码注册名」在 220 宽按钮里会超长（如 犹格自爆虫 PF_YogsBoomer），
                // 自动缩字号保证整段可见，字号上限 16、下限 11。
                if (btn.Label != null)
                {
                    btn.Label.enableAutoSizing = true;
                    btn.Label.fontSizeMin = 11f;
                    btn.Label.fontSizeMax = 16f;
                }
                UiKit.AddFrame(btn.Rect, 0f, 0f, 220f, 34f, UiKit.SectionLine, 1f);
            }
        }
    }

    // 召唤列表的滚轮滚动：吸取 LMaxCodex 的经验，新 Input System 上报的 scrollDelta 很小（约 0.1），
    // 这里不再累计阈值，只看方向，每次滚轮固定移动 Step 像素（测试面板里的列表内容不多，不做平滑动画）。
    internal sealed class TestPanelScroll : MonoBehaviour, IScrollHandler
    {
        internal RectTransform Content;
        internal RectTransform Viewport;
        internal float Step = 84f;

        public void OnScroll(PointerEventData eventData)
        {
            if (Content == null || Viewport == null)
            {
                return;
            }
            float dy = eventData.scrollDelta.y;
            if (Mathf.Abs(dy) < 0.0001f)
            {
                return;
            }
            int dir = dy > 0f ? -1 : 1; // 滚轮向上 = 往列表顶部（偏移减小）
            float max = Mathf.Max(0f, Content.rect.height - Viewport.rect.height);
            if (max <= 0.5f)
            {
                return;
            }
            Vector2 pos = Content.anchoredPosition;
            pos.y = Mathf.Clamp(pos.y + dir * Step, 0f, max);
            Content.anchoredPosition = pos;
        }
    }
}