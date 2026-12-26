using System;
using System.Globalization;
using BepInEx;
using flanne;
using flanne.Player;
using TMPro;
using UnityEngine;

namespace LMaxInfoPanel
{
    // LMax 的信息面板 / LMax Info Panel
    // 在战斗 HUD 最上面那条等级条（LevelDisplay：「Level n」）的右边，实时显示当前的经验倍率：「经验倍率×n」。
    // 数据源是玩家身上的 flanne.Player.PlayerXP.xpMultiplier（StatMod）：
    //   GainXP(amount) 实际入账 = xpMultiplier.Modify(amount) = (amount + flat) * (1 + _multiplierBonus) * _multiplierReduction
    //   游戏里所有经验加成/减益都加在这个 StatMod 上（夏娜「快速学习」+40%、符文「成长」每级 +4%、难度词条的 XP 削减等），
    //   所以经验倍率 = xpMultiplier.Modify(1f)（原版从不给 xpMultiplier 加 flat，Modify(1) 就是纯倍率），每帧读一次实时刷新。
    // 不碰游戏逻辑、不改任何资产、无 Harmony 补丁：只是在原版 LevelDisplay 节点下面挂一个自己的 TMP 文本，跟着 HUD 一起显隐。
    [BepInPlugin(GUID, PluginName, Version)]
    public class InfoPanelPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.infopanel";
        public const string PluginName = "LMax Info Panel";
        public const string Version = "1.0.1";

        internal void Awake()
        {
            // 常驻承载物体：跨场景存活；真正的文本挂在每局战斗场景的 HUD 上（场景销毁时跟着销毁，下局重建）
            var go = new GameObject("LMaxInfoPanel");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<XPMultiplierDisplay>();
            Logger.LogMessage("[LMaxInfoPanel] Awake — 信息面板 armed");
        }
    }

    // 经验倍率文本：挂在原版 HUD 的 LevelDisplay 下面，位于「Level n」的右边
    internal sealed class XPMultiplierDisplay : MonoBehaviour
    {
        const string NodeName = "LMaxXPMultiplier";
        const float Gap = 24f;        // 与 LevelDisplay 右边缘的间距（画布单位，原版画布 800x450；1.0.1 从 6 拉到 24，离「Level n」远一点）
        const float FontScale = 1f;   // 字号相对原版「Level」标签的倍数
        const string Prefix = "经验倍率×";

        TMP_Text label;          // 我们自己的文本（场景切换后 Unity 判空，自动重建）
        float shownMult = float.NaN;
        bool warnLogged;

        void LateUpdate()
        {
            try
            {
                // 文本没了（还没进局 / 刚换场景）→ 尝试找 HUD 重建
                if (label == null)
                {
                    var pc0 = PlayerController.Instance;
                    if (pc0 == null) return;                       // 不在局内（主菜单 / 结算后）
                    var levelDisplay = FindLevelDisplay();
                    if (levelDisplay == null)
                    {
                        if (!warnLogged) { warnLogged = true; Debug.LogWarning("[LMaxInfoPanel] 找不到 HUD 的 LevelDisplay"); }
                        return;
                    }
                    label = FindOrCreate(levelDisplay);
                    if (label == null) return;
                    shownMult = float.NaN;
                }

                var pc = PlayerController.Instance;
                if (pc == null) return;
                var xp = pc.GetComponent<PlayerXP>();
                if (xp == null) xp = pc.GetComponentInChildren<PlayerXP>(true);
                if (xp == null || xp.xpMultiplier == null) return;

                // 经验倍率 = StatMod.Modify(1)：原版 GainXP 里 xpMultiplier.Modify(amount) 的纯倍率部分
                float mult = xp.xpMultiplier.Modify(1f);
                if (float.IsNaN(shownMult) || Mathf.Abs(mult - shownMult) > 0.0005f)
                {
                    shownMult = mult;
                    label.text = Prefix + mult.ToString("0.###", CultureInfo.InvariantCulture);
                }
            }
            catch (Exception e) { Debug.LogWarning("[LMaxInfoPanel] LateUpdate failed: " + e); }
        }

        // 战斗场景里的等级条：Canvas/HUDPanel/LevelDisplay（场景 level1 的固定层级）
        static Transform FindLevelDisplay()
        {
            var go = GameObject.Find("Canvas/HUDPanel/LevelDisplay");
            if (go != null) return go.transform;
            // 兜底：从原版 TimerUI 往上找同一个 HUD 面板下的 LevelDisplay
            var timer = UnityEngine.Object.FindObjectOfType<flanne.UI.TimerUI>();
            if (timer != null && timer.transform.parent != null)
                return timer.transform.parent.Find("LevelDisplay");
            return null;
        }

        // 找已注入的节点，没有就新建：以 LevelDisplay 的右上角为基准（锚点 (1,1)、枢轴 (0,1)、间距 Gap），
        // 这样「Level n」文本宽度变化 / LevelDisplay 挪位置 / 升级动画缩放时，文本都跟着走。
        static TMP_Text FindOrCreate(Transform levelDisplay)
        {
            var exist = levelDisplay.Find(NodeName);
            if (exist != null)
            {
                var existTmp = exist.GetComponent<TMP_Text>();
                if (existTmp != null) return existTmp;
            }

            // 取原版「Level」标签的字体、字号、颜色、材质，让新文本和 HUD 其他字一个画风
            var srcGo = levelDisplay.Find("Label");
            var src = srcGo != null ? srcGo.GetComponent<TMP_Text>() : null;

            var lrt = levelDisplay as RectTransform;
            float h = (lrt != null && lrt.rect.height > 0f) ? lrt.rect.height : 29.66f;

            var go = new GameObject(NodeName, typeof(RectTransform));
            var rt = (RectTransform)go.transform;
            rt.SetParent(levelDisplay, false);
            rt.anchorMin = new Vector2(1f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0f, 1f);
            rt.sizeDelta = new Vector2(280f, h);   // 宽给足，文本 Overflow 不换行
            rt.anchoredPosition = new Vector2(Gap, 0f);

            var tmp = go.AddComponent<TextMeshProUGUI>();
            if (src != null)
            {
                tmp.font = src.font;
                if (src.fontSharedMaterial != null) tmp.fontSharedMaterial = src.fontSharedMaterial;
                tmp.fontSize = src.fontSize * FontScale;
                tmp.color = src.color;
            }
            else
            {
                tmp.font = TMP_Settings.defaultFontAsset;
                tmp.fontSize = 23f;
                tmp.color = new Color(0.96f, 0.84f, 0.76f, 1f);
            }
            // 左对齐 + 垂直居中：必须用 Left（本版本 TMP 的枚举里 Left = 垂直 Middle + 水平 Left，即 513），不能用 MidlineLeft——
            // Midline 对齐的是字体自身的「中线」（x-height 中点，受降部空间影响），实际字形看起来比「Level n」偏低
            tmp.alignment = TextAlignmentOptions.Left;
            tmp.raycastTarget = false;
            tmp.overflowMode = TextOverflowModes.Overflow;     // 别让行框把 × 这类字形裁掉
            tmp.extraPadding = true;
            tmp.text = Prefix + "1";
            Debug.Log("[LMaxInfoPanel] 经验倍率文本已挂到 LevelDisplay 右侧（原版标签字号=" + (src != null ? src.fontSize.ToString("0.##") : "?")
                + " 颜色=" + (src != null ? src.color.ToString() : "?") + " 节点高度=" + h.ToString("0.##") + "）");
            return tmp;
        }
    }
}