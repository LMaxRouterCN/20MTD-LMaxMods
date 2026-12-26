using System;
using System.Reflection;
using BepInEx;
using flanne;
using flanne.Core;
using flanne.Player;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace LMaxLevelBoosts
{
    // LMax 的等级增益 / LMax Level Boosts
    // 玩家在游戏里等级每比上一级大一级（升级），移速（MoveSpeed）、射速（FireRate）、子弹伤害（BulletDamage）就再 ×1.02；
    // 等级降回去（降级）就除回去（×1.02 的倒数）——保证「等级每高一级，这三项乘 102%」。
    // 只动原版属性修正器（flanne.StatMod 的倍率加成），不碰任何资产、不改游戏逻辑，新开一局属性自然重置。
    // 1.2.0 起：ESC 暂停时在角色左边显示一个信息框（标题 / 倍率 / 等级 / 移速·攻速·伤害 ×倍率 + 当前数值），带向左弹出动画。
    [BepInPlugin(GUID, PluginName, Version)]
    public class LevelBoostsPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.levelboosts";
        public const string PluginName = "LMax Level Boosts";
        public const string Version = "1.2.0";

        internal void Awake()
        {
            new Harmony(GUID).PatchAll();   // ESC 暂停面板：PauseState.Enter / Exit 挂面板
            // 常驻承载物体：跨场景存活，监听组件挂上去即可
            var go = new GameObject("LMaxLevelBoosts");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<LevelBoostWatcher>();
            Logger.LogMessage("[LMaxLevelBoosts] Awake — 等级增益 armed");
        }
    }

    // 等级监听器：每帧盯住玩家的 PlayerXP.level，和上次结算的等级一比——
    // 升了几级就把三条属性倍率连乘几次 1.02，降了几级就连除几次（×1.02^(-n)）。
    // 不用 OnLevelChanged 事件：它只在升级时触发（GainXP 里），降级不会发，轮询等级本身升级降级都覆盖。
    internal sealed class LevelBoostWatcher : MonoBehaviour
    {
        internal const float FactorPerLevel = 1.02f;   // 每比上一级大一级，乘 102%
        // StatMod._multiplierBonus 是私有字段，读它才知道当前总倍率是多少（StatMod 没暴露 getter）
        static readonly FieldInfo MultBonusField = AccessTools.Field(typeof(StatMod), "_multiplierBonus");
        PlayerXP tracked;   // 本局正在盯的 PlayerXP（换局 / 回主菜单后自动换）
        int lastLevel;      // 上次结算时的等级（开局初值 = 当前等级，不补乘）

        void Update()
        {
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null) { tracked = null; return; }   // 不在局内（主菜单 / 结算后）不盯
                var xp = pc.GetComponent<PlayerXP>();
                if (xp == null) xp = pc.GetComponentInChildren<PlayerXP>(true);
                if (xp == null) return;
                if (!ReferenceEquals(xp, tracked))
                {
                    // 新开一局是新的 PlayerXP：只记下当前等级当基准，不动属性
                    tracked = xp;
                    lastLevel = xp.level;
                    return;
                }
                int level = xp.level;
                int step = level - lastLevel;
                if (step == 0) return;   // 等级没变
                lastLevel = level;
                if (pc.stats == null) return;
                // 升 n 级：ratio = 1.02^n；降 n 级：ratio = 1.02^(-n)（乘回去，正好抵消之前乘的）
                float ratio = Mathf.Pow(FactorPerLevel, step);
                ApplyRatio(pc.stats, StatType.MoveSpeed, ratio);      // 移速
                ApplyRatio(pc.stats, StatType.FireRate, ratio);        // 射速（攻速）
                ApplyRatio(pc.stats, StatType.BulletDamage, ratio);    // 子弹伤害
                Debug.Log("[LMaxLevelBoosts] 等级 " + (level - step) + " -> " + level + "，移速/射速/子弹伤害倍率 ×" + ratio);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxLevelBoosts] Update failed: " + e); }
        }

        // 把一条属性的当前总倍率 (1 + _multiplierBonus) 乘 ratio：
        // 原版 StatMod.Modify(x) = (x + flatBonus) * (1 + _multiplierBonus) * _multiplierReduction，
        // 新总倍率 = (1 + bonus) * ratio → 需要追加的增量 delta = (1 + bonus) * (ratio - 1)，AddMultiplierBonus(delta) 即可。
        static void ApplyRatio(StatsHolder stats, StatType type, float ratio)
        {
            var mod = stats[type];
            if (mod == null) return;
            float bonus = MultBonusField != null ? (float)MultBonusField.GetValue(mod) : 0f;
            mod.AddMultiplierBonus((1f + bonus) * (ratio - 1f));
        }
    }

    // ESC 暂停屏左侧信息框：进 PauseState 显示、离 PauseState 隐藏；每次显示时重算等级 / 倍率 / 当前数值
    internal static class LevelBoostPanel
    {
        const float Width = 340f;        // 框宽（屏幕像素）
        const float Height = 224f;       // 框高
        const float MarginLeft = 56f;    // 兜底：拿不到暂停菜单位置时才贴屏幕左边
        const string Title = "LMaxLevelBoosts";
        const float Pad = 16f;           // 框内边距
        const float RowH = 32f;          // 行高
        const int TitleSize = 24;        // 标题字号
        const int RowSize = 20;          // 正文行字号

        static GameObject canvasGo;
        static RectTransform panelRt;
        static TMP_Text levelText;
        static TMP_Text moveLabel, moveValue;
        static TMP_Text fireLabel, fireValue;
        static TMP_Text dmgLabel, dmgValue;

        internal static void Show()
        {
            try
            {
                if (canvasGo == null) Build();
                ApplyLayout();   // 每次显示时重新定位（暂停菜单 RectTransform 此时已 Show，位置可读）
                Refresh();
                canvasGo.SetActive(true);   // 激活时 SlideOutLeft.OnEnable 会重新播「向左弹出」动画
            }
            catch (Exception e) { Debug.LogWarning("[LMaxLevelBoosts] panel show failed: " + e); }
        }

        // 定位：游戏自己的暂停菜单（继续/选项/多重能力/放弃）在角色右边；本框以屏幕中线为轴镜像到角色左边，
        // 垂直方向与暂停菜单同一水平带——两边对称，不管什么分辨率/相机偏移都跟着暂停菜单走。
        // 拿不到暂停菜单（gc/pauseMenu 为空）时退回兜底位置：贴屏幕左侧、垂直居中偏上。
        static void ApplyLayout()
        {
            float sw = Screen.width, sh = Screen.height;
            float left = MarginLeft, top = (sh - Height) * 0.5f - 40f;
            var gc = UnityEngine.Object.FindObjectOfType<GameController>();
            if (gc != null && gc.pauseMenu != null)
            {
                var prt = gc.pauseMenu.GetComponent<RectTransform>();
                if (prt != null)
                {
                    var corners = new Vector3[4];
                    prt.GetWorldCorners(corners);
                    // 世界坐标 → 屏幕像素：ScreenSpaceCamera 画布要走它自己的相机（Overlay 画布不用转）
                    var canvas = prt.GetComponentInParent<Canvas>();
                    var cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) ? canvas.worldCamera : null;
                    float xMin = float.MaxValue, xMax = float.MinValue, yMin = float.MaxValue, yMax = float.MinValue;
                    for (int i = 0; i < 4; i++)
                    {
                        Vector2 p = RectTransformUtility.WorldToScreenPoint(cam, corners[i]);
                        if (p.x < xMin) xMin = p.x;
                        if (p.x > xMax) xMax = p.x;
                        if (p.y < yMin) yMin = p.y;
                        if (p.y > yMax) yMax = p.y;
                    }
                    // 镜像：暂停菜单左边缘离屏幕中线多远，本框右边缘就离中线多远；垂直中心对齐暂停菜单中心
                    left = sw - xMin - Width;
                    top = sh - (yMin + yMax) * 0.5f - Height * 0.5f;
                }
            }
            panelRt.anchoredPosition = new Vector2(left, -top);   // 顶左原点：y 向下为负
            var slide = panelRt.GetComponent<SlideOutLeft>();
            if (slide != null)
            {
                slide.to = panelRt.anchoredPosition;
                slide.from = new Vector2(slide.to.x + 56f, slide.to.y);   // 从右边 56px 处滑进来
            }
        }

        internal static void Hide()
        {
            if (canvasGo != null && canvasGo.activeSelf) canvasGo.SetActive(false);
        }

        static void Build()
        {
            var font = GetSceneFont();
            float sw = Screen.width, sh = Screen.height;

            // 独立 Overlay Canvas：游戏暂停界面是 ScreenSpaceCamera 画布，Overlay 天然盖在它上面；
            // 层级 32755 —— 在升级图鉴（LMaxCodex 的 32760）下面、图鉴打开时本框被压在后面
            canvasGo = new GameObject("LMaxLevelBoostsPanel", typeof(Canvas));
            UnityEngine.Object.DontDestroyOnLoad(canvasGo);
            var cv = canvasGo.GetComponent<Canvas>();
            cv.renderMode = RenderMode.ScreenSpaceOverlay;
            cv.sortingOrder = 32755;
            var cvRt = canvasGo.GetComponent<RectTransform>();
            cvRt.sizeDelta = new Vector2(sw, sh);
            canvasGo.SetActive(false);

            // 框：初始放在兜底位置，每次 Show 时由 ApplyLayout 按暂停菜单镜像到角色左边
            panelRt = NewRect("panel", canvasGo.transform, new Rect(MarginLeft, (sh - Height) * 0.5f - 40f, Width, Height));
            var bg = panelRt.gameObject.AddComponent<Image>();
            bg.color = new Color(0.09f, 0.07f, 0.05f, 0.95f);
            bg.raycastTarget = false;
            // 「向左弹出」动画：从右边 56px 处滑到最终位置，easeOutBack 带一点过冲（会稍微越过一点点再弹回）
            var slide = panelRt.gameObject.AddComponent<SlideOutLeft>();
            slide.to = panelRt.anchoredPosition;
            slide.from = new Vector2(slide.to.x + 56f, slide.to.y);

            float innerW = Width - Pad * 2f;
            float y = 10f;
            // 标题行
            var title = MakeText("title", panelRt, font, TitleSize, new Rect(Pad, y, innerW, 34f), TextAlignmentOptions.Left);
            title.text = "<b>" + Title + "</b>";
            y += 40f;
            // 倍率行（静态：每级 ×1.02）
            var rate = MakeText("rate", panelRt, font, RowSize, new Rect(Pad, y, innerW, RowH), TextAlignmentOptions.Left);
            rate.text = "倍率:×" + LevelBoostWatcher.FactorPerLevel.ToString("0.##") + "/级";
            y += RowH;
            // 等级行
            levelText = MakeText("level", panelRt, font, RowSize, new Rect(Pad, y, innerW, RowH), TextAlignmentOptions.Left);
            y += RowH;
            // 三条属性行：左「移速:×1.04」+ 右侧整段「当前<n>」右对齐（「当前」两字跟着数值一起贴右边）
            const float valW = 110f;   // 右侧数值列宽（同一右边界 → 右对齐）
            float labelW = innerW - valW;
            float valX = Pad + labelW;
            moveLabel = MakeText("moveLabel", panelRt, font, RowSize, new Rect(Pad, y, labelW, RowH), TextAlignmentOptions.Left);
            moveValue = MakeText("moveValue", panelRt, font, RowSize, new Rect(valX, y, valW, RowH), TextAlignmentOptions.TopRight);
            y += RowH;
            fireLabel = MakeText("fireLabel", panelRt, font, RowSize, new Rect(Pad, y, labelW, RowH), TextAlignmentOptions.Left);
            fireValue = MakeText("fireValue", panelRt, font, RowSize, new Rect(valX, y, valW, RowH), TextAlignmentOptions.TopRight);
            y += RowH;
            dmgLabel = MakeText("dmgLabel", panelRt, font, RowSize, new Rect(Pad, y, labelW, RowH), TextAlignmentOptions.Left);
            dmgValue = MakeText("dmgValue", panelRt, font, RowSize, new Rect(valX, y, valW, RowH), TextAlignmentOptions.TopRight);
        }

        // 每次显示时按当前等级 / 当前属性刷新文字
        static void Refresh()
        {
            int level = 1;
            float moveV = 0f, fireV = 0f, dmgV = 0f;
            bool have = false;
            var pc = PlayerController.Instance;
            if (pc != null)
            {
                var xp = pc.GetComponent<PlayerXP>();
                if (xp == null) xp = pc.GetComponentInChildren<PlayerXP>(true);
                if (xp != null) level = Mathf.Max(1, xp.level);
                moveV = pc.finalMoveSpeed;   // 原版属性：stats[MoveSpeed].Modify(movementSpeed)
                if (pc.gun != null)
                {
                    // 攻速 = 每秒射击次数 = 1 / shotCooldown（和武器面板的「射速」同口径）；伤害 = gun.damage
                    float cd = pc.gun.shotCooldown;
                    fireV = cd > 0.0001f ? 1f / cd : 0f;
                    dmgV = pc.gun.damage;
                }
                have = true;
            }
            float mult = Mathf.Pow(LevelBoostWatcher.FactorPerLevel, level - 1);
            string m = "×" + mult.ToString("0.###");
            levelText.text = "等级:" + level;
            moveLabel.text = "移速:" + m;
            fireLabel.text = "攻速:" + m;
            dmgLabel.text = "伤害:" + m;
            // 右对齐列整段是「当前<数值>」：右边界对齐，「当前」两字跟着数值一起走
            moveValue.text = "当前" + (have ? moveV.ToString("0.##") : "—");
            fireValue.text = "当前" + (have ? fireV.ToString("0.##") : "—");
            dmgValue.text = "当前" + (have ? dmgV.ToString("0.##") : "—");
        }

        static TMP_FontAsset GetSceneFont()
        {
            var t = UnityEngine.Object.FindObjectsOfType<TMP_Text>();
            return t.Length > 0 ? t[0].font : TMP_Settings.defaultFontAsset;
        }

        // 顶左原点语义：rect 的 (x,y)=父物体左上角、y 向下；锚点/枢轴均为顶左（与图鉴同套写法）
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
            tmp.overflowMode = TextOverflowModes.Overflow;   // 别让行框把 × 之类的字形裁掉
            tmp.extraPadding = true;
            return tmp;
        }

        // 向左弹出：显示时从右侧偏移 56px 处滑到最终位置；easeOutBack 末段会稍微冲过头（往左一点）再弹回来
        internal sealed class SlideOutLeft : MonoBehaviour
        {
            public Vector2 from;
            public Vector2 to;
            public float duration = 0.26f;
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
                t += Time.unscaledDeltaTime;   // 暂停时 timeScale = 0，必须用 unscaled
                float k = Mathf.Clamp01(t / duration);
                Apply(k);
                if (k >= 1f) played = true;   // 不 disable 组件：下次窗口重新激活时 OnEnable 还要再播一遍
            }

            void Apply(float k)
            {
                const float c1 = 1.1f, c3 = c1 + 1f;   // easeOutBack 的经典系数
                float x = k - 1f;
                float e = 1f + c3 * x * x * x + c1 * x * x;
                ((RectTransform)transform).anchoredPosition = Vector2.LerpUnclamped(from, to, e);
            }
        }
    }

    // 进 ESC 暂停状态：PauseState.Enter 执行完（pauseMenu / powerupListUI 已 Show）后把信息框显示出来
    [HarmonyPatch(typeof(PauseState), "Enter")]
    internal static class PauseEnterPatch
    {
        static void Postfix() { LevelBoostPanel.Show(); }
    }

    // 离开 ESC 暂停状态（恢复战斗 / 进设置 / 协同 / 放弃）：把信息框收起来
    [HarmonyPatch(typeof(PauseState), "Exit")]
    internal static class PauseExitPatch
    {
        static void Postfix() { LevelBoostPanel.Hide(); }
    }
}