using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using HarmonyLib;
using flanne;
using flanne.UIExtensions;
using MenuBase = flanne.UIExtensions.Menu;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LMaxCodex
{
    [BepInPlugin(GUID, "LMax Codex", "1.0.0")]
    public class CodexPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.codex";

        internal void Awake()
        {
            new Harmony(GUID).PatchAll();
            Logger.LogMessage("[LMaxCodex] Awake — 升级图鉴 armed");
        }

        internal void Update()
        {
            // 游戏构建层关闭了旧输入管理器（disableOldInputManagerSupport），必须走新 Input System
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb != null && kb.f1Key.wasPressedThisFrame) CodexUI.Toggle();
        }
    }

    // ============ 升级图鉴（运行时活对象直采，零资产解析） ============

    internal class CodexEntry
    {
        public Powerup Powerup;
        public string Source;   // 通用池 / 恶魔交易 / 某角色专属
    }

    internal static class CodexData
    {
        internal static PowerupPoolProfile MainProfile;   // 首次进局由 InitPowerupPool 捕获
        internal static PowerupPoolProfile DevilProfile;
        internal static bool PoolCached => MainProfile != null;

        internal static List<CodexEntry> Collect()
        {
            var list = new List<CodexEntry>();
            if (PoolCached)
            {
                foreach (var p in MainProfile.powerupPool) list.Add(new CodexEntry { Powerup = p, Source = "通用池" });
                if (DevilProfile != null)
                    foreach (var p in DevilProfile.powerupPool) list.Add(new CodexEntry { Powerup = p, Source = "恶魔交易" });
            }
            // 角色专属：从标题场景 CharacterMenu 的活条目采
            try
            {
                var cm = UnityEngine.Object.FindObjectOfType<flanne.UI.CharacterMenu>();
                if (cm != null)
                {
                    var dataUIs = (List<DataUI<CharacterData>>)AccessTools
                        .Field(typeof(DataListMenu<CharacterData>), "dataUIs").GetValue(cm);
                    if (dataUIs != null)
                    {
                        foreach (var d in dataUIs)
                        {
                            var ch = d.data;
                            if (ch == null || ch.exclusivePowerups == null) continue;
                            foreach (var p in ch.exclusivePowerups.powerupPool)
                                list.Add(new CodexEntry { Powerup = p, Source = ch.nameString + " 专属" });
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] character pool collect failed: " + e); }
            return list;
        }

        // 富文本全文（图鉴正文）
        internal static string BuildText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("<size=140%><b>升 级 图 鉴</b></size>");
            sb.AppendLine($"<size=70%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 运行时实采</size>");
            if (!PoolCached)
                sb.AppendLine("<color=#f5d6c1>（通用池与恶魔池将在你本会话第一次进局后自动补全；角色专属已就位）</color>");
            sb.AppendLine();

            var entries = Collect();
            string lastSource = null;
            foreach (var e in entries)
            {
                if (e.Powerup == null) continue;
                if (e.Source != lastSource)
                {
                    lastSource = e.Source;
                    sb.AppendLine($"<color=#f5d6c1><b>◆ {e.Source}</b></color>");
                }
                string pre = e.Powerup.prereqs != null && e.Powerup.prereqs.Count > 0
                    ? "  <size=70%><color=#a8a29a>前置：" +
                      string.Join("、", e.Powerup.prereqs.Select(x => x.nameString)) + "</color></size>"
                    : "";
                sb.AppendLine($"<b>{e.Powerup.nameString}</b>{pre}");
                sb.AppendLine(e.Powerup.description);
                sb.AppendLine();
            }
            if (entries.Count == 0) sb.AppendLine("<color=#fd5161>未采集到词条（本场景无数据源）</color>");
            return sb.ToString();
        }

        // 单条目富文本（图标行右侧文本块）
        internal static string EntryText(Powerup p)
        {
            string pre = p.prereqs != null && p.prereqs.Count > 0
                ? "\n<size=70%><color=#a8a29a>前置：" +
                  string.Join("、", p.prereqs.Select(x => x.nameString)) + "</color></size>"
                : "";
            return $"<b>{p.nameString}</b>{pre}\n{p.description}";
        }

        // 纯文本文档导出（去富文本标签）
        internal static string BuildMd()
        {
            var t = BuildText()
                .Replace("<br>", "\n")
                .Replace("</br>", "\n");
            var sb = new StringBuilder();
            bool inTag = false;
            foreach (var c in t)
            {
                if (c == '<') inTag = true;
                else if (c == '>') inTag = false;
                else if (!inTag) sb.Append(c);
            }
            return sb.ToString();
        }
    }

    internal static class CodexUI
    {
        internal static GameObject CanvasGo;
        internal static RectTransform ContentRt;
        internal static ScrollRect Scroll;
        internal static TMP_FontAsset Font;
        internal static float RowW;
        internal static bool Visible;
        internal static string ExportedNote;

        // 开窗滑入：窗口从屏幕底边升到居中；easeOutBack 带一丁点过冲，落点有点「弹上来」的手感
        internal sealed class SlideIn : MonoBehaviour
        {
            public Vector2 from;
            public Vector2 to;
            public float duration = 0.28f;
            float t;
            bool played;

            void OnEnable()
            {
                t = 0f;
                played = false;
                Apply(0f);
            }

            void Update()
            {
                if (played) return;
                t += Time.unscaledDeltaTime;
                float k = Mathf.Clamp01(t / duration);
                Apply(k);
                if (k >= 1f) played = true;   // 不 disable 组件：下次窗口重新激活时 OnEnable 还要再播一遍
            }

            void Apply(float k)
            {
                const float c1 = 1.1f, c3 = c1 + 1f;
                float x = k - 1f;
                float e = 1f + c3 * x * x * x + c1 * x * x;
                ((RectTransform)transform).anchoredPosition = Vector2.LerpUnclamped(from, to, e);
            }
        }

        internal static void Toggle()
        {
            try
            {
                if (CanvasGo == null) Build();
                Visible = !Visible;
                CanvasGo.SetActive(Visible);
                if (Visible) FillRows();
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] codex toggle failed: " + e); }
        }

        static void Build()
        {
            Font = GetSceneFont();
            float sw = Screen.width, sh = Screen.height;
            float W = sw * 0.62f, H = sh * 0.88f;

            CanvasGo = new GameObject("LMaxCodexCanvas", typeof(Canvas), typeof(GraphicRaycaster));
            var cv = CanvasGo.GetComponent<Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceOverlay;
            cv.sortingOrder = 32760; // 压过游戏所有 UI 层
            CanvasGo.SetActive(false);
            var cvRt = CanvasGo.GetComponent<RectTransform>();
            cvRt.sizeDelta = new Vector2(sw, sh);

            // 遮罩底：全屏（顶左原点，y 向下）
            var dim = NewRect("dim", CanvasGo.transform, new Rect(0, 0, sw, sh));
            var dimImg = dim.gameObject.AddComponent<Image>();
            dimImg.color = new Color(0, 0, 0, 0.86f);

            // 窗体：屏幕居中；打开时从屏幕底边（整扇在屏外）滑上来
            var win = NewRect("window", CanvasGo.transform, new Rect((sw - W) / 2f, (sh - H) / 2f, W, H));
            var winImg = win.gameObject.AddComponent<Image>();
            winImg.color = new Color(0.09f, 0.07f, 0.05f, 0.98f);
            var slide = win.gameObject.AddComponent<SlideIn>();
            slide.to = win.anchoredPosition;
            slide.from = new Vector2(slide.to.x, -(sh + 12f));

            // 标题 + 关闭 + 导出（顶栏）
            var title = MakeText("title", win.transform, Font, 30, new Rect(12, 4, 420, 42), TextAlignmentOptions.Left);
            title.text = "<b>升级图鉴</b>  <size=60%><color=#a8a29a>F1 开关 · 滚轮翻页</color></size>";
            var closeBtn = MakeButton("close", win.transform, new Rect(W - 100, 6, 88, 36), "关闭", font: Font);
            closeBtn.onClick.AddListener(Toggle);
            var exportBtn = MakeButton("export", win.transform, new Rect(W - 212, 6, 104, 36), "导出MD", font: Font);
            exportBtn.onClick.AddListener(ExportMd);

            // 滚动区：顶 52 起、底留 12
            var scroll = NewRect("scroll", win.transform, new Rect(8, 52, W - 16, H - 64));
            var viewport = NewRect("viewport", scroll.transform, new Rect(0, 0, W - 16, H - 64));
            // 透明接收层：滚轮/拖拽只从「射线命中的 Graphic」往父级冒泡到 ScrollRect；
            // 之前这层没有 Graphic，命中落到窗体底板 winImg 上，事件到不了 ScrollRect，所以滚不动
            var vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = new Color(0f, 0f, 0f, 0f);
            vpImg.raycastTarget = true;
            viewport.gameObject.AddComponent<RectMask2D>();

            // content：顶左锚，行由 FillRows 逐条铺（含图标），高度手填
            var content = NewRect("content", viewport.transform, new Rect(0, 0, W - 16, 0));
            ContentRt = content;
            RowW = W - 16 - 8;

            var sr = scroll.gameObject.AddComponent<ScrollRect>();
            sr.viewport = viewport.GetComponent<RectTransform>();
            sr.content = ContentRt;
            sr.vertical = true;
            sr.horizontal = false;
            sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            sr.scrollSensitivity = 120f; // 滚轮一格 ≈ 两行（原来的 28 一格只挪半行，太钝）
            Scroll = sr;
        }

        // 逐条目铺行：每行＝图标（Powerup.icon 直取）＋名称/前置/描述
        static void FillRows()
        {
            for (int i = ContentRt.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(ContentRt.GetChild(i).gameObject);

            float y = 8f;
            if (ExportedNote != null)
            {
                y = AddTextRow(ExportedNote, y);
                ExportedNote = null;
            }
            y = AddTextRow($"<size=140%><b>升 级 图 鉴</b></size>", y, 4f);
            y = AddTextRow($"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 运行时实采</size>", y, 8f);
            if (!CodexData.PoolCached)
                y = AddTextRow("<color=#f5d6c1>（通用池与恶魔池在你本会话第一次进局后自动补全；角色专属已就位）</color>", y, 8f);

            var entries = CodexData.Collect();
            string lastSource = null;
            foreach (var e in entries)
            {
                if (e.Powerup == null) continue;
                if (e.Source != lastSource)
                {
                    lastSource = e.Source;
                    y = AddTextRow($"<color=#f5d6c1><b>◆ {e.Source}</b></color>", y, 12f);
                }
                y = AddEntryRow(e.Powerup, y);
            }
            if (entries.Count == 0)
                y = AddTextRow("<color=#fd5161>未采集到词条（本场景无数据源）</color>", y, 8f);

            ContentRt.sizeDelta = new Vector2(ContentRt.sizeDelta.x, y + 8);
        }

        static float AddTextRow(string rich, float y, float gapAfter = 6f)
        {
            var txt = MakeText("row", ContentRt.transform, Font, 18, new Rect(4, y, RowW - 8, 10), TextAlignmentOptions.TopLeft);
            txt.text = rich;
            float h = Mathf.Max(24f, txt.preferredHeight + 6f);
            txt.rectTransform.sizeDelta = new Vector2(RowW - 8, h);
            return y + h + gapAfter;
        }

        static float AddEntryRow(Powerup p, float y)
        {
            var rowRt = NewRect("entry", ContentRt.transform, new Rect(2, y, RowW, 10));
            // 图标槽：icon 为空也留位占行，行不塌
            var iconRt = NewRect("icon", rowRt.transform, new Rect(4, 4, 38, 38));
            var img = iconRt.gameObject.AddComponent<Image>();
            img.raycastTarget = false;
            if (p.icon != null) { img.sprite = p.icon; img.preserveAspect = true; }
            else img.color = new Color(1f, 1f, 1f, 0.06f);

            float tw = RowW - 52;
            var txt = MakeText("txt", rowRt.transform, Font, 18, new Rect(50, 2, tw, 10), TextAlignmentOptions.TopLeft);
            txt.text = FixSymbols(CodexData.EntryText(p));
            float h = Mathf.Max(50f, txt.preferredHeight + 12f);
            rowRt.sizeDelta = new Vector2(RowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);
            return y + h + 6f;
        }

        // 主字体 Lantern 是像素字体，+ % 这类运算符字形只有 8~9px 而且贴在字顶，
        // 小字号下看着缺胳膊少腿；换成全角形交给中文回退字体（Noto Sans）渲染，跟汉字同高同基线
        static string FixSymbols(string s)
        {
            if (string.IsNullOrEmpty(s)) return s;
            var sb = new StringBuilder(s.Length + 8);
            bool inTag = false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '<') inTag = true;
                else if (c == '>') inTag = false;
                if (!inTag)
                {
                    if (c == '+') { sb.Append('＋'); continue; }
                    if (c == '%') { sb.Append('％'); continue; }
                }
                sb.Append(c);
            }
            return sb.ToString();
        }

        static void ExportMd()
        {
            try
            {
                var path = Application.dataPath + "/../LMax_升级图鉴.md";
                File.WriteAllText(path, CodexData.BuildMd(), new UTF8Encoding(false));
                ExportedNote = "<color=#9fe6a8>已导出：游戏根目录/LMax_升级图鉴.md</color>";
                if (Visible) FillRows();
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] export failed: " + e); }
        }

        static TMP_FontAsset GetSceneFont()
        {
            var t = UnityEngine.Object.FindObjectsOfType<TMP_Text>();
            return t.Length > 0 ? t[0].font : TMP_Settings.defaultFontAsset;
        }

        // 统一顶左原点语义：rect 的 (x,y)=父物体左上角、y 向下；锚点/枢轴均为顶左
        static RectTransform NewRect(string name, Transform parent, Rect rect)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var rt = go.GetComponent<RectTransform>();
            rt.SetParent(parent, false);
            rt.anchorMin = new Vector2(0, 1);
            rt.anchorMax = new Vector2(0, 1);
            rt.pivot = new Vector2(0, 1);
            rt.sizeDelta = new Vector2(rect.width, rect.height);
            rt.anchoredPosition = new Vector2(rect.x, -rect.y);
            return rt;
        }

        static TMP_Text MakeText(string name, Transform parent, TMP_FontAsset font, int size, Rect rect, TextAlignmentOptions align)
        {
            var rt = NewRect(name, parent, rect);
            var tmp = rt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = font;
            tmp.fontSize = size;
            tmp.alignment = align;
            tmp.color = new Color(0.92f, 0.88f, 0.82f);
            tmp.raycastTarget = false;
            tmp.overflowMode = TextOverflowModes.Overflow; // 别让行框把 + × 这类字形裁掉
            tmp.extraPadding = true;
            return tmp;
        }

        static Button MakeButton(string name, Transform parent, Rect rect, string label, TMP_FontAsset font)
        {
            var rt = NewRect(name, parent, rect);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = new Color(0.25f, 0.2f, 0.16f, 0.95f);
            var btn = rt.gameObject.AddComponent<Button>();
            var labelRt = NewRect("label", rt, new Rect(0, 0, rect.width, rect.height));
            var tmp = labelRt.gameObject.AddComponent<TextMeshProUGUI>();
            tmp.font = font; tmp.fontSize = 18; tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(0.95f, 0.9f, 0.8f); tmp.text = label;
            return btn;
        }
    }

    // 池缓存：进局时由 PowerupGenerator 捕获（资产引用跨场景存活）
    [HarmonyPatch(typeof(PowerupGenerator), "InitPowerupPool")]
    internal static class PoolCacher
    {
        static void Postfix()
        {
            try
            {
                var gen = PowerupGenerator.Instance;
                if (gen == null) return;
                var f1 = AccessTools.Field(typeof(PowerupGenerator), "profile");
                var f2 = AccessTools.Field(typeof(PowerupGenerator), "devilDealProfile");
                CodexData.MainProfile = (PowerupPoolProfile)f1.GetValue(gen);
                CodexData.DevilProfile = (PowerupPoolProfile)f2.GetValue(gen);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] pool cache failed: " + e); }
        }
    }

    // 主菜单底部按钮：TitleMainMenuState.Enter 后延迟注入（等菜单 Show 完）
    [HarmonyPatch(typeof(flanne.TitleScreen.TitleMainMenuState), "Enter")]
    internal static class TitleButtonInjector
    {
        static void Postfix(object __instance)
        {
            var plugin = UnityEngine.Object.FindObjectOfType<CodexPlugin>();
            if (plugin == null) return;
            plugin.StartCoroutine(DelayedInject(0.7f, __instance));
        }

        static System.Collections.IEnumerator DelayedInject(float wait, object state)
        {
            yield return new WaitForSeconds(wait);
            try
            {
                var controllerField = AccessTools.Field(typeof(flanne.TitleScreen.TitleScreenState), "owner");
                var controller = controllerField.GetValue(state) as flanne.TitleScreen.TitleScreenController;
                if (controller == null) yield break;
                var mainMenu = (MenuBase)AccessTools.Field(typeof(flanne.TitleScreen.TitleScreenController), "mainMenu").GetValue(controller);
                if (mainMenu == null) yield break;
                var entries = (List<ButtonExtension>)AccessTools.Field(typeof(MenuBase), "entries").GetValue(mainMenu);
                if (entries == null || entries.Count == 0) yield break;

                if (mainMenu.transform.Find("LMaxCodexButton") != null) yield break; // 已注入

                var src = entries[entries.Count - 1];
                var btnGo = UnityEngine.Object.Instantiate(src.gameObject, src.transform.parent);
                btnGo.name = "LMaxCodexButton";
                UnityEngine.Object.Destroy(btnGo.GetComponent<ButtonExtension>());
                // 克隆体自带的本地化组件下一帧会把标签盖回「退出」，先销毁再写字
                var localizer = btnGo.GetComponentInChildren<flanne.UI.TextLocalizerUI>(true);
                if (localizer != null) UnityEngine.Object.Destroy(localizer);
                var unlockable = btnGo.GetComponent<Unlockable>();
                if (unlockable != null) UnityEngine.Object.Destroy(unlockable);

                // 无布局组时手动下移一行，避免和真退出按钮重叠吃点击
                var rt = btnGo.GetComponent<RectTransform>();
                if (rt != null && src.transform.parent.GetComponent<LayoutGroup>() == null)
                    rt.anchoredPosition -= new Vector2(0, rt.rect.height + 12f);

                var btn = btnGo.GetComponent<Button>();
                if (btn != null)
                {
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(CodexUI.Toggle);
                }
                var tmp = btnGo.GetComponentInChildren<TMP_Text>(true);
                if (tmp != null) tmp.text = "升级图鉴";
                else
                {
                    var legacy = btnGo.GetComponentInChildren<UnityEngine.UI.Text>(true);
                    if (legacy != null) legacy.text = "升级图鉴";
                }
                Debug.Log("[LMaxCodex] title codex button injected");
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] title button failed: " + e); }
        }
    }

    // ESC 暂停菜单底部按钮：PauseState.Enter 注入
    [HarmonyPatch(typeof(flanne.Core.PauseState), "Enter")]
    internal static class PauseButtonInjector
    {
        static void Postfix(object __instance)
        {
            try
            {
                var ownerF = AccessTools.Field(typeof(flanne.Core.GameState), "owner");
                var owner = ownerF.GetValue(__instance) as flanne.Core.GameController;
                if (owner == null) return;
                var giveup = (Button)AccessTools.Field(typeof(flanne.Core.GameController), "giveupButton").GetValue(owner);
                if (giveup == null) return;
                var pc = giveup.GetComponentInParent<Canvas>();
                if (pc == null || pc.rootCanvas == null) return;
                var proot = pc.rootCanvas.transform;
                if (proot.Find("LMaxCodexButton") != null) return;

                var btnGo = UnityEngine.Object.Instantiate(giveup.gameObject, giveup.transform.parent);
                btnGo.name = "LMaxCodexButton";
                // 销毁本地化组件再写字，否则下一帧标签被盖回「放弃」
                var localizer = btnGo.GetComponentInChildren<flanne.UI.TextLocalizerUI>(true);
                if (localizer != null) UnityEngine.Object.Destroy(localizer);

                // 放弃=面板末行，塞面板内必出框；改挂暂停屏根canvas底部居中当独立胶囊
                var btn = btnGo.GetComponent<Button>();
                if (btn != null)
                {
                    btn.onClick.RemoveAllListeners();
                    btn.onClick.AddListener(CodexUI.Toggle);
                }
                var tmp = btnGo.GetComponentInChildren<TMP_Text>(true);
                if (tmp != null) tmp.text = "升级图鉴";
                else
                {
                    var legacy = btnGo.GetComponentInChildren<UnityEngine.UI.Text>(true);
                    if (legacy != null) legacy.text = "升级图鉴";
                }

                btnGo.transform.SetParent(proot, false);
                var crt = btnGo.GetComponent<RectTransform>();
                if (crt != null)
                {
                    crt.anchorMin = new Vector2(0.5f, 0f);
                    crt.anchorMax = new Vector2(0.5f, 0f);
                    crt.pivot = new Vector2(0.5f, 0f);
                    crt.anchoredPosition = new Vector2(0f, 36f);
                }
                Debug.Log("[LMaxCodex] pause codex button injected");
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] pause button failed: " + e); }
        }
    }

    // 退出暂停（继续 / 放弃）时撤掉胶囊按钮：挂在根 canvas 上，不会跟 pauseMenu 一起隐藏
    [HarmonyPatch(typeof(flanne.Core.PauseState), "Exit")]
    internal static class PauseButtonCleanup
    {
        static void Postfix(object __instance)
        {
            try
            {
                var ownerF = AccessTools.Field(typeof(flanne.Core.GameState), "owner");
                var owner = ownerF.GetValue(__instance) as flanne.Core.GameController;
                if (owner == null) return;
                var giveup = (Button)AccessTools.Field(typeof(flanne.Core.GameController), "giveupButton").GetValue(owner);
                if (giveup == null) return;
                var pc = giveup.GetComponentInParent<Canvas>();
                if (pc == null || pc.rootCanvas == null) return;
                var t = pc.rootCanvas.transform.Find("LMaxCodexButton");
                if (t != null)
                {
                    t.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(t.gameObject);
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] pause cleanup failed: " + e); }
        }
    }
}
