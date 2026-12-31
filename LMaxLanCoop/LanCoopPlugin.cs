using System;
using System.Collections;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using flanne;
using flanne.Core;
using flanne.Player;
using HarmonyLib;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

namespace LMaxLanCoop
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class LanCoopPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.lmaxrouter.mtd.lancoop";
        public const string PluginName = "LMax的局域网状态同步联机";
        public const string PluginVersion = "0.3.0";

        internal static LanCoopPlugin Instance;
        internal static ManualLogSource Log;

        internal static float SnapshotRate = 15f;
        internal static float InputRate = 20f;
        internal static bool ShowHud = true;
        internal static int ConfiguredPort = 47820;
        internal static string ConfiguredIp = "127.0.0.1";
        internal static bool SharedCamera = true;
        internal static float SharedCameraPadding = 1.8f;
        internal static float SharedCameraMaxZoom = 1.75f;
        internal static bool AutoReconnect = true;
        internal static float ReconnectTimeout = 15f;
        internal static string AutoRole = null; // "host" / "client" 来自命令行，用于隔离桌面的自动化测试

        private float _nextGunCatalogScanAt;

        // 标题界面有 GunMenu 的全量 GunData，趁这时把全枪型弹体目录缓存下来，后续战斗场景解析客户端任意枪弹体都不缺。
        private void Update()
        {
            if (SceneManager.GetActiveScene().name != "TitleScreen") return;
            if (Time.unscaledTime < _nextGunCatalogScanAt) return;
            _nextGunCatalogScanAt = Time.unscaledTime + 1f;
            CoopSession.CaptureGunCatalog();
        }

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            ConfigEntry<int> portCfg = Config.Bind("Network", "Port", 47820, "UDP 监听/连接端口（主机监听、客户端连接）。");
            ConfigEntry<string> ipCfg = Config.Bind("Network", "ConnectAddress", "127.0.0.1", "客户端要连接的主机 IP 或局域网地址。");
            ConfigEntry<float> snapCfg = Config.Bind("Network", "SnapshotRate", 15f, "主机每秒发送的状态快照次数。");
            ConfigEntry<float> inputCfg = Config.Bind("Network", "InputRate", 20f, "客户端每秒上传的输入次数。");
            ConfigEntry<bool> hudCfg = Config.Bind("UI", "ShowHud", true, "是否显示左上角的联机状态面板与按键提示。");
            ConfigEntry<bool> sharedCamCfg = Config.Bind("Camera", "SharedCamera", true, "联机时让镜头跟随两名玩家的中点并按距离自动拉远；关闭后保持原版单人镜头。");
            ConfigEntry<float> sharedCamPadCfg = Config.Bind("Camera", "SharedCameraPadding", 1.8f, "共享镜头在两名玩家外围预留的世界单位边距。");
            ConfigEntry<float> sharedCamZoomCfg = Config.Bind("Camera", "SharedCameraMaxZoom", 1.75f, "共享镜头相对原版 orthographicSize 的最大放大倍数（避免拉得过远）。");
            ConfigEntry<bool> autoReconnectCfg = Config.Bind("Network", "AutoReconnect", true, "客户端与主机失联后，是否在同一局战斗内自动重试连接直到 ReconnectTimeout 秒。");
            ConfigEntry<float> reconnectTimeoutCfg = Config.Bind("Network", "ReconnectTimeout", 15f, "客户端自动重连的最长尝试窗口（秒），从检测到断线开始计算。");

            ConfiguredPort = portCfg.Value;
            ConfiguredIp = ipCfg.Value;
            SnapshotRate = Mathf.Clamp(snapCfg.Value, 5f, 60f);
            InputRate = Mathf.Clamp(inputCfg.Value, 5f, 60f);
            ShowHud = hudCfg.Value;
            SharedCamera = sharedCamCfg.Value;
            SharedCameraPadding = Mathf.Clamp(sharedCamPadCfg.Value, 0f, 10f);
            SharedCameraMaxZoom = Mathf.Clamp(sharedCamZoomCfg.Value, 1f, 4f);
            AutoReconnect = autoReconnectCfg.Value;
            ReconnectTimeout = Mathf.Clamp(reconnectTimeoutCfg.Value, 3f, 120f);

            // 命令行覆盖（--lmaxmp-port= / --lmaxmp-ip= / --lmaxmp-auto=host|client），不写回配置文件。
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i];
                if (a.StartsWith("--lmaxmp-port=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(a.Substring("--lmaxmp-port=".Length), out int p)) ConfiguredPort = Mathf.Clamp(p, 1, 65535);
                }
                else if (a.StartsWith("--lmaxmp-ip=", StringComparison.OrdinalIgnoreCase))
                {
                    ConfiguredIp = a.Substring("--lmaxmp-ip=".Length).Trim();
                }
                else if (a.StartsWith("--lmaxmp-auto=", StringComparison.OrdinalIgnoreCase))
                {
                    AutoRole = a.Substring("--lmaxmp-auto=".Length).Trim().ToLowerInvariant();
                }
            }

            CoopPatches.Apply();
            CoopSession session = CoopSession.Ensure();
            session.Configure(ConfiguredPort, ConfiguredIp);
            // 共享镜头组件常驻在会话对象上，内部按会话是否激活与配置开关决定是否接管 Camera.main。
            if (session.GetComponent<CoopSharedCamera>() == null) session.gameObject.AddComponent<CoopSharedCamera>();

            GameObject uiGo = new GameObject("LMaxLanCoopUi");
            DontDestroyOnLoad(uiGo);
            uiGo.AddComponent<CoopUi>();

            if (AutoRole == "host" || AutoRole == "client")
            {
                GameObject testGo = new GameObject("LMaxLanCoopAutoTest");
                DontDestroyOnLoad(testGo);
                AutoTestPilot pilot = testGo.AddComponent<AutoTestPilot>();
                pilot.Role = AutoRole;
            }

            Log.LogInfo("[LMaxLanCoop] loaded version=" + PluginVersion + " port=" + ConfiguredPort + " ip=" + ConfiguredIp
                + " snapshotRate=" + SnapshotRate + " inputRate=" + InputRate);
        }
    }

    // 游戏内联机入口：F8 建房 / F9 加入 / F10 断开，左上角显示状态面板。
    internal sealed class CoopUi : MonoBehaviour
    {
        private GUIStyle _labelStyle;
        private GUIStyle _boxStyle;
        private Texture2D _bgTex;
        private Font _font;

        private void Update()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            Keyboard kb = Keyboard.current;
            if (kb == null) return;

            // 只在战斗场景中允许启动/断开；结算后按 F10 也可以断开。
            bool inBattle = SceneManager.GetActiveScene().name == "Battle" && PlayerController.Instance != null;
            if (!inBattle) return;

            if (kb.f8Key.wasPressedThisFrame && s.Role == CoopRole.None)
            {
                if (!s.StartHost()) LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] F8 建房失败: " + s.LastError);
            }
            else if (kb.f9Key.wasPressedThisFrame && s.Role == CoopRole.None)
            {
                if (!s.StartClient(null)) LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] F9 加入失败: " + s.LastError);
            }
            else if (kb.f10Key.wasPressedThisFrame && (s.Role != CoopRole.None))
            {
                s.StopSession("手动断开 (F10)");
            }
        }

        private void EnsureStyles()
        {
            if (_font == null)
            {
                _font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 15);
            }
            if (_bgTex == null)
            {
                _bgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _bgTex.SetPixel(0, 0, new Color(0.05f, 0.08f, 0.06f, 0.78f));
                _bgTex.Apply();
            }
            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(GUI.skin.label)
                {
                    font = _font,
                    fontSize = 14,
                    richText = true,
                    wordWrap = true,
                    alignment = TextAnchor.UpperLeft,
                    padding = new RectOffset(10, 10, 8, 8),
                };
                _labelStyle.normal.textColor = new Color(0.85f, 0.97f, 0.85f, 1f);
            }
            if (_boxStyle == null)
            {
                _boxStyle = new GUIStyle(GUI.skin.box);
                _boxStyle.normal.background = _bgTex;
            }
        }

        private void OnGUI()
        {
            if (!LanCoopPlugin.ShowHud) return;
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            if (SceneManager.GetActiveScene().name != "Battle" || PlayerController.Instance == null) return;

            EnsureStyles();
            string text = BuildHudText(s);
            GUIContent content = new GUIContent(text);
            float width = Mathf.Min(560f, Screen.width - 20f);
            Vector2 size = _labelStyle.CalcSize(content);
            float height = Mathf.Max(30f, _labelStyle.CalcHeight(content, width - 20f) + 14f);
            Rect box = new Rect(10f, 10f, width, height);
            GUI.Box(box, GUIContent.none, _boxStyle);
            GUI.Label(new Rect(box.x, box.y, box.width, box.height), text, _labelStyle);
        }

        private static string BuildHudText(CoopSession s)
        {
            PlayerController pc = PlayerController.Instance;
            PlayerHealth ph = pc != null ? pc.playerHealth : null;
            string self = ph != null ? ("HP " + ph.hp + "/" + ph.maxHP + " 护盾 " + ph.shp) : "HP ?";
            if (s.Role == CoopRole.None || s.Phase == CoopPhase.Idle)
            {
                string err = string.IsNullOrEmpty(s.LastError) ? "" : ("\n<color=#ff9c7a>上次错误: " + s.LastError + "</color>");
                return "LMax 局域网状态同步联机 [MVP]\n"
                    + "F8 创建房间（主机）    F9 加入房间（客户端 → " + s.ConnectIp + ":" + s.Port + "）\n"
                    + "双方先各自进入一局战斗，再由一方按 F8、另一方按 F9。\n"
                    + "F10 断开会话    |    自己: " + self + err;
            }
            if (s.Phase == CoopPhase.Listening)
            {
                return "LMax 联机：<b>主机等待客户端连接</b>  UDP 端口 " + s.Port + "\n"
                    + "客户端进入战斗后按 F9（连接地址 " + s.ConnectIp + "）    F10 取消";
            }
            if (s.Phase == CoopPhase.Connecting)
            {
                return "LMax 联机：<b>正在连接主机</b> " + s.ConnectIp + ":" + s.Port + " ...    F10 取消";
            }
            if (s.Phase == CoopPhase.Failed)
            {
                return "LMax 联机：<color=#ff9c7a>" + (s.LastError ?? "连接失败") + "</color>\nF8 重试建房 / F9 重试加入";
            }
            if (s.IsHostActive)
            {
                CoopProxyAvatar proxy = s.RemoteAvatar;
                string peer = proxy != null ? ("客户端: 存活=" + proxy.IsAlive + " HP " + proxy.Hp + "/" + proxy.MaxHp + " 护盾 " + proxy.Shp) : "客户端代理未就绪";
                return "LMax 联机：<b>主机联机中</b>    UDP 端口 " + s.Port + "    F10 断开\n"
                    + peer + "\n"
                    + "自己: " + self + "    同步敌人 " + s.LastEnemyCount + " / 弹体 " + s.LastBulletCount + "    快照 " + s.LastSnapshotBytes + " B\n"
                    + "收到客户端开火请求 " + s.FireRequestsAccepted + "（拒绝 " + s.FireRequestsRejected + "）";
            }
            if (s.IsClientActive)
            {
                return "LMax 联机：<b>客户端联机中</b>    主机 " + s.ConnectIp + ":" + s.Port + "    F10 断开\n"
                    + "自己: " + self + "    主机 HP " + s.HostHp + "/" + s.HostMaxHp + " 护盾 " + s.HostShp + "\n"
                    + "同步敌人 " + s.ClientEnemyPuppetCount + " / 弹体 " + s.ClientBulletPuppetCount;
            }
            return s.StatusText ?? "LMax 联机";
        }
    }

    // 自动化实机测试：通过隐藏桌面 + 命令行参数启动两个隔离副本，自动进入战斗并完成建连、移动、开火、统计日志。
    internal sealed class AutoTestPilot : MonoBehaviour
    {
        public string Role;
        private bool _keepAlive;
        private bool _reconnectTest;
        private bool _farTest;
        private bool _viaMenu;
        private bool _dropInjected;
        private float _moveSeconds;
        private float _powerupWait;
        private float _movePhase;

        private IEnumerator Start()
        {
            _keepAlive = Array.IndexOf(Environment.GetCommandLineArgs(), "--lmaxmp-auto-keepalive") >= 0;
            _reconnectTest = Array.IndexOf(Environment.GetCommandLineArgs(), "--lmaxmp-auto-reconnect") >= 0;
            _farTest = Array.IndexOf(Environment.GetCommandLineArgs(), "--lmaxmp-auto-far") >= 0;
            _viaMenu = Array.IndexOf(Environment.GetCommandLineArgs(), "--lmaxmp-auto-viamenu") >= 0;
            yield return new WaitForSecondsRealtime(1.5f);
            if (_viaMenu)
            {
                // 回归测试用：模拟正常玩家先经过标题界面选枪，再进入战斗，检验全枪型弹体目录是否被完整抓取。
                SceneManager.LoadScene("TitleScreen", LoadSceneMode.Single);
                yield return new WaitForSecondsRealtime(2.5f);
            }
            LanCoopPlugin.Log.LogInfo("[AutoTest] role=" + Role + " loading Battle scene keepAlive=" + _keepAlive);
            SceneManager.LoadScene("Battle", LoadSceneMode.Single);

            float deadline = Time.realtimeSinceStartup + 12f;
            while (Time.realtimeSinceStartup < deadline)
            {
                if (PlayerController.Instance != null && FindObjectOfType<GameController>()?.CurrentState is CombatState) break;
                yield return null;
            }
            yield return new WaitForSecondsRealtime(1.0f);

            Camera testCam = Camera.main;
            if (testCam != null)
            {
                string comps = "";
                Component[] cs = testCam.GetComponents<Component>();
                for (int ci = 0; ci < cs.Length; ci++) comps += (ci > 0 ? "," : "") + (cs[ci] != null ? cs[ci].GetType().Name : "null");
                LanCoopPlugin.Log.LogInfo("[AutoTest] camera name=" + testCam.name + " ortho=" + testCam.orthographic
                    + " size=" + testCam.orthographicSize + " fieldOfView=" + testCam.fieldOfView
                    + " parent=" + (testCam.transform.parent != null ? testCam.transform.parent.name + "/" + testCam.transform.parent.parent?.name : "null")
                    + " comps=" + comps);
            }

            CoopSession session = CoopSession.Instance;
            if (session == null) yield break;
                // 长测时把主机本地玩家血量拉高，避免自动脚本站桩被围殴死导致提前结束；
                // 客户端血量由主机快照权威驱动，测试脚本不能强行回满（否则会反复触发受击事件）。
                if (_keepAlive && Role == "host" && PlayerController.Instance != null && PlayerController.Instance.playerHealth != null)
                {
                    PlayerController.Instance.playerHealth.maxHP = 20;
                    PlayerController.Instance.playerHealth.hp = 20;
                }
            if (Role == "host") session.StartHost();
            else session.StartClient(LanCoopPlugin.ConfiguredIp);

            deadline = Time.realtimeSinceStartup + 8f;
            while (Time.realtimeSinceStartup < deadline && !session.IsActive)
            {
                yield return null;
            }
            LanCoopPlugin.Log.LogInfo("[AutoTest] connect result active=" + session.IsActive + " phase=" + session.Phase + " err=" + session.LastError);
            if (Role == "host") LanCoopPlugin.Log.LogInfo("[AutoTest] gun pools " + session.DebugVerifyAllGunPools());

            float stopAt = Time.realtimeSinceStartup + 30f;
            float nextLog = 0f;
            float lastShot = 0f;
            bool injectedHostLevel = false;
            bool injectedClientLevel = false;
            // 主机和客户端走不同方向的路线，便于从代理体坐标验证输入同步确实来自对端。
            Vector3 origin = PlayerController.Instance != null ? PlayerController.Instance.transform.position : Vector3.zero;
            Vector3 target = Role == "host"
                ? origin + new Vector3(0f, 3f, 0f)
                : origin + (_farTest ? new Vector3(22f, 0f, 0f) : new Vector3(5f, 0f, 0f));
            int shots = 0;

            while (Time.realtimeSinceStartup < stopAt)
            {
                GameController gc = FindObjectOfType<GameController>();
                PlayerController pc = PlayerController.Instance;
                if (_keepAlive && Role == "host" && pc != null && pc.playerHealth != null && pc.playerHealth.hp > 0 && pc.playerHealth.hp < pc.playerHealth.maxHP)
                {
                    pc.playerHealth.hp = pc.playerHealth.maxHP; // 仅测试脚本：保持主机玩家高血量，不影响对端权威逻辑
                }

                // 测试脚本自动跳过升级弹窗：模拟玩家选完升级（直接回战斗状态），用于验证暂停同步与恢复。
                if (gc != null && gc.CurrentState is PowerupMenuState)
                {
                    _powerupWait += Time.unscaledDeltaTime;
                    // 3 秒兜底：若安装了 LMaxAutoGame，它会在约 0.7 秒自动确认升级并在约 1.7 秒回到 CombatState；
                    // 等待 3 秒可避免测试脚本与自动托管同时操作升级菜单。
                    if (_powerupWait > 3f)
                    {
                        _powerupWait = 0f;
                        LanCoopPlugin.Log.LogInfo("[AutoTest] dismissing PowerupMenuState role=" + Role);
                        if (PauseController.SharedInstance != null) PauseController.SharedInstance.UnPause();
                        gc.ChangeState<CombatState>();
                    }
                }
                else
                {
                    _powerupWait = 0f;
                }

                // 测试脚本：第 8 秒让主机本地升一级（验证主机升级弹窗暂停同步），
                // 第 18 秒由主机向客户端发一笔共享经验使客户端升级（验证客户端升级弹窗暂停同步）。
                float elapsed = Time.realtimeSinceStartup - (stopAt - 30f);
                PlayerXP xpComp = FindObjectOfType<PlayerXP>();
                if (_keepAlive && Role == "host" && session.IsActive && !injectedHostLevel && elapsed > 8f)
                {
                    injectedHostLevel = true;
                    LanCoopPlugin.Log.LogInfo("[AutoTest] injecting host level up xp level=" + (xpComp != null ? xpComp.level : -1));
                    if (xpComp != null) xpComp.GainXP(20f);
                }
                // 重连测试：第 6 秒模拟客户端断网 7 秒（覆盖主机 6 秒超时回 Listening + 客户端自动重连）。
                if (_reconnectTest && Role == "client" && session.IsActive && !_dropInjected && elapsed > 6f)
                {
                    _dropInjected = true;
                    session.DebugSimulateClientNetworkDrop(7f);
                }
                if (_keepAlive && Role == "host" && session.IsActive && !injectedClientLevel && elapsed > 18f)
                {
                    injectedClientLevel = true;
                    LanCoopPlugin.Log.LogInfo("[AutoTest] injecting shared xp to client level=" + (xpComp != null ? xpComp.level : -1));
                    session.OnHostXpPickup(100f);
                }

                if (gc != null && gc.CurrentState is CombatState && pc != null && pc.playerHealth != null && pc.playerHealth.hp > 0 && session.IsActive && !PauseController.isPaused)
                {
                    // 自动移动：先走到各自身份对应的目标点，然后原地小幅晃动
                    if (_moveSeconds < 1.4f)
                    {
                        _moveSeconds += Time.deltaTime;
                        pc.transform.position = Vector3.MoveTowards(pc.transform.position, target, 3.5f * Time.deltaTime);
                    }
                    else
                    {
                        _movePhase += Time.deltaTime * 1.5f;
                        Vector3 wobble = target + new Vector3(Mathf.Sin(_movePhase) * 0.4f, Mathf.Cos(_movePhase) * 0.4f, 0f);
                        pc.transform.position = Vector3.MoveTowards(pc.transform.position, wobble, 3.5f * Time.deltaTime);
                    }

                    // 自动开火：直接拉 Gun 的开火开关，不依赖输入设备（隐藏桌面没有真实键鼠）
                    if (pc.gun != null && Time.realtimeSinceStartup >= lastShot)
                    {
                        lastShot = Time.realtimeSinceStartup + 0.35f;
                        pc.gun.StartShooting();
                        shots++;
                    }
                }
                if (Time.realtimeSinceStartup >= nextLog)
                {
                    nextLog = Time.realtimeSinceStartup + 1f;
                    int hp = pc != null && pc.playerHealth != null ? pc.playerHealth.hp : -1;
                    string proxy = "";
                    if (session.IsHostActive && session.RemoteAvatar != null)
                    {
                        CoopProxyAvatar a = session.RemoteAvatar;
                        proxy = " proxyPos=" + a.transform.position.ToString("F1") + " proxyHp=" + a.Hp + "/" + a.MaxHp
                            + " peerDist=" + (pc != null ? Vector3.Distance(pc.transform.position, a.transform.position).ToString("F1") : "?");
                    }
                    string pos = pc != null ? pc.transform.position.ToString("F1") : "null";
                    string state = gc != null && gc.CurrentState != null ? gc.CurrentState.GetType().Name : "null";
                    int xpLevel = -1;
                    PlayerXP xpNow = FindObjectOfType<PlayerXP>();
                    if (xpNow != null) xpLevel = xpNow.level;
                    Camera camNow = Camera.main;
                    string camInfo = camNow != null
                        ? " cam=" + camNow.transform.position.ToString("F1") + " camSize=" + camNow.orthographicSize.ToString("F2")
                        : " cam=null";
                    LanCoopPlugin.Log.LogInfo("[AutoTest] t=" + (Time.realtimeSinceStartup - stopAt + 30f).ToString("F1")
                        + " role=" + Role + " phase=" + session.Phase + " state=" + state + " ts=" + Time.timeScale.ToString("F1")
                        + " pos=" + pos + " hp=" + hp + " lv=" + xpLevel
                        + " enemies=" + session.LastEnemyCount + " puppetsE=" + session.ClientEnemyPuppetCount + " bullets=" + session.LastBulletCount + " puppetsB=" + session.ClientBulletPuppetCount
                        + " fireReq=" + session.FireRequestsAccepted + "/" + session.FireRequestsRejected + " shots=" + shots + proxy + camInfo);
                }
                yield return null;
            }

            // 最终汇总
            PlayerController last = PlayerController.Instance;
            LanCoopPlugin.Log.LogInfo("[AutoTest] DONE role=" + Role + " active=" + session.IsActive + " phase=" + session.Phase
                + " lastHp=" + (last != null && last.playerHealth != null ? last.playerHealth.hp : -1)
                + " fireReq=" + session.FireRequestsAccepted + "/" + session.FireRequestsRejected
                + " puppetsE=" + session.ClientEnemyPuppetCount + " puppetsB=" + session.ClientBulletPuppetCount);
            yield return new WaitForSecondsRealtime(1f);
            Application.Quit();
        }
    }
}
