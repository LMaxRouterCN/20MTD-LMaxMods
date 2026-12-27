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
    [BepInPlugin(GUID, "LMax Codex", "1.5.0")]
    public class CodexPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.codex";
        public const string Version = "1.5.0";
        internal static CodexPlugin Instance;

        internal void Awake()
        {
            Instance = this;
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
            // 图鉴开着时：← → 横向翻页（第 1 页升级图鉴 / 第 2 页本局技能 / 第 3 页角色专属 / 第 4 页武器进化路线）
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
        // 数据版本号：只有数据真正变化才递增，缓存页面据此判断要不要重铺（避免每次开图鉴全量重建）
        internal static int PoolVersion;
        internal static int CharactersVersion;
        internal static int WeaponsVersion;
        internal static List<CharacterData> AllCharacters = new List<CharacterData>();   // 标题选人界面缓存，局内第 3 页用
        internal static List<GunData> AllWeapons = new List<GunData>();                 // 标题选枪界面缓存，第 4 页用
        static readonly FieldInfo CharacterMenuDataUIsF =
            AccessTools.Field(typeof(DataListMenu<CharacterData>), "dataUIs");
        static readonly FieldInfo GunMenuDataUIsF =
            AccessTools.Field(typeof(flanne.UI.GunMenu), "dataUIs");

        // 进局时由 PowerupGenerator.InitPowerupPool 调用；只有池引用变化才升版本，重开一局同一套池不会触发第 1 页重铺
        internal static void SetPools(PowerupPoolProfile main, PowerupPoolProfile devil)
        {
            if (ReferenceEquals(MainProfile, main) && ReferenceEquals(DevilProfile, devil)) return;
            MainProfile = main;
            DevilProfile = devil;
            PoolVersion++;
        }

        // 从标题场景 CharacterMenu 的活条目里缓存全部角色（CharacterData 自带 description 特性 + exclusivePowerups 专属词条）。
        // 局内 CharacterMenu 已随标题场景销毁，只能靠这份缓存；每次进选人界面 / 采图鉴时刷新一次。
        internal static List<CharacterData> CacheCharacters()
        {
            try
            {
                var cm = UnityEngine.Object.FindObjectOfType<flanne.UI.CharacterMenu>();
                if (cm != null && CharacterMenuDataUIsF != null)
                {
                    var dataUIs = CharacterMenuDataUIsF.GetValue(cm) as List<DataUI<CharacterData>>;
                    if (dataUIs != null)
                    {
                        var list = new List<CharacterData>();
                        foreach (var d in dataUIs)
                        {
                            var ch = d != null ? d.data : null;
                            if (ch == null || list.Contains(ch)) continue;
                            list.Add(ch);
                        }
                        // 内容没变就不换引用、不升版本，第 3 页缓存继续用
                        if (list.Count > 0 && !SameReferences(list, AllCharacters))
                        {
                            AllCharacters = list;
                            CharactersVersion++;
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] character cache failed: " + e); }
            return AllCharacters;
        }

        // 从标题场景 GunMenu 的活条目里按选枪菜单顺序缓存全部武器（含 LMaxWeapons 等模组追加的枪）。
        // 标题场景没有 GunMenu 时（局内）保留已有缓存；缓存为空时退回扫描已加载的 GunData 资产按资产名排序兜底。
        internal static List<GunData> CacheWeapons()
        {
            try
            {
                var gm = UnityEngine.Object.FindObjectOfType<flanne.UI.GunMenu>();
                if (gm != null && GunMenuDataUIsF != null)
                {
                    var dataUIs = GunMenuDataUIsF.GetValue(gm) as List<DataUI<GunData>>;
                    if (dataUIs != null)
                    {
                        var list = new List<GunData>();
                        foreach (var d in dataUIs)
                        {
                            var g = d != null ? d.data : null;
                            if (g == null || list.Contains(g)) continue;
                            list.Add(g);
                        }
                        if (list.Count > 0 && !SameReferences(list, AllWeapons))
                        {
                            AllWeapons = list;
                            WeaponsVersion++;
                        }
                    }
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] weapon cache failed: " + e); }

            if (AllWeapons.Count == 0)
            {
                try
                {
                    var found = new List<GunData>();
                    foreach (var g in Resources.FindObjectsOfTypeAll<GunData>())
                    {
                        if (g == null || g.gunEvolutions == null || g.gunEvolutions.Count == 0) continue;
                        if (!found.Contains(g)) found.Add(g);
                    }
                    if (found.Count > 0)
                    {
                        // 兜底顺序固定按资产名英文序，保证不同场景/多次打开顺序一致
                        found.Sort((a, b) => string.CompareOrdinal(a.name, b.name));
                        AllWeapons = found;
                        WeaponsVersion++;
                    }
                }
                catch (Exception e) { Debug.LogWarning("[LMaxCodex] weapon fallback cache failed: " + e); }
            }
            return AllWeapons;
        }

        static bool SameReferences<T>(List<T> a, List<T> b) where T : class
        {
            if (a == null || b == null || a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!ReferenceEquals(a[i], b[i])) return false;
            return true;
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
            // 角色专属词条只在第 3 页「角色专属」里展示，第 1 页不再重复列出
            return list;
        }

        // 富文本全文（图鉴正文）
        internal static string BuildText()
        {
            var sb = new StringBuilder();
            sb.AppendLine("<size=140%><b>升 级 图 鉴</b></size>");
            sb.AppendLine($"<size=70%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 运行时实采</size>");
            if (!PoolCached)
                sb.AppendLine("<color=#f5d6c1>（通用池与恶魔池将在你本会话第一次进局后自动补全）</color>");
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

        // 一次刷新里把「key → 已装备活拷贝」建成字典，避免每行都重新扫一遍 _equippedPerks + 反射 KeyOf（O(N²) 变 O(N)）
        internal static Dictionary<string, Powerup> BuildLiveMap(List<Powerup> equipped)
        {
            var map = new Dictionary<string, Powerup>();
            if (equipped == null) return map;
            for (int i = 0; i < equipped.Count; i++)
            {
                var p = equipped[i];
                if (p == null) continue;
                string key = KeyOf(p);
                if (!string.IsNullOrEmpty(key) && !map.ContainsKey(key)) map[key] = p;
            }
            return map;
        }
    }

    // 本局（单次运行，无尽模式也一样）的选词条次数：PlayerPerks.Equip(Powerup) 每调一次 +1
    // 不落盘——只服务「这一局」的实时查看；PlayerPerks.Start（新开一局）时清零
    internal static class CodexRun
    {
        static readonly Dictionary<string, int> counts = new Dictionary<string, int>();
        static PlayerPerks tracked;
        // 每一局唯一编号：PlayerPerks.Start / 换 PlayerPerks 实例时递增；技能页据此判断是不是新一局（同局只增量追加）
        internal static int Generation { get; private set; }

        internal static void BeginRun(PlayerPerks pp)
        {
            counts.Clear();
            tracked = pp;
            Generation++;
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

        // 批量刷新 UI 时先 Sync 一次，再逐行调用这个无同步版本（避免每行都走一遍 PlayerController.Instance / Sync）
        internal static int CountNoSync(string key)
        {
            int c;
            return key != null && counts.TryGetValue(key, out c) ? c : 0;
        }
    }

    // 一页图鉴：各自独立的 ScrollRect + content，横向并排放在同一个裁剪容器里
    // 每页内容构建一次后缓存（StaticVersion 记录对应的数据版本），开图鉴/翻页只复用，不销毁重建
    internal sealed class CodexPage
    {
        internal RectTransform Root;      // ScrollRect 所在（也负责横向位置：i*PageW - 偏移）
        internal ScrollRect Scroll;
        internal RectTransform Content;   // 行容器
        internal float RowW;
        internal bool HasContent;         // 是否已经铺过内容（StaticVersion=-1 也能和未构建区分）
        internal int StaticVersion = -1;  // 静态数据版本（第 1/3/4 页：池/角色/武器版本）
        internal float ContentY;          // 当前内容底部 y（增量追加新行时从这里继续铺）
        // 第 2 页「本局技能」的缓存/增量追加状态
        internal int SkillsRunGeneration = -1;   // 已铺内容对应的局（CodexRun.Generation；-1=不在局内）
        internal int SkillsBuiltCount;           // 已铺出来的已装备技能数量
        internal TMP_Text SkillsHeaderText;      // 「本局角色：… 已获得 N 个技能」这一行，数量变化时原地改字
        internal string SkillsCharName;
        internal GameObject SkillsEmptyNote;     // 「这一局还没选过升级技能」提示行（拿到第一个技能后隐藏）
        // 本页里所有带右侧计数的词条行（第 1/2/3 页共用），刷新时只改这两列文字
        internal readonly List<CodexRowView> Rows = new List<CodexRowView>();
    }

    // 词条行的动态计数视图：静态文本建一次，之后开图鉴/拿技能只更新「选择次数 / 叠层·计数」两列
    internal sealed class CodexRowView
    {
        internal Powerup Powerup;
        internal string Key;            // CodexStats.KeyOf 结果，构建时算一次
        internal string Counter;        // 带计数器词条的静态阈值（如 0/500）；没有计数器为 null
        internal TMP_Text PicksText;    // 选择次数列
        internal TMP_Text StacksText;   // 叠层·计数列（仅 Counter != null 时创建）
        internal bool LastInRun;        // 上次刷新时是否在局内
        internal int LastPicks = -1;    // 上次刷新的选择次数
        internal string LastLive;       // 上次刷新的实时计数文本
    }

    internal static class CodexUI
    {
        internal static GameObject CanvasGo;
        internal static GameObject CursorCanvasGo;   // 常驻准星层（独立 Overlay Canvas，不随图鉴开关）
        internal static CanvasGroup CanvasGroup;     // 隐藏预热时把整层透明度压 0 且屏蔽输入
        internal static CodexPage[] Pages;      // [0] 升级图鉴 ｜ [1] 本局技能 ｜ [2] 角色专属（特性 + 专属词条）｜ [3] 武器进化路线
        internal static RectTransform PagesClip;
        internal static TMP_Text PageLabel;
        internal static float PageW;
        internal static int CurrentPage;        // 0..3
        internal static float CurrentOffset;    // 当前横向偏移（= 当前页 * PageW，动画途中是中间值）
        internal static PageSlide Slider;
        internal static ClipRefresher Clipper;   // 内容重建后补刷裁剪的渲染前回调
        internal static TMP_FontAsset Font;
        internal static bool Visible;
        internal static string ExportedNote;
        // 横向翻页动画：把各页的 x 从 From 平滑（easeOutCubic）滑到 To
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
        // 刚被页面构建函数（EnsurePage 等）新建出来的 TMP 文字头一两帧正好赶上重建，本帧的矩形裁剪对它们不生效，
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
                if (Visible)
                {
                    // 恢复显示：预热时 CanvasGroup 被压成透明/屏蔽输入，这里全部恢复
                    if (CanvasGroup != null)
                    {
                        CanvasGroup.alpha = 1f;
                        CanvasGroup.interactable = true;
                        CanvasGroup.blocksRaycasts = true;
                    }
                    CanvasGo.SetActive(true);
                    // 只刷新当前页的动态计数（选择次数/叠层）；静态内容已缓存，不再每次开图鉴全量重建全部页面
                    if (Slider != null) Slider.Playing = false;
                    EnsurePage(CurrentPage);
                    UpdatePageRowStats(Pages[CurrentPage]);
                    if (PageLabel != null) PageLabel.text = (CurrentPage + 1) + " / " + Pages.Length;
                    ApplyPageOffset(CurrentPage * PageW);
                    if (Clipper != null) Clipper.Kick(ClipKickFrames);
                }
                else
                {
                    if (Slider != null) Slider.Playing = false;
                    CanvasGo.SetActive(false);
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] codex toggle failed: " + e); }
        }

        static void Build()
        {
            // 字体只在第一次建 Canvas 时取一次；Canvas 设为 DontDestroyOnLoad 后跨场景复用，不再进一次战斗重建整套 UI
            if (Font == null) Font = GetSceneFont();
            float sw = Screen.width, sh = Screen.height;
            float W = sw * 0.62f, H = sh * 0.88f;

            CanvasGo = new GameObject("LMaxCodexCanvas", typeof(Canvas), typeof(GraphicRaycaster));
            UnityEngine.Object.DontDestroyOnLoad(CanvasGo);   // 跨标题/战斗场景常驻，预热好的页面缓存一并保留
            var cv = CanvasGo.GetComponent<Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceOverlay;
            cv.sortingOrder = 32760; // 压过游戏所有 UI 层
            CanvasGroup = CanvasGo.AddComponent<CanvasGroup>();   // 隐藏预热用：alpha=0 + 屏蔽射线，用户看不到也点不到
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
            PageLabel.text = "1 / 4";
            var nextBtn = MakeButton("nextPage", win.transform, new Rect(midX + 66, 6, 104, 36), "下一页 ▶", font: Font);
            nextBtn.onClick.AddListener(NextPage);

            // 翻页动画驱动器（挂在 Canvas 上，随窗口开关启停）
            Slider = CanvasGo.AddComponent<PageSlide>();
            // 渲染前补刷裁剪的回调器（同样挂在 Canvas 上，随窗口开关启停）
            Clipper = CanvasGo.AddComponent<ClipRefresher>();

            // 翻页裁剪区：顶 52 起、底留 12；里面横向并排四页，超出部分裁掉。
            // 注意：只在这里挂唯一一个 RectMask2D（整棵翻页区共用这一个裁剪器）；
            // 之前在每页 viewport 上还各挂了一个 RectMask2D（嵌套裁剪），翻页时文字被内层 mask 认领，
            // 外层 pagesClip 的 mask 裁不到它们，导致相邻页文字会先露在窗体左右两侧再滑进来。
            PageW = W - 16f;
            var clip = NewRect("pagesClip", win.transform, new Rect(8, 52, PageW, H - 64));
            clip.gameObject.AddComponent<RectMask2D>();
            PagesClip = clip;
            Pages = new CodexPage[4];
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

            // content：顶左锚，行由各页构建函数（EnsurePage 分派）逐条铺（含图标），高度手填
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

        // 把四页的横向位置按统一偏移摆好：page[i].x = i*PageW - offset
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

        // 翻到指定页：确保该页内容已构建（命中缓存则 O(1)）+ 刷新右侧动态计数 + 横向滑过去
        internal static void SwitchTo(int idx)
        {
            if (Pages == null) return;
            idx = Mathf.Clamp(idx, 0, Pages.Length - 1);
            if (idx == CurrentPage) return;
            CurrentPage = idx;
            if (PageLabel != null) PageLabel.text = (CurrentPage + 1) + " / " + Pages.Length;
            EnsurePage(idx);
            UpdatePageRowStats(Pages[idx]);
            float target = idx * PageW;
            if (Slider != null) Slider.Play(CurrentOffset, target);
            else ApplyPageOffset(target);
            // 新页首次构建/重铺的 TMP 文字这几帧还没被 RectMask2D 真正裁上（见 ClipRefresher 注释），请它在渲染前补刷裁剪
            if (Clipper != null) Clipper.Kick(ClipKickFrames);
        }

        // 每次内容重建 / 开始翻页后，需要渲染前补刷裁剪的帧数（实测新建 TMP 文字约 2 帧后裁剪才稳定，留点余量）
        const int ClipKickFrames = 6;

        // ============ 页面缓存 / 隐藏预热 ============
        // 目标：开图鉴、翻页时不出现「销毁重建整页 TMP」的卡顿。
        // 做法：每页只构建一次，静态数据版本没变就直接复用；隐藏时把需要重铺的页面提前铺好（alpha=0 + 屏蔽输入）。
        // TMP 的 preferredHeight 走纯字体排版计算，不依赖 Canvas 是否可见；但为了让 Sprite/TMP 组件正常 OnEnable，
        // 预热时短暂激活 Canvas 并把 CanvasGroup 压成透明、不可交互，铺完立刻关掉。

        // 清空某一页的已建内容 + 所有缓存状态（只在数据版本变化/新一局/导出重铺时调用）
        static void ClearPage(CodexPage page)
        {
            for (int i = page.Content.childCount - 1; i >= 0; i--)
                UnityEngine.Object.Destroy(page.Content.GetChild(i).gameObject);
            page.Rows.Clear();
            page.HasContent = false;
            page.StaticVersion = -1;
            page.ContentY = 0f;
            page.SkillsRunGeneration = -1;
            page.SkillsBuiltCount = 0;
            page.SkillsHeaderText = null;
            page.SkillsCharName = null;
            page.SkillsEmptyNote = null;
            page.Content.sizeDelta = new Vector2(page.Content.sizeDelta.x, 0f);
        }

        static void SetPageContentHeight(CodexPage page, float y)
        {
            page.ContentY = y;
            page.Content.sizeDelta = new Vector2(page.Content.sizeDelta.x, y + 8f);
        }

        // 隐藏预热：把 Canvas 临时激活但整层透明 + 屏蔽输入，铺完恢复隐藏。
        // 如果当前本来就可见（用户正开着图鉴），直接原地构建，不做透明处理。
        static bool BeginHiddenWork()
        {
            if (CanvasGo == null || Pages == null || Visible) return false;
            if (CanvasGroup != null)
            {
                CanvasGroup.alpha = 0f;
                CanvasGroup.interactable = false;
                CanvasGroup.blocksRaycasts = false;
            }
            if (!CanvasGo.activeSelf) CanvasGo.SetActive(true);
            return true;
        }

        static void EndHiddenWork(bool activated)
        {
            if (!activated || Visible || CanvasGo == null) return;
            CanvasGo.SetActive(false);
        }

        // 在后台（图鉴关闭时）预热某一页；已经在缓存里的页面调用它只会做一次版本比较，几乎零开销
        internal static void PrewarmPageHidden(int idx)
        {
            try
            {
                if (CanvasGo == null || Pages == null || idx < 0 || idx >= Pages.Length) return;
                bool activated = BeginHiddenWork();
                try
                {
                    EnsurePage(idx);
                    UpdatePageRowStats(Pages[idx]);
                    // 用户正开着图鉴且这一页刚追加/重铺了 TMP：补刷几帧裁剪，避免新文字短暂越过翻页裁剪区
                    if (Visible && Clipper != null) Clipper.Kick(ClipKickFrames);
                }
                finally { EndHiddenWork(activated); }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] prewarm page " + idx + " failed: " + e); }
        }

        // 确保某一页内容与当前数据版本一致（缓存复用 / 失效重铺）
        static void EnsurePage(int idx)
        {
            if (Pages == null || idx < 0 || idx >= Pages.Length) return;
            var page = Pages[idx];
            if (idx == 0)
            {
                // 第 1 页：只包含通用池 + 恶魔交易（角色专属统一在第 3 页）；导出提示出现时也需要重铺一次
                bool needRebuild = !page.HasContent || page.StaticVersion != CodexData.PoolVersion || ExportedNote != null;
                if (!needRebuild) return;
                ClearPage(page);
                float y = FillCodexPage(page, 8f);
                SetPageContentHeight(page, y);
                page.StaticVersion = CodexData.PoolVersion;
                page.HasContent = true;
            }
            else if (idx == 1)
            {
                EnsureSkillsPage(page);
            }
            else if (idx == 2)
            {
                // 第 3 页：角色特性 + 专属词条（静态，角色缓存变化才重铺）
                int ver = CodexData.CharactersVersion;
                if (page.HasContent && page.StaticVersion == ver) return;
                ClearPage(page);
                float y = FillExclusivePage(page, 8f);
                SetPageContentHeight(page, y);
                page.StaticVersion = ver;
                page.HasContent = true;
            }
            else
            {
                // 第 4 页：全部武器的进化路线（静态，武器缓存变化才重铺）
                if (CodexData.AllWeapons == null || CodexData.AllWeapons.Count == 0) CodexData.CacheWeapons();
                int ver = CodexData.WeaponsVersion;
                if (page.HasContent && page.StaticVersion == ver) return;
                ClearPage(page);
                float y = FillWeaponsPage(page, 8f);
                SetPageContentHeight(page, y);
                page.StaticVersion = ver;
                page.HasContent = true;
            }
        }

        // 标题主菜单按钮注入完成后调用：建立常驻 Canvas 并逐帧预热各页（把构建耗时挪到玩家看菜单时，打开图鉴瞬间无感）
        internal static void OnTitleMenuReady()
        {
            try
            {
                if (CanvasGo == null) Build();
                CodexData.CacheCharacters();
                CodexData.CacheWeapons();
                if (CodexPlugin.Instance != null) CodexPlugin.Instance.StartCoroutine(PrewarmAllRoutine());
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] title prewarm setup failed: " + e); }
        }

        // 每帧只预铺一页，避免同一帧连续构建多页造成掉帧
        static System.Collections.IEnumerator PrewarmAllRoutine()
        {
            for (int i = 0; i < Pages.Length; i++)
            {
                PrewarmPageHidden(i);
                yield return null;
            }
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
            y = AddTextRow(page, "<size=65%><color=#a8a29a>右侧两列（局内实时）：选择次数＝这一局选了几次 ｜ 叠层＝可叠层词条（业力/圣恩这类带计数器的）本局叠层数 + 距下次触发的计数（如 433/500）　　右侧翻页可看「本局技能」「角色专属」「武器进化路线」（← → 或顶栏按钮）</color></size>", y, 8f);
            if (!CodexData.PoolCached)
                y = AddTextRow(page, "<color=#f5d6c1>（通用池与恶魔池在你本会话第一次进局后自动补全）</color>", y, 8f);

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
        // 右侧两列沿用第 1 页：本局选择次数 + 可叠层词条的叠层数/距下次触发计数。
        // 性能：同一局内页面只建一次，每拿一个新技能由 Equip 后置补丁触发「只追加新行」；新开一局/换了本局角色才整页重铺。
        static void EnsureSkillsPage(CodexPage page)
        {
            CodexRun.Sync();
            bool inRun = CodexRun.InRun;
            int gen = inRun ? CodexRun.Generation : -1;
            List<Powerup> equipped = inRun ? CodexStats.EquippedList() : null;
            var pc = PlayerController.Instance;
            string charName = (inRun && pc != null && pc.loadedCharacter != null) ? pc.loadedCharacter.nameString : "?";
            bool needRebuild = !page.HasContent
                || page.SkillsRunGeneration != gen
                || (inRun && (equipped.Count < page.SkillsBuiltCount || page.SkillsCharName != charName));
            if (needRebuild)
            {
                ClearPage(page);
                page.HasContent = true;
                page.SkillsRunGeneration = gen;
                page.SkillsBuiltCount = 0;
                float y = FillSkillsHeader(page, inRun, charName);
                if (inRun)
                {
                    if (equipped.Count == 0)
                    {
                        TMP_Text emptyTmp;
                        y = AddTextRow(page, "<color=#a8a29a>这一局还没选过升级技能</color>", y, 8f, out emptyTmp);
                        page.SkillsEmptyNote = emptyTmp != null ? emptyTmp.gameObject : null;
                    }
                    else
                    {
                        y = AppendSkillsRows(page, equipped, 0, y);
                        page.SkillsBuiltCount = equipped.Count;
                        UpdateSkillsHeaderCount(page);
                    }
                }
                SetPageContentHeight(page, y);
                UpdatePageRowStats(page);
                return;
            }
            if (!inRun) return;
            if (equipped.Count > page.SkillsBuiltCount)
            {
                // 同一局：列表只会在末尾追加（Equip 一次加一个不重复的技能拷贝），只从上次铺到的位置继续增量追加
                if (page.SkillsBuiltCount == 0 && page.SkillsEmptyNote != null) page.SkillsEmptyNote.SetActive(false);
                float y = AppendSkillsRows(page, equipped, page.SkillsBuiltCount, page.ContentY);
                page.SkillsBuiltCount = equipped.Count;
                SetPageContentHeight(page, y);
                UpdateSkillsHeaderCount(page);
                UpdatePageRowStats(page);
            }
        }

        static float FillSkillsHeader(CodexPage page, bool inRun, string charName)
        {
            page.SkillsHeaderText = null;
            page.SkillsEmptyNote = null;
            page.SkillsCharName = charName;
            float y = 8f;
            y = AddTextRow(page, $"<size=140%><b>本 局 技 能</b></size>", y, 4f);
            y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 2 页 · 本局人物已获得的技能</size>", y, 8f);
            y = AddTextRow(page, "<size=65%><color=#a8a29a>按获得顺序列出这一局已装备的技能（词条）；右侧同样显示本局选择次数、以及可叠层技能的叠层数与计数</color></size>", y, 8f);
            if (!inRun)
                return AddTextRow(page, "<color=#f5d6c1>当前不在战斗中：开局后这里会实时显示本局人物已获得的技能</color>", y, 8f);
            TMP_Text header;
            y = AddTextRow(page, SkillsHeaderRich(charName, 0), y, 10f, out header);
            page.SkillsHeaderText = header;
            return y;
        }

        static string SkillsHeaderRich(string charName, int count)
        {
            return $"<color=#f5d6c1><b>◆ 本局角色：{charName}</b></color>　<size=75%><color=#a8a29a>已获得 {count} 个技能</color></size>";
        }

        // 拿到新技能后数量变化：只改标题那一行的文字，不重建整页
        static void UpdateSkillsHeaderCount(CodexPage page)
        {
            if (page.SkillsHeaderText == null) return;
            string wanted = SkillsHeaderRich(page.SkillsCharName ?? "?", page.SkillsBuiltCount);
            if (page.SkillsHeaderText.text != wanted) page.SkillsHeaderText.text = wanted;
        }

        static float AppendSkillsRows(CodexPage page, List<Powerup> equipped, int start, float y)
        {
            for (int i = start; i < equipped.Count; i++)
                y = AddEntryRow(page, equipped[i], y);
            return y;
        }

        // 第 3 页：所有角色的专属词条（CharacterData.exclusivePowerups；第 1 页已不再重复列出）
        // + 角色特性描述（CharacterData.description，如夏娜「每次升级，有一次机会可以重置可选择的技能。」）。
        // 右侧两列沿用第 1 页：局内显示本局选择次数 + 可叠层词条的叠层/计数，不在局内显示 —。
        static float FillExclusivePage(CodexPage page, float y)
        {
            y = AddTextRow(page, $"<size=140%><b>角 色 专 属</b></size>", y, 4f);
            y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 3 页 · 角色特性 + 专属词条</size>", y, 8f);
            y = AddTextRow(page, "<size=65%><color=#a8a29a>每个角色：特性描述 + 该角色的专属词条（全部角色专属统一在此页列出）；右侧同样显示本局选择次数、可叠层词条的叠层数与计数</color></size>", y, 8f);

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

        // 第 4 页：全部武器（基础武器 → 20 级三选一的进化分支）的进化路线。
        // 数据来源：CodexData.AllWeapons（标题选枪界面 GunMenu 顺序，含 LMaxWeapons 等模组追加的枪）。
        // 每把基础武器：图标 + 名称 + 基础数值 + 描述；下面缩进铺它的全部 GunEvolution（图标 + 名称 + 进化效果）。
        // 静态页面：只构建一次并缓存，武器缓存变化才重铺。
        static float FillWeaponsPage(CodexPage page, float y)
        {
            var weapons = CodexData.AllWeapons;
            int evoTotal = 0;
            if (weapons != null)
            {
                for (int i = 0; i < weapons.Count; i++)
                {
                    var g = weapons[i];
                    if (g == null || g.gunEvolutions == null) continue;
                    for (int j = 0; j < g.gunEvolutions.Count; j++)
                        if (g.gunEvolutions[j] != null) evoTotal++;
                }
            }
            y = AddTextRow(page, $"<size=140%><b>武 器 进 化 路 线</b></size>", y, 4f);
            y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 4 页 · 全部武器与进化分支</size>", y, 8f);
            if (weapons == null || weapons.Count == 0)
                return AddTextRow(page, "<color=#f5d6c1>还没采到武器数据：在标题界面进过一次选枪界面（或打开过一次图鉴）后会自动补全</color>", y, 8f);

            y = AddTextRow(page, $"<size=72%><color=#a8a29a>共 {weapons.Count} 把武器 · {evoTotal} 条进化路线｜武器升到 20 级时从该武器的进化分支里三选一；缩进行就是它的进化选项</color></size>", y, 10f);
            for (int i = 0; i < weapons.Count; i++)
            {
                var gun = weapons[i];
                if (gun == null) continue;
                y = AddWeaponBaseRow(page, gun, y);
                float branchTop = y;
                var evos = gun.gunEvolutions;
                int evoCount = 0;
                if (evos != null && evos.Count > 0)
                {
                    for (int j = 0; j < evos.Count; j++)
                    {
                        if (evos[j] == null) continue;
                        y = AddEvolutionRow(page, gun, evos[j], y);
                        evoCount++;
                    }
                }
                if (evoCount == 0)
                    y = AddTextRow(page, "　　<size=80%><color=#7a746c>（暂无进化路线）</color></size>", y, 8f);
                else
                    AddBranchLine(page, branchTop - 2f, y + 2f);   // 左侧细竖线把基础武器和它的进化分支连成树
                y += 10f;
            }
            return y;
        }

        // 基础武器行：图标 + 名称 + 一行基础数值 + 游戏内武器描述
        static float AddWeaponBaseRow(CodexPage page, GunData gun, float y)
        {
            float rowW = page.RowW;
            var rowRt = NewRect("weapon", page.Content.transform, new Rect(2, y, rowW, 10));
            var iconRt = NewRect("icon", rowRt.transform, new Rect(4, 4, 42, 42));
            var img = iconRt.gameObject.AddComponent<Image>();
            img.raycastTarget = false;
            if (gun.icon != null) { img.sprite = gun.icon; img.preserveAspect = true; }
            else img.color = new Color(1f, 1f, 1f, 0.06f);

            string name = "";
            string desc = "";
            try { name = FixSymbols(gun.nameString ?? gun.name); } catch { name = gun.name; }
            try { desc = FixSymbols(gun.description ?? ""); } catch { }
            string body = $"<color=#f5d6c1><b>◆ {name}</b></color>\n<size=72%><color=#a8a29a>{WeaponStatsLine(gun)}</color></size>";
            if (!string.IsNullOrEmpty(desc)) body += $"\n<size=80%><color=#d8d0c4>{desc}</color></size>";

            float tw = rowW - 54f - 6f;
            var txt = MakeText("txt", rowRt.transform, Font, 18, new Rect(54, 2, tw, 10), TextAlignmentOptions.TopLeft);
            txt.text = body;
            float h = Mathf.Max(54f, txt.preferredHeight + 12f);
            rowRt.sizeDelta = new Vector2(rowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);
            return y + h + 4f;
        }

        // 武器基础数值一行摘要（跳过对理解无意义的默认值，如单发弹丸、无限穿透 999）
        static string WeaponStatsLine(GunData g)
        {
            var sb = new StringBuilder();
            sb.Append("伤害 ").Append(g.damage.ToString("0.##"));
            if (g.shotCooldown > 0f) sb.Append(" ｜ 间隔 ").Append(g.shotCooldown.ToString("0.##")).Append(" 秒");
            sb.Append(" ｜ 弹匣 ").Append(g.maxAmmo);
            if (g.reloadDuration > 0f) sb.Append(" ｜ 装填 ").Append(g.reloadDuration.ToString("0.##")).Append(" 秒");
            if (g.numOfProjectiles > 1) sb.Append(" ｜ 弹丸 ").Append(g.numOfProjectiles);
            if (g.piercing > 0 && g.piercing < 100) sb.Append(" ｜ 穿透 ").Append(g.piercing);
            if (g.projectileSpeed > 0f) sb.Append(" ｜ 弹速 ").Append(g.projectileSpeed.ToString("0.##"));
            return sb.ToString();
        }

        // 进化分支行：缩进 + 小图标 + 进化名 + 进化效果描述
        static float AddEvolutionRow(CodexPage page, GunData baseGun, GunEvolution evo, float y)
        {
            float rowW = page.RowW - 26f;   // 缩进 26px，左边缘给树状竖线留位置
            var rowRt = NewRect("evolution", page.Content.transform, new Rect(2 + 26f, y, rowW, 10));
            var iconRt = NewRect("icon", rowRt.transform, new Rect(4, 5, 30, 30));
            var img = iconRt.gameObject.AddComponent<Image>();
            img.raycastTarget = false;
            Sprite icon = evo.icon != null ? evo.icon : (baseGun != null ? baseGun.icon : null);
            if (icon != null) { img.sprite = icon; img.preserveAspect = true; }
            else img.color = new Color(1f, 1f, 1f, 0.06f);

            string evoName = "";
            string desc = "";
            try { evoName = FixSymbols(evo.nameString ?? evo.name); } catch { evoName = evo.name; }
            try { desc = FixSymbols(evo.description ?? ""); } catch { }
            string title = $"<color=#f5d6c1><b>{evoName}</b></color>";
            // 注：GunEvolution.gunData 在原版数据里指向的是「所属基础武器」（如左轮手枪的三个进化都指向左轮手枪），
            // 并不是进化后的新枪体；之前在这里追加「→ 枪体名」会显示成「暴击之威 → 左轮手枪」造成误解，已去掉。
            string body = title + (string.IsNullOrEmpty(desc) ? "" : $"\n<size=85%>{desc}</size>");

            float tw = rowW - 40f - 6f;
            var txt = MakeText("txt", rowRt.transform, Font, 17, new Rect(40, 2, tw, 10), TextAlignmentOptions.TopLeft);
            txt.text = body;
            float h = Mathf.Max(40f, txt.preferredHeight + 10f);
            rowRt.sizeDelta = new Vector2(rowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);
            return y + h + 4f;
        }

        // 树状连接线：一条 2px 宽的竖线，从基础武器行下方串起它所有进化分支
        static void AddBranchLine(CodexPage page, float yTop, float yBottom)
        {
            if (yBottom <= yTop + 2f) return;
            var lineRt = NewRect("branchLine", page.Content.transform, new Rect(2 + 16f, yTop, 2f, yBottom - yTop));
            var lineImg = lineRt.gameObject.AddComponent<Image>();
            lineImg.color = new Color(0.62f, 0.52f, 0.40f, 0.42f);
            lineImg.raycastTarget = false;
        }

        static float AddTextRow(CodexPage page, string rich, float y, float gapAfter = 6f)
        {
            TMP_Text _;
            return AddTextRow(page, rich, y, gapAfter, out _);
        }

        // 与上面同义，额外把新建的 TMP 文本引用交出去（第 2 页标题行数量变化时原地改字用）
        static float AddTextRow(CodexPage page, string rich, float y, float gapAfter, out TMP_Text txt)
        {
            float rowW = page.RowW;
            txt = MakeText("row", page.Content.transform, Font, 18, new Rect(4, y, rowW - 8, 10), TextAlignmentOptions.TopLeft);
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

            // 动态计数的两列先建空文本，页面整体构建完后由 UpdatePageRowStats 统一填一次；
            // 行视图缓存 key / 静态阈值 / 文本引用，之后开图鉴只改这两列文字，不重建整行
            var ta = MakeText("picks", rowRt.transform, Font, 17, new Rect(xA, 4, colAW, 24), TextAlignmentOptions.TopRight);
            string key = CodexStats.KeyOf(p);
            string counter = CodexStats.FindCounter(p);   // 池里资产上的计数永远是 0，只用来判定「带计数器的可叠层词条」+ 阈值
            TMP_Text tb = null;
            if (counter != null)
                tb = MakeText("stacks", rowRt.transform, Font, 17, new Rect(xB, 4, colBW, 24), TextAlignmentOptions.TopRight);

            page.Rows.Add(new CodexRowView
            {
                Powerup = p,
                Key = key,
                Counter = counter,
                PicksText = ta,
                StacksText = tb,
                LastInRun = false,
                LastPicks = -1,
                LastLive = null,
            });
            return y + h + 6f;
        }

        // 刷新一页所有词条行的右侧动态两列（选择次数 / 叠层·计数）。
        // 只改文字、不动布局/不新建对象；每帧只应在开图鉴、翻页、拿到新技能后调用。
        static void UpdatePageRowStats(CodexPage page)
        {
            if (page == null || page.Rows.Count == 0) return;
            CodexRun.Sync();
            bool inRun = CodexRun.InRun;
            Dictionary<string, Powerup> liveMap = null;
            if (inRun)
            {
                // 只有「已选过且带计数器」的词条才需要实时计数，按需建一次 key→活拷贝 字典
                for (int i = 0; i < page.Rows.Count; i++)
                {
                    var row = page.Rows[i];
                    if (row.Counter != null && CodexRun.CountNoSync(row.Key) > 0)
                    {
                        liveMap = CodexStats.BuildLiveMap(CodexStats.EquippedList());
                        break;
                    }
                }
            }
            for (int i = 0; i < page.Rows.Count; i++)
            {
                var row = page.Rows[i];
                int picks = inRun ? CodexRun.CountNoSync(row.Key) : 0;
                string live = null;
                if (inRun && row.Counter != null && picks > 0)
                {
                    Powerup eq = null;
                    if (liveMap != null && row.Key != null) liveMap.TryGetValue(row.Key, out eq);
                    if (eq != null) live = CodexStats.FindCounter(eq);
                    if (string.IsNullOrEmpty(live)) live = row.Counter;
                }
                ApplyRowStats(row, inRun, picks, live);
            }
        }

        // 单行动态文字：只有值发生变化才重新拼字符串/赋 text（TMP 赋相同文本也会走一遍解析）
        static void ApplyRowStats(CodexRowView row, bool inRun, int picks, string live)
        {
            bool changed = row.LastInRun != inRun || row.LastPicks != picks || row.LastLive != live;
            if (!changed) return;

            if (row.PicksText != null)
            {
                string s = !inRun ? "<color=#7a746c>选择次数 —</color>"
                    : picks > 0 ? $"<color=#f5d6c1>选择次数</color> {picks}"
                    : "<color=#7a746c>选择次数 0</color>";
                if (row.PicksText.text != s) row.PicksText.text = s;
            }
            if (row.Counter != null && row.StacksText != null)
            {
                string s;
                if (!inRun) s = "<color=#7a746c>叠层 —</color>";
                else if (picks <= 0) s = "<color=#7a746c>叠层 0</color>";
                else s = $"<color=#f5d6c1>叠层</color> {picks}  <color=#9fe6a8>{live}</color>";
                if (row.StacksText.text != s) row.StacksText.text = s;
            }
            row.LastInRun = inRun;
            row.LastPicks = picks;
            row.LastLive = live;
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
                // 导出提示只在第 1 页显示：只让第 1 页失效（ExportedNote != null 时 EnsurePage(0) 会重铺）
                if (Visible && CurrentPage == 0)
                {
                    EnsurePage(0);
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

        // Equip 后置：此时 _equippedPerks 已经加进技能拷贝；让第 2 页「本局技能」只增量追加新行（隐藏时后台铺好）
        static void Postfix()
        {
            try
            {
                if (CodexUI.CanvasGo != null) CodexUI.PrewarmPageHidden(1);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] skills page incremental update failed: " + e); }
        }
    }

    // 新一局：PlayerPerks.Start 重建 _equippedPerks，本局叠层计数清零
    [HarmonyPatch(typeof(PlayerPerks), "Start")]
    internal static class RunStartResetPatch
    {
        static void Postfix(PlayerPerks __instance)
        {
            try
            {
                CodexRun.BeginRun(__instance);
                // 新一局把第 2 页重置成空技能表（隐藏预热；之后每拿一个技能只追加一行）
                if (CodexUI.CanvasGo != null) CodexUI.PrewarmPageHidden(1);
            }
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
                if (CodexUI.CanvasGo != null) CodexUI.PrewarmPageHidden(2);
                Debug.Log("[LMaxCodex] character cache refreshed: " + chars.Count);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] character cache patch failed: " + e); }
        }
    }

    // 进入选枪界面时缓存全部武器（含模组追加的枪），第 4 页「武器进化路线」靠这份缓存
    [HarmonyPatch(typeof(flanne.TitleScreen.GunSelectState), "Enter")]
    internal static class WeaponCachePatch
    {
        static void Postfix()
        {
            try
            {
                var guns = CodexData.CacheWeapons();
                if (CodexUI.CanvasGo != null) CodexUI.PrewarmPageHidden(3);
                Debug.Log("[LMaxCodex] weapon cache refreshed: " + guns.Count);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] weapon cache patch failed: " + e); }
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
                // SetPools 内部只在池引用真正变化时升版本；随后隐藏预热第 1 页，首次打开图鉴就不用现铺 124 行
                CodexData.SetPools(f1.GetValue(gen) as PowerupPoolProfile, f2.GetValue(gen) as PowerupPoolProfile);
                if (CodexUI.CanvasGo != null) CodexUI.PrewarmPageHidden(0);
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
                // 建立常驻图鉴 Canvas 并逐帧隐藏预热全部页面：把首次构建开销挪到菜单待机时，按 F1/点按钮不再卡一下
                CodexUI.OnTitleMenuReady();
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
