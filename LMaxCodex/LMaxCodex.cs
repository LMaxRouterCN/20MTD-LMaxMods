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
    [BepInPlugin(GUID, "LMax Codex", "1.6.0")]
    public class CodexPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.codex";
        public const string Version = "1.6.0";
        internal static CodexPlugin Instance;

        internal void Awake()
        {
            Instance = this;
            new Harmony(GUID).PatchAll();
            CodexUI.EnsureCursorLayer();   // 常驻准星层：不随图鉴开关，始终压在最上层（含 ESC 暂停菜单）
            Logger.LogMessage("[LMaxCodex] Awake — 升级图鉴/怪物图鉴 armed");
        }

        internal void Update()
        {
            // 游戏构建层关闭了旧输入管理器（disableOldInputManagerSupport），必须走新 Input System
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (kb == null) return;
            if (kb.f1Key.wasPressedThisFrame)
            {
                // F1 在放大窗口打开时也直接收起整个图鉴（先把弹窗状态归零，避免下次打开残留）
                if (CodexUI.PopupShowing) CodexUI.ClosePopup(true);
                CodexUI.Toggle();
            }
            // 图鉴开着时：放大窗口优先吃掉 ESC（关闭弹窗）并屏蔽翻页；否则 ← → 横向翻页
            if (CodexUI.Visible)
            {
                if (CodexUI.PopupShowing)
                {
                    if (kb.escapeKey.wasPressedThisFrame) CodexUI.ClosePopup();
                    return;
                }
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
        internal static int MonstersVersion;   // 怪物图鉴数据版本（CodexMonsters.Cache 刷新时递增，第 5 页据此重建）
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
        internal static CodexPage[] Pages;      // [0] 升级图鉴 ｜ [1] 本局技能 ｜ [2] 角色专属（特性 + 专属词条）｜ [3] 武器进化路线 ｜ [4] 怪物图鉴
        internal static RectTransform PagesClip;
        internal static TMP_Text PageLabel;
        internal static float PageW;
        internal static int CurrentPage;        // 0..4
        internal const int MonsterPageIndex = 4;   // 第 5 页（0 基索引 4）= 怪物图鉴，主菜单/暂停菜单的「怪物图鉴」按钮直达这一页
        internal static float CurrentOffset;    // 当前横向偏移（= 当前页 * PageW，动画途中是中间值）
        internal static PageSlide Slider;
        internal static ClipRefresher Clipper;   // 内容重建后补刷裁剪的渲染前回调
        internal static TMP_FontAsset Font;
        internal static bool Visible;
        internal static string ExportedNote;
        // 全图鉴统一字号（所有页面/按钮/顶栏各比 1.5.x/1.6.0 初版大一号；改这里即全部同步生效）
        internal const int FontSizeTitle = 31;        // 顶栏「LMax 图鉴」（原 30）
        internal const int FontSizeButton = 19;       // 顶栏按钮（原 18）
        internal const int FontSizePageLabel = 19;    // 页码（原 18）
        internal const int FontSizeBody = 19;         // 行正文 / 普通文本行（原 18）
        internal const int FontSizeEvolution = 18;    // 武器进化行（原 17）
        internal const int FontSizeEntrySub = 18;     // 词条行右侧计数两列（原 17）
        internal const int FontSizePopupTitle = 27;   // 放大窗口标题
        internal const int FontSizePopupDetail = 27;  // 放大窗口详情正文（相对普通行 19 明显大一档）
        internal const int FontSizePopupImageTitle = 23; // 图像放大窗口标题
        // 双击弹出的独立放大窗口（详情/图像共用同一扇窗体；再按模式切换内部内容）
        internal static GameObject PopupGo;
        internal static RectTransform PopupPanel;
        internal static RectTransform PopupInner;
        internal static RectTransform PopupSep;
        internal static float PopupPanelW, PopupPanelMaxH;
        internal static CanvasGroup PopupGroup;
        internal static PopupAnim PopupAnimator;
        internal static RectTransform PopupBody;
        internal static float PopupBodyW, PopupBodyH;
        internal static GameObject PopupDetailRoot;
        internal static RectTransform PopupDetailVp;
        internal static ScrollRect PopupDetailScroll;
        internal static RectTransform PopupDetailContent;
        internal static TMP_Text PopupDetailText;
        internal static GameObject PopupImageRoot;
        internal static Image PopupImage;
        internal static RectTransform PopupImageRt;
        internal static TMP_Text PopupTitleText;
        internal static bool PopupShowing;   // 逻辑上是否处于放大窗口打开状态（关闭动画中也可能为 false）
        // 后台增量预热调度：标题/菜单待机时每帧只铺一行，避免整页同步构建阻塞主线程
        static UnityEngine.Coroutine PrewarmCo;
        static CodexPage PrewarmPartial;   // 正在增量构建中的页；用户中途打开图鉴时要清掉这半页
        static bool PrewarmDirty;          // 调度器运行期间又收到缓存刷新请求
        // 一页的增量构建计划：Steps 里每个 Action 只建一行（一帧只执行一个），Finish 收尾写内容高度
        sealed class PrewarmPlan
        {
            internal readonly List<System.Action> Steps = new List<System.Action>();
            internal System.Action Finish;
        }
        // 武器页单把武器的跨步骤状态（基础行执行后才知道分支树的竖线起点）
        sealed class WeaponPlanState
        {
            internal float BranchTop;
            internal int EvoCount;
        }
        // 怪物图鉴图标缓存：嵌入资源 → Sprite，整局只加载一次（24 张像素小图，占内存极小）
        static readonly Dictionary<string, Sprite> MonsterIcons = new Dictionary<string, Sprite>();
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
                    // 关掉可能残留的放大窗口（正常关闭时已收起，这里兜底归零状态）
                    ClosePopup(true);
                    // 先停掉后台增量预热并丢掉半成品页，下面按需同步补齐当前页（已完整缓存的页照常复用）
                    StopPrewarmForOpen();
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
                    ClosePopup(true);
                    if (Slider != null) Slider.Playing = false;
                    CanvasGo.SetActive(false);
                    // 图鉴关掉后继续把上次被中断的其余页面分帧预热完
                    KickPrewarm();
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] codex toggle failed: " + e); }
        }

        // 菜单入口按页直达：主菜单/暂停菜单里「升级图鉴」与「怪物图鉴」是两个并列入口，
        // 不能复用 Toggle 的“记住上次页码”语义，否则点升级图鉴可能又回到上次看的怪物页。
        internal static void OpenUpgradeCodex() { OpenCodexPage(0); }
        internal static void OpenMonsterCodex() { OpenCodexPage(MonsterPageIndex); }

        static void OpenCodexPage(int idx)
        {
            if (CanvasGo == null || Pages == null) Build();
            idx = Mathf.Clamp(idx, 0, Pages.Length - 1);
            if (!Visible)
            {
                CurrentPage = idx;   // 先定位再走 Toggle，Toggle 内部会按 CurrentPage 确保内容并摆好横向偏移
                Toggle();
            }
            else
            {
                SwitchTo(idx);
            }
        }

        // 通用菜单按钮克隆：把原版菜单按钮（退出 / 放弃）复制一份，清掉会覆盖文字的组件并挂上新标签/点击事件。
        // 两类按钮都保留 ButtonExtension（悬停/选中高亮动画挂在上面的持久事件上）；主菜单额外销毁 Unlockable，暂停菜单保持原样。
        internal static GameObject CloneMenuButton(GameObject src, Transform parent, string name, string label,
            UnityEngine.Events.UnityAction onClick, bool titleStyle)
        {
            var btnGo = UnityEngine.Object.Instantiate(src, parent);
            btnGo.name = name;
            var ext = btnGo.GetComponent<ButtonExtension>();
            if (titleStyle)
            {
                // 主菜单按钮的高亮/悬停动画挂在 ButtonExtension 的 onPointerEnter/onPointerExit/onSelect/onDeselect 持久事件上。
                // 之前把整个组件 Destroy 掉导致克隆按钮没有悬停高亮；现在保留组件，只清空它自带的 onClick 事件（原版「退出」逻辑），
                // 下面再清空 Button 自身的监听，只保留我们新挂的打开图鉴回调。Unlockable 仍按原逻辑销毁。
                if (ext != null) ext.onClick = new UnityEngine.Events.UnityEvent();
                var unlockable = btnGo.GetComponent<Unlockable>();
                if (unlockable != null) UnityEngine.Object.Destroy(unlockable);
            }
            // 克隆体自带的本地化组件下一帧会把标签盖回原文（「退出」/「放弃」），先销毁再写字
            var localizer = btnGo.GetComponentInChildren<flanne.UI.TextLocalizerUI>(true);
            if (localizer != null) UnityEngine.Object.Destroy(localizer);

            var btn = btnGo.GetComponent<Button>();
            if (btn != null)
            {
                // 清掉 Button 自身监听（含 ButtonExtension.Awake 注册的 OnClick），只保留我们的回调；
                // 悬停/选中由 EventSystem 直接调 ButtonExtension.OnPointerEnter/OnSelect，不依赖 btn.onClick。
                btn.onClick.RemoveAllListeners();
                btn.onClick.AddListener(onClick);
            }
            var tmp = btnGo.GetComponentInChildren<TMP_Text>(true);
            if (tmp != null) tmp.text = label;
            else
            {
                var legacy = btnGo.GetComponentInChildren<UnityEngine.UI.Text>(true);
                if (legacy != null) legacy.text = label;
            }
            return btnGo;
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
            var title = MakeText("title", win.transform, Font, FontSizeTitle, new Rect(12, 2, 440, 44), TextAlignmentOptions.Left);
            title.text = "<b>LMax 图鉴</b>  <size=60%><color=#a8a29a>F1 开关 · 滚轮 · ← → 翻页</color></size>";
            var closeBtn = MakeButton("close", win.transform, new Rect(W - 100, 6, 88, 36), "关闭", font: Font);
            closeBtn.onClick.AddListener(Toggle);
            var exportBtn = MakeButton("export", win.transform, new Rect(W - 212, 6, 104, 36), "导出MD", font: Font);
            exportBtn.onClick.AddListener(ExportMd);

            // 翻页条（顶栏中间）：上一页 / 页码 / 下一页；也可以按键盘 ← →
            float midX = W * 0.5f;
            var prevBtn = MakeButton("prevPage", win.transform, new Rect(midX - 170, 6, 104, 36), "◀ 上一页", font: Font);
            prevBtn.onClick.AddListener(PrevPage);
            PageLabel = MakeText("pageLabel", win.transform, Font, FontSizePageLabel, new Rect(midX - 56, 4, 112, 38), TextAlignmentOptions.Center);
            PageLabel.text = "1 / 5";
            var nextBtn = MakeButton("nextPage", win.transform, new Rect(midX + 66, 6, 104, 36), "下一页 ▶", font: Font);
            nextBtn.onClick.AddListener(NextPage);

            // 翻页动画驱动器（挂在 Canvas 上，随窗口开关启停）
            Slider = CanvasGo.AddComponent<PageSlide>();
            // 渲染前补刷裁剪的回调器（同样挂在 Canvas 上，随窗口开关启停）
            Clipper = CanvasGo.AddComponent<ClipRefresher>();

            // 翻页裁剪区：顶 52 起、底留 12；里面横向并排五页，超出部分裁掉。
            // 注意：只在这里挂唯一一个 RectMask2D（整棵翻页区共用这一个裁剪器）；
            // 之前在每页 viewport 上还各挂了一个 RectMask2D（嵌套裁剪），翻页时文字被内层 mask 认领，
            // 外层 pagesClip 的 mask 裁不到它们，导致相邻页文字会先露在窗体左右两侧再滑进来。
            PageW = W - 16f;
            var clip = NewRect("pagesClip", win.transform, new Rect(8, 52, PageW, H - 64));
            clip.gameObject.AddComponent<RectMask2D>();
            PagesClip = clip;
            Pages = new CodexPage[5];   // 第 5 页（索引 4）= 怪物图鉴
            for (int i = 0; i < Pages.Length; i++) Pages[i] = BuildPage(i, H - 64f);
            CurrentPage = 0;
            ApplyPageOffset(0f);

            // 独立放大窗口：挂在 CanvasGo 最末（同级最后渲染，压过窗体与所有页面），初始隐藏。
            // 双击条目/图标时由行/图标上的点击组件调用 ShowDetailPopup / ShowImagePopup 打开。
            BuildPopup(sw, sh);

            // 准星补绘层不在这里建：它挂在独立的常驻 Canvas 上（见 EnsureCursorLayer），
            // 否则图鉴一关（比如按 ESC 开暂停菜单时）副本就跟着 CanvasGo 失活，准星会掉回暂停菜单下面。
        }

        // ============ 双击条目/图像：独立放大窗口 ============
        // 窗体只建一次，挂在 CanvasGo 最末；详情模式显示可滚动的大号富文本，图像模式把 sprite 等比放大居中。
        static void BuildPopup(float sw, float sh)
        {
            // 放大窗口整体放大一档：宽 80% 屏宽（上限 1500px）、高 88% 屏高（上限 950px）
            float pw = Mathf.Min(sw * 0.80f, 1500f);
            float ph = Mathf.Min(sh * 0.88f, 950f);
            PopupPanelW = pw;
            PopupPanelMaxH = ph;
            var root = NewRect("codexPopup", CanvasGo.transform, new Rect(0, 0, sw, sh));
            PopupGo = root.gameObject;
            PopupGroup = root.gameObject.AddComponent<CanvasGroup>();
            PopupGroup.alpha = 0f;
            PopupGroup.interactable = true;
            PopupGroup.blocksRaycasts = true;

            // 全屏点击遮罩：点窗体外部也可关闭（挡住底下页面滚轮/点击）
            var blocker = NewRect("blocker", root, new Rect(0, 0, sw, sh));
            var blockerImg = blocker.gameObject.AddComponent<Image>();
            blockerImg.color = new Color(0f, 0f, 0f, 0.58f);
            blockerImg.raycastTarget = true;
            blocker.gameObject.AddComponent<PopupDimClick>();

            // 居中面板：pivot 改中心，开合缩放动画围绕中心缩放
            var panel = NewRect("panel", root, new Rect(0, 0, pw, ph));
            panel.pivot = new Vector2(0.5f, 0.5f);
            panel.anchoredPosition = new Vector2(sw * 0.5f, -sh * 0.5f);
            PopupPanel = panel;
            var panelImg = panel.gameObject.AddComponent<Image>();
            panelImg.color = new Color(0.62f, 0.52f, 0.40f, 0.95f);   // 外圈暖棕金边
            panelImg.raycastTarget = true;

            float iw = pw - 4f, ih = ph - 4f;
            var inner = NewRect("inner", panel, new Rect(2f, 2f, iw, ih));
            PopupInner = inner;
            var innerImg = inner.gameObject.AddComponent<Image>();
            innerImg.color = new Color(0.09f, 0.075f, 0.06f, 0.99f);
            innerImg.raycastTarget = true;

            // 标题栏
            PopupTitleText = MakeText("popupTitle", inner, Font, FontSizePopupTitle, new Rect(18f, 5f, iw - 140f, 42f), TextAlignmentOptions.Left);
            PopupTitleText.color = new Color(0.96f, 0.84f, 0.68f, 1f);
            PopupTitleText.overflowMode = TextOverflowModes.Ellipsis;
            PopupTitleText.text = "详情";
            var closeBtn = MakeButton("popupClose", inner, new Rect(iw - 100f, 8f, 88f, 34f), "关闭", font: Font);
            closeBtn.onClick.AddListener(() => ClosePopup());
            // 标题栏下分隔线
            var sep = NewRect("sep", inner, new Rect(14f, 50f, iw - 28f, 1f));
            PopupSep = sep;
            var sepImg = sep.gameObject.AddComponent<Image>();
            sepImg.color = new Color(0.62f, 0.52f, 0.40f, 0.38f);
            sepImg.raycastTarget = false;

            // 内容区
            float bodyW = iw - 28f, bodyH = ih - 66f;
            PopupBodyW = bodyW; PopupBodyH = bodyH;
            PopupBody = NewRect("body", inner, new Rect(14f, 58f, bodyW, bodyH));

            // —— 详情模式：可平滑滚动的大字号文本 ——
            var detail = NewRect("detail", PopupBody, new Rect(0, 0, bodyW, bodyH));
            PopupDetailRoot = detail.gameObject;
            var detailVp = NewRect("viewport", detail, new Rect(0, 0, bodyW, bodyH));
            PopupDetailVp = detailVp;
            var detailVpImg = detailVp.gameObject.AddComponent<Image>();
            detailVpImg.color = new Color(0f, 0f, 0f, 0f);
            detailVpImg.raycastTarget = true;
            detailVp.gameObject.AddComponent<RectMask2D>();
            PopupDetailContent = NewRect("content", detailVp, new Rect(0, 0, bodyW - 18f, 0f));
            PopupDetailText = MakeText("text", PopupDetailContent, Font, FontSizePopupDetail, new Rect(4f, 0f, bodyW - 26f, 10f), TextAlignmentOptions.TopLeft);
            PopupDetailText.color = new Color(0.92f, 0.88f, 0.82f, 1f);
            PopupDetailText.enableWordWrapping = true;   // 明确开启自动换行（弹窗正文较长，必须按窗宽折行）
            var detailSr = detail.gameObject.AddComponent<ScrollRect>();
            detailSr.viewport = detailVp;
            detailSr.content = PopupDetailContent;
            detailSr.vertical = true;
            detailSr.horizontal = false;
            detailSr.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            detailSr.movementType = ScrollRect.MovementType.Clamped;
            detailSr.scrollSensitivity = 0f;
            PopupDetailScroll = detailSr;
            var detailWheel = detail.gameObject.AddComponent<CodexSmoothScroll>();
            detailWheel.Scroll = detailSr;
            detailWheel.PixelStep = 96f;   // 弹窗内每次滚轮平滑滚动约三行大字

            // —— 图像模式：单个 sprite 等比放大居中 ——
            var imageRoot = NewRect("imageRoot", PopupBody, new Rect(0, 0, bodyW, bodyH));
            PopupImageRoot = imageRoot.gameObject;
            PopupImageRt = NewRect("image", imageRoot, new Rect(0, 0, 10f, 10f));
            PopupImage = PopupImageRt.gameObject.AddComponent<Image>();
            PopupImage.raycastTarget = false;
            PopupImage.preserveAspect = true;
            PopupImage.color = Color.white;

            var anim = root.gameObject.AddComponent<PopupAnim>();
            anim.Group = PopupGroup;
            anim.Panel = panel;
            PopupAnimator = anim;

            PopupImageRoot.SetActive(false);
            PopupGo.SetActive(false);
        }

        // 按当前模式调整放大窗尺寸：详情窗随内容高度收缩（短条目不留大片空白），封顶后内部滚动；图像窗用最大高度
        static void ApplyPopupLayout(float panelH)
        {
            if (PopupPanel == null) return;
            panelH = Mathf.Clamp(panelH, 240f, PopupPanelMaxH);
            PopupPanel.sizeDelta = new Vector2(PopupPanelW, panelH);
            float iw = PopupPanelW - 4f, ih = panelH - 4f;
            if (PopupInner != null) PopupInner.sizeDelta = new Vector2(iw, ih);
            if (PopupSep != null) PopupSep.sizeDelta = new Vector2(iw - 28f, 1f);
            float bodyW = iw - 28f, bodyH = ih - 66f;
            PopupBodyW = bodyW;
            PopupBodyH = bodyH;
            if (PopupBody != null) PopupBody.sizeDelta = new Vector2(bodyW, bodyH);
            if (PopupDetailRoot != null) ((RectTransform)PopupDetailRoot.transform).sizeDelta = new Vector2(bodyW, bodyH);
            if (PopupDetailVp != null) PopupDetailVp.sizeDelta = new Vector2(bodyW, bodyH);
            if (PopupImageRoot != null) ((RectTransform)PopupImageRoot.transform).sizeDelta = new Vector2(bodyW, bodyH);
        }

        // 双击条目：打开详情放大窗
        internal static void ShowDetailPopup(string title, string body)
        {
            if (PopupGo == null) return;
            PopupShowing = true;
            PopupGo.SetActive(true);
            if (PopupAnimator != null) PopupAnimator.PlayShow();
            PopupDetailRoot.SetActive(true);
            PopupImageRoot.SetActive(false);

            PopupTitleText.fontSize = FontSizePopupTitle;
            PopupTitleText.text = string.IsNullOrEmpty(title) ? "详情" : title;
            PopupDetailText.fontSize = FontSizePopupDetail;
            PopupDetailText.text = body ?? "";

            // 先按固定窗宽预排一次拿到真实换行高度，再决定面板高度（宽度不随高度变化）
            float textW = PopupPanelW - 32f - 26f;
            PopupDetailText.rectTransform.sizeDelta = new Vector2(textW, 10f);
            PopupDetailText.ForceMeshUpdate();
            float prefH = PopupDetailText.preferredHeight;
            // 短条目也保证 340px 窗口高度，避免宽窗被压成太扁的一条
            ApplyPopupLayout(Mathf.Max(340f, prefH + 110f));
            textW = PopupBodyW - 26f;
            PopupDetailText.rectTransform.sizeDelta = new Vector2(textW, prefH + 8f);
            PopupDetailContent.sizeDelta = new Vector2(PopupBodyW - 18f, Mathf.Max(PopupBodyH, prefH + 16f));
            PopupDetailContent.anchoredPosition = new Vector2(0f, 0f);
            if (PopupDetailScroll != null)
            {
                PopupDetailScroll.velocity = Vector2.zero;
                PopupDetailScroll.verticalNormalizedPosition = 1f;
                var wheel = PopupDetailScroll.GetComponent<CodexSmoothScroll>();
                if (wheel != null) wheel.ResetState();
            }
        }

        // 双击图像：打开图像放大窗（等比缩放，保持像素风 Point 过滤）
        internal static void ShowImagePopup(Sprite sprite, string title)
        {
            if (PopupGo == null || sprite == null) return;
            PopupShowing = true;
            PopupGo.SetActive(true);
            if (PopupAnimator != null) PopupAnimator.PlayShow();
            PopupDetailRoot.SetActive(false);
            PopupImageRoot.SetActive(true);
            ApplyPopupLayout(PopupPanelMaxH);

            PopupTitleText.fontSize = FontSizePopupImageTitle;
            PopupTitleText.text = string.IsNullOrEmpty(title) ? "图像" : title;
            PopupImage.sprite = sprite;
            PopupImage.color = Color.white;
            PopupImage.preserveAspect = true;

            float ar = sprite.rect.width / Mathf.Max(1f, sprite.rect.height);
            float maxW = PopupBodyW - 40f, maxH = PopupBodyH - 22f;
            float w = maxW, h = w / ar;
            if (h > maxH) { h = maxH; w = h * ar; }
            PopupImageRt.sizeDelta = new Vector2(w, h);
            PopupImageRt.anchoredPosition = new Vector2((PopupBodyW - w) * 0.5f, -(PopupBodyH - h) * 0.5f);
        }

        // 关闭放大窗：默认播淡出缩放动画；immediate=true 时立即收起（关闭整个图鉴/切换状态时兜底）
        internal static void ClosePopup() { ClosePopup(false); }

        internal static void ClosePopup(bool immediate)
        {
            if (PopupGo == null) { PopupShowing = false; return; }
            bool wasOpen = PopupShowing || PopupGo.activeSelf;
            PopupShowing = false;
            if (PopupDetailScroll != null)
            {
                PopupDetailScroll.velocity = Vector2.zero;
                var wheel = PopupDetailScroll.GetComponent<CodexSmoothScroll>();
                if (wheel != null) wheel.ResetState();
            }
            if (!wasOpen) return;
            if (immediate || PopupAnimator == null)
            {
                if (PopupAnimator != null) PopupAnimator.StopImmediate();
                PopupGo.SetActive(false);
            }
            else
            {
                PopupAnimator.PlayHide();
            }
        }

        // 给可双击的行挂交互：整行透明 Image 接双击开详情，图标自身接双击开图像（图标的点击优先于行）
        static void AddRowInteractions(RectTransform rowRt, Image iconImg, Sprite icon, string title, string body)
        {
            var bg = rowRt.gameObject.AddComponent<Image>();
            bg.color = new Color(0.95f, 0.88f, 0.74f, 0f);
            bg.raycastTarget = true;
            var hover = rowRt.gameObject.AddComponent<CodexRowHover>();
            hover.Background = bg;
            var click = rowRt.gameObject.AddComponent<CodexRowClick>();
            click.DetailTitle = title;
            click.DetailBody = body;
            if (icon != null && iconImg != null)
            {
                iconImg.raycastTarget = true;
                var ic = iconImg.gameObject.AddComponent<CodexIconClick>();
                ic.Icon = icon;
                ic.IconName = title;
            }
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
            sr.movementType = ScrollRect.MovementType.Clamped;
            sr.scrollSensitivity = 0f; // 滚轮完全交给 CodexSmoothScroll 接管（固定距离 + 平滑动画）
            var wheel = root.gameObject.AddComponent<CodexSmoothScroll>();
            wheel.Scroll = sr;
            wheel.PixelStep = 120f;     // 页面内滚轮每次固定滚动 120px（约 4~5 行 19 号字），不按条目顶部吸附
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

        // 在后台（图鉴关闭时）预热某一页：
        // 第 2 页「本局技能」要即时反映刚拿到的技能且每次只追加/重铺少量行，保持同步；
        // 第 1/3/4/5 页是重页面（整页几十到上百行），图鉴关闭时交给增量调度器每帧一行慢慢铺，不阻塞当前菜单。
        internal static void PrewarmPageHidden(int idx)
        {
            try
            {
                if (CanvasGo == null || Pages == null || idx < 0 || idx >= Pages.Length) return;
                if (idx == 1)
                {
                    bool activated = BeginHiddenWork();
                    try
                    {
                        EnsurePage(idx);
                        UpdatePageRowStats(Pages[idx]);
                        // 用户正开着图鉴且这一页刚追加/重铺了 TMP：补刷几帧裁剪，避免新文字短暂越过翻页裁剪区
                        if (Visible && Clipper != null) Clipper.Kick(ClipKickFrames);
                    }
                    finally { EndHiddenWork(activated); }
                    return;
                }
                if (Visible)
                {
                    // 图鉴正开着：必须立刻显示一致的内容，直接同步补齐当前页
                    EnsurePage(idx);
                    UpdatePageRowStats(Pages[idx]);
                    if (Clipper != null) Clipper.Kick(ClipKickFrames);
                    return;
                }
                KickPrewarm();
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] prewarm page " + idx + " failed: " + e); }
        }

        // 启动/唤醒后台增量预热调度器（已有调度器时只标脏，由它重新扫描失效页）
        static void KickPrewarm()
        {
            if (CanvasGo == null || Pages == null) return;
            PrewarmDirty = true;
            if (PrewarmCo != null) return;
            if (CodexPlugin.Instance == null) return;
            PrewarmCo = CodexPlugin.Instance.StartCoroutine(PrewarmAllRoutine());
        }

        // 打开图鉴前调用：停掉正在跑的增量预热，清掉只铺了一半的页，防止调度器在用户看图时继续往隐藏页塞行。
        // 已完整铺好并打上版本号的页不受影响，直接复用。
        static void StopPrewarmForOpen()
        {
            PrewarmDirty = false;
            if (PrewarmCo != null && CodexPlugin.Instance != null)
            {
                CodexPlugin.Instance.StopCoroutine(PrewarmCo);
            }
            PrewarmCo = null;
            if (PrewarmPartial != null)
            {
                ClearPage(PrewarmPartial);
                PrewarmPartial = null;
            }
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
            else if (idx == 3)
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
            else
            {
                // 第 5 页：怪物图鉴（静态，怪物数据缓存变化才重铺；数据在标题菜单待机时已扫描缓存）
                if (!CodexMonsters.Cached) CodexMonsters.Cache();
                int ver = CodexData.MonstersVersion;
                if (page.HasContent && page.StaticVersion == ver) return;
                ClearPage(page);
                float y = FillMonstersPage(page, 8f);
                SetPageContentHeight(page, y);
                page.StaticVersion = ver;
                page.HasContent = true;
            }
        }

        // 标题主菜单按钮注入完成后调用：建立常驻 Canvas 并启动分帧预热（把构建耗时挪到玩家看菜单时，打开图鉴瞬间无感）
        internal static void OnTitleMenuReady()
        {
            try
            {
                if (CanvasGo == null) Build();
                CodexData.CacheCharacters();
                CodexData.CacheWeapons();
                CodexMonsters.Cache(force: true);   // 标题界面一次性扫全部 AIComponent / MapData，预热第 5 页时直接可用
                if (CodexPlugin.Instance != null) StartPrewarm();
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] title prewarm setup failed: " + e); }
        }

        // 从头启动后台增量预热（先停掉旧调度器，避免标题菜单多次进入时叠加多个协程）
        static void StartPrewarm()
        {
            StopPrewarmForOpen();
            KickPrewarm();
        }

        // 该静态页是否需要（重）铺：版本比较，返回版本号；第 2 页技能页不走这里
        static bool StaticPageNeedsBuild(int idx, CodexPage page, out int ver)
        {
            ver = -1;
            switch (idx)
            {
                case 0:
                    // 导出提示不在隐藏页里消耗，留给玩家真正打开图鉴时同步显示
                    if (ExportedNote != null) return false;
                    ver = CodexData.PoolVersion;
                    return !page.HasContent || page.StaticVersion != ver;
                case 2:
                    ver = CodexData.CharactersVersion;
                    return !page.HasContent || page.StaticVersion != ver;
                case 3:
                    if (CodexData.AllWeapons == null || CodexData.AllWeapons.Count == 0) CodexData.CacheWeapons();
                    ver = CodexData.WeaponsVersion;
                    return !page.HasContent || page.StaticVersion != ver;
                case 4:
                    if (!CodexMonsters.Cached) CodexMonsters.Cache();
                    ver = CodexData.MonstersVersion;
                    return !page.HasContent || page.StaticVersion != ver;
                default:
                    return false;
            }
        }

        // 后台增量预热调度器：每帧只执行一行构建（一页几十行被摊到几十帧），打开图鉴/切菜单不再整页卡死主线程。
        // Canvas 在整段预热期间保持「激活 + 全透明 + 屏蔽输入」：
        // 1) TMP 的 preferredHeight 需要组件已 OnEnable 才能算出正确行高（关闭 Canvas 时行高偏小会导致文字重叠）；
        // 2) 不能每行开关 Canvas，每次激活都会让已有页面的 TMP/Canvas 重新 OnEnable 重建。
        // 页与页之间空一帧；运行中若又收到缓存刷新请求（PrewarmDirty），本轮扫完会再扫一遍失效页。
        // 用户打开图鉴时由 StopPrewarmForOpen 中断并清掉未完成的半页，剩余页面在关闭图鉴后继续。
        static System.Collections.IEnumerator PrewarmAllRoutine()
        {
            // 触发预热的这一帧通常还叠着菜单按钮注入/缓存扫描，先让这一帧画完，下一帧再开始铺行
            yield return null;
            bool activated = BeginHiddenWork();
            try
            {
                while (true)
                {
                    PrewarmDirty = false;
                    bool didWork = false;
                    for (int i = 0; i < Pages.Length; i++)
                    {
                        if (Visible) { PrewarmCo = null; yield break; }
                        if (i == 1) continue;   // 技能页由 PrewarmPageHidden(1) 按获得技能增量维护
                        var page = Pages[i];
                        int ver;
                        if (!StaticPageNeedsBuild(i, page, out ver)) continue;
                        didWork = true;
                        ClearPage(page);
                        PrewarmPartial = page;
                        PrewarmPlan plan;
                        try { plan = BuildPrewarmPlan(i, page); }
                        catch (Exception e)
                        {
                            Debug.LogWarning("[LMaxCodex] prewarm plan page " + i + " failed: " + e);
                            ClearPage(page);
                            PrewarmPartial = null;
                            continue;
                        }
                        if (plan == null) { ClearPage(page); PrewarmPartial = null; continue; }
                        bool failed = false;
                        // 注意用 Count 实时判断：第 1 页的 Collect/条目遍历在第一个步骤里才执行，它会往 Steps 末尾追加行步骤
                        for (int s = 0; s < plan.Steps.Count; s++)
                        {
                            if (Visible) { PrewarmCo = null; yield break; }
                            try { plan.Steps[s](); }
                            catch (Exception e)
                            {
                                failed = true;
                                Debug.LogWarning("[LMaxCodex] prewarm step page " + i + " step " + s + " failed: " + e);
                            }
                            if (failed) break;
                            yield return null;   // 一行一帧：单帧只承担一行的 TMP 排版成本
                        }
                        if (failed)
                        {
                            ClearPage(page);
                            PrewarmPartial = null;
                            continue;
                        }
                        plan.Finish();
                        page.StaticVersion = ver;
                        page.HasContent = true;
                        PrewarmPartial = null;
                        yield return null;   // 页与页之间空一帧
                    }
                    if (!didWork || !PrewarmDirty) break;
                }
            }
            finally
            {
                // 仍处于隐藏态才关掉 Canvas；如果用户已打开图鉴（Visible），Canvas 要留给 Toggle 正常显示
                EndHiddenWork(activated);
                PrewarmCo = null;
            }
        }

        // 为指定页生成增量构建计划：每个 Step 只调用一次原有的单行构建函数，Finish 写内容高度。
        // 同步 Fill*Page 保持原样用于「用户打开图鉴时立刻补齐」；这里只负责把同样的行拆成可一帧一步的小块。
        static PrewarmPlan BuildPrewarmPlan(int idx, CodexPage page)
        {
            switch (idx)
            {
                case 0: return PlanCodexPage(page);
                case 2: return PlanExclusivePage(page);
                case 3: return PlanWeaponsPage(page);
                case 4: return PlanMonstersPage(page);
                default: return null;
            }
        }

        // 第 1 页增量计划：标题/说明行逐行铺；条目列表的 Collect 与条目遍历放到第一个步骤里执行（避免计划阶段同步扫描）
        static PrewarmPlan PlanCodexPage(CodexPage page)
        {
            var plan = new PrewarmPlan();
            float y = 8f;
            plan.Steps.Add(() => { y = AddTextRow(page, "<size=140%><b>升 级 图 鉴</b></size>", y, 4f); });
            plan.Steps.Add(() => { y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 运行时实采</size>", y, 8f); });
            plan.Steps.Add(() => { y = AddTextRow(page, "<size=65%><color=#a8a29a>右侧两列（局内实时）：选择次数＝这一局选了几次 ｜ 叠层＝可叠层词条（业力/圣恩这类带计数器的）本局叠层数 + 距下次触发的计数（如 433/500）　　右侧翻页可看「本局技能」「角色专属」「武器进化路线」「怪物图鉴」（← → 或顶栏按钮）</color></size>", y, 8f); });
            if (!CodexData.PoolCached)
                plan.Steps.Add(() => { y = AddTextRow(page, "<color=#f5d6c1>（通用池与恶魔池在你本会话第一次进局后自动补全）</color>", y, 8f); });
            plan.Steps.Add(() =>
            {
                var entries = CodexData.Collect();
                string lastSource = null;
                if (entries != null)
                {
                    for (int k = 0; k < entries.Count; k++)
                    {
                        var e = entries[k];
                        if (e == null || e.Powerup == null) continue;
                        if (e.Source != lastSource)
                        {
                            string src = e.Source;
                            lastSource = e.Source;
                            plan.Steps.Add(() => { y = AddTextRow(page, $"<color=#f5d6c1><b>◆ {src}</b></color>", y, 12f); });
                        }
                        var pu = e.Powerup;
                        plan.Steps.Add(() => { y = AddEntryRow(page, pu, y); });
                    }
                }
                if (entries == null || entries.Count == 0)
                    plan.Steps.Add(() => { y = AddTextRow(page, "<color=#fd5161>未采集到词条（本场景无数据源）</color>", y, 8f); });
            });
            plan.Finish = () => SetPageContentHeight(page, y);
            return plan;
        }

        // 第 3 页增量计划：角色特性行 + 专属词条行，一行一步
        static PrewarmPlan PlanExclusivePage(CodexPage page)
        {
            var plan = new PrewarmPlan();
            float y = 8f;
            plan.Steps.Add(() => { y = AddTextRow(page, "<size=140%><b>角 色 专 属</b></size>", y, 4f); });
            plan.Steps.Add(() => { y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 3 页 · 角色特性 + 专属词条</size>", y, 8f); });
            plan.Steps.Add(() => { y = AddTextRow(page, "<size=65%><color=#a8a29a>每个角色：特性描述 + 该角色的专属词条（全部角色专属统一在此页列出）；右侧同样显示本局选择次数、可叠层词条的叠层数与计数</color></size>", y, 8f); });

            var characters = CodexData.AllCharacters;
            if (characters == null || characters.Count == 0)
            {
                plan.Steps.Add(() => { y = AddTextRow(page, "<color=#f5d6c1>还没采到角色数据：在标题界面进过一次选人界面（或打开过一次图鉴）后会自动补全</color>", y, 8f); });
                plan.Finish = () => SetPageContentHeight(page, y);
                return plan;
            }

            for (int i = 0; i < characters.Count; i++)
            {
                var ch = characters[i];
                if (ch == null) continue;
                string chName = ch.nameString;
                string desc = FixSymbols(ch.description ?? "");
                plan.Steps.Add(() =>
                {
                    y = AddTextRow(page, $"<color=#f5d6c1><b>◆ {chName}</b></color>　<size=80%><color=#e6dccb>特性：{desc}</color></size>", y, 8f);
                });
                var pool = ch.exclusivePowerups != null ? ch.exclusivePowerups.powerupPool : null;
                if (pool == null || pool.Count == 0)
                {
                    plan.Steps.Add(() => { y = AddTextRow(page, "<size=80%><color=#7a746c>（无专属词条）</color></size>", y, 12f); });
                    continue;
                }
                for (int j = 0; j < pool.Count; j++)
                {
                    var p = pool[j];
                    if (p == null) continue;
                    plan.Steps.Add(() => { y = AddEntryRow(page, p, y); });
                }
            }
            plan.Finish = () => SetPageContentHeight(page, y);
            return plan;
        }

        // 第 4 页增量计划：基础武器行 + 每条进化分支行 + 分支树竖线，一行一步
        static PrewarmPlan PlanWeaponsPage(CodexPage page)
        {
            var plan = new PrewarmPlan();
            float y = 8f;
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
            int weaponCount = weapons != null ? weapons.Count : 0;
            plan.Steps.Add(() => { y = AddTextRow(page, "<size=140%><b>武 器 进 化 路 线</b></size>", y, 4f); });
            plan.Steps.Add(() => { y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 4 页 · 全部武器与进化分支</size>", y, 8f); });
            if (weapons == null || weapons.Count == 0)
            {
                plan.Steps.Add(() => { y = AddTextRow(page, "<color=#f5d6c1>还没采到武器数据：在标题界面进过一次选枪界面（或打开过一次图鉴）后会自动补全</color>", y, 8f); });
                plan.Finish = () => SetPageContentHeight(page, y);
                return plan;
            }
            plan.Steps.Add(() => { y = AddTextRow(page, $"<size=72%><color=#a8a29a>共 {weaponCount} 把武器 · {evoTotal} 条进化路线｜武器升到 20 级时从该武器的进化分支里三选一；缩进行就是它的进化选项</color></size>", y, 10f); });
            for (int i = 0; i < weapons.Count; i++)
            {
                var gun = weapons[i];
                if (gun == null) continue;
                var st = new WeaponPlanState();
                plan.Steps.Add(() => { y = AddWeaponBaseRow(page, gun, y); st.BranchTop = y; });
                var evos = gun.gunEvolutions;
                int evoCount = 0;
                if (evos != null)
                {
                    for (int j = 0; j < evos.Count; j++)
                    {
                        var ev = evos[j];
                        if (ev == null) continue;
                        evoCount++;
                        plan.Steps.Add(() => { y = AddEvolutionRow(page, gun, ev, y); st.EvoCount++; });
                    }
                }
                if (evoCount == 0)
                {
                    plan.Steps.Add(() => { y = AddTextRow(page, "　　<size=80%><color=#7a746c>（暂无进化路线）</color></size>", y, 8f); });
                }
                else
                {
                    plan.Steps.Add(() => { AddBranchLine(page, st.BranchTop - 2f, y + 2f); });
                }
                plan.Steps.Add(() => { y += 10f; });
            }
            plan.Finish = () => SetPageContentHeight(page, y);
            return plan;
        }

        // 第 5 页增量计划：头注 + 分组标题 + 每条怪物行，一行一步
        static PrewarmPlan PlanMonstersPage(CodexPage page)
        {
            var plan = new PrewarmPlan();
            float y = 8f;
            var monsters = CodexMonsters.All;
            plan.Steps.Add(() => { y = AddTextRow(page, "<size=140%><b>怪 物 图 鉴</b></size>", y, 4f); });
            plan.Steps.Add(() => { y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 5 页 · 原版 + 模组敌对单位（自动发现）</size>", y, 8f); });
            if (monsters == null || monsters.Count == 0)
            {
                plan.Steps.Add(() => { y = AddTextRow(page, "<color=#fd5161>未采集到怪物数据（标题菜单预热失败，可在标题界面重新打开图鉴重试）</color>", y, 8f); });
                plan.Finish = () => SetPageContentHeight(page, y);
                return plan;
            }
            plan.Steps.Add(() =>
            {
                y = AddTextRow(page,
                    "<size=65%><color=#a8a29a>名字＝代码内注册名 ＋ 自取中文名 ｜ 地图写法＝地图名 ＋ 模式分钟数（森林10＝森林 10 分钟，森林20＝森林 20 分钟，南瓜田20＝南瓜田 20 分钟，神殿20＝神殿 20 分钟，森林·无尽＝无尽模式）｜ Boss 刷新时间如 15:00＝第 15 分钟刷新 ｜ 数值取自运行时 prefab 与地图出怪表：普通波/精英波显示「实战生命」范围，召唤物与隐藏事件显示 prefab 基础生命 ｜ 无尽模式每轮循环会乘算成长倍率，表内为各波次基础值 ｜ 自动扫描同时带 AIComponent + Health 的 prefab（含森林之树）；未登记中文名的模组怪物只显示注册名 ｜ 出没＝原版 MapData 聚合 ＋ 模组通过入口协议追加的来源</color></size>",
                    y, 8f);
            });
            plan.Steps.Add(() => { y = AddTextRow(page, $"<size=72%><color=#a8a29a>共 {monsters.Count} 种 · 按 普通敌人 → 精英敌人 → Boss → 召唤物 → 隐藏事件 → 其他 排列</color></size>", y, 10f); });
            string lastGroup = null;
            for (int i = 0; i < monsters.Count; i++)
            {
                var m = monsters[i];
                if (m == null || m.Def == null) continue;
                if (lastGroup != m.Def.Group)
                {
                    lastGroup = m.Def.Group;
                    string grp = lastGroup;
                    plan.Steps.Add(() => { y = AddTextRow(page, $"<color=#f5d6c1><b>◆◆ {grp}</b></color>", y, 6f); });
                }
                var mm = m;
                plan.Steps.Add(() => { y = AddMonsterRow(page, mm, y); });
            }
            plan.Finish = () => SetPageContentHeight(page, y);
            return plan;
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
            y = AddTextRow(page, "<size=65%><color=#a8a29a>右侧两列（局内实时）：选择次数＝这一局选了几次 ｜ 叠层＝可叠层词条（业力/圣恩这类带计数器的）本局叠层数 + 距下次触发的计数（如 433/500）　　右侧翻页可看「本局技能」「角色专属」「武器进化路线」「怪物图鉴」（← → 或顶栏按钮）</color></size>", y, 8f);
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
            var txt = MakeText("txt", rowRt.transform, Font, FontSizeBody, new Rect(54, 2, tw, 10), TextAlignmentOptions.TopLeft);
            txt.text = body;
            float h = Mathf.Max(54f, txt.preferredHeight + 12f);
            rowRt.sizeDelta = new Vector2(rowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);
            AddRowInteractions(rowRt, img, gun.icon, name, body);   // 双击行看详情、双击图标单独放大图像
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
            var txt = MakeText("txt", rowRt.transform, Font, FontSizeEvolution, new Rect(40, 2, tw, 10), TextAlignmentOptions.TopLeft);
            txt.text = body;
            float h = Mathf.Max(40f, txt.preferredHeight + 10f);
            rowRt.sizeDelta = new Vector2(rowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);
            AddRowInteractions(rowRt, img, icon, evoName, body);   // 双击行看详情、双击图标单独放大图像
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

        // 第 5 页：怪物图鉴。全部数据由 CodexMonsters 从运行时 prefab + MapData 聚合，UI 只负责排版。
        // 每行：左侧原版精灵图标（嵌入 PNG），右侧「注册名 · 中文名 [分组] / 数值 / 出没 / 介绍」。
        static float FillMonstersPage(CodexPage page, float y)
        {
            var monsters = CodexMonsters.All;
            y = AddTextRow(page, $"<size=140%><b>怪 物 图 鉴</b></size>", y, 4f);
            y = AddTextRow(page, $"<size=90%>LMax Codex · {DateTime.Now:yyyy-MM-dd HH:mm} · 第 5 页 · 原版 + 模组敌对单位（自动发现）</size>", y, 8f);
            if (monsters == null || monsters.Count == 0)
                return AddTextRow(page, "<color=#fd5161>未采集到怪物数据（标题菜单预热失败，可在标题界面重新打开图鉴重试）</color>", y, 8f);

            y = AddTextRow(page,
                "<size=65%><color=#a8a29a>名字＝代码内注册名 ＋ 自取中文名 ｜ 地图写法＝地图名 ＋ 模式分钟数（森林10＝森林 10 分钟，森林20＝森林 20 分钟，南瓜田20＝南瓜田 20 分钟，神殿20＝神殿 20 分钟，森林·无尽＝无尽模式）｜ Boss 刷新时间如 15:00＝第 15 分钟刷新 ｜ 数值取自运行时 prefab 与地图出怪表：普通波/精英波显示「实战生命」范围，召唤物与隐藏事件显示 prefab 基础生命 ｜ 无尽模式每轮循环会乘算成长倍率，表内为各波次基础值 ｜ 自动扫描同时带 AIComponent + Health 的 prefab（含森林之树）；未登记中文名的模组怪物只显示注册名 ｜ 出没＝原版 MapData 聚合 ＋ 模组通过入口协议追加的来源</color></size>",
                y, 8f);
            y = AddTextRow(page,
                $"<size=72%><color=#a8a29a>共 {monsters.Count} 种 · 按 普通敌人 → 精英敌人 → Boss → 召唤物 → 隐藏事件 → 其他 排列</color></size>",
                y, 10f);

            string lastGroup = null;
            for (int i = 0; i < monsters.Count; i++)
            {
                var m = monsters[i];
                if (m == null || m.Def == null) continue;
                if (lastGroup != m.Def.Group)
                {
                    lastGroup = m.Def.Group;
                    y = AddTextRow(page, $"<color=#f5d6c1><b>◆◆ {lastGroup}</b></color>", y, 6f);
                }
                y = AddMonsterRow(page, m, y);
            }
            return y;
        }

        // 单个怪物条目行：图标固定 58×58 槽，正文自动撑高；不同字段用不同色区分，便于扫读
        static float AddMonsterRow(CodexPage page, MonsterInfo m, float y)
        {
            var def = m.Def;
            float rowW = page.RowW;
            var rowRt = NewRect("monster", page.Content.transform, new Rect(2, y, rowW, 10));
            var iconRt = NewRect("icon", rowRt.transform, new Rect(4, 4, 58, 58));
            var img = iconRt.gameObject.AddComponent<Image>();
            img.raycastTarget = false;
            var sp = LoadMonsterIcon(def.Key);
            if (sp == null) sp = m.RuntimeIcon;   // 动态发现的模组怪物没有嵌入 PNG 时，用 prefab 上的 SpriteRenderer 兜底
            if (sp != null)
            {
                img.sprite = sp;
                img.preserveAspect = true;
                img.color = Color.white;
            }
            else img.color = new Color(1f, 1f, 1f, 0.06f);

            var sb = new StringBuilder();
            sb.Append("<color=#f5d6c1><b>◆ ").Append(def.Key).Append("</b></color>");
            if (!string.IsNullOrEmpty(def.Name) && def.Name != def.Key)
                sb.Append("  <color=#e6dccb>").Append(def.Name).Append("</color>");
            sb.Append("  <size=70%><color=#9fe6a8>[").Append(def.Group).Append("]</color></size>");
            if (!string.IsNullOrEmpty(m.StatsLine))
                sb.Append("\n<size=72%><color=#a8a29a>").Append(m.StatsLine).Append("</color></size>");
            if (!string.IsNullOrEmpty(m.SpawnLine))
                sb.Append("\n<size=72%><color=#e5c07b>").Append(m.SpawnLine).Append("</color></size>");
            if (!string.IsNullOrEmpty(def.Desc))
                sb.Append("\n<size=80%><color=#d8d0c4>").Append(def.Desc).Append("</color></size>");

            float tw = rowW - 70f - 6f;
            var txt = MakeText("txt", rowRt.transform, Font, FontSizeBody, new Rect(70, 2, tw, 10), TextAlignmentOptions.TopLeft);
            string rich = FixSymbols(sb.ToString());
            txt.text = rich;
            float h = Mathf.Max(66f, txt.preferredHeight + 12f);
            rowRt.sizeDelta = new Vector2(rowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);
            string rowTitle = (string.IsNullOrEmpty(def.Name) || def.Name == def.Key) ? def.Key : def.Key + " · " + def.Name;
            AddRowInteractions(rowRt, img, sp, rowTitle, rich);   // 双击行看详情、双击图标单独放大图像
            return y + h + 8f;
        }

        // 从嵌入资源读取怪物图标：优先固定逻辑名，找不到再按后缀兜底，避免构建工具改动资源名前缀时整页丢图。
        // 纹理用 Point 过滤保持像素风；Sprite 只创建一次并缓存，不做多份实例。
        static Sprite LoadMonsterIcon(string key)
        {
            if (string.IsNullOrEmpty(key)) return null;
            Sprite cached;
            if (MonsterIcons.TryGetValue(key, out cached)) return cached;
            try
            {
                var asm = Assembly.GetExecutingAssembly();
                Stream stream = asm.GetManifestResourceStream("LMaxCodex.MonsterIcons." + key + ".png");
                if (stream == null)
                {
                    string suffix = "." + key + ".png";
                    foreach (var res in asm.GetManifestResourceNames())
                    {
                        if (res.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                        {
                            stream = asm.GetManifestResourceStream(res);
                            break;
                        }
                    }
                }
                if (stream == null) return null;
                byte[] bytes;
                using (var ms = new MemoryStream())
                {
                    stream.CopyTo(ms);
                    bytes = ms.ToArray();
                }
                stream.Dispose();
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                tex.name = "MonsterIcon_" + key;
                tex.filterMode = FilterMode.Point;
                tex.wrapMode = TextureWrapMode.Clamp;
                if (!tex.LoadImage(bytes, false))
                {
                    UnityEngine.Object.Destroy(tex);
                    return null;
                }
                var sprite = Sprite.Create(tex, new Rect(0, 0, tex.width, tex.height), new Vector2(0.5f, 0.5f), 32f);
                sprite.name = "MonsterIcon_" + key;
                MonsterIcons[key] = sprite;
                return sprite;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxCodex] load monster icon failed: " + key + " — " + e.Message);
                return null;
            }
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
            txt = MakeText("row", page.Content.transform, Font, FontSizeBody, new Rect(4, y, rowW - 8, 10), TextAlignmentOptions.TopLeft);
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

            string entryName = "";
            try { entryName = FixSymbols(p.nameString ?? p.name); } catch { entryName = p.name; }
            string entryRich = FixSymbols(CodexData.EntryText(p));
            var txt = MakeText("txt", rowRt.transform, Font, FontSizeBody, new Rect(50, 2, tw, 10), TextAlignmentOptions.TopLeft);
            txt.text = entryRich;
            float h = Mathf.Max(50f, txt.preferredHeight + 12f);
            rowRt.sizeDelta = new Vector2(rowW, h);
            txt.rectTransform.sizeDelta = new Vector2(tw, h - 4f);

            // 动态计数的两列先建空文本，页面整体构建完后由 UpdatePageRowStats 统一填一次；
            // 行视图缓存 key / 静态阈值 / 文本引用，之后开图鉴只改这两列文字，不重建整行
            var ta = MakeText("picks", rowRt.transform, Font, FontSizeEntrySub, new Rect(xA, 4, colAW, 24), TextAlignmentOptions.TopRight);
            string key = CodexStats.KeyOf(p);
            string counter = CodexStats.FindCounter(p);   // 池里资产上的计数永远是 0，只用来判定「带计数器的可叠层词条」+ 阈值
            TMP_Text tb = null;
            if (counter != null)
                tb = MakeText("stacks", rowRt.transform, Font, FontSizeEntrySub, new Rect(xB, 4, colBW, 24), TextAlignmentOptions.TopRight);
            AddRowInteractions(rowRt, img, p.icon, entryName, entryRich);   // 双击行看详情、双击图标单独放大图像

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
            tmp.font = font; tmp.fontSize = FontSizeButton; tmp.alignment = TextAlignmentOptions.Center;
            tmp.color = new Color(0.95f, 0.9f, 0.8f); tmp.text = label;
            return btn;
        }
    }

    // ============ 图鉴交互组件 ============

    // 平滑滚动：页面与弹窗内滚轮都按固定像素距离平滑滚动。
    // 所有位移都用 unscaledDeltaTime 缓动，不受暂停/慢动作影响；拖拽时取消缓动，不抢 ScrollRect 的拖拽。
    internal sealed class CodexSmoothScroll : MonoBehaviour, IScrollHandler, IBeginDragHandler
    {
        public ScrollRect Scroll;
        public float PixelStep = 96f;

        bool animating;
        float fromOffset, toOffset, animT, animDur;

        // 关闭弹窗/重置内容时调用：清掉未完成的滚动动画
        public void ResetState()
        {
            animating = false;
            if (Scroll != null && Scroll.content != null)
            {
                var p = Scroll.content.anchoredPosition;
                p.y = Mathf.Clamp(p.y, 0f, MaxOffset());
                Scroll.content.anchoredPosition = p;
                Scroll.velocity = Vector2.zero;
            }
        }

        public void OnBeginDrag(PointerEventData eventData)
        {
            animating = false;
        }

        public void OnScroll(PointerEventData eventData)
        {
            if (Scroll == null || Scroll.content == null || Scroll.viewport == null) return;
            float dy = eventData.scrollDelta.y;
            if (Mathf.Abs(dy) < 0.0001f) return;
            // 每次滚轮事件直接走一步：Unity 新 Input System 上报的单格 delta 很小（约 0.1），
            // 若再按阈值累计会导致玩家滚好几下才动一次，所以不再累计，只看方向。
            int dir = dy > 0f ? -1 : 1;   // 滚轮向上 = 往页首（偏移减小），向下 = 往页尾（偏移增大）
            Step(dir);
            Scroll.velocity = Vector2.zero;
        }

        void Step(int dir)
        {
            float max = MaxOffset();
            if (max <= 0.5f) { animating = false; return; }
            float actual = Mathf.Clamp(Scroll.content.anchoredPosition.y, 0f, max);
            float cur = animating ? toOffset : actual;
            toOffset = Mathf.Clamp(cur + dir * PixelStep, 0f, max);
            fromOffset = actual;
            if (Mathf.Abs(toOffset - fromOffset) < 0.25f) { animating = false; return; }
            animT = 0f;
            // 短距离一格约 0.12~0.16s，快速连滚时略延长但不超过 0.30s
            animDur = Mathf.Clamp(0.12f + Mathf.Abs(toOffset - fromOffset) / 2400f, 0.12f, 0.30f);
            animating = true;
        }

        void Update()
        {
            if (!animating || Scroll == null || Scroll.content == null) return;
            animT += Time.unscaledDeltaTime;
            float k = animDur > 0f ? Mathf.Clamp01(animT / animDur) : 1f;
            float e = 1f - Mathf.Pow(1f - k, 3f);   // easeOutCubic
            float off = Mathf.Lerp(fromOffset, toOffset, e);
            ApplyOffset(off);
            if (k >= 1f)
            {
                animating = false;
                ApplyOffset(toOffset);
            }
        }

        void ApplyOffset(float y)
        {
            if (Scroll == null || Scroll.content == null) return;
            var p = Scroll.content.anchoredPosition;
            p.y = y;
            Scroll.content.anchoredPosition = p;
            Scroll.velocity = Vector2.zero;
        }

        float MaxOffset()
        {
            if (Scroll == null || Scroll.content == null || Scroll.viewport == null) return 0f;
            return Mathf.Max(0f, Scroll.content.rect.height - Scroll.viewport.rect.height);
        }
    }

    // 放大窗口开合动画：CanvasGroup 淡入淡出 + 面板轻微缩放（全部 unscaled）
    internal sealed class PopupAnim : MonoBehaviour
    {
        public CanvasGroup Group;
        public RectTransform Panel;
        float t, dur;
        bool playing, closing;
        float fromA, toA, fromS, toS;

        public void PlayShow()
        {
            if (Group == null || Panel == null) return;
            Group.alpha = 0f;
            Group.interactable = true;
            Group.blocksRaycasts = true;
            Panel.localScale = new Vector3(0.94f, 0.94f, 1f);
            fromA = 0f; toA = 1f;
            fromS = 0.94f; toS = 1f;
            t = 0f; dur = 0.18f;
            playing = true; closing = false;
        }

        public void PlayHide()
        {
            if (Group == null || Panel == null || !gameObject.activeSelf)
            {
                if (gameObject.activeSelf) gameObject.SetActive(false);
                return;
            }
            if (!playing && Group.alpha <= 0.001f)
            {
                gameObject.SetActive(false);
                return;
            }
            fromA = Group.alpha; toA = 0f;
            fromS = Panel.localScale.x; toS = 0.96f;
            t = 0f; dur = 0.12f;
            playing = true; closing = true;
            Group.interactable = false;
            Group.blocksRaycasts = false;
        }

        public void StopImmediate()
        {
            playing = false;
            closing = false;
            if (Group != null)
            {
                Group.alpha = 0f;
                Group.interactable = true;
                Group.blocksRaycasts = true;
            }
            if (Panel != null) Panel.localScale = Vector3.one;
        }

        void Update()
        {
            if (!playing || Group == null || Panel == null) return;
            t += Time.unscaledDeltaTime;
            float k = dur > 0f ? Mathf.Clamp01(t / dur) : 1f;
            if (!closing)
            {
                float e = 1f - Mathf.Pow(1f - k, 3f);
                Group.alpha = Mathf.Lerp(fromA, toA, e);
                float s = Mathf.Lerp(fromS, toS, e);
                Panel.localScale = new Vector3(s, s, 1f);
                if (k >= 1f) { playing = false; Group.alpha = 1f; Panel.localScale = Vector3.one; }
            }
            else
            {
                float e = k * k;
                Group.alpha = Mathf.Lerp(fromA, toA, e);
                float s = Mathf.Lerp(fromS, toS, e);
                Panel.localScale = new Vector3(s, s, 1f);
                if (k >= 1f) { playing = false; gameObject.SetActive(false); }
            }
        }
    }

    // 点击放大窗外部遮罩关闭（面板自身有 raycastTarget 的 Image，内部点击不会落到遮罩上）
    internal sealed class PopupDimClick : MonoBehaviour, IPointerClickHandler
    {
        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left) CodexUI.ClosePopup();
        }
    }

    // 行悬停淡入淡出高亮，提示该行可双击放大
    internal sealed class CodexRowHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
    {
        public Image Background;
        float level, target;
        bool dirty;

        public void OnPointerEnter(PointerEventData eventData) { target = 1f; dirty = true; }
        public void OnPointerExit(PointerEventData eventData) { target = 0f; dirty = true; }
        void OnDisable() { level = 0f; target = 0f; dirty = false; Apply(); }

        void Update()
        {
            if (!dirty) return;
            level = Mathf.MoveTowards(level, target, Time.unscaledDeltaTime * 7f);
            Apply();
            if (Mathf.Abs(level - target) < 0.0001f) { level = target; dirty = false; }
        }

        void Apply()
        {
            if (Background != null) Background.color = new Color(0.95f, 0.88f, 0.74f, level * 0.075f);
        }
    }

    // 双击条目行 → 打开单个放大详情窗口
    internal sealed class CodexRowClick : MonoBehaviour, IPointerClickHandler
    {
        public string DetailTitle = "";
        public string DetailBody = "";

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || eventData.clickCount != 2) return;
            if (CodexUI.PopupShowing) return;
            CodexUI.ShowDetailPopup(DetailTitle, DetailBody);
        }
    }

    // 双击图标 → 单独放大图像（图标自身有 IPointerClickHandler，事件不会冒泡到行上）
    internal sealed class CodexIconClick : MonoBehaviour, IPointerClickHandler
    {
        public Sprite Icon;
        public string IconName = "";

        public void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || eventData.clickCount != 2) return;
            if (CodexUI.PopupShowing) return;
            CodexUI.ShowImagePopup(Icon, IconName);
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

                var src = entries[entries.Count - 1];   // 以最后一个原版条目（退出）为模板克隆
                var parent = src.transform.parent;
                bool hasUpgrade = parent.Find("LMaxCodexButton") != null;
                bool hasMonster = parent.Find("LMaxMonsterCodexButton") != null;
                if (hasUpgrade && hasMonster) yield break; // 两个并列入口都已注入

                // 主菜单没有布局组时，克隆体只会在原位置叠住「退出」；按行号手动往下挪出位置。
                // 升级图鉴占第 1 行，怪物图鉴占第 2 行；有 LayoutGroup 时由布局组自动竖向排开。
                bool manualLayout = parent.GetComponent<LayoutGroup>() == null;
                if (!hasUpgrade)
                {
                    var btnGo = CodexUI.CloneMenuButton(src.gameObject, parent, "LMaxCodexButton", "升级图鉴", CodexUI.OpenUpgradeCodex, true);
                    var rt = btnGo.GetComponent<RectTransform>();
                    if (rt != null && manualLayout)
                        rt.anchoredPosition -= new Vector2(0, rt.rect.height + 12f);
                }
                if (!hasMonster)
                {
                    var btnGo = CodexUI.CloneMenuButton(src.gameObject, parent, "LMaxMonsterCodexButton", "怪物图鉴", CodexUI.OpenMonsterCodex, true);
                    var rt = btnGo.GetComponent<RectTransform>();
                    if (rt != null && manualLayout)
                        rt.anchoredPosition -= new Vector2(0, (rt.rect.height + 12f) * 2f);
                }
                Debug.Log("[LMaxCodex] title codex buttons injected (升级图鉴 + 怪物图鉴)");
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
                bool hasUpgrade = proot.Find("LMaxCodexButton") != null;
                bool hasMonster = proot.Find("LMaxMonsterCodexButton") != null;
                if (hasUpgrade && hasMonster) return;

                // 放弃=面板末行，塞面板内必出框；所以两个图鉴入口都改挂暂停屏根 canvas 底部，左右并排成两颗独立胶囊。
                // 宽度直接取原版「放弃」按钮的 RectTransform，不写死像素；取不到时退回 200 宽度兜底。
                var giveupRt = giveup.GetComponent<RectTransform>();
                float w = giveupRt != null ? giveupRt.rect.width : 0f;
                if (w <= 1f) w = 200f;
                float half = (w + 8f) * 0.5f;   // 两个按钮之间留 8px 间隙
                if (!hasUpgrade)
                {
                    var btnGo = CodexUI.CloneMenuButton(giveup.gameObject, proot, "LMaxCodexButton", "升级图鉴", CodexUI.OpenUpgradeCodex, false);
                    PlacePauseButton(btnGo, -half);
                }
                if (!hasMonster)
                {
                    var btnGo = CodexUI.CloneMenuButton(giveup.gameObject, proot, "LMaxMonsterCodexButton", "怪物图鉴", CodexUI.OpenMonsterCodex, false);
                    PlacePauseButton(btnGo, half);
                }
                Debug.Log("[LMaxCodex] pause codex buttons injected (升级图鉴 + 怪物图鉴)");
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] pause button failed: " + e); }
        }

        // 把克隆出来的胶囊按钮挂到底部居中锚点，x 为相对屏幕中线的偏移
        static void PlacePauseButton(GameObject btnGo, float x)
        {
            var crt = btnGo.GetComponent<RectTransform>();
            if (crt == null) return;
            crt.anchorMin = new Vector2(0.5f, 0f);
            crt.anchorMax = new Vector2(0.5f, 0f);
            crt.pivot = new Vector2(0.5f, 0f);
            crt.anchoredPosition = new Vector2(x, 36f);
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
                var proot = pc.rootCanvas.transform;
                // 两个并列入口都要撤掉（升级图鉴 + 怪物图鉴）；漏掉任意一个都会在退出暂停后残留
                var t = proot.Find("LMaxCodexButton");
                if (t != null)
                {
                    t.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(t.gameObject);
                }
                var t2 = proot.Find("LMaxMonsterCodexButton");
                if (t2 != null)
                {
                    t2.gameObject.SetActive(false);
                    UnityEngine.Object.Destroy(t2.gameObject);
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxCodex] pause cleanup failed: " + e); }
        }
    }
}
