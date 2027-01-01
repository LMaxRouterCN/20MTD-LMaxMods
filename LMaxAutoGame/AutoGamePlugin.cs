using System.Reflection;
using BepInEx;
using BepInEx.Logging;
using flanne;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;

namespace LMaxAutoGame
{
    // 自动游戏模组入口：只负责读配置、打 Harmony 补丁、创建常驻的自动托管对象。
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class AutoGamePlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.lmaxrouter.mtd.autogame";
        public const string PluginName = "LMax的自动游戏模组";
        public const string PluginVersion = "1.2.0";

        internal static AutoGamePlugin Instance;
        internal static ManualLogSource Log;

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            // 读取/自播种全部可调参数
            AutoGameSettings.Load(Config);

            // 拦截原版空格自动瞄准切换：避免 Ctrl+Alt+Space 或托管期间误改原版 autoAim
            AutoGamePatches.Apply();

            // 托管控制器 + 屏幕提示，跨场景常驻
            GameObject go = new GameObject("LMaxAutoGame");
            DontDestroyOnLoad(go);
            go.AddComponent<AutoGameBot>();
            go.AddComponent<AutoGameHud>();

            Log.LogInfo("[LMaxAutoGame] loaded version=" + PluginVersion
                + " defaultEnabled=" + AutoGameSettings.DefaultEnabled
                + " overlay='" + AutoGameSettings.OverlayText + "'");
        }
    }

    // Harmony 补丁集合：本模组只改一处——原版 ShootingCursor.OnAutoAimToggle 的前缀拦截。
    internal static class AutoGamePatches
    {
        private static bool _applied;

        internal static void Apply()
        {
            if (_applied) return;
            _applied = true;

            MethodInfo target = AccessTools.Method(typeof(ShootingCursor), "OnAutoAimToggle");
            if (target == null)
            {
                AutoGamePlugin.Log.LogWarning("[LMaxAutoGame] 找不到 ShootingCursor.OnAutoAimToggle，跳过自动瞄准拦截补丁");
                return;
            }
            MethodInfo prefix = typeof(AutoGamePatches).GetMethod(nameof(OnAutoAimTogglePrefix), BindingFlags.Static | BindingFlags.NonPublic);
            Harmony harmony = new Harmony(AutoGamePlugin.PluginGuid + ".autogame");
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
        }

        // 返回 false 表示跳过原版 OnAutoAimToggle：托管启用期间，或玩家正按住 Ctrl+Alt 准备按 Space 开关托管时。
        private static bool OnAutoAimTogglePrefix()
        {
            return !AutoGameInputGuard.ShouldSuppressAutoAim();
        }
    }

    // 供补丁查询的静态判断：不依赖场景里的对象引用是否还活着（Unity 对象已销毁时 == null 仍然成立）。
    internal static class AutoGameInputGuard
    {
        internal static bool ShouldSuppressAutoAim()
        {
            AutoGameBot bot = AutoGameBot.Instance;
            if (bot != null && bot.SuppressesAutoAimInput) return true;

            Keyboard kb = Keyboard.current;
            if (kb == null) return false;
            bool ctrl = kb.leftCtrlKey.isPressed || kb.rightCtrlKey.isPressed;
            bool alt = kb.leftAltKey.isPressed || kb.rightAltKey.isPressed;
            return ctrl && alt;
        }
    }
}
