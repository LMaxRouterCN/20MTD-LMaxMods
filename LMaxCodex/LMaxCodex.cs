using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using BepInEx;
using HarmonyLib;
using flanne;
using flanne.PerkSystem;
using flanne.PerkSystem.Triggers;
using flanne.UIExtensions;
using MenuBase = flanne.UIExtensions.Menu;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace LMaxCodex
{
    [BepInPlugin(GUID, "LMax Codex", "1.4.4")]
    public class CodexPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.codex";
        public const string Version = "1.4.4";

        internal void Awake()
        {
            new Harmony(GUID).PatchAll();
            CodexUI.EnsureCursorLayer();   // 常驻准星层：不随图鉴开关，始终压在最上层（含 ESC 暂停菜单）
            Logger.LogMessage("[LMaxCodex] Awake — 升级图鉴 armed");
        }

        internal void Update()
        {
            // 游戏构建层关闭了旧输入管理器（disableOldInputManagerSupport），必须走新 Input System
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return;
            if (kb.f1Key.wasPressedThisFrame) CodexUI.Toggle();
            // 图鉴开着时：← → 横向翻页（第 1 页升级图鉴 ↔ 第 2 页本局技能）
            if (CodexUI.Visible)
            {
                if (kb.leftArrowKey.wasPressedThisFrame) CodexUI.PrevPage();
                else if (kb.rightArrowKey.wasPressedThisFrame) CodexUI.NextPage();
            }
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
        internal static List<CharacterData> AllCharacters = new List<CharacterData>();   // 标题选人界面缓存，局内第 3 页用

        // 从标题场景 CharacterMenu 的活条目里缓存全部角色（CharacterData 自带 description 特性 + exclusivePowerups 专属词条）。
        // 局内 CharacterMenu 已随标题场景销毁，只能靠这份缓存；每次进选人界面 / 采图鉴时刷新一次。
        internal static List<CharacterData> CacheCharacters()
        {
            try
            {
                var cm = UnityEngine.Object.FindObjectOfType<flanne.UI.CharacterMenu>();
                if (cm != null)
                {
                    var dataUIs = (List<DataUI<CharacterData>>)AccessTools
                        .Field(typeof(DataListMenu<CharacterData>), "dataUIs").GetValue(cm);
                    if (dataUIs != null)
                    {
                        var list = new List<CharacterData>();
                        foreach (var d in dataUIs)
                        {
                            var ch = d != null ? d.data : null;
                            if (ch == null || list.Contains(ch)) continue;
                            list.Add(ch);
                        }
                        if (list.Count > 0) AllCharacters = list;
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] character cache failed: " + e); }
            return AllCharacters;
        }

        internal static List<CodexEntry> Collect()
        {
            var list = new List<CodexEntry>();
            if (PoolCached)
            {
                foreach (var p in MainProfile.powerupPool) list.Add(new CodexEntry { Powerup = p, Source = "通用池" });
                if (DevilProfile != null)
                    foreach (var p in DevilProfile.powerupPool) list.Add(new CodexEntry { Powerup = p, Source = "恶魔交易" });
            }
            // 角色专属：标题场景从 CharacterMenu 活条目采并缓存；局内用缓存
            try
            {
                var characters = CacheCharacters();
                if (characters != null)
                {
                    foreach (var ch in characters)
                    {
                        if (ch == null || ch.exclusivePowerups == null) continue;
                        foreach (var p in ch.exclusivePowerups.powerupPool)
                            list.Add(new CodexEntry { Powerup = p, Source = ch.nameString + " 专属" });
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

    // ============ 选择次数（累计，落盘）与局内叠层/计数（实时） ============

    internal static class CodexStats
    {
        static readonly FieldInfo NameIdF = AccessTools.Field(typeof(Powerup), "nameStrID");
        static readonly FieldInfo DesIdF = AccessTools.Field(typeof(Powerup), "desStrID");
        static readonly FieldInfo KeyF = AccessTools.Field(AccessTools.TypeByName("flanne.LocalizedString"), "key");
        static readonly FieldInfo EffectsF = AccessTools.Field(typeof(Powerup), "effects");
        static readonly FieldInfo StackedF = AccessTools.Field(typeof(Powerup), "stackedEffects");
        static readonly FieldInfo TriggerF = AccessTools.Field(typeof(PerkEffect), "trigger");
        static readonly FieldInfo EquippedF = AccessTools.Field(typeof(PlayerPerks), "_equippedPerks");
        static readonly FieldInfo KillCurF = AccessTools.Field(typeof(OnKillTrigger), "_killCounter");
        static readonly FieldInfo KillToF = AccessTools.Field(typeof(OnKillTrigger), "killsToTrigger");
        static readonly FieldInfo ShootCurF = AccessTools.Field(typeof(OnShootTrigger), "_shotCounter");
        static readonly FieldInfo ShootToF = AccessTools.Field(typeof(OnShootTrigger), "shotsToTrigger");
        static readonly FieldInfo ThunderCurF = AccessTools.Field(typeof(OnThunderTrigger), "_thunderCounter");
        static readonly FieldInfo ThunderToF = AccessTools.Field(typeof(OnThunderTrigger), "thunderHitsToTrigger");

        // 词条稳定 key：本地化 key（nameStrID.key，如 tome_of_glass_name），取不到就退回显示名
        internal static string KeyOf(Powerup p)
        {
            try
            {
                if (p == null) return null;
                string k = KeyFieldOf(NameIdF, p);
                if (!string.IsNullOrEmpty(k)) return k;
                k = KeyFieldOf(DesIdF, p);
                if (!string.IsNullOrEmpty(k)) return k;
                return p.nameString ?? "";
            }
            catch { return null; }
        }

        static string KeyFieldOf(FieldInfo idField, Powerup p)
        {
            if (idField == null || KeyF == null) return null;
            object ls = idField.GetValue(p); // LocalizedString 是结构体，装箱后反射取 key
            return ls == null ? null : KeyF.GetValue(ls) as string;
        }

        // 带计数器的叠层型词条（业力/圣恩这类：OnKillTrigger / OnShootTrigger / OnThunderTrigger）：
        // 返回 "当前计数/触发阈值"。传池里的资产 → 静态判定 + 阈值（资产上的计数永远是 0）；
        // 传局内已装备的拷贝 → 实时计数（Equip 时深拷贝过，触发器计数器只记在那份拷贝上）
        internal static string FindCounter(Powerup p)
        {
            if (p == null) return null;
            string r = CounterIn(EffectsF != null ? EffectsF.GetValue(p) as PerkEffect[] : null);
            if (r == null && StackedF != null) r = CounterIn(StackedF.GetValue(p) as PerkEffect[]);
            return r;
        }

        static string CounterIn(PerkEffect[] effects)
        {
            if (effects == null || TriggerF == null) return null;
            for (int i = 0; i < effects.Length; i++)
            {
                var e = effects[i];
                if (e == null) continue;
                object trg = TriggerF.GetValue(e);
                if (trg == null) continue;
                if (trg is OnKillTrigger) return Num(KillCurF, trg) + "/" + Num(KillToF, trg);
                if (trg is OnShootTrigger) return Num(ShootCurF, trg) + "/" + Num(ShootToF, trg);
                if (trg is OnThunderTrigger) return Num(ThunderCurF, trg) + "/" + Num(ThunderToF, trg);
            }
            return null;
        }

        static string Num(FieldInfo f, object o)
        {
            try { return f == null ? "?" : Convert.ToInt32(f.GetValue(o)).ToString(); }
            catch { return "?"; }
        }

        // 本局已装备的词条列表（各自是 Equip 时深拷贝的活拷贝，计数/叠层都记在它们身上）；不在局内返回空表
        internal static List<Powerup> EquippedList()
        {
            var result = new List<Powerup>();
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null || pc.playerPerks == null || EquippedF == null) return result;
                var list = EquippedF.GetValue(pc.playerPerks) as List<Powerup>;
                if (list == null) return result;
                for (int i = 0; i < list.Count; i++)
                    if (list[i] != null) result.Add(list[i]);
            }
            catch { }
            return result;
        }

        // 当前局里已装备的那份拷贝
        internal static Powerup FindEquippedLive(string key)
        {
            try
            {
                var list = EquippedList();
                for (int i = 0; i < list.Count; i++)
                {
                    if (KeyOf(list[i]) == key) return list[i];
                }
            }
            catch { }
            return null;
        }
    }

    // 本局（单次运行，无尽模式也一样）的选词条次数：PlayerPerks.Equip(Powerup) 每调一次 +1
    // 不落盘——只服务「这一局」的实时查看；PlayerPerks.Start（新开一局）时清零
    internal static class CodexRun
    {
        static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
        static PlayerPerks tracked;

        internal static void BeginRun(PlayerPerks pp)
        {
            counts.Clear();
            tracked = pp;
        }

        internal static bool InRun
        {
            get
            {
                try { var pc = PlayerController.Instance; return pc != null && pc.playerPerks != null; }
                catch { return false; }
            }
        }

        // 换了新一局（PlayerPerks 实例变了）就清零；正常情况下由 Start 的 Postfix 先清
        internal static void Sync()
        {
            try
            {
                var pc = PlayerController.Instance;
                var pp = pc != null ? pc.playerPerks : null;
                if (pp != null && !ReferenceEquals(pp, tracked)) BeginRun(pp);
            }
            catch { }
        }

        internal static void OnEquip(Powerup perk)
        {
            if (perk == null) return;
            Sync();
            string key = CodexStats.KeyOf(perk);
            if (string.IsNullOrEmpty(key)) return;
            int c;
            counts.TryGetValue(key, out c);
            counts[key] = ++c;
            Debug.Log("[LMaxCodex] picked " + key + " 本局x" + c);
        }

        internal static int Count(string key)
        {
            Sync();
            int c;
            return key != null && counts.TryGetValue(key, out c) ? c : 0;
        }
    }

    // 一页图鉴：各自独立的 ScrollRect + content，横向并排放在同一个裁剪容器里
    internal sealed class CodexPage
    {
        internal RectTransform Root;      // ScrollRect 所在（也负责横向位置：i*PageW - 偏移）
        internal ScrollRect Scroll;
        internal RectTransform Content;   // 行容器
        internal float RowW;
    }

    internal static class CodexUI
    {
        internal static GameObject CanvasGo;
        internal static GameObject CursorCanvasGo;   // 常驻准星层（独立 Overlay Canvas，不随图鉴开关）
        internal static CodexPage[] Pages;      // [0] 升级图鉴 ｜ [1] 本局技能 ｜ [2] 角色专属（特性 + 专属词条）
        internal static RectTransform PagesClip;
        internal static TMP_Text PageLabel;
        internal static float PageW;
        internal static int CurrentPage;        // 0 或 1
        internal static float CurrentOffset;    // 当前横向偏移（= 当前页 * PageW，动画途中是中间值）
        internal static PageSlide Slider;
        internal static ClipRefresher Clipper;   // 内容重建后补刷裁剪的渲染前回调
        internal static TMP_FontAsset Font;
        internal static bool Visible;
        internal static string ExportedNote;

        // 横向翻页动画：把两页的 x 从 From 平滑（easeOutCubic）滑到 To
        internal sealed class PageSlide : MonoBehaviour
        {
            public float From;
            public float To;
            public float Duration = 0.22f;
            float t;
            public bool Playing;

            public void Play(float from, float to)
            {
                From = from;
                To = to;
                t = 0f;
                Playing = true;
            }

            void Update()
            {
                if (!Playing) return;
                t += Time.unscaledDeltaTime;
                float k = Mathf.Clamp01(t / Duration);
                float e = 1f - Mathf.Pow(1f - k, 3f);   // easeOutCubic
                CodexUI.ApplyPageOffset(Mathf.LerpUnclamped(From, To, e));
                if (k >= 1f)
                {
                    Playing = false;
                    CodexUI.ApplyPageOffset(To);
                }
            }
        }

        // 内容重建后的「补裁一次」：
        // CanvasUpdateRegistry.PerformUpdate 的顺序是【先 ClipperRegistry.Cull()（RectMask2D 在这里给各 CanvasRenderer
        // SetClipRect/EnableRectClipping）→ 再跑 Graphic.Rebuild（TMP 在这里重建网格/材质）】。
        // 刚被 FillPage 新建出来的 TMP 文字头一两帧正好赶上重建，本帧的矩形裁剪对它们不生效，
        // 于是翻页/开窗时会先看到新页文字整段露在窗体左右外侧，随后才被裁掉（用户报的「先露出来再滑进去」）。
        // 这里挂 Canvas.willRenderCanvases：订阅晚于 uGUI 与 TMP，回调在所有重建之后、真正渲染之前，
        // 每次 Kick 之后的几帧里重新强制 pagesClip 刷一遍裁剪，让该帧渲染时裁剪已经生效。
        internal sealed class ClipRefresher : MonoBehaviour
        {
            int framesLeft;   // 还需要补刷的帧数

            // 每次页面内容重建 / 翻页后调用；frames 为要覆盖的帧数
            public void Kick(int frames) { if (frames > framesLeft) framesLeft = frames; }

            void OnEnable() { Canvas.willRenderCanvases += OnWillRenderCanvases; }
            void OnDisable() { Canvas.willRenderCanvases -= OnWillRenderCanvases; framesLeft = 0; }

            void OnWillRenderCanvases()
            {
                if (framesLeft <= 0) return;
                framesLeft--;
                CodexUI.ForceClipNow();
            }
        }

        // 立刻强制 pagesClip 的 RectMask2D 对全部子级重刷一遍裁剪。
        // RectMask2D 平时只在裁剪矩形变化或 m_ForceClip 时才重新 SetClipRect；
        // AddClippable 会把 m_ForceClip 置 true（对已在集合里的对象重复调用也安全，只是立 flag），
        // 紧跟着同步 PerformClipping 就会立刻把裁剪重新下发到每个 CanvasRenderer。
        internal static void ForceClipNow()
        {
            if (PagesClip == null || Pages == null) return;
            var mask = PagesClip.GetComponent<RectMask2D>();
            if (mask == null) return;
            var anchor = FirstPageGraphic();
            if (anchor != null) mask.AddClippable(anchor);   // 重复 Add 已在集合里的对象是安全的，只为把 m_ForceClip 立起来
            mask.PerformClipping();
        }

        // 随便找一个页面里的 Graphic，配合 AddClippable 用来触发 RectMask2D 的强制重刷
        static MaskableGraphic FirstPageGraphic()
        {
            for (int i = 0; i < Pages.Length; i++)
            {
                var page = Pages[i];
                if (page == null || page.Content == null) continue;
                for (int c = 0; c < page.Content.childCount; c++)
                {
                    var g = page.Content.GetChild(c).GetComponentInChildren<MaskableGraphic>(true);
                    if (g != null) return g;
                }
            }
            return null;
        }

        // 局内准星补绘：游戏自己的准星是 ShootingCursor.cursorTransform，挂在游戏自己的 Canvas 上，会被图鉴（32760）和 ESC 暂停菜单盖住。
        // 做法：在一块常驻的独立 Overlay Canvas（EnsureCursorLayer 创建，sortingOrder 32767 最高）上放一个同精灵的 Image 副本，
        // LateUpdate 里每帧抄真准星的位置/旋转/尺寸/图片（只抄不接管），这样图鉴开着、ESC 暂停菜单开着时准星都画在最上面；
        // 离局 / 原准星隐藏时副本跟着隐藏。
        internal sealed class CursorGhost : MonoBehaviour
        {
            public RectTransform Target;
            public Image TargetImage;
            static readonly FieldInfo CursorTransformF = AccessTools.Field(typeof(ShootingCursor), "cursorTransform");
            RectTransform srcRt;
            Image srcImg;

            void LateUpdate()
            {
                try
                {
                    if (Target == null) return;
                    var sc = ShootingCursor.Instance;
                    var t = (sc != null && CursorTransformF != null) ? CursorTransformF.GetValue(sc) as RectTransform : null;
                    if (t == null || !t.gameObject.activeInHierarchy)
                    {
                        if (Target.gameObject.activeSelf) Target.gameObject.SetActive(false);
                        return;
                    }
                    if (!ReferenceEquals(t, srcRt))
                    {
                        srcRt = t;
                        srcImg = t.GetComponent<Image>();
                        if (srcImg == null) srcImg = t.GetComponentInChildren<Image>(true);
                    }
                    if (srcImg == null)
                    {
                        if (Target.gameObject.activeSelf) Target.gameObject.SetActive(false);
                        return;
                    }
                    if (!Target.gameObject.activeSelf) Target.gameObject.SetActive(true);

                    // 把真准星「在屏幕上实际画出来的像素几何」投影到本层：
                    // 真准星 Canvas/ShootingCursor/CursorImage 挂在 ScreenSpaceCamera 画布上（UICam，CanvasScaler scaleFactor=2.4，
                    // 画布矩形 800x450 → 1920x1080），那个画布 RectTransform 的缩放是 0；
                    // 以前直接抄 t.lossyScale 得到 0×0 的幽灵、抄 t.position 得到世界坐标 (-2.5,-4.5)，幽灵既零尺寸又不在准星位置上，
                    // 所以图鉴一开就把真准星遮住。这里改走屏幕像素：pivot 用 WorldToScreenPoint，宽高/旋转取两条边在屏幕上的像素长度与倾角，
                    // 再落到本层 Overlay 画布（无 CanvasScaler，1 单位 = 1 像素，世界坐标即屏幕像素）。
                    var srcCanvas = t.GetComponentInParent<Canvas>();
                    Camera cam = null;
                    if (srcCanvas != null && srcCanvas.renderMode != RenderMode.ScreenSpaceOverlay)
                        cam = srcCanvas.worldCamera != null ? srcCanvas.worldCamera : Camera.main;
                    Vector3 spPivot = RectTransformUtility.WorldToScreenPoint(cam, t.TransformPoint(Vector3.zero));   // RectTransform 本地原点 = pivot 点
                    Vector3 spMin = RectTransformUtility.WorldToScreenPoint(cam, t.TransformPoint(new Vector3(t.rect.xMin, t.rect.yMin, 0f)));
                    Vector3 spX = RectTransformUtility.WorldToScreenPoint(cam, t.TransformPoint(new Vector3(t.rect.xMax, t.rect.yMin, 0f)));
                    Vector3 spY = RectTransformUtility.WorldToScreenPoint(cam, t.TransformPoint(new Vector3(t.rect.xMin, t.rect.yMax, 0f)));
                    float w = (spX - spMin).magnitude;   // 屏幕像素宽
                    float h = (spY - spMin).magnitude;   // 屏幕像素高
                    float angle = Mathf.Atan2(spX.y - spMin.y, spX.x - spMin.x) * Mathf.Rad2Deg;   // 屏幕空间倾角
                    var parentRt = Target.parent as RectTransform;
                    Vector3 worldPos;
                    if (parentRt == null || w <= 0.01f || h <= 0.01f
                        || !RectTransformUtility.ScreenPointToWorldPointInRectangle(parentRt, spPivot, null, out worldPos))
                    {
                        if (Target.gameObject.activeSelf) Target.gameObject.SetActive(false);
                        return;
                    }
                    // pivot 沿用真准星的（旋转围绕同一个支点），尺寸/角度/位置都用屏幕像素结果
                    Target.pivot = t.pivot;
                    Target.sizeDelta = new Vector2(w, h);
                    Target.localEulerAngles = new Vector3(0f, 0f, angle);
                    Target.position = worldPos;

                    TargetImage.sprite = srcImg.sprite;
                    TargetImage.color = srcImg.color;
                    TargetImage.preserveAspect = srcImg.preserveAspect;
                    TargetImage.type = srcImg.type;
                    TargetImage.fillAmount = srcImg.fillAmount;
                }
                catch { }
            }
        }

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
                if (Visible) RefreshAll();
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
            title.text = "<b>升级图鉴</b>  <size=60%><color=#a8a29a>F1 开关 · 滚轮滚动 · ← → 翻页</color></size>";
            var closeBtn = MakeButton("close", win.transform, new Rect(W - 100, 6, 88, 36), "关闭", font: Font);
            closeBtn.onClick.AddListener(Toggle);
            var exportBtn = MakeButton("export", win.transform, new Rect(W - 212, 6, 104, 36), "导出MD", font: Font);
            exportBtn.onClick.AddListener(ExportMd);

            // 翻页条（顶栏中间）：上一页 / 页码 / 下一页；也可以按键盘 ← →
            float midX = W * 0.5f;
            var prevBtn = MakeButton("prevPage", win.transform, new Rect(midX - 170, 6, 104, 36), "◀ 上一页", font: Font);
            prevBtn.onClick.AddListener(PrevPage);
            PageLabel = MakeText("pageLabel", win.transform, Font, 18, new Rect(midX - 56, 6, 112, 36), TextAlignmentOptions.Center);
            PageLabel.text = "1 / 3";
            var nextBtn = MakeButton("nextPage", win.transform, new Rect(midX + 66, 6, 104, 36), "下一页 ▶", font: Font);
            nextBtn.onClick.AddListener(NextPage);

            // 翻页动画驱动器（挂在 Canvas 上，随窗口开关启停）
            Slider = CanvasGo.AddComponent<PageSlide>();
            // 渲染前补刷裁剪的回调器（同样挂在 Canvas 上，随窗口开关启停）
            Clipper = CanvasGo.AddComponent<ClipRefresher>();

            // 翻页裁剪区：顶 52 起、底留 12；里面横向并排三页，超出部分裁掉。
            // 注意：只在这里挂唯一一个 RectMask2D（整棵翻页区共用这一个裁剪器）；
            // 之前在每页 viewport 上还各挂了一个 RectMask2D（嵌套裁剪），翻页时文字被内层 mask 认领，
            // 外层 pagesClip 的 mask 裁不到它们，导致相邻页文字会先露在窗体左右两侧再滑进来。
            PageW = W - 16f;
            var clip = NewRect("pagesClip", win.transform, new Rect(8, 52, PageW, H - 64));
            clip.gameObject.AddComponent<RectMask2D>();
            PagesClip = clip;
            Pages = new CodexPage[3];
            for (int i = 0; i < Pages.Length; i++) Pages[i] = BuildPage(i, H - 64f);
            CurrentPage = 0;
            ApplyPageOffset(0f);

            // 准星补绘层不在这里建：它挂在独立的常驻 Canvas 上（见 EnsureCursorLayer），
            // 否则图鉴一关（比如按 ESC 开暂停菜单时）副本就跟着 CanvasGo 失活，准星会掉回暂停菜单下面。
        }

        // 常驻准星层：独立 Overlay Canvas + DontDestroyOnLoad，不随图鉴开关启停。
        // sortingOrder 32767 是最高值，压过游戏全部 UI（含 ESC 暂停菜单）和图鉴窗口（32760）。
        // 之前准星副本挂在 CanvasGo（图鉴窗口）底下，图鉴关着时整个 Canvas 失活，副本跟着消失，
        // 只剩游戏自己的准星，而它在游戏 UI 里排在 ESC 暂停菜单下面 → 看起来就是准星被暂停菜单盖住。
        internal static void EnsureCursorLayer()
        {
            if (CursorCanvasGo != null) return;
            CursorCanvasGo = new GameObject("LMaxCodexCursorLayer", typeof(Canvas));
            UnityEngine.Object.DontDestroyOnLoad(CursorCanvasGo);
            var cv = CursorCanvasGo.GetComponent<Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceOverlay;
            cv.sortingOrder = 32767;
            var ghostRt = NewRect("cursorGhost", CursorCanvasGo.transform, new Rect(0, 0, 32, 32));
            ghostRt.pivot = new Vector2(0.5f, 0.5f);
            var ghostImg = ghostRt.gameObject.AddComponent<Image>();
            ghostImg.raycastTarget = false;
            ghostRt.gameObject.SetActive(false);
            var ghost = CursorCanvasGo.AddComponent<CursorGhost>();
            ghost.Target = ghostRt;
            ghost.TargetImage = ghostImg;
        }

        // 造一页：root(ScrollRect) > viewport(透明接收层，不再挂 RectMask2D，裁剪统一交给外层 pagesClip) > content(行容器)
        static CodexPage BuildPage(int idx, float viewH)
        {
            var root = NewRect("page" + idx, PagesClip, new Rect(idx * PageW, 0, PageW, viewH));
            var viewport = NewRect("viewport", root, new Rect(0, 0, PageW, viewH));
            // 透明接收层：滚轮/拖拽只从「射线命中的 Graphic」往父级冒泡到 ScrollRect；
            // 之前这层没有 Graphic，命中落到窗体底板 winImg 上，事件到不了 ScrollRect，所以滚不动
            var vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = new Color(0f, 0f, 0f, 0f);
            vpImg.raycastTarget = true;

            // content：顶左锚，行由 FillPage 逐条铺（含图标），高度手填
            var content = NewRect("content", viewport, new Rect(0, 0, PageW, 0));
            var sr = root.gameObject.AddComponent<ScrollRect>();
            sr.viewport = viewport;
            sr.content = content;
            sr.vertical = true;
            sr.horizontal = false;
            sr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            sr.scrollSensitivity = 120f; // 滚轮一格 ≈ 两行（原来的 28 一格只挪半行，太钝）
            return new CodexPage { Root = root, Scroll = sr, Content = content, RowW = PageW - 8f };
        }

        // 把两页的横向位置按统一偏移摆好：page[i].x = i*PageW - offset
        internal static void ApplyPageOffset(float offset)
        {
            CurrentOffset = offset;
            if (Pages == null) return;
            for (int i = 0; i < Pages.Length; i++)
            {
                if (Pages[i] != null && Pages[i].Root != null)
                    Pages[i].Root.anchoredPosition = new Vector2(i * PageW - offset, 0f);
            }
        }

        internal static void PrevPage() { SwitchTo(CurrentPage - 1); }
        internal static void NextPage() { SwitchTo(CurrentPage + 1); }

        // 翻到指定页：刷新该页内容 + 横向滑过去
        internal static void SwitchTo(int idx)
        {
            if (Pages == null) return;
            idx = Mathf.Clamp(idx, 0, Pages.Length - 1);
            if (idx == CurrentPage) return;
            CurrentPage = idx;
            if (PageLabel != null) PageLabel.text = (CurrentPage + 1) + " / " + Pages.Length;
            FillPage(idx);
            float target = idx * PageW;
            if (Slider != null) Slider.Play(CurrentOffset, target);
            else ApplyPageOffset(target);
            // 新页文字刚建出来这几帧还没被 RectMask2D 真正裁上（见 ClipRefresher 注释），请它在渲染前补刷裁剪
            if (Clipper != null) Clipper.Kick(ClipKickFrames);
        }

        // 每次内容重建 / 开始翻页后，需要渲染前补刷裁剪的帧数（实测新建 TMP 文字约 2 帧后裁剪才稳定，留点余量）
        const int ClipKickFrames = 6;

        // 打开窗口时把两页都重铺一遍，并直接归位到当前页（不播翻页动画）
        static void RefreshAll()
        {
            if (Pages == null) return;
            // 关窗时如果翻页动画还没播完，先掐掉，避免下次开窗又从头滑一遍
            if (Slider != null) Slider.Playing = false;
            for (int i = 0; i < Pages.Length; i++) FillPage(i);
            if (PageLabel != null) PageLabel.text = (CurrentPage + 1) + " / " + Pages.Length;
            ApplyPageOffset(CurrentPage * PageW);
            // 刚铺出来的三页文字同样要补刷裁剪，避免开窗那几帧右侧关着的页漏字
            if (Clipper != null) Clipper.Kick(ClipKickFrames);
        }

        // 重铺某一页：先清空该页的 content，再按页号分派
        static void FillPage(int idx)
        {
            if (Pages == null || idx < 0 || idx >= Pages.Length) return;
            var page = Pages[idx];
            for (int i = page.Content.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(page.Content.GetChild(i).gameObject);

            float y = idx == 0 ? FillCodexPage(page, 8f) : idx == 1 ? FillSkillsPage(page, 8f) : FillExclusivePage(page, 8f);
            page.Content.sizeDelta = new Vector2(page.Content.sizeDelta.x, y + 8);
        }

        // 第 1 页：逐条目铺行，每行＝图标（Powerup.icon 直取）＋名称/前置/描述
        static float FillCodexPage(CodexPage page, float y)
        {
            if (ExportedNote != null)
            {
                y = AddTextRow(page, ExportedNote, y);
                ExportedNote = null;
            }
            y = AddTextRow(page, $"<size=140%><b>升 级 图 鉴</b></size>", y, 4f);
            y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 运行时实采</size>", y, 8f);
            y = AddTextRow(page, "<size=65%><color=#a8a29a>右侧两列（局内实时）：选择次数＝这一局选了几次 ｜ 叠层＝可叠层词条（业力/圣恩这类带计数器的）本局叠层数 + 距下次触发的计数（如 433/500）　　右侧翻页可看「本局技能」「角色专属」（← → 或顶栏按钮）</color></size>", y, 8f);
            if (!CodexData.PoolCached)
                y = AddTextRow(page, "<color=#f5d6c1>（通用池与恶魔池在你本会话第一次进局后自动补全；角色专属已就位）</color>", y, 8f);

            var entries = CodexData.Collect();
            string lastSource = null;
            foreach (var e in entries)
            {
                if (e.Powerup == null) continue;
                if (e.Source != lastSource)
                {
                    lastSource = e.Source;
                    y = AddTextRow(page, $"<color=#f5d6c1><b>◆ {e.Source}</b></color>", y, 12f);
                }
                y = AddEntryRow(page, e.Powerup, y);
            }
            if (entries.Count == 0)
                y = AddTextRow(page, "<color=#fd5161>未采集到词条（本场景无数据源）</color>", y, 8f);
            return y;
        }

        // 第 2 页（局内）：本局人物已获得的技能（PlayerPerks._equippedPerks 的活拷贝，按获得顺序），
        // 右侧两列沿用第 1 页：本局选择次数 + 可叠层词条的叠层数/距下次触发计数
        static float FillSkillsPage(CodexPage page, float y)
        {
            y = AddTextRow(page, $"<size=140%><b>本 局 技 能</b></size>", y, 4f);
            y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 2 页 · 本局人物已获得的技能</size>", y, 8f);
            y = AddTextRow(page, "<size=65%><color=#a8a29a>按获得顺序列出这一局已装备的技能（词条）；右侧同样显示本局选择次数、以及可叠层技能的叠层数与计数</color></size>", y, 8f);

            if (!CodexRun.InRun)
                return AddTextRow(page, "<color=#f5d6c1>当前不在战斗中：开局后这里会实时显示本局人物已获得的技能</color>", y, 8f);

            var pc = PlayerController.Instance;
            string charName = (pc != null && pc.loadedCharacter != null) ? pc.loadedCharacter.nameString : "?";
            var equipped = CodexStats.EquippedList();
            y = AddTextRow(page, $"<color=#f5d6c1><b>◆ 本局角色：{charName}</b></color>　<size=75%><color=#a8a29a>已获得 {equipped.Count} 个技能</color></size>", y, 10f);
            if (equipped.Count == 0)
                return AddTextRow(page, "<color=#a8a29a>这一局还没选过升级技能</color>", y, 8f);
            for (int i = 0; i < equipped.Count; i++)
                y = AddEntryRow(page, equipped[i], y);
            return y;
        }

        // 第 3 页：所有角色的专属词条（与第 1 页「角色专属」同源：CharacterData.exclusivePowerups）
        // + 角色特性描述（CharacterData.description，如夏娜「每次升级，有一次机会可以重置可选择的技能。」）。
        // 右侧两列沿用第 1 页：局内显示本局选择次数 + 可叠层词条的叠层/计数，不在局内显示 —。
        static float FillExclusivePage(CodexPage page, float y)
        {
            y = AddTextRow(page, $"<size=140%><b>角 色 专 属</b></size>", y, 4f);
            y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 3 页 · 角色特性 + 专属词条</size>", y, 8f);
            y = AddTextRow(page, "<size=65%><color=#a8a29a>每个角色：特性描述 + 该角色的专属词条（即第 1 页「角色专属」分组）；右侧同样显示本局选择次数、可叠层词条的叠层数与计数</color></size>", y, 8f);

            var characters = CodexData.AllCharacters;
            if (characters == null || characters.Count == 0)
                return AddTextRow(page, "<color=#f5d6c1>还没采到角色数据：在标题界面进过一次选人界面（或打开过一次图鉴）后会自动补全</color>", y, 8f);

            for (int i = 0; i < characters.Count; i++)
            {
                var ch = characters[i];
                if (ch == null) continue;
                string desc = FixSymbols(ch.description ?? "");
                y = AddTextRow(page, $"<color=#f5d6c1><b>◆ {ch.nameString}</b></color>　<size=80%><color=#e6dccb>特性：{desc}</color></size>", y, 8f);
                var pool = ch.exclusivePowerups != null ? ch.exclusivePowerups.powerupPool : null;
                if (pool == null || pool.Count == 0)
                {
                    y = AddTextRow(page, "<size=80%><color=#7a746c>（无专属词条）</color></size>", y, 12f);
                    continue;
                }
                for (int j = 0; j < pool.Count; j++)
                    y = AddEntryRow(page, pool[j], y);
            }
            return y;
        }

        static float AddTextRow(CodexPage page, string rich, float y, float gapAfter = 6f)
        {
            float rowW = page.RowW;
            var txt = MakeText("row", page.Content.transform, Font, 18, new Rect(4, y, rowW - 8, 10), TextAlignmentOptions.TopLeft);
            txt.text = rich;
            float h = Mathf.Max(24f, txt.preferredHeight + 6f);
            txt.rectTransform.sizeDelta = new Vector2(rowW - 8, h);
            return y + h + gapAfter;
        }

        static float AddEntryRow(CodexPage page, Powerup p, float y)
        {
            float rowW = page.RowW;
            var rowRt = NewRect("entry", page.Content.transform, new Rect(2, y, rowW, 10));
            // 图标槽：icon 为空也留位占行，行不塌
            var iconRt = NewRect("icon", rowRt.transform, new Rect(4, 4, 38, 38));
            var img = iconRt.gameObject.AddComponent<Image>();
            img.raycastTarget = false;
            if (p.icon != null) { img.sprite = p.icon; img.preserveAspect = true; }
            else img.color = new Color(1f, 1f, 1f, 0.06f);

            // 右侧两列（右对齐，局内实时）：A 本局选择次数 ｜ B 可叠层词条本局叠层数 + 距下次触发计数（如 433/500）
            const float colAW = 124f, colBW = 212f, colGap = 8f, padR = 8f;
            float xB = rowW - padR - colBW;
            float xA = xB - colGap - colAW;
            float tw = xA - 8f - 50f;

            var txt = MakeText("txt", rowRt.transform, Font, 18, new Rect(50, 2, tw, 10), TextAlignmentOptions.TopLeft);
            txt.text = FixSymbols(CodexData.EntryText(p));
            float h = Mathf.Max(50f, txt.preferredHeight + 12f);
            rowRt.sizeDelta = new Vector2(rowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);

            string key = CodexStats.KeyOf(p);
            bool inRun = CodexRun.InRun;
            int picks = inRun ? CodexRun.Count(key) : 0;
            var ta = MakeText("picks", rowRt.transform, Font, 17, new Rect(xA, 4, colAW, 24), TextAlignmentOptions.TopRight);
            if (!inRun) ta.text = "<color=#7a746c>选择次数 —</color>";
            else if (picks > 0) ta.text = $"<color=#f5d6c1>选择次数</color> {picks}";
            else ta.text = "<color=#7a746c>选择次数 0</color>";

            string counter = CodexStats.FindCounter(p);   // 池里资产上的计数永远是 0，只用来判定「带计数器的可叠层词条」+ 阈值
            if (counter != null)
            {
                int stacks = inRun ? CodexRun.Count(key) : 0;
                var tb = MakeText("stacks", rowRt.transform, Font, 17, new Rect(xB, 4, colBW, 24), TextAlignmentOptions.TopRight);
                if (!inRun) tb.text = "<color=#7a746c>叠层 —</color>";
                else if (stacks <= 0) tb.text = "<color=#7a746c>叠层 0</color>";
                else
                {
                    string live = null;
                    var eq = CodexStats.FindEquippedLive(key);
                    if (eq != null) live = CodexStats.FindCounter(eq);
                    if (string.IsNullOrEmpty(live)) live = counter;
                    tb.text = $"<color=#f5d6c1>叠层</color> {stacks}  <color=#9fe6a8>{live}</color>";
                }
            }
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
                if (Visible)
                {
                    FillPage(0);
                    if (Clipper != null) Clipper.Kick(ClipKickFrames);   // 重铺后同样补刷几帧裁剪
                }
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

    // 选词条计数：升级三选一 / 宝箱 / 恶魔交易 / 夏娜光环 / 三连发 都会走 PlayerPerks.Equip(Powerup)
    [HarmonyPatch(typeof(PlayerPerks), "Equip", new Type[] { typeof(Powerup) })]
    internal static class PickCounterPatch
    {
        static void Prefix(Powerup perk)
        {
            try { CodexRun.OnEquip(perk); }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] pick counter failed: " + e); }
        }
    }

    // 新一局：PlayerPerks.Start 重建 _equippedPerks，本局叠层计数清零
    [HarmonyPatch(typeof(PlayerPerks), "Start")]
    internal static class RunStartResetPatch
    {
        static void Postfix(PlayerPerks __instance)
        {
            try { CodexRun.BeginRun(__instance); }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] run reset failed: " + e); }
        }
    }

    // 进入选人界面时缓存全部角色数据（特性描述 + 专属词条），局内图鉴第 3 页靠这份缓存
    [HarmonyPatch(typeof(flanne.TitleScreen.CharacterSelectState), "Enter")]
    internal static class CharacterCachePatch
    {
        static void Postfix()
        {
            try
            {
                var chars = CodexData.CacheCharacters();
                Debug.Log("[LMaxCodex] character cache refreshed: " + chars.Count);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] character cache patch failed: " + e); }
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
