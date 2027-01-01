using System;
using System.Collections;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using flanne;
using flanne.Core;
using flanne.Player;
using flanne.TitleScreen;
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
        // 0.8.6：升级瞬间立即播回原版人物升级演出（闪白 + LevelupFX + 迷雾圈扩散），按 F/ESC 只负责打开选择面板。
        // 0.8.5：拾取范围改为读取玩家真实 PickupRange 碰撞体，本配置仅作为无法读取时的兜底半径（原版基础半径 2.0）
        // 0.8.4：单人隔离（目录懒抓取 + 补丁早退）；0.8.3：房客也拥有普通怪刷怪区（Boss 仍跟随房主位置）
        public const string PluginVersion = "0.8.6";

        internal static LanCoopPlugin Instance;
        internal static ManualLogSource Log;

        // 0.8.2：跨模组世界角色监听（可选集成入口，不需要引用联机程序集）。
        // 参数 true = 当前本地是远端权威的副本世界（RemoteReplica，房客战斗世界）；false = 本地权威（单机/房主）。
        private Action<bool> _worldRoleListeners;

        /// <summary>
        /// 0.8.2：注册世界角色变化监听器，并在注册时立刻回调一次当前角色。
        /// 供独立模组（如 LMaxMonstersAndSpawning）在组合根一次性接入后按事件开关本地模拟作用域；不再需要每帧查询或反射轮询。
        /// 返回 true 表示注册成功；listener 为 null 时返回 false。
        /// </summary>
        public bool RegisterWorldRoleListener(Action<bool> listener)
        {
            if (listener == null) return false;
            _worldRoleListeners += listener;
            try
            {
                // 立刻同步当前世界角色，调用方无需再自行查询一次
                listener(CoopWorldAuthority.IsClientDriven());
            }
            catch (Exception ex)
            {
                Log?.LogWarning("[LMaxLanCoop] 世界角色监听器首次回调失败: " + ex.Message);
            }
            return true;
        }

        // 0.8.2：会话层世界角色变化的分发入口（由 CoopSession 状态切换调用，仅主线程）
        internal static void NotifyWorldRoleChanged(bool isReplica)
        {
            LanCoopPlugin instance = Instance;
            Action<bool> handlers = instance != null ? instance._worldRoleListeners : null;
            if (handlers == null) return;
            Delegate[] list = handlers.GetInvocationList();
            for (int i = 0; i < list.Length; i++)
            {
                try
                {
                    ((Action<bool>)list[i])(isReplica);
                }
                catch (Exception ex)
                {
                    Log?.LogWarning("[LMaxLanCoop] 世界角色监听器回调失败: " + ex.Message);
                }
            }
        }

        internal static float SnapshotRate = 15f;
        internal static float InputRate = 20f;
        internal static bool ExtrapolationEnabled = true;       // 0.4.2：客户端按主机速度做快照间短外推
        internal static int EnemyExtrapolationMs = 120;          // 敌人最多外推毫秒数（0=不外推）
        internal static int BulletExtrapolationMs = 220;         // 弹体最多外推毫秒数（0=不外推）
        internal static bool LocalFirePrediction = true;         // 0.4.2：客户端开火本地预测弹道（幽灵弹）
        internal static int LocalFirePredictionTimeoutMs = 500;  // 预测弹道等待主机权威弹体接管的最长毫秒数
        internal static bool ShowHud = true;
        internal static int ConfiguredPort = 47820;
        internal static string ConfiguredIp = "127.0.0.1";
        internal static int DiscoveryPort = 47821;
        internal static float PeerTimeout = 5f;
        internal static bool SharedCamera = false; // 0.4.0：默认关闭共享镜头，每个玩家看自己的镜头
        internal static float SharedCameraPadding = 1.8f;
        internal static float SharedCameraMaxZoom = 1.75f;
        internal static bool AutoReconnect = true;
        internal static float ReconnectTimeout = 15f;
        internal static float ReviveSeconds = 3f;
        internal static float ReviveRadius = 1.4f;
        internal static float PickupRadius = 2f;
        internal static float PickupScanInterval = 0.25f;
        internal static int DropLevelsOnRevive = 5;
        // 0.4.3：拾取物被认领后飞向拾取者并播放原版吸附动画的时长（秒）
        internal static float PickupFlyDuration = 0.3f;
        // 0.4.3：房客被怪物近身命中时的击退力度与速度指数衰减系数（世界单位/秒、1/秒）
        internal static float EnemyKnockbackForce = 5f;
        internal static float KnockbackDamping = 16f;
        // 0.8.3：房客普通怪刷怪区开关与每个刷怪区统计在场怪物数量的半径倍率（相对原版 HordeSpawner.spawnRadius）
        internal static bool ClientSpawnZones = true;
        internal static float SpawnZoneCountRadiusMultiplier = 2f;
        // 0.4.3：客户端技能伤害场（HarmfulOnContact）向主机上报的间隔（秒）
        internal static float SkillFieldSendInterval = 0.1f;
        // 0.5.0：影子受击体伤害意图（ShadowDamage）的合并节流发送间隔（秒，可配置，禁止硬编码轮询）
        // 0.6.0：影子受击体的冻结/击退意图（ShadowStatus/ShadowKnockback）复用同一节流间隔
        internal static float ShadowDamageSendInterval = 0.05f;
        internal static string AutoRole = null;       // "host" / "client" 来自命令行，用于隔离桌面的自动化测试
        internal static int AutoLobbyMode = 0;        // 自动测试房主默认模式：0 标准 / 1 快速 / 2 无尽
        internal static int AutoLobbyMap = 0;         // 自动测试房主默认地图：0 森林 / 1 神庙 / 2 南瓜地
        internal static string AutoUiStage = null;    // 可选 UI 自动化阶段：page2 / page3（调试入口）
        internal static float AutoStartDelay = 0f;    // 自动测试：房主凑齐 2 人后延迟多少秒再自动开始（留时间截大厅图）
        internal static float AutoJoinDelay = 0f;     // 自动测试：客户端发现房间后延迟多少秒再加入（留时间截房间列表）
        internal static bool AutoOpenRename = false;  // 自动测试：房主大厅凑齐 2 人后打开改名弹窗供截图检查
        internal static int AutoCharIndex = -1;       // 自动测试：强制选择排序后的第 N 个角色（验证远端外观不同）
        internal static int AutoGunIndex = -1;        // 自动测试：强制选择排序后的第 N 把枪
        internal static float AutoFailDelay = -1f;    // 自动测试：战斗开始后 N 秒强制判负（验证全灭后重玩回大厅）
        internal static float AutoRetryDelay = -1f;   // 自动测试：结算界面出现后 N 秒自动点“重玩”（房主/房客共同默认）
        internal static float AutoRetryDelayHost = -1f;   // 自动测试：房主单独的结算后重玩延迟（验证谁点谁先回房间）
        internal static float AutoRetryDelayClient = -1f; // 自动测试：房客单独的结算后重玩延迟
        internal static float AutoLeaveAfter = -1f;   // 自动测试：回到大厅后 N 秒自动点“返回”（验证干净回到选枪界面）
        internal static float AutoQuitAfter = -1f;    // 自动测试：结算界面出现后 N 秒自动点“退出”（验证结算页退出房间回选枪界面）
        internal static string AutoPlayerName = null; // 自动测试/调试：启动时指定本地玩家名（双开同机共享 PlayerPrefs 时仍能验证不同名字）
        internal static float AutoReplayAfter = -1f;  // 自动测试：房主回到大厅后 N 秒自动再开一局（验证第二局客户端画面/特效）
        internal static string AutoRenameHost = null;   // 自动测试：房主进大厅凑齐 2 人后模拟改名（验证改名后的战斗名牌）
        internal static string AutoRenameClient = null; // 自动测试：房客进入大厅后模拟改名

        // 0.8.4：单人隔离——联机目录抓取挪到多人流程入口（CoopSession.EnterLobbyAsHost / JoinRoom），
        // 标题界面不再常驻每秒全量扫描资源，单人既不执行扫描也不持有枪械/角色资源强引用。
        // 同时各 Harmony 补丁的 helper 入口增加角色/阶段早退，单人热路径只做一两个 bool 判断。

        private void Awake()
        {
            Instance = this;
            Log = Logger;

            ConfigEntry<int> portCfg = Config.Bind("Network", "Port", 47820, "UDP 监听/连接端口（主机监听，客户端通过房间发现自动得到端口）。");
            ConfigEntry<string> ipCfg = Config.Bind("Network", "ConnectAddress", "127.0.0.1", "未使用房间发现时的手动连接地址（调试用）。");
            ConfigEntry<int> discCfg = Config.Bind("Network", "DiscoveryPort", 47821, "局域网房间发现 UDP 广播端口（主机监听查询，客户端向此端口广播查询）。");
            ConfigEntry<float> snapCfg = Config.Bind("Network", "SnapshotRate", 15f, "主机每秒发送的状态快照次数。");
            ConfigEntry<float> inputCfg = Config.Bind("Network", "InputRate", 20f, "客户端每秒上传的输入次数。");
            ConfigEntry<float> peerTimeoutCfg = Config.Bind("Network", "PeerTimeout", 5f, "主机判定成员掉线/离线尸体的超时秒数。");
            ConfigEntry<bool> hudCfg = Config.Bind("UI", "ShowHud", true, "是否显示战斗内的联机状态面板与救援条提示。");
            ConfigEntry<bool> sharedCamCfg = Config.Bind("Camera", "SharedCamera", false, "已停用：0.4.0 起每个玩家始终使用自己的原版镜头，不再共享/拉远镜头（保留配置项仅为兼容旧配置文件）。");
            ConfigEntry<float> sharedCamPadCfg = Config.Bind("Camera", "SharedCameraPadding", 1.8f, "共享镜头在玩家外围预留的世界单位边距。");
            ConfigEntry<float> sharedCamZoomCfg = Config.Bind("Camera", "SharedCameraMaxZoom", 1.75f, "共享镜头相对原版 orthographicSize 的最大放大倍数。");
            ConfigEntry<bool> autoReconnectCfg = Config.Bind("Network", "AutoReconnect", true, "客户端与主机失联后，是否在同一局战斗内自动重试连接直到 ReconnectTimeout 秒。");
            ConfigEntry<float> reconnectTimeoutCfg = Config.Bind("Network", "ReconnectTimeout", 15f, "客户端自动重连的最长尝试窗口（秒）。");
            ConfigEntry<float> reviveSecCfg = Config.Bind("Gameplay", "ReviveSeconds", 3f, "队友站在尸体上充满救援条所需秒数。");
            ConfigEntry<float> reviveRadiusCfg = Config.Bind("Gameplay", "ReviveRadius", 1.4f, "触发救援判定时队友与尸体的最大距离。");
            ConfigEntry<float> pickupRadiusCfg = Config.Bind("Gameplay", "PickupRadius", 2f,
                "无法读取玩家真实 PickupRange 碰撞体时的兜底拾取半径（原版基础半径 2.0；正常对局按每个玩家自己的实际拾取范围判定）。");
            ConfigEntry<float> pickupScanCfg = Config.Bind("Gameplay", "PickupScanInterval", 0.25f, "主机扫描场上拾取物的间隔秒数。");
            ConfigEntry<float> pickupFlyCfg = Config.Bind("Gameplay", "PickupFlyDuration", 0.3f, "拾取物被认领后飞向拾取者的动画时长（秒），到达后才结算奖励。");
            ConfigEntry<float> enemyKbForceCfg = Config.Bind("Gameplay", "EnemyKnockbackForce", 5f, "房客代理体被怪物近身命中时的击退初速度（世界单位/秒）。");
            ConfigEntry<float> kbDampingCfg = Config.Bind("Gameplay", "KnockbackDamping", 16f, "房客被击退速度的指数衰减系数（1/秒，越大停得越快）。");
            ConfigEntry<bool> clientSpawnZonesCfg = Config.Bind("Gameplay", "ClientSpawnZones", true,
                "房客也拥有和房主一样的普通怪刷怪区：主机按每个存活房客所在位置分别运行原版 HordeSpawner 普通怪刷怪；Boss 与模组环境/Boss 排期仍以房主位置为准。");
            ConfigEntry<float> spawnZoneRadiusCfg = Config.Bind("Gameplay", "SpawnZoneCountRadiusMultiplier", 2f,
                "每个玩家刷怪区统计在场怪物数量的半径 = 原版 HordeSpawner.spawnRadius × 该倍率（1~6）。玩家相距超过两倍该半径时各自独立计算上限。");
            ConfigEntry<float> skillFieldIntervalCfg = Config.Bind("Gameplay", "SkillFieldSendInterval", 0.1f, "房客本地持续伤害场（HarmfulOnContact）上报主机的间隔秒数。");
            ConfigEntry<float> shadowDamageIntervalCfg = Config.Bind("Gameplay", "ShadowDamageSendInterval", 0.05f, "房客影子受击体拦截到的伤害合并后发送给主机的间隔秒数（0.01~0.5）。");
            ConfigEntry<int> dropLevelsCfg = Config.Bind("Gameplay", "DropLevelsOnRevive", 5, "被队友救起时掉落的等级数（同时清空升级）。");
            // 0.8.0：大厅人机（全部数值可调，配置自播种；默认值与独立自动游戏模组一致）
            ConfigEntry<int> botMaxCfg = Config.Bind("Bot", "MaxCount", 3, "大厅最多可添加的人机数量（1~7）。");
            ConfigEntry<int> botMaxHpCfg = Config.Bind("Bot", "MaxHp", 3, "人机每局出生最大生命值（1~20）。");
            ConfigEntry<int> botMaxShpCfg = Config.Bind("Bot", "MaxShp", 3, "人机每局出生最大护盾值（0~20，且与 MaxHp 相加不超过 20）。");
            ConfigEntry<float> botSpeedCfg = Config.Bind("Bot", "MoveSpeed", 7.8f, "人机移动速度（世界单位/秒）。");
            ConfigEntry<float> botPreferredRangeCfg = Config.Bind("Bot", "PreferredRange", 4.2f, "人机理想交战距离（敌人体表），更近后撤、更远接近。");
            ConfigEntry<float> botFireRangeCfg = Config.Bind("Bot", "FireRange", 8.5f, "人机开火距离（敌人体表），超出时只走位不开火。");
            ConfigEntry<float> botRangeHysteresisCfg = Config.Bind("Bot", "RangeHysteresis", 0.9f, "人机射程带惰性区间，避免在边界抖动。");
            ConfigEntry<float> botStandoffCfg = Config.Bind("Bot", "StandoffStrength", 1.4f, "人机比理想射程更近时的后撤权重。");
            ConfigEntry<float> botApproachCfg = Config.Bind("Bot", "ApproachStrength", 0.9f, "人机比理想射程更远时的接近权重。");
            ConfigEntry<float> botEnemyAvoidPaddingCfg = Config.Bind("Bot", "EnemyAvoidPadding", 3.2f, "人机对敌人的软排斥起始体表距离。");
            ConfigEntry<float> botEnemyAvoidStrengthCfg = Config.Bind("Bot", "EnemyAvoidStrength", 2.4f, "人机远离敌人的基础权重。");
            ConfigEntry<float> botEnemyPredictionCfg = Config.Bind("Bot", "EnemyPredictionTime", 0.2f, "人机按敌人速度预测位置的提前秒数。");
            ConfigEntry<float> botOrbitDistanceCfg = Config.Bind("Bot", "OrbitDistance", 4.2f, "人机绕最近敌人移动的起始体表距离。");
            ConfigEntry<float> botOrbitStrengthCfg = Config.Bind("Bot", "OrbitStrength", 0.65f, "人机切向绕行权重。");
            ConfigEntry<float> botDensityRadiusCfg = Config.Bind("Bot", "EnemyDensityRadius", 7f, "人机统计敌人稀疏方向的半径。");
            ConfigEntry<float> botDensityStrengthCfg = Config.Bind("Bot", "EnemyDensityStrength", 1.1f, "人机朝敌人稀少方向移动的权重。");
            ConfigEntry<float> botProjRadiusCfg = Config.Bind("Bot", "ProjectileAvoidRadius", 4.5f, "人机检测敌方弹幕的半径。");
            ConfigEntry<float> botProjClearanceCfg = Config.Bind("Bot", "ProjectileClearance", 1.0f, "人机弹道闪避的安全横向距离。");
            ConfigEntry<float> botObstacleClearanceCfg = Config.Bind("Bot", "ObstacleClearance", 0.25f, "人机与树木/障碍实体外保留的最小间距。");
            ConfigEntry<float> botObstaclePaddingCfg = Config.Bind("Bot", "ObstacleAvoidPadding", 1.4f, "人机开始绕开树木/障碍物的外距离带。");
            ConfigEntry<float> botHazardClearanceCfg = Config.Bind("Bot", "HazardClearance", 0.35f, "人机避开爆炸/危险区外额外保留的安全边距。");
            ConfigEntry<float> botLeashReturnCfg = Config.Bind("Bot", "LeashReturnRange", 3f, "人机超出跟随/周旋半径后拉回力度达到满值的距离。");
            ConfigEntry<float> botLeashStrengthCfg = Config.Bind("Bot", "LeashStrength", 2.0f, "人机拉回跟随点/周旋点的权重。");
            ConfigEntry<float> botRescueAttractCfg = Config.Bind("Bot", "RescueAttractStrength", 3.2f, "人机救援倒地队友时朝目标移动的权重。");
            ConfigEntry<float> botRescueHoldCfg = Config.Bind("Bot", "RescueHoldRadius", 0.45f, "人机到达倒地队友该距离内后站定施救（世界单位）。");
            ConfigEntry<float> botRescueRiskRadiusCfg = Config.Bind("Bot", "RescueRiskRadius", 4.0f, "评估救援风险时统计倒地队友周围敌人的半径。");
            ConfigEntry<int> botRescueRiskEnemiesCfg = Config.Bind("Bot", "RescueRiskEnemyCount", 3, "人机只有 1 血且倒地队友周围敌人数达到该值、又没有其他存活队友接应时，先在附近周旋清怪再救，避免送死。");
            ConfigEntry<float> botRescueSearchCfg = Config.Bind("Bot", "RescueSearchRadius", 20f, "人机主动前往救援倒地队友的最大搜索半径。");
            ConfigEntry<int> botRescueCommitHpCfg = Config.Bind("Bot", "RescueCommitHp", 2, "人机生命值达到该值时即使风险高也会坚决救（1~20）。");
            ConfigEntry<float> botCautiousLeashCfg = Config.Bind("Bot", "CautiousLeashRadius", 5.5f, "人机谨慎救援时在倒地队友附近周旋的最大半径。");
            ConfigEntry<float> botFollowLeashCfg = Config.Bind("Bot", "FollowLeashRadius", 14f, "人机跟随房主时的最大活动半径。");
            ConfigEntry<float> botRescueAvoidScaleCfg = Config.Bind("Bot", "RescueEnemyAvoidScale", 0.65f, "人机救援途中对敌人的软排斥缩放（贴身硬回避始终保留）。");
            ConfigEntry<float> botRescueHardPaddingCfg = Config.Bind("Bot", "RescueEnemyHardPadding", 0.45f, "人机贴身硬回避开始生效的额外间距（世界单位）。");
            ConfigEntry<float> botProjectileAvoidCfg = Config.Bind("Bot", "ProjectileAvoidStrength", 3.0f, "人机闪避敌方弹幕的权重。");
            ConfigEntry<float> botObstacleAvoidCfg = Config.Bind("Bot", "ObstacleAvoidStrength", 3.5f, "人机绕开树木/障碍物的权重。");
            ConfigEntry<float> botHazardAvoidCfg = Config.Bind("Bot", "HazardAvoidStrength", 4.0f, "人机避开爆炸/范围伤害预警的权重。");
            ConfigEntry<float> botHazardScanCfg = Config.Bind("Bot", "HazardScanInterval", 0.06f, "人机扫描场上静态危险区的最短间隔秒数。");
            ConfigEntry<float> botTurnCfg = Config.Bind("Bot", "TurnSharpness", 16f, "人机走位方向平滑转向锐度。");
            ConfigEntry<float> botStopCfg = Config.Bind("Bot", "StopDeceleration", 12f, "人机无走位意图时方向回零速度。");
            ConfigEntry<float> botDamageCfg = Config.Bind("Bot", "DamageMultiplier", 1f, "人机弹体伤害倍率（1=与原版枪械一致）。");
            ConfigEntry<bool> botVerboseCfg = Config.Bind("Bot", "VerboseLog", false, "每秒输出人机状态日志（排查用）。");
            ConfigEntry<bool> extrapCfg = Config.Bind("Latency", "ExtrapolationEnabled", true, "主机快照附带速度，客户端在两帧快照之间按速度预测位置以降低显示延迟；关闭后只做位置平滑。");
            ConfigEntry<int> enemyExtrapCfg = Config.Bind("Latency", "EnemyExtrapolationMs", 120, "怪物位置最多外推的毫秒数（0=不外推）；冻结/特殊蓄力中的怪物始终不外推。");
            ConfigEntry<int> bulletExtrapCfg = Config.Bind("Latency", "BulletExtrapolationMs", 220, "弹体位置最多外推的毫秒数（0=不外推）。");
            ConfigEntry<bool> localFireCfg = Config.Bind("Latency", "LocalFirePrediction", true, "客户端开火时是否立即显示本地预测弹道；主机权威弹体到达后自动接管，不改变伤害判定。");
            ConfigEntry<int> localFireTimeoutCfg = Config.Bind("Latency", "LocalFirePredictionTimeoutMs", 500, "本地预测弹道等待主机确认的最长毫秒数，超时未匹配则回收。");

            ConfiguredPort = portCfg.Value;
            ConfiguredIp = ipCfg.Value;
            DiscoveryPort = discCfg.Value;
            SnapshotRate = Mathf.Clamp(snapCfg.Value, 5f, 60f);
            InputRate = Mathf.Clamp(inputCfg.Value, 5f, 60f);
            PeerTimeout = Mathf.Clamp(peerTimeoutCfg.Value, 1f, 60f);
            ShowHud = hudCfg.Value;
            // 强制关闭共享镜头：旧配置文件里可能仍是 true，这里不读它，保证每个人始终看自己的角色。
            _ = sharedCamCfg.Value;
            SharedCamera = false;
            SharedCameraPadding = Mathf.Clamp(sharedCamPadCfg.Value, 0f, 10f);
            SharedCameraMaxZoom = Mathf.Clamp(sharedCamZoomCfg.Value, 1f, 4f);
            AutoReconnect = autoReconnectCfg.Value;
            ReconnectTimeout = Mathf.Clamp(reconnectTimeoutCfg.Value, 3f, 120f);
            ReviveSeconds = Mathf.Clamp(reviveSecCfg.Value, 0.5f, 30f);
            ReviveRadius = Mathf.Clamp(reviveRadiusCfg.Value, 0.3f, 10f);
            PickupRadius = Mathf.Clamp(pickupRadiusCfg.Value, 0.3f, 10f);
            PickupScanInterval = Mathf.Clamp(pickupScanCfg.Value, 0.05f, 2f);
            PickupFlyDuration = Mathf.Clamp(pickupFlyCfg.Value, 0.05f, 2f);
            EnemyKnockbackForce = Mathf.Clamp(enemyKbForceCfg.Value, 0f, 40f);
            KnockbackDamping = Mathf.Clamp(kbDampingCfg.Value, 0.5f, 100f);
            ClientSpawnZones = clientSpawnZonesCfg.Value;
            SpawnZoneCountRadiusMultiplier = Mathf.Clamp(spawnZoneRadiusCfg.Value, 1f, 6f);
            SkillFieldSendInterval = Mathf.Clamp(skillFieldIntervalCfg.Value, 0.03f, 1f);
            ShadowDamageSendInterval = Mathf.Clamp(shadowDamageIntervalCfg.Value, 0.01f, 0.5f);
            DropLevelsOnRevive = Mathf.Clamp(dropLevelsCfg.Value, 0, 99);
            CoopBotTuning.MaxCount = Mathf.Clamp(botMaxCfg.Value, 1, 7);
            CoopBotTuning.MaxHp = Mathf.Clamp(botMaxHpCfg.Value, 1, 20);
            CoopBotTuning.MaxShp = Mathf.Clamp(botMaxShpCfg.Value, 0, 20);
            CoopBotTuning.MoveSpeed = Mathf.Clamp(botSpeedCfg.Value, 1f, 20f);
            CoopBotTuning.PreferredRange = Mathf.Clamp(botPreferredRangeCfg.Value, 0.5f, 30f);
            CoopBotTuning.FireRange = Mathf.Clamp(botFireRangeCfg.Value, 0.5f, 50f);
            CoopBotTuning.RangeHysteresis = Mathf.Clamp(botRangeHysteresisCfg.Value, 0f, 10f);
            CoopBotTuning.StandoffStrength = Mathf.Clamp(botStandoffCfg.Value, 0f, 20f);
            CoopBotTuning.ApproachStrength = Mathf.Clamp(botApproachCfg.Value, 0f, 20f);
            CoopBotTuning.EnemyAvoidPadding = Mathf.Clamp(botEnemyAvoidPaddingCfg.Value, 0.5f, 20f);
            CoopBotTuning.EnemyAvoidStrength = Mathf.Clamp(botEnemyAvoidStrengthCfg.Value, 0f, 20f);
            CoopBotTuning.EnemyPredictionTime = Mathf.Clamp(botEnemyPredictionCfg.Value, 0f, 2f);
            CoopBotTuning.OrbitDistance = Mathf.Clamp(botOrbitDistanceCfg.Value, 0.1f, 30f);
            CoopBotTuning.OrbitStrength = Mathf.Clamp(botOrbitStrengthCfg.Value, 0f, 10f);
            CoopBotTuning.EnemyDensityRadius = Mathf.Clamp(botDensityRadiusCfg.Value, 0.5f, 30f);
            CoopBotTuning.EnemyDensityStrength = Mathf.Clamp(botDensityStrengthCfg.Value, 0f, 20f);
            CoopBotTuning.ProjectileAvoidRadius = Mathf.Clamp(botProjRadiusCfg.Value, 0.5f, 20f);
            CoopBotTuning.ProjectileClearance = Mathf.Clamp(botProjClearanceCfg.Value, 0.1f, 10f);
            CoopBotTuning.ObstacleClearance = Mathf.Clamp(botObstacleClearanceCfg.Value, 0f, 10f);
            CoopBotTuning.ObstacleAvoidPadding = Mathf.Clamp(botObstaclePaddingCfg.Value, 0f, 10f);
            CoopBotTuning.HazardClearance = Mathf.Clamp(botHazardClearanceCfg.Value, 0f, 10f);
            CoopBotTuning.LeashReturnRange = Mathf.Clamp(botLeashReturnCfg.Value, 0.2f, 50f);
            CoopBotTuning.LeashStrength = Mathf.Clamp(botLeashStrengthCfg.Value, 0f, 20f);
            CoopBotTuning.RescueAttractStrength = Mathf.Clamp(botRescueAttractCfg.Value, 0f, 20f);
            CoopBotTuning.RescueHoldRadius = Mathf.Clamp(botRescueHoldCfg.Value, 0.15f, 3f);
            CoopBotTuning.RescueRiskRadius = Mathf.Clamp(botRescueRiskRadiusCfg.Value, 1f, 20f);
            CoopBotTuning.RescueRiskEnemyCount = Mathf.Clamp(botRescueRiskEnemiesCfg.Value, 0, 50);
            CoopBotTuning.RescueSearchRadius = Mathf.Clamp(botRescueSearchCfg.Value, 1f, 100f);
            CoopBotTuning.RescueCommitHp = Mathf.Clamp(botRescueCommitHpCfg.Value, 1, 20);
            CoopBotTuning.CautiousLeashRadius = Mathf.Clamp(botCautiousLeashCfg.Value, 1f, 30f);
            CoopBotTuning.FollowLeashRadius = Mathf.Clamp(botFollowLeashCfg.Value, 2f, 100f);
            CoopBotTuning.RescueEnemyAvoidScale = Mathf.Clamp(botRescueAvoidScaleCfg.Value, 0f, 1f);
            CoopBotTuning.RescueEnemyHardPadding = Mathf.Clamp(botRescueHardPaddingCfg.Value, 0.05f, 3f);
            CoopBotTuning.ProjectileAvoidStrength = Mathf.Clamp(botProjectileAvoidCfg.Value, 0f, 20f);
            CoopBotTuning.ObstacleAvoidStrength = Mathf.Clamp(botObstacleAvoidCfg.Value, 0f, 20f);
            CoopBotTuning.HazardAvoidStrength = Mathf.Clamp(botHazardAvoidCfg.Value, 0f, 20f);
            CoopBotTuning.HazardScanInterval = Mathf.Clamp(botHazardScanCfg.Value, 0.02f, 1f);
            CoopBotTuning.TurnSharpness = Mathf.Clamp(botTurnCfg.Value, 0.1f, 100f);
            CoopBotTuning.StopDeceleration = Mathf.Clamp(botStopCfg.Value, 0.1f, 100f);
            CoopBotTuning.DamageMultiplier = Mathf.Clamp(botDamageCfg.Value, 0f, 100f);
            CoopBotTuning.VerboseLog = botVerboseCfg.Value;
            ExtrapolationEnabled = extrapCfg.Value;
            EnemyExtrapolationMs = Mathf.Clamp(enemyExtrapCfg.Value, 0, 400);
            BulletExtrapolationMs = Mathf.Clamp(bulletExtrapCfg.Value, 0, 400);
            LocalFirePrediction = localFireCfg.Value;
            LocalFirePredictionTimeoutMs = Mathf.Clamp(localFireTimeoutCfg.Value, 100, 2000);

            // 命令行覆盖（--lmaxmp-port= / --lmaxmp-ip= / --lmaxmp-discport= / --lmaxmp-auto=host|client），不写回配置文件。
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
                else if (a.StartsWith("--lmaxmp-discport=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(a.Substring("--lmaxmp-discport=".Length), out int dp)) DiscoveryPort = Mathf.Clamp(dp, 1, 65535);
                }
                else if (a.StartsWith("--lmaxmp-auto=", StringComparison.OrdinalIgnoreCase))
                {
                    AutoRole = a.Substring("--lmaxmp-auto=".Length).Trim().ToLowerInvariant();
                }
                else if (a.StartsWith("--lmaxmp-auto-lobby-mode=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(a.Substring("--lmaxmp-auto-lobby-mode=".Length), out int m)) AutoLobbyMode = Mathf.Clamp(m, 0, 2);
                }
                else if (a.StartsWith("--lmaxmp-auto-lobby-map=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(a.Substring("--lmaxmp-auto-lobby-map=".Length), out int mp)) AutoLobbyMap = Mathf.Clamp(mp, 0, 2);
                }
                else if (a.StartsWith("--lmaxmp-auto-ui=", StringComparison.OrdinalIgnoreCase))
                {
                    AutoUiStage = a.Substring("--lmaxmp-auto-ui=".Length).Trim().ToLowerInvariant();
                }
                else if (a.StartsWith("--lmaxmp-autostart-delay=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(a.Substring("--lmaxmp-autostart-delay=".Length), out float sd)) AutoStartDelay = Mathf.Clamp(sd, 0f, 60f);
                }
                else if (a.StartsWith("--lmaxmp-autorename=", StringComparison.OrdinalIgnoreCase))
                {
                    AutoOpenRename = a.Substring("--lmaxmp-autorename=".Length).Trim() == "1";
                }
                else if (a.StartsWith("--lmaxmp-auto-char-index=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(a.Substring("--lmaxmp-auto-char-index=".Length), out int ci)) AutoCharIndex = ci;
                }
                else if (a.StartsWith("--lmaxmp-auto-gun-index=", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(a.Substring("--lmaxmp-auto-gun-index=".Length), out int gi)) AutoGunIndex = gi;
                }
                else if (a.StartsWith("--lmaxmp-autotest-fail-after=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(a.Substring("--lmaxmp-autotest-fail-after=".Length), out float fd)) AutoFailDelay = Mathf.Clamp(fd, 0f, 600f);
                }
                else if (a.StartsWith("--lmaxmp-autotest-retry-after=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(a.Substring("--lmaxmp-autotest-retry-after=".Length), out float rd)) AutoRetryDelay = Mathf.Clamp(rd, 0f, 600f);
                }
                else if (a.StartsWith("--lmaxmp-autotest-retry-host=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(a.Substring("--lmaxmp-autotest-retry-host=".Length), out float rdh)) AutoRetryDelayHost = Mathf.Clamp(rdh, 0f, 600f);
                }
                else if (a.StartsWith("--lmaxmp-autotest-retry-client=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(a.Substring("--lmaxmp-autotest-retry-client=".Length), out float rdc)) AutoRetryDelayClient = Mathf.Clamp(rdc, 0f, 600f);
                }
                else if (a.StartsWith("--lmaxmp-autotest-leave-after=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(a.Substring("--lmaxmp-autotest-leave-after=".Length), out float la)) AutoLeaveAfter = Mathf.Clamp(la, 0f, 600f);
                }
                else if (a.StartsWith("--lmaxmp-autotest-quit-after=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(a.Substring("--lmaxmp-autotest-quit-after=".Length), out float qa)) AutoQuitAfter = Mathf.Clamp(qa, 0f, 600f);
                }
                else if (a.StartsWith("--lmaxmp-name=", StringComparison.OrdinalIgnoreCase))
                {
                    AutoPlayerName = a.Substring("--lmaxmp-name=".Length).Trim();
                }
                else if (a.StartsWith("--lmaxmp-autotest-replay-after=", StringComparison.OrdinalIgnoreCase))
                {
                    if (float.TryParse(a.Substring("--lmaxmp-autotest-replay-after=".Length), out float rp)) AutoReplayAfter = Mathf.Clamp(rp, 0f, 600f);
                }
                else if (a.StartsWith("--lmaxmp-autotest-rename-host=", StringComparison.OrdinalIgnoreCase))
                {
                    AutoRenameHost = a.Substring("--lmaxmp-autotest-rename-host=".Length).Trim();
                }
                else if (a.StartsWith("--lmaxmp-autotest-rename-client=", StringComparison.OrdinalIgnoreCase))
                {
                    AutoRenameClient = a.Substring("--lmaxmp-autotest-rename-client=".Length).Trim();
                }
            }

            CoopPatches.Apply();
            CoopSession session = CoopSession.Ensure();
            session.Configure(ConfiguredPort, ConfiguredIp);
            session.ConfigureDiscovery(DiscoveryPort);
            // 命令行指定玩家名时在进入大厅前写入内存名（PlayerPrefs 同机双开共享，不能只依赖磁盘值）
            if (!string.IsNullOrEmpty(AutoPlayerName)) session.SetLocalName(AutoPlayerName);
            // 共享镜头已在 0.4.0 停用：不再挂 CoopSharedCamera，摄像机完全由各自本地玩家控制。

            GameObject uiGo = new GameObject("LMaxLanCoopUi");
            DontDestroyOnLoad(uiGo);
            uiGo.AddComponent<CoopUi>();
            uiGo.AddComponent<CoopLobbyUi>();
            // 0.4.3：战斗内队友出屏时在屏幕边缘显示圆形裁剪头像 + 玩家名
            uiGo.AddComponent<CoopEdgeMarkersUi>();

            if (AutoRole == "host" || AutoRole == "client" || !string.IsNullOrEmpty(AutoUiStage))
            {
                GameObject testGo = new GameObject("LMaxLanCoopAutoTest");
                DontDestroyOnLoad(testGo);
                AutoTestPilot pilot = testGo.AddComponent<AutoTestPilot>();
                pilot.Role = AutoRole;
            }

            Log.LogInfo("[LMaxLanCoop] loaded version=" + PluginVersion + " port=" + ConfiguredPort + " ip=" + ConfiguredIp
                + " discoveryPort=" + DiscoveryPort + " snapshotRate=" + SnapshotRate + " inputRate=" + InputRate
                + " extrapolation=" + ExtrapolationEnabled + " enemyMs=" + EnemyExtrapolationMs + " bulletMs=" + BulletExtrapolationMs
                + " localFirePrediction=" + LocalFirePrediction + " localFireTimeoutMs=" + LocalFirePredictionTimeoutMs
                + " pickupFly=" + PickupFlyDuration + " skillFieldInterval=" + SkillFieldSendInterval);
        }
    }

    // 战斗内联机 HUD（IMGUI，仅战斗场景且联机会话非空闲时显示）：
    // 左上状态面板、中央倒地提示、所有倒地玩家的救援条（世界坐标转屏幕）。F10 手动退出/断开。
    internal sealed class CoopUi : MonoBehaviour
    {
        private GUIStyle _labelStyle;
        private GUIStyle _boxStyle;
        private GUIStyle _centerStyle;
        private Texture2D _bgTex;
        private Texture2D _barBgTex;
        private Texture2D _barFillTex;
        private Font _font;
        private readonly List<ReviveBarInfo> _bars = new List<ReviveBarInfo>();
        private readonly List<NameTagInfo> _nameTags = new List<NameTagInfo>();
        private GUIStyle _nameStyle;
        private GUIStyle _nameShadowStyle;
        private GUIStyle _promptStyle;
        private GUIStyle _promptShadowStyle;
        private readonly List<Vector3> _tempAnchors = new List<Vector3>();

        private void Update()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            Keyboard kb = Keyboard.current;
            if (kb == null) return;
            if (SceneManager.GetActiveScene().name != "Battle" || PlayerController.Instance == null) return;
            if (kb.f10Key.wasPressedThisFrame && s.Role != CoopRole.None)
            {
                // F10：房主退出立即结束整局；房客退出变尸体并等待重连/重新加入
                s.HandleManualDisconnect();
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
            if (_barBgTex == null)
            {
                _barBgTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _barBgTex.SetPixel(0, 0, new Color(0.08f, 0.08f, 0.08f, 0.85f));
                _barBgTex.Apply();
            }
            if (_barFillTex == null)
            {
                _barFillTex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
                _barFillTex.SetPixel(0, 0, new Color(0.45f, 0.90f, 0.55f, 1f));
                _barFillTex.Apply();
            }
            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(GUI.skin.label)
                {
                    font = _font,
                    fontSize = 13,
                    richText = true,
                    wordWrap = true,
                    alignment = TextAnchor.UpperLeft,
                    padding = new RectOffset(10, 10, 6, 6),
                };
                _labelStyle.normal.textColor = new Color(0.85f, 0.97f, 0.85f, 1f);
            }
            if (_centerStyle == null)
            {
                _centerStyle = new GUIStyle(GUI.skin.label)
                {
                    font = _font,
                    fontSize = 24,
                    richText = true,
                    wordWrap = false,
                    alignment = TextAnchor.MiddleCenter,
                };
                _centerStyle.normal.textColor = new Color(1f, 0.88f, 0.72f, 1f);
            }
            if (_boxStyle == null)
            {
                _boxStyle = new GUIStyle(GUI.skin.box);
                _boxStyle.normal.background = _bgTex;
            }
            if (_nameStyle == null)
            {
                _nameStyle = new GUIStyle(GUI.skin.label)
                {
                    font = _font,
                    fontSize = 14,
                    fontStyle = FontStyle.Bold,
                    richText = false,
                    wordWrap = false,
                    alignment = TextAnchor.MiddleCenter,
                };
                _nameStyle.normal.textColor = new Color(1f, 0.96f, 0.86f, 1f);
            }
            if (_nameShadowStyle == null)
            {
                _nameShadowStyle = new GUIStyle(_nameStyle);
                _nameShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
            }
            // 0.4.7：升级暂存提示“选择n个升级(F)”的字体样式（中下方居中、带阴影便于在亮/暗背景上辨认）。
            if (_promptStyle == null)
            {
                _promptStyle = new GUIStyle(GUI.skin.label)
                {
                    font = _font,
                    fontSize = 24,
                    fontStyle = FontStyle.Bold,
                    richText = false,
                    wordWrap = false,
                    alignment = TextAnchor.MiddleCenter,
                };
                _promptStyle.normal.textColor = new Color(1f, 0.92f, 0.68f, 1f);
            }
            if (_promptShadowStyle == null)
            {
                _promptShadowStyle = new GUIStyle(_promptStyle);
                _promptShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.85f);
            }
        }

        private void OnGUI()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return;
            if (SceneManager.GetActiveScene().name != "Battle") return;
            if (s.Role == CoopRole.None) return;
            EnsureStyles();

            // 1. 中央倒地提示（本地玩家倒地）
            bool localDowned = (s.IsHostActive && s.IsHostDowned) || (s.IsClientActive && s.IsLocalClientDowned);
            if (localDowned)
            {
                GUI.Label(new Rect(Screen.width * 0.5f - 320f, Screen.height * 0.5f + 40f, 640f, 40f),
                    "你已倒地，等待队友站到你身上救援", _centerStyle);
            }

            // 2. 救援条（自己 + 其他倒地队友）
            _bars.Clear();
            s.CollectReviveBars(_bars);
            Camera cam = Camera.main;
            for (int i = 0; i < _bars.Count; i++)
            {
                ReviveBarInfo b = _bars[i];
                float barW = b.IsLocal ? 260f : 140f;
                float barH = b.IsLocal ? 20f : 12f;
                float x, y;
                if (b.IsLocal)
                {
                    x = Screen.width * 0.5f - barW * 0.5f;
                    y = Screen.height * 0.5f - 60f;
                }
                else
                {
                    if (cam == null) continue;
                    Vector3 sp = cam.WorldToScreenPoint(b.WorldPos + new Vector3(0f, 1.1f, 0f));
                    if (sp.z < 0f) continue;
                    x = sp.x - barW * 0.5f;
                    y = Screen.height - sp.y - barH;
                }
                GUI.DrawTexture(new Rect(x - 2f, y - 2f, barW + 4f, barH + 4f), _barBgTex);
                float fill = Mathf.Clamp01(b.Progress);
                if (fill > 0f) GUI.DrawTexture(new Rect(x, y, barW * fill, barH), _barFillTex);
                if (b.IsLocal)
                {
                    // 0.4.3：_centerStyle 字号 24 的实际行高约 32px，原来 24px 高的 Rect 会把“救援中 X%”上下裁切；
                    // 改为 40px 高并再往上抬一点，与救援条保持清晰间距
                    GUI.Label(new Rect(x, y - 62f, barW, 40f), "救援中 " + Mathf.RoundToInt(fill * 100f) + "%", _centerStyle);
                }
                else
                {
                    GUIStyle small = new GUIStyle(_labelStyle);
                    small.fontSize = 12;
                    small.alignment = TextAnchor.LowerCenter;
                    small.padding = new RectOffset(0, 0, 0, 0);
                    GUI.Label(new Rect(x - 30f, y - 22f, barW + 60f, 20f), (b.Name ?? "队友") + " 倒地", small);
                }
            }

            // 2.5 玩家头顶名牌（仅存活玩家；倒地/离线玩家由救援条和边缘头像显示，避免和救援条文字重叠）
            _nameTags.Clear();
            s.CollectPlayerNameTags(_nameTags);
            if (cam != null)
            {
                for (int i = 0; i < _nameTags.Count; i++)
                {
                    NameTagInfo t = _nameTags[i];
                    if (string.IsNullOrEmpty(t.Name)) continue;
                    Vector3 tsp = cam.WorldToScreenPoint(t.WorldPos + new Vector3(0f, 1.25f, 0f));
                    if (tsp.z <= 0f) continue;
                    float nw = 240f;
                    float nh = 22f;
                    float nx = tsp.x - nw * 0.5f;
                    float ny = Screen.height - tsp.y - nh;
                    GUI.Label(new Rect(nx + 1.5f, ny + 1.5f, nw, nh), t.Name, _nameShadowStyle);
                    GUI.Label(new Rect(nx, ny, nw, nh), t.Name, _nameStyle);
                }
            }

            // 2.7 升级暂存提示：0.4.7 起升级不再强制暂停弹窗，改由待选队列在画面中下方提示“选择n个升级(F)”。
            CoopBattleMenu battleMenu = CoopBattleMenu.Instance;
            if (battleMenu != null && battleMenu.ShouldShowUpgradePrompt)
            {
                string prompt = "选择" + battleMenu.PendingCount + "个升级(F)";
                float pw = 560f;
                float ph = 44f;
                // 画面水平居中、中线偏下（约 72% 高度），避开最底部的原版按键提示条。
                float px = Screen.width * 0.5f - pw * 0.5f;
                float py = Screen.height * 0.72f;
                GUI.Label(new Rect(px + 2f, py + 2f, pw, ph), prompt, _promptShadowStyle);
                GUI.Label(new Rect(px, py, pw, ph), prompt, _promptStyle);
            }

            if (!LanCoopPlugin.ShowHud) return;

            // 3. 状态面板：0.4.1 修复原 GUILayout.Box(ExpandHeight=true) 抢占整块 300px 高度导致的左上角大黑块；
            // 改成仅包住文字内容的紧凑半透明面板，并挪到左下角，不再遮住左上角的心/弹药等原版 HUD。
            const float panelW = 340f;
            const float panelH = 196f;
            Rect panelRect = new Rect(12f, Mathf.Max(12f, Screen.height - panelH - 32f), panelW, panelH);
            GUI.Box(panelRect, GUIContent.none, _boxStyle);
            GUILayout.BeginArea(panelRect);
            GUILayout.BeginVertical(_labelStyle);
            GUILayout.Label("<b>LMax联机 v" + LanCoopPlugin.PluginVersion + "</b>  角色=" + s.Role + " 阶段=" + s.Phase);
            GUILayout.Label("状态: " + (s.StatusText ?? ""));
            if (!string.IsNullOrEmpty(s.LastError)) GUILayout.Label("错误: " + s.LastError);
            GUILayout.Label("房间人数: " + s.ConnectedLobbyPlayerCount + "  主机HP=" + s.HostHp + "/" + s.HostMaxHp + "  护盾=" + s.HostShp);
            if (s.IsClientActive || s.IsClientBattle)
            {
                GUILayout.Label("快照: 敌人木偶=" + s.ClientEnemyPuppetCount + " 弹体木偶=" + s.ClientBulletPuppetCount + " 上次字节=" + s.LastSnapshotBytes);
                GUILayout.Label("开火请求: 接受=" + s.FireRequestsAccepted + " 拒绝=" + s.FireRequestsRejected);
                if (s.IsClientReconnectingOrWaiting) GUILayout.Label("正在重连主机，请稍候...");
            }
            else if (s.IsHostActive)
            {
                GUILayout.Label("敌人=" + s.LastEnemyCount + " 弹体=" + s.LastBulletCount);
            }
            GUILayout.Label("F10: 手动退出联机");
            GUILayout.EndVertical();
            GUILayout.EndArea();
        }
    }

    // 自动化测试飞行员（仅命令行 --lmaxmp-auto=host|client 时创建）：
    // host 自动进入多人游戏大厅、等待至少 1 名客户端加入并全部准备后开始游戏；
    // client 通过局域网房间发现找到非自己的房间并双击逻辑等价地 JoinRoom，然后等待对局开始/重连。
    internal sealed class AutoTestPilot : MonoBehaviour
    {
        public string Role;

        private IEnumerator Start()
        {
            LanCoopPlugin.Log.LogInfo("[AutoTest] start role=" + Role + " ui=" + (LanCoopPlugin.AutoUiStage ?? ""));
            CoopSession s = CoopSession.Ensure();
            // 等待标题界面完全初始化
            while (SceneManager.GetActiveScene().name != "TitleScreen" || FindObjectOfType<TitleScreenController>() == null)
                yield return null;
            float t0 = Time.unscaledTime;
            while (Time.unscaledTime - t0 < 1.5f) yield return null;
            // 自动测试：按排序索引换角色/枪，验证“看别人不再和自己一样”
            if (LanCoopPlugin.AutoCharIndex >= 0)
            {
                CharacterData[] cs = Resources.FindObjectsOfTypeAll<CharacterData>();
                Array.Sort(cs, (x, y) => string.CompareOrdinal(x != null ? x.name : "", y != null ? y.name : ""));
                if (cs.Length > 0)
                {
                    CharacterData pick = cs[Mathf.Clamp(LanCoopPlugin.AutoCharIndex, 0, cs.Length - 1)];
                    Loadout.CharacterSelection = pick;
                    LanCoopPlugin.Log.LogInfo("[AutoTest] force character=" + pick.name + " index=" + Mathf.Clamp(LanCoopPlugin.AutoCharIndex, 0, cs.Length - 1) + "/" + cs.Length);
                }
            }
            if (LanCoopPlugin.AutoGunIndex >= 0)
            {
                GunData[] gs = Resources.FindObjectsOfTypeAll<GunData>();
                Array.Sort(gs, (x, y) => string.CompareOrdinal(x != null ? x.name : "", y != null ? y.name : ""));
                if (gs.Length > 0)
                {
                    GunData pick = gs[Mathf.Clamp(LanCoopPlugin.AutoGunIndex, 0, gs.Length - 1)];
                    Loadout.GunSelection = pick;
                    LanCoopPlugin.Log.LogInfo("[AutoTest] force gun=" + pick.name + " index=" + Mathf.Clamp(LanCoopPlugin.AutoGunIndex, 0, gs.Length - 1) + "/" + gs.Length);
                }
            }

            if (!string.IsNullOrEmpty(LanCoopPlugin.AutoUiStage))
            {
                // 先等标题界面走完初始化与主菜单入场（否则后台协程会在我们强制展示之后又把标题/主菜单显示出来）
                TitleScreenController tsc0 = FindObjectOfType<TitleScreenController>();
                float waitMenu = Time.unscaledTime + 10f;
                while (tsc0 != null && !(tsc0.CurrentState is TitleMainMenuState) && Time.unscaledTime < waitMenu)
                    yield return null;
                yield return new WaitForSecondsRealtime(0.8f);
                // UI 调试阶段：不依赖真实鼠标点击，强制构建并在原版面板上展示注入后的第 1 页/克隆的第 2、3 页
                CoopLobbyUi ui = CoopLobbyUi.Instance;
                float uiDeadline = Time.unscaledTime + 5f;
                while (ui != null && !ui.DebugForceBuildForTest() && Time.unscaledTime < uiDeadline)
                    yield return null;
                yield return new WaitForSecondsRealtime(0.5f);
                if (ui != null)
                {
                    string stage = LanCoopPlugin.AutoUiStage;
                    if (stage == "page2") ui.DebugShowPage2ForTest();
                    else if (stage == "page3") ui.DebugShowPage3ForTest();
                    yield return new WaitForSecondsRealtime(0.3f);
                    LanCoopPlugin.Log.LogInfo("[AutoTest] ui stage=" + stage + " page1Bounds=" + ui.DebugDescribePage1());
                    if (stage == "page1") LanCoopPlugin.Log.LogInfo("[AutoTest] page1 probe=" + ui.DebugProbeMultiplayerButton());
                    else if (stage == "page1click")
                    {
                        LanCoopPlugin.Log.LogInfo("[AutoTest] page1 probe=" + ui.DebugProbeMultiplayerButton());
                        yield return new WaitForSecondsRealtime(0.2f);
                        LanCoopPlugin.Log.LogInfo("[AutoTest] page1 clickChain=" + ui.DebugSimulateClickChainForTest());
                    }
                    if (stage == "page2") LanCoopPlugin.Log.LogInfo("[AutoTest] page2 toggles=" + ui.DebugDescribeToggles(false));
                    else if (stage == "page3") LanCoopPlugin.Log.LogInfo("[AutoTest] page3 toggles=" + ui.DebugDescribeToggles(true));
                }
            }

            if (Role == "host")
            {
                yield return RunHost(s);
            }
            else if (Role == "client")
            {
                yield return RunClient(s);
            }
        }

        private IEnumerator RunHost(CoopSession s)
        {
            float timeout = Time.unscaledTime + 120f;
            bool entered = false;
            while (!entered && Time.unscaledTime < timeout)
            {
                entered = s.EnterLobbyAsHost(LanCoopPlugin.AutoLobbyMode, LanCoopPlugin.AutoLobbyMap);
                if (!entered)
                {
                    LanCoopPlugin.Log.LogWarning("[AutoTest] EnterLobbyAsHost failed: " + s.LastError);
                    yield return new WaitForSecondsRealtime(1f);
                }
            }
            if (!entered)
            {
                LanCoopPlugin.Log.LogError("[AutoTest] host enter lobby timeout");
                yield break;
            }
            LanCoopPlugin.Log.LogInfo("[AutoTest] host in lobby, waiting for clients...");
            float nextLog = 0f;
            float bothReadyAt = 0f;
            bool openedRename = false;
            bool renamedForTest = false;
            while (s.IsHostInLobby && Time.unscaledTime < timeout)
            {
                if (!renamedForTest && s.ConnectedLobbyPlayerCount >= 2 && !string.IsNullOrEmpty(LanCoopPlugin.AutoRenameHost))
                {
                    renamedForTest = true;
                    s.SetLocalName(LanCoopPlugin.AutoRenameHost);
                    LanCoopPlugin.Log.LogInfo("[AutoTest] host simulated rename -> " + s.LocalName);
                }
                if (Time.unscaledTime >= nextLog)
                {
                    nextLog = Time.unscaledTime + 2f;
                    IReadOnlyList<RoomInfo> rooms = s.Rooms;
                    string roomList = "";
                    for (int ri = 0; ri < rooms.Count; ri++)
                    {
                        RoomInfo rinfo = rooms[ri];
                        if (rinfo != null) roomList += (ri > 0 ? "," : "") + rinfo.Key + (s.IsOwnRoom(rinfo) ? "(own)" : "");
                    }
                    LanCoopPlugin.Log.LogInfo("[AutoTest] host lobby players=" + s.ConnectedLobbyPlayerCount + " canStart=" + s.CanStartLobby + " rooms=" + rooms.Count + "[" + roomList + "]");
                }
                if (s.ConnectedLobbyPlayerCount >= 2 && !openedRename && LanCoopPlugin.AutoOpenRename)
                {
                    openedRename = true;
                    CoopLobbyUi ui = CoopLobbyUi.Instance;
                    if (ui != null) ui.DebugOpenRenameModalForTest();
                    LanCoopPlugin.Log.LogInfo("[AutoTest] host opened rename modal for screenshot");
                }
                if (s.ConnectedLobbyPlayerCount >= 2 && s.CanStartLobby)
                {
                    if (bothReadyAt <= 0f) bothReadyAt = Time.unscaledTime;
                    if (Time.unscaledTime - bothReadyAt >= LanCoopPlugin.AutoStartDelay)
                    {
                        if (s.StartBattleFromLobby()) break;
                        LanCoopPlugin.Log.LogWarning("[AutoTest] StartBattleFromLobby failed: " + s.LastError);
                        yield return new WaitForSecondsRealtime(0.5f);
                    }
                }
                yield return null;
            }
            LanCoopPlugin.Log.LogInfo("[AutoTest] host battle flow phase=" + s.Phase);
            yield return MonitorBattle(s);
        }

        private IEnumerator RunClient(CoopSession s)
        {
            float timeout = Time.unscaledTime + 120f;
            bool joined = false;
            float nextScanLog = 0f;
            float joinDelayUntil = 0f; // 配合 AutoStartDelay 给大厅截图留出时间
            // 按真实 UI 流程：先进入自己的大厅（建立房间+开始浏览局域网），再扫描并双击加入目标房间
            if (s.Phase == CoopPhase.Idle)
            {
                while (s.Phase == CoopPhase.Idle && Time.unscaledTime < timeout)
                {
                    if (s.EnterLobbyAsHost(LanCoopPlugin.AutoLobbyMode, LanCoopPlugin.AutoLobbyMap)) break;
                    yield return new WaitForSecondsRealtime(0.5f);
                }
                LanCoopPlugin.Log.LogInfo("[AutoTest] client entered own lobby as browser, phase=" + s.Phase + " port=" + s.Port);
            }
            while (!joined && Time.unscaledTime < timeout)
            {
                IReadOnlyList<RoomInfo> rooms = s.Rooms;
                RoomInfo target = null;
                for (int i = 0; i < rooms.Count; i++)
                {
                    if (rooms[i] != null && !s.IsOwnRoom(rooms[i])) { target = rooms[i]; break; }
                }
                if (target != null)
                {
                    if (joinDelayUntil <= 0f && LanCoopPlugin.AutoStartDelay > 0f)
                    {
                        joinDelayUntil = Time.unscaledTime + LanCoopPlugin.AutoStartDelay * 0.5f;
                        LanCoopPlugin.Log.LogInfo("[AutoTest] client found room " + target.Key + ", waiting before join for lobby screenshot");
                    }
                    if (joinDelayUntil > 0f && Time.unscaledTime < joinDelayUntil)
                    {
                        yield return null;
                        continue;
                    }
                    LanCoopPlugin.Log.LogInfo("[AutoTest] client found room " + target.Key + " host=" + target.HostName);
                    if (s.JoinRoom(target)) joined = true;
                    else
                    {
                        LanCoopPlugin.Log.LogWarning("[AutoTest] JoinRoom failed: " + s.LastError);
                        yield return new WaitForSecondsRealtime(0.5f);
                    }
                }
                else
                {
                    if (Time.unscaledTime >= nextScanLog)
                    {
                        nextScanLog = Time.unscaledTime + 2f;
                        LanCoopPlugin.Log.LogInfo("[AutoTest] client scanning rooms... count=" + rooms.Count);
                    }
                    yield return new WaitForSecondsRealtime(0.1f);
                }
            }
            if (!joined)
            {
                LanCoopPlugin.Log.LogError("[AutoTest] client join timeout");
                yield break;
            }
            // 等待大厅/战斗
            float lobbyWait = Time.unscaledTime + 15f;
            while (!s.IsClientInLobby && !s.IsClientActive && !s.IsClientBattle && !s.IsLoadingBattle && Time.unscaledTime < lobbyWait)
            {
                yield return null;
            }
            LanCoopPlugin.Log.LogInfo("[AutoTest] client lobby joined phase=" + s.Phase + " players=" + s.LobbyPlayers.Count);
            if (s.IsClientInLobby)
            {
                s.SetLocalReady(true);
                if (!string.IsNullOrEmpty(LanCoopPlugin.AutoRenameClient))
                {
                    s.SetLocalName(LanCoopPlugin.AutoRenameClient);
                    LanCoopPlugin.Log.LogInfo("[AutoTest] client simulated rename -> " + s.LocalName);
                }
            }
            yield return MonitorBattle(s);
        }

        private bool _poolsDumped;

        // 自动测试诊断：把当前对象池里每个 tag 的模板名、脚本组件与池大小打到日志，便于精确区分特效/玩法对象。
        private void DumpPoolTagsOnce()
        {
            if (_poolsDumped) return;
            _poolsDumped = true;
            ObjectPooler op = ObjectPooler.SharedInstance;
            if (op == null || op.itemDictionary == null) return;
            foreach (var kv in op.itemDictionary)
            {
                ObjectPoolItem item = kv.Value;
                if (item == null || item.objectToPool == null) continue;
                string comps = "";
                MonoBehaviour[] ms = item.objectToPool.GetComponentsInChildren<MonoBehaviour>(true);
                for (int i = 0; i < ms.Length; i++)
                {
                    if (ms[i] == null) continue;
                    if (comps.Length > 0) comps += ",";
                    comps += ms[i].GetType().Name;
                }
                if (comps.Length > 240) comps = comps.Substring(0, 240) + "...";
                int poolCount = 0;
                if (op.pooledObjectsDictionary != null && op.pooledObjectsDictionary.TryGetValue(kv.Key, out List<GameObject> pooled) && pooled != null) poolCount = pooled.Count;
                LanCoopPlugin.Log.LogInfo("[AutoTest][Pool] tag=" + kv.Key + " prefab=" + item.objectToPool.name + " pool=" + poolCount + " comps=" + comps);
            }
        }

        private IEnumerator MonitorBattle(CoopSession s)
        {
            float nextLog = 0f;
            float battleStartAt = -1f;
            float endedAt = -1f;
            float lobbyReturnedAt = -1f;
            float replayLobbyAt = -1f;
            bool failTriggered = false;
            bool retryTriggered = false;
            bool leaveTriggered = false;
            bool quitTriggered = false;
            bool replayTriggered = false;
            while (true)
            {
                // 自动测试：全灭 → 结算 → 点重玩 → 回多人房间
                if (battleStartAt < 0f && (s.IsHostActive || s.IsClientActive)) battleStartAt = Time.unscaledTime;
                if (s.IsHostActive) DumpPoolTagsOnce();
                if (!failTriggered && LanCoopPlugin.AutoFailDelay >= 0f && s.IsHostActive && battleStartAt >= 0f
                    && Time.unscaledTime - battleStartAt >= LanCoopPlugin.AutoFailDelay)
                {
                    failTriggered = true;
                    LanCoopPlugin.Log.LogInfo("[AutoTest] forcing battle fail for retry test");
                    s.DebugForceFailBattleForTest();
                }
                if (s.Phase == CoopPhase.Ended)
                {
                    if (endedAt < 0f) endedAt = Time.unscaledTime;
                    float retryDelay = s.Role == CoopRole.Host ? LanCoopPlugin.AutoRetryDelayHost : LanCoopPlugin.AutoRetryDelayClient;
                    if (retryDelay < 0f) retryDelay = LanCoopPlugin.AutoRetryDelay;
                    if (!retryTriggered && retryDelay >= 0f && Time.unscaledTime - endedAt >= retryDelay)
                    {
                        retryTriggered = true;
                        bool handled = s.HandleRetryClick();
                        LanCoopPlugin.Log.LogInfo("[AutoTest] auto retry click handled=" + handled + " role=" + s.Role);
                    }
                    // 自动测试：结算界面点“退出” → 离开/关闭房间并干净回到选枪界面
                    if (!quitTriggered && LanCoopPlugin.AutoQuitAfter >= 0f && Time.unscaledTime - endedAt >= LanCoopPlugin.AutoQuitAfter)
                    {
                        quitTriggered = true;
                        bool handled = s.HandleQuitToTitleClick();
                        LanCoopPlugin.Log.LogInfo("[AutoTest] auto quit click handled=" + handled + " role=" + s.Role);
                    }
                }
                // 自动测试：回到大厅后延迟点击“返回”，验证退出房间干净回到选枪界面
                if (s.IsInLobby && SceneManager.GetActiveScene().name == "TitleScreen")
                {
                    if (lobbyReturnedAt < 0f) lobbyReturnedAt = Time.unscaledTime;
                    if (!leaveTriggered && LanCoopPlugin.AutoLeaveAfter >= 0f && Time.unscaledTime - lobbyReturnedAt >= LanCoopPlugin.AutoLeaveAfter)
                    {
                        leaveTriggered = true;
                        CoopLobbyUi ui = CoopLobbyUi.Instance;
                        if (ui != null)
                        {
                            LanCoopPlugin.Log.LogInfo("[AutoTest] auto lobby back before=" + ui.DebugDescribeTitleStateForTest());
                            ui.DebugClickLobbyBackForTest();
                            LanCoopPlugin.Log.LogInfo("[AutoTest] auto lobby back clicked role=" + s.Role + " phase=" + s.Phase);
                        }
                    }
                    // 自动测试：房主回到房间后延迟再开一局，验证第二局进入战斗的同步/画面
                    if (s.Role == CoopRole.Host && !replayTriggered && LanCoopPlugin.AutoReplayAfter >= 0f)
                    {
                        if (replayLobbyAt < 0f) replayLobbyAt = Time.unscaledTime;
                        if (Time.unscaledTime - replayLobbyAt >= LanCoopPlugin.AutoReplayAfter)
                        {
                            if (s.CanStartLobby)
                            {
                                replayTriggered = true;
                                bool started = s.StartBattleFromLobby();
                                LanCoopPlugin.Log.LogInfo("[AutoTest] auto replay StartBattleFromLobby=" + started + " err=" + s.LastError);
                                lobbyReturnedAt = -1f;
                                replayLobbyAt = -1f;
                            }
                            else
                            {
                                // 等所有人准备就绪；保留 replayLobbyAt 让就绪后立即开局
                                replayLobbyAt = Time.unscaledTime - LanCoopPlugin.AutoReplayAfter;
                            }
                        }
                    }
                }
                else
                {
                    lobbyReturnedAt = -1f;
                    replayLobbyAt = -1f;
                }
                if (Time.unscaledTime >= nextLog)
                {
                    nextLog = Time.unscaledTime + 2f;
                    string battleInfo = "";
                    if (SceneManager.GetActiveScene().name == "Battle")
                    {
                        PlayerController pc = PlayerController.Instance;
                        int hp = pc != null && pc.playerHealth != null ? pc.playerHealth.hp : -1;
                        int maxHp = pc != null && pc.playerHealth != null ? pc.playerHealth.maxHP : -1;
                        PlayerXP pxp = pc != null ? pc.GetComponent<PlayerXP>() : null;
                        int lvl = pxp != null ? pxp.level : -1;
                        battleInfo = " hp=" + hp + "/" + maxHp + " lvl=" + lvl;
                    }
                    string titleInfo = "";
                    if (SceneManager.GetActiveScene().name == "TitleScreen" && CoopLobbyUi.Instance != null)
                    {
                        titleInfo = " title[" + CoopLobbyUi.Instance.DebugDescribeTitleStateForTest() + "]";
                    }
                    LanCoopPlugin.Log.LogInfo("[AutoTest] monitor role=" + s.Role + " phase=" + s.Phase + " scene=" + SceneManager.GetActiveScene().name
                        + " players=" + s.ConnectedLobbyPlayerCount + " canStart=" + s.CanStartLobby + " enemies=" + s.LastEnemyCount + " puppets=" + s.ClientEnemyPuppetCount
                        + " hostHp=" + s.HostHp + "/" + s.HostMaxHp + " status=" + s.StatusText + battleInfo + titleInfo
                        + " motion[enemies=" + s.LastExtrapolatableEnemyCount + "/" + s.LastEnemyCount + " bullets=" + s.LastMovingBulletCount + "/" + s.LastBulletCount
                        + " predictActive=" + s.PredictedShotsActive + " spawned=" + s.PredictedShotsSpawned + " matched=" + s.PredictedShotsMatched + " expired=" + s.PredictedShotsExpired + "]");
                }
                yield return new WaitForSecondsRealtime(1f);
            }
        }
    }
}

