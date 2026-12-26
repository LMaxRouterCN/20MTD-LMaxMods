using System;
using BepInEx;
using flanne;
using flanne.Core;
using flanne.UI;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

namespace AutoFire
{
    // 自动开火 / Auto Fire
    // 原版开火读的是 Input System 输入动作「Fire」（按住 LMB = Fire 一直为 1；松开 = canceled → 停火）。
    // 本模组给这个动作直接加上 Ctrl 键的绑定（<Keyboard>/leftCtrl、rightCtrl），按住 Ctrl 走的完全是「按住左键」同一条输入路径
    // ——开火、停顿、自动换弹、开火时减速（ShootingState 的 moveSpeedMultiplier）全都和按住左键一模一样。
    // 进入战斗后：和原版一样在屏幕底部操作指引里多出一条「Ctrl (Hold)-自动开火」（整条克隆原版「Space (Toggle)-自动射击」那格，跟着原版一起显示/隐藏/排版）。
    [BepInPlugin(GUID, PluginName, Version)]
    public class AutoFirePlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.autofire";
        public const string PluginName = "Auto Fire";
        public const string Version = "1.0.0";

        internal void Awake()
        {
            var go = new GameObject("AutoFire");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<AutoFireWatcher>();
            Logger.LogMessage("[AutoFire] Awake — 自动开火 armed");
        }
    }

    internal sealed class AutoFireWatcher : MonoBehaviour
    {
        const string CtrlLeft = "<Keyboard>/leftCtrl";
        const string CtrlRight = "<Keyboard>/rightCtrl";
        PlayerController boundPc;   // 已处理过的那一局的 PlayerController
        bool hintDone;              // 本局底部操作指引是否已注入成功

        void Update()
        {
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null) { boundPc = null; hintDone = false; return; }   // 不在局内（主菜单 / 结算后）
                if (!ReferenceEquals(pc, boundPc))
                {
                    boundPc = pc;
                    hintDone = false;
                    AddCtrlBinding(pc);
                }
                // 原版指引可能要等战斗界面出来后文字才齐，没找到就隔几帧再试（每 8 帧一次，找到即停）
                if (!hintDone && (Time.frameCount & 7) == 0) hintDone = HudHint.Ensure("Ctrl", "自动开火");
            }
            catch (Exception e) { Debug.LogWarning("[AutoFire] Update failed: " + e); }
        }

        // 给原版「Fire」动作加上 Ctrl 键绑定（已加过就不重复加：同一份 actions 资产可能被多次复用）
        static void AddCtrlBinding(PlayerController pc)
        {
            var pi = pc.playerInput;
            if (pi == null) { Debug.LogWarning("[AutoFire] playerInput 为空，跳过"); return; }
            var actions = pi.actions;
            if (actions == null) { Debug.LogWarning("[AutoFire] actions 为空，跳过"); return; }
            var fire = actions.FindAction("Fire", false);
            if (fire == null) { Debug.LogWarning("[AutoFire] 找不到 Fire 动作"); return; }
            bool hasLeft = false, hasRight = false;
            foreach (var b in fire.bindings)
            {
                if (b.path == CtrlLeft) hasLeft = true;
                if (b.path == CtrlRight) hasRight = true;
            }
            if (!hasLeft) fire.AddBinding(CtrlLeft);
            if (!hasRight) fire.AddBinding(CtrlRight);
            Debug.Log("[AutoFire] Fire 动作加 Ctrl 绑定：left 已有=" + hasLeft + " right 已有=" + hasRight + " 绑定总数=" + fire.bindings.Count + " actionEnabled=" + fire.enabled);
        }
    }

    // 底部操作指引注入：
    // 原版每条指引是 ControlsDisplay/KBMControls 下的一格（比如 AutoAimControls：Keybind「Space」+ HoldPrompt「(Toggle)」+ Dash「-」+ Action「自动射击」）。
    // 这里找到「(Toggle)」那一格的父物体（整格），整格克隆到同一容器里（容器自己的布局组会自动把整排重新居中），
    // 拆掉克隆体上会自动改字的组件（KeybindDisplay 按动作刷新按键名、TextLocalizerUI 按语言刷新词条），再把三段字换成本模组的。
    internal static class HudHint
    {
        const string NodeName = "LMaxHint_AutoFire";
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