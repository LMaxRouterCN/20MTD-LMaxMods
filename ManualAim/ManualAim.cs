using System;
using System.Reflection;
using BepInEx;
using flanne;
using flanne.Core;
using flanne.UI;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ManualAim
{
    // 手动瞄准 / Manual Aim
    // 按住 Shift（左/右 Shift 都算）：子弹散布 ×0.4（-60%）、移速 ×0.8（-20%）；松开立即还原。
    // 只动原版属性修正器 flanne.StatMod 的倍率加成（和 LMaxLevelBoosts 同一套手法），不碰资产、不改游戏逻辑。
    // 进入战斗后：和原版一样在屏幕底部操作指引里多出一条「Shift (Hold)-手动瞄准」（整条克隆原版「Space (Toggle)-自动射击」那格，跟着原版一起显示/隐藏/排版）。
    [BepInPlugin(GUID, PluginName, Version)]
    public class ManualAimPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.manualaim";
        public const string PluginName = "Manual Aim";
        public const string Version = "1.1.0";

        internal void Awake()
        {
            var go = new GameObject("ManualAim");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<ManualAimWatcher>();
            Logger.LogMessage("[ManualAim] Awake — 手动瞄准 armed");
        }
    }

    // 每帧盯住：在局内（PlayerController.Instance != null）且未暂停时，Shift 按住 / 松开 切换两条属性的倍率。
    // 用「当前总倍率 × ratio」的增量写法（delta = (1 + bonus) × (ratio - 1)），撤回时乘倒数，精确可逆。
    internal sealed class ManualAimWatcher : MonoBehaviour
    {
        internal const float SpreadRatio = 0.4f;   // 散布 -60%（×0.4）
        internal const float MoveRatio = 0.8f;     // 移速 -20%
        // StatMod._multiplierBonus 是私有字段，读它才知道当前总倍率是多少（同 LMaxLevelBoosts）
        static readonly FieldInfo MultBonusField = AccessTools.Field(typeof(StatMod), "_multiplierBonus");
        bool applied;               // 当前是否已施加「手动瞄准」的倍率
        PlayerController boundPc;   // 已挂上操作指引的那一局的 PlayerController
        bool hintDone;              // 本局底部操作指引是否已注入成功

        void Update()
        {
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null) { applied = false; boundPc = null; hintDone = false; return; }   // 不在局内（主菜单 / 结算后）
                if (!ReferenceEquals(pc, boundPc))
                {
                    // 新的一局：重新注入底部操作指引（旧局的对象已随场景销毁）
                    boundPc = pc;
                    applied = false;
                    hintDone = false;
                }
                // 原版指引可能要等战斗界面出来后文字才齐，没找到就隔几帧再试（每 8 帧一次，找到即停）
                if (!hintDone && (Time.frameCount & 7) == 0) hintDone = HudHint.Ensure("Shift", "手动瞄准");
                // 暂停时保持现状（暂停里不能动属性），恢复后再按 Shift 状态结算
                if (PauseController.isPaused) return;
                bool shift = false;
                var kb = UnityEngine.InputSystem.Keyboard.current;
                if (kb != null) shift = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                if (shift == applied) return;
                applied = shift;
                var stats = pc.stats;
                if (stats == null) return;
                float sp = shift ? SpreadRatio : 1f / SpreadRatio;
                float mv = shift ? MoveRatio : 1f / MoveRatio;
                ApplyRatio(stats, StatType.Spread, sp);      // 散布
                ApplyRatio(stats, StatType.MoveSpeed, mv);   // 移速
                Debug.Log("[ManualAim] 手动瞄准" + (shift ? "按住：散布×0.4、移速×0.8" : "松开：还原"));
            }
            catch (Exception e) { Debug.LogWarning("[ManualAim] Update failed: " + e); }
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

    // 底部操作指引注入：
    // 原版每条指引是 ControlsDisplay/KBMControls 下的一格（比如 AutoAimControls：Keybind「Space」+ HoldPrompt「(Toggle)」+ Dash「-」+ Action「自动射击」）。
    // 这里找到「(Toggle)」那一格的父物体（整格），整格克隆到同一容器里（容器自己的布局组会自动把整排重新居中），
    // 拆掉克隆体上会自动改字的组件（KeybindDisplay 按动作刷新按键名、TextLocalizerUI 按语言刷新词条），再把三段字换成本模组的。
    internal static class HudHint
    {
        const string NodeName = "LMaxHint_ManualAim";
        static TMP_Text injected;   // 已注入那格里的 Action 文本（场景换了自动失效）

        internal static bool Ensure(string keyText, string actionText)
        {
            try
            {
                if (injected != null)
                {
                    if (injected.transform.parent != null) return true;
                    injected = null;
                }
                // 1) 找原版「(Toggle)」那格
                TMP_Text toggle = null;
                foreach (var t in UnityEngine.Object.FindObjectsOfType<TMP_Text>())
                {
                    string s = t.text;
                    if (!string.IsNullOrEmpty(s) && (s == "(Toggle)" || s.Contains("(Toggle)"))) { toggle = t; break; }
                }
                if (toggle == null) { Debug.LogWarning("[HudHint] 找不到原版操作指引（(Toggle) 那格）"); return false; }
                var entry = toggle.transform.parent;      // 整格（挂 KeybindDisplay 的物体）
                var container = entry.parent;              // 整排的容器
                var node = container.Find(NodeName);
                if (node == null)
                {
                    var clone = UnityEngine.Object.Instantiate(entry.gameObject, container);
                    clone.name = NodeName;
                    // 拆掉会自动改字的组件：整格上的 KeybindDisplay（每帧按 InputActionReference 刷新按键名）
                    var kd = clone.GetComponent<KeybindDisplay>();
                    if (kd != null) UnityEngine.Object.Destroy(kd);
                    // 子级上的 TextLocalizerUI（按语言刷新「(Toggle)」「自动射击」）
                    foreach (var loc in clone.GetComponentsInChildren<TextLocalizerUI>(true)) UnityEngine.Object.Destroy(loc);
                    node = clone.transform;
                    node.SetAsLastSibling();
                    var lg = container.GetComponent<LayoutGroup>();
                    if (lg == null)
                    {
                        // 没有布局组：摆到上一格右边（间隔沿用原版格间距：取前两格的 anchoredPosition.x 差）
                        var rt = (RectTransform)node;
                        var c0 = (RectTransform)container.GetChild(0);
                        var c1 = (RectTransform)container.GetChild(1);
                        float step = c1.anchoredPosition.x - c0.anchoredPosition.x;
                        if (step <= 0f) step = 400f;
                        rt.anchoredPosition = new Vector2(c1.anchoredPosition.x + (container.childCount - 2) * step, c1.anchoredPosition.y);
                    }
                }
                // 2) 换字：Keybind / HoldPrompt / Action 三段
                var kb = node.Find("Keybind"); if (kb != null) { var t = kb.GetComponent<TMP_Text>(); if (t != null) t.text = keyText; }
                var hp = node.Find("HoldPrompt"); if (hp != null) { var t = hp.GetComponent<TMP_Text>(); if (t != null) t.text = "(Hold)"; }
                var ac = node.Find("Action"); if (ac != null) { var t = ac.GetComponent<TMP_Text>(); if (t != null) { t.text = actionText; injected = t; } }
                if (injected == null) { Debug.LogWarning("[HudHint] 克隆体里找不到 Action 文本"); return false; }
                // 3) 原版两侧文字都是右对齐：提示词从「(Toggle)」换成更短的「(Hold)」后，左端往右缩了一截，
                //    「键名→提示」之间的空隙就变大了。把按键名右移（原提示词宽 − 新提示词宽）补回去，空隙和原版一致。
                try
                {
                    var ohp = entry.Find("HoldPrompt");
                    var ohT = ohp != null ? ohp.GetComponent<TMP_Text>() : null;
                    var chp = hp != null ? hp.GetComponent<TMP_Text>() : null;
                    var ck = kb as RectTransform;
                    if (ohT != null && chp != null && ck != null)
                    {
                        ohT.ForceMeshUpdate(); chp.ForceMeshUpdate();
                        float w0 = ohT.textBounds.size.x, w1 = chp.textBounds.size.x;   // 原版「(Toggle)」/ 克隆「(Hold)」的字形宽度（本地单位）
                        string al = ohT.alignment.ToString();
                        float delta = al.Contains("Right") ? (w0 - w1) : (al.Contains("Center") ? (w0 - w1) * 0.5f : 0f);
                        if (delta > 0f) ck.anchoredPosition = new Vector2(ck.anchoredPosition.x + delta, ck.anchoredPosition.y);
                    }
                }
                catch (Exception e) { Debug.LogWarning("[HudHint] 空隙校正失败: " + e.Message); }
                return true;
            }
            catch (Exception e) { Debug.LogWarning("[HudHint] Ensure failed: " + e); return false; }
        }
    }
}