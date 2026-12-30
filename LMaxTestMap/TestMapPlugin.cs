using BepInEx;
using BepInEx.Configuration;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LMaxTestMap
{
    // LMax的测试地图 / LMax Test Map
    // 入口：
    //   1. 选模式页面把鼠标移到屏幕右下角，会弹出「进入测试地图」按钮；
    //   2. 选模式页面用键盘依次按 1-3-3-2-3，直接进入测试地图。
    // 测试地图复用当前已选的角色 / 枪械 / 符文，底图使用森林·无尽的 PF_EndlessForestMap，
    // 但清空全部原版刷怪表；LMax的怪物和出怪会按地图名 LMaxTestMap 识别它，只保留莎布逃逸游走系统。
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class TestMapPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.lmaxrouter.mtd.testmap";
        public const string PluginName = "LMax的测试地图";
        public const string PluginVersion = "1.0.0";

        internal static TestMapPlugin Instance;

        private void Awake()
        {
            Instance = this;
            TestMapSettings.ResetDefaults();

            // 配置自播种：不改动玩法数值，只把入口热区 / 面板尺寸 / 召唤距离暴露出来，方便换分辨率或调布局。
            TestMapSettings.EntryHotZoneWidth = Mathf.Clamp(
                Config.Bind("UI", "EntryHotZoneWidth", 320f,
                    "选模式页面触发「进入测试地图」按钮的右下角热区宽度（参考分辨率 1920x1080 下的像素）").Value, 80f, 960f);
            TestMapSettings.EntryHotZoneHeight = Mathf.Clamp(
                Config.Bind("UI", "EntryHotZoneHeight", 180f,
                    "选模式页面触发「进入测试地图」按钮的右下角热区高度（参考分辨率 1920x1080 下的像素）").Value, 60f, 540f);
            TestMapSettings.PanelWidth = Mathf.Clamp(
                Config.Bind("UI", "PanelWidth", 1180f,
                    "测试面板宽度（参考分辨率 1920x1080 下的像素）").Value, 860f, 1900f);
            TestMapSettings.PanelHeight = Mathf.Clamp(
                Config.Bind("UI", "PanelHeight", 900f,
                    "测试面板高度（参考分辨率 1920x1080 下的像素）").Value, 620f, 1040f);
            TestMapSettings.SummonRadius = Mathf.Clamp(
                Config.Bind("Summon", "SummonRadius", 2.4f,
                    "召唤普通怪物时与玩家的初始距离（单位：游戏内世界单位）").Value, 1f, 12f);
            TestMapSettings.BossSummonRadius = Mathf.Clamp(
                Config.Bind("Summon", "BossSummonRadius", 5f,
                    "召唤高血量 Boss / 特殊怪时与玩家的初始距离（单位：游戏内世界单位）").Value, 1f, 16f);

            // 常驻会话对象：跨标题/战斗场景存活，负责入口按钮、键盘序列、测试面板与作弊状态。
            GameObject sessionGo = new GameObject("LMaxTestMapSession");
            Object.DontDestroyOnLoad(sessionGo);
            sessionGo.AddComponent<TestMapSession>();

            SceneManager.sceneLoaded += OnSceneLoadedForLog;
            Debug.Log("[LMax的测试地图] 已加载：选模式页面右下角悬停，或按 1-3-3-2-3 进入测试地图");
        }

        private void OnSceneLoadedForLog(Scene scene, LoadSceneMode mode)
        {
            Debug.Log("[LMax的测试地图] 场景加载完成: " + scene.name + " (" + mode + ")");
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoadedForLog;
        }
    }

    // 运行期可调参数（由插件入口从 BepInEx 配置写入；会话与 UI 只读这里）。
    internal static class TestMapSettings
    {
        internal const string TestMapName = "LMaxTestMap";
        internal const string TitleEntryHotKey = "13323";

        internal static float EntryHotZoneWidth = 320f;
        internal static float EntryHotZoneHeight = 180f;
        internal static float PanelWidth = 1180f;
        internal static float PanelHeight = 900f;
        internal static float SummonRadius = 2.4f;
        internal static float BossSummonRadius = 5f;

        internal static void ResetDefaults()
        {
            EntryHotZoneWidth = 320f;
            EntryHotZoneHeight = 180f;
            PanelWidth = 1180f;
            PanelHeight = 900f;
            SummonRadius = 2.4f;
            BossSummonRadius = 5f;
        }
    }
}