using System;
using BepInEx;
using flanne;
using flanne.Core;
using flanne.UI;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.UI;

namespace AutoFire
{
    // 自动开火 / Auto Fire
    // 原版开火读的是 Input System 输入动作「Fire」（按住 LMB = Fire 一直为 1；松开 = canceled → 停火）。
    // 本模组做成开关：按一下 Ctrl（左右都算）＝ 持续按住左键（一直开火），再按一下 Ctrl ＝ 松开（停火）。
    // 做法：往 Input System 里加一块「虚拟键盘」（不抢真实键盘的 Keyboard.current），只给 Fire 动作加一条专属于它的 <Keyboard>/scrollLock 绑定；
    // 开关 ON 时让虚拟键盘「按住 ScrollLock」并一直保持，OFF 时松开——对游戏来说和真的按住左键一模一样，
    // 开火、停顿、自动换弹、开火时减速（ShootingState 的 moveSpeedMultiplier）全都走原版同一条路径。
    // 进入战斗后：和原版一样在屏幕底部操作指引里多出一条「Ctrl (Toggle)-自动开火」（整条克隆原版「Space (Toggle)-自动射击」那格，跟着原版一起显示/隐藏/排版）。
    [BepInPlugin(GUID, PluginName, Version)]
    public class AutoFirePlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.autofire";
        public const string PluginName = "Auto Fire";
        public const string Version = "1.1.0";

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
        const string SimKeyPath = "<Keyboard>/scrollLock";   // 虚拟键盘的专用模拟键（ScrollLock 平常没人按，不会和游戏按键冲突）
        const string VirtualDeviceName = "LMaxAutoFireKeyboard";
        Keyboard virtualKb;         // 虚拟键盘（全局只建一次，InputSystem 的设备本来就不随场景销毁）
        PlayerController boundPc;   // 已处理过的那一局的 PlayerController
        bool hintDone;              // 本局底部操作指引是否已注入成功
        bool autoOn;                // 开关状态：true = 虚拟键盘按住 ScrollLock（持续开火）

        void Update()
        {
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null)
                {
                    // 不在局内（主菜单 / 结算后）：离开局内时把模拟按住松开，开关归零
                    if (autoOn) { autoOn = false; Release(); }
                    boundPc = null; hintDone = false;
                    return;
                }
                if (!ReferenceEquals(pc, boundPc))
                {
                    boundPc = pc;
                    hintDone = false;
                    autoOn = false;
                    Release();
                    Setup(pc);
                }
                // 原版指引可能要等战斗界面出来后文字才齐，没找到就隔几帧再试（每 8 帧一次，找到即停）
                if (!hintDone && (Time.frameCount & 7) == 0) hintDone = HudHint.Ensure("Ctrl", "自动开火");
                if (PauseController.isPaused) return;   // 暂停菜单里不响应
                var kb = Keyboard.current;
                if (kb == null) return;
                // Ctrl 按下沿：翻转开关（左右 Ctrl 都算，同一帧两个都按只算一次）
                if (kb.leftCtrlKey.wasPressedThisFrame || kb.rightCtrlKey.wasPressedThisFrame)
                {
                    autoOn = !autoOn;
                    Apply();
                    Debug.Log("[AutoFire] Ctrl 切换：自动开火 " + (autoOn ? "ON（持续按住左键）" : "OFF"));
                }
            }
            catch (Exception e) { Debug.LogWarning("[AutoFire] Update failed: " + e); }
        }

        // 进战斗时做两件事：没建过虚拟键盘就建一块（若它抢了 current 就把真实键盘让回 current）；给 Fire 动作补上专属的模拟绑定
        void Setup(PlayerController pc)
        {
            if (virtualKb == null)
            {
                var realKb = Keyboard.current;   // 建之前真正的键盘
                virtualKb = InputSystem.AddDevice<Keyboard>(VirtualDeviceName);
                // 新设备可能被 Input System 当成 current（最后使用的键盘）——被抢了就立刻让真实键盘重新成为 current，不影响游戏里的其它键盘判断
                if (realKb != null && !ReferenceEquals(Keyboard.current, realKb)) realKb.MakeCurrent();
                Debug.Log("[AutoFire] 已建虚拟键盘 deviceId=" + virtualKb.deviceId + " current=" + (Keyboard.current != null ? Keyboard.current.name : "null") + " devices=" + InputSystem.devices.Count);
            }
            var pi = pc.playerInput;
            if (pi == null) { Debug.LogWarning("[AutoFire] playerInput 为空，跳过"); return; }
            var actions = pi.actions;
            if (actions == null) { Debug.LogWarning("[AutoFire] actions 为空，跳过"); return; }
            var fire = actions.FindAction("Fire", false);
            if (fire == null) { Debug.LogWarning("[AutoFire] 找不到 Fire 动作"); return; }
            bool has = false;
            foreach (var b in fire.bindings) { if (b.path == SimKeyPath) { has = true; break; } }
            if (!has) fire.AddBinding(SimKeyPath);
            Debug.Log("[AutoFire] Fire 动作绑定模拟键：已有=" + has + " 绑定总数=" + fire.bindings.Count + " actionEnabled=" + fire.enabled);
        }

        // 把开关状态落到虚拟键盘上：ON = 按住 ScrollLock（保持该状态，游戏一直读为 1），OFF = 全松开
        void Apply()
        {
            if (virtualKb == null) return;
            InputSystem.QueueStateEvent(virtualKb, autoOn ? new KeyboardState(Key.ScrollLock) : new KeyboardState());
        }
        void Release() { if (virtualKb != null) InputSystem.QueueStateEvent(virtualKb, new KeyboardState()); }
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
                // 2) 换字：Keybind / HoldPrompt / Action 三段（本模组是「按一下开、再按一下关」的开关，提示词保持原版的「(Toggle)」）
                var kb = node.Find("Keybind"); if (kb != null) { var t = kb.GetComponent<TMP_Text>(); if (t != null) t.text = keyText; }
                var hp = node.Find("HoldPrompt"); if (hp != null) { var t = hp.GetComponent<TMP_Text>(); if (t != null) t.text = "(Toggle)"; }
                var ac = node.Find("Action"); if (ac != null) { var t = ac.GetComponent<TMP_Text>(); if (t != null) { t.text = actionText; injected = t; } }
                if (injected == null) { Debug.LogWarning("[HudHint] 克隆体里找不到 Action 文本"); return false; }
                return true;
            }
            catch (Exception e) { Debug.LogWarning("[HudHint] Ensure failed: " + e); return false; }
        }
    }
}