using System;
using System.Globalization;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // LMax的怪物和出怪 / LMax Monsters & Spawning
    // 森林·无尽（Endless_Forest）完整扩展：
    //   - 保留并配置化树后脑怪：开局 5 分钟后每 4 秒从树后钻出，同时最多 50 只；
    //   - 补齐原版不在无尽循环里的 6 种普通怪（南瓜田 / 神殿来源，按原地图时段与数量原样混入，20 分钟后按 0.5 倍时间压缩循环）；
    //   - 无尽循环的修格斯由 3 只改为 2 只；
    //   - 树位无限刷新（4 块地 × 9 位 = 36 棵），累计砍死 12 棵树触发行走的树并每棵钻出 15 只脑怪（默认，可配置），
    //     第 12 棵死亡后等 60 秒并对齐整分钟刷罗戈格（同场唯一，击杀给玩家 1 个孢子花）；
    //   - 2.1.0：森林·无尽普通怪刷怪表与树后脑怪的刷怪量、刷怪速度、刷怪上限随时间线性增加（见 SpawnTimeScaling.cs）；
    //   - 累计击杀 5000 刷死神（登场 1–2 点伤害，可被信仰守护挡掉）；
    //   - 开局随机 10–20 分钟刷犹格（携带 5 只巨型自爆虫，同侧出现），之后每次独立随机；
    //   - 27:00 首次刷哈斯塔，之后每升 10 级刷 1 只并重置 27 分钟；27 分钟到点清小怪 + 把非罗戈格 Boss 变成哈斯塔（继承血量比例），
    //     场上哈斯塔全灭后才重新计 27 分钟；
    //   - 30:00 后任意莎布首次血量 ≤50% 即永久远离玩家游走；身边出现 Boomer / BigBoomer 时完整蓄力并短距冲锋，撞到才踹向玩家。
    //
    // 文件分层：
    //   LMaxMonstersAndSpawning.cs             —— 插件入口 + BepInEx 配置自播种 + Harmony 安装 + 图鉴来源注册
    //   SpawningSettings.cs       —— 全部可调数值的运行时静态表 + 森林·无尽判定
    //   BrainPrefabCatalog.cs     —— 从已加载地图资产里找 BrainMonster 预制体并生成常驻模板
    //   BrainTreeSpawnDirector.cs —— 树后脑怪的计时、选树、对象池生成、钻出动画与状态还原
    //   EndlessForestCatalog.cs   —— 补齐怪物 / Boss / 罗戈格 / 行走树 / 孢子花的常驻模板与源地图刷怪快照
    //   EndlessSpawnPatches.cs    —— Harmony Prefix：向原版 HordeSpawner / BossSpawner 注入缺失怪与修格斯数量（仅本地权威世界）
    //   EndlessForestDirector.cs  —— 总导演：新局重置 + 按序驱动各子系统（挂在仅本地权威运行的环境模拟作用域内）
    //   EndlessForestTemplatePrewarm.cs —— 常驻资产预热：模板克隆 + 缺失怪对象池（单机/房主/房客都运行）
    //   WorldSimulationScope.cs   —— 世界角色监听 + 环境模拟作用域总开关（房客副本世界整体停用本模组环境模拟）
    //   SpawnTimeScaling.cs       —— 2.1.0 新增：刷怪量 / 刷怪速度 / 刷怪上限随时间线性成长的纯计算与活跃 SpawnSession 应用
    //   EndlessTreeSystem.cs      —— 树槽位、无限补种、行走的树、罗戈格与孢子花奖励
    //   EndlessBossDirector.cs    —— 死神经杀计数、犹格排期与随从、哈斯塔排期 / 清场 / 转换
    //   ShubEscapeSystem.cs       —— 莎布半血逃逸游走与撞自爆虫
    //   CodexBridge.cs            —— 可选软对接 LMaxCodex 的怪物图鉴入口协议（不产生硬依赖）
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class MonstersAndSpawningPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.lmaxrouter.mtd.spawning";
        public const string PluginName = "LMax的怪物和出怪";
        // 2.1.0：刷怪量 / 刷怪速度 / 刷怪上限按时间线性成长（普通怪刷怪表 + 树后脑怪），行走的树默认每棵吐 15 只
        // 2.0.4：修复罗戈格奖励的孢子花轨道圆心指向自身 Firepoint 导致不跟玩家、漂出屏幕的问题
        // 2.0.3：与 LMaxLanCoop 软适配（世界角色事件 + 环境模拟作用域），房客副本世界停用本模组环境模拟
        // 2.0.2：Shub 逃逸游走 / 撞自爆虫；2.0.1：修复行走树 / 罗戈格初始速度和池对象预热
        // 2.0.0：补齐原版 6 种普通怪、行走的树与罗戈格、死神、犹格、哈斯塔
        public const string PluginVersion = "2.1.0";

        /// <summary>从开局第几分钟开始让脑怪从树后钻出来（默认 5 分钟）。</summary>
        internal static ConfigEntry<float> StartTimeMinutes;

        /// <summary>两次钻出之间的间隔（秒，默认 4 秒；受时间倍率影响，暂停时不推进）。</summary>
        internal static ConfigEntry<float> SpawnIntervalSeconds;

        /// <summary>本模组同时在场的脑怪上限（默认 50 只）。</summary>
        internal static ConfigEntry<int> MaxAlive;

        /// <summary>单只脑怪从树后钻到树侧的动画时长（秒，默认 0.8 秒）。</summary>
        internal static ConfigEntry<float> EmergeDurationSeconds;

        private void Awake()
        {
            // 配置自播种：没有配置文件时 BepInEx 会把默认值落盘成 LMax的怪物和出怪.cfg；
            // 已有配置时保留用户改过的值。所有玩法数值统一写入 SpawningSettings，各子系统只读静态表。
            SpawningSettings.ResetDefaults();

            // ---------- Spawning：树后脑怪 ----------
            StartTimeMinutes = Config.Bind(
                "Spawning",
                "StartTimeMinutes",
                5f,
                "无尽模式中从开局第几分钟开始让最小脑怪从树后钻出来（默认 5 分钟）");
            SpawnIntervalSeconds = Config.Bind(
                "Spawning",
                "SpawnIntervalSeconds",
                4f,
                "两次从树后钻出脑怪的时间间隔（秒，默认 4 秒；受时间倍率影响，暂停时不推进）");
            MaxAlive = Config.Bind(
                "Spawning",
                "MaxAlive",
                50,
                "本模组同时在场的脑怪数量上限（默认 50；死亡或场景切换后自动释放名额）");
            EmergeDurationSeconds = Config.Bind(
                "Spawning",
                "EmergeDurationSeconds",
                0.8f,
                "单只脑怪从树后钻到树侧的动画时长（秒，默认 0.8 秒）");
            SpawningSettings.BrainStartTimeSeconds = Mathf.Clamp(StartTimeMinutes.Value, 0f, 180f) * 60f;
            SpawningSettings.BrainSpawnIntervalSeconds = Mathf.Clamp(SpawnIntervalSeconds.Value, 0.2f, 60f);
            SpawningSettings.BrainMaxAlive = Mathf.Clamp(MaxAlive.Value, 1, 64);
            SpawningSettings.BrainEmergeDurationSeconds = Mathf.Clamp(EmergeDurationSeconds.Value, 0.1f, 3f);

            // ---------- EndlessForest：树 / 行走的树 / 罗戈格 / 刷怪表注入 ----------
            SpawningSettings.TreeKillThreshold = Mathf.Clamp(
                Config.Bind("EndlessForest", "TreeKillThreshold", 12,
                    "累计砍死多少棵静止树后触发行走的树与罗戈格排期（默认 12）").Value, 1, 999);
            SpawningSettings.WalkingTreeBrainCount = Mathf.Clamp(
                Config.Bind("EndlessForest", "WalkingTreeBrainCount", 15,
                    "每棵行走的树出现时从树里钻出的脑怪数量（默认 15）").Value, 0, 50);
            SpawningSettings.WalkingTreeBrainReleaseIntervalSeconds = Mathf.Clamp(
                Config.Bind("EndlessForest", "WalkingTreeBrainReleaseIntervalSeconds", 0.12f,
                    "行走树钻出脑怪之间的错峰间隔（秒，默认 0.12）").Value, 0.01f, 2f);
            SpawningSettings.RhogogDelaySeconds = Mathf.Clamp(
                Config.Bind("EndlessForest", "RhogogDelaySeconds", 60f,
                    "砍死第 12 棵树后等待多少秒再对齐到下一个整分钟刷罗戈格（默认 60 秒）").Value, 0f, 600f);
            SpawningSettings.ShoggothPerLoop = Mathf.Clamp(
                Config.Bind("EndlessForest", "ShoggothPerLoop", 2,
                    "森林·无尽每轮循环刷出的修格斯数量（原版 3，默认改 2）").Value, 0, 32);
            SpawningSettings.MissingMonsterPoolPrewarm = Mathf.Clamp(
                Config.Bind("EndlessForest", "MissingMonsterPoolPrewarm", 64,
                    "补入的 6 种普通怪对象池预热数量（默认 64）").Value, 1, 1000);

            // ---------- TimeScaling：刷怪随时间线性成长（2.1.0） ----------
            // 三项都是线性倍率：1 + 已过分钟数 × 该值；默认每分钟 +5%，即 20:00 时正好 2 倍；0 关闭对应成长。
            // 玩家可在 cfg 里分别调整，不需要改代码。
            SpawningSettings.SpawnAmountGrowthPerMinute = Mathf.Clamp(
                Config.Bind("TimeScaling", "AmountGrowthPerMinute", 0.05f,
                    "刷怪量成长速率：单次刷出数量倍率 = 1 + 已过分钟数 × 该值（默认 0.05，即每分钟 +5%、20:00 时 2 倍；0 关闭）。对森林·无尽的普通怪刷怪表和树后脑怪都生效").Value, 0f, 1f);
            SpawningSettings.SpawnSpeedGrowthPerMinute = Mathf.Clamp(
                Config.Bind("TimeScaling", "SpeedGrowthPerMinute", 0.05f,
                    "刷怪速度成长速率：刷怪频率倍率 = 1 + 已过分钟数 × 该值（默认 0.05，即每分钟 +5%、20:00 时 2 倍；0 关闭）。实际间隔 = 原间隔 / 倍率，对普通怪刷怪表和树后脑怪都生效").Value, 0f, 1f);
            SpawningSettings.SpawnCapGrowthPerMinute = Mathf.Clamp(
                Config.Bind("TimeScaling", "CapGrowthPerMinute", 0.05f,
                    "刷怪上限成长速率：同时在场上限倍率 = 1 + 已过分钟数 × 该值（默认 0.05，即每分钟 +5%、20:00 时 2 倍；0 关闭）。对普通怪每个刷怪时段的上限和树后脑怪在场上限都生效").Value, 0f, 1f);

            // ---------- Bosses：死神 / 犹格 / 哈斯塔 ----------
            SpawningSettings.ReaperKillInterval = Mathf.Clamp(
                Config.Bind("Bosses", "ReaperKillInterval", 5000,
                    "森林·无尽每累计击杀多少个敌方单位刷 1 只死神（默认 5000；静止树不计）").Value, 1, 10000000);
            float yogMin = Mathf.Clamp(
                Config.Bind("Bosses", "YogIntervalMinMinutes", 10f,
                    "犹格两次出现之间的最小间隔分钟数（默认 10）").Value, 0.1f, 180f);
            float yogMax = Mathf.Clamp(
                Config.Bind("Bosses", "YogIntervalMaxMinutes", 20f,
                    "犹格两次出现之间的最大间隔分钟数（默认 20；首次随机也在该区间内）").Value, 0.1f, 180f);
            if (yogMax < yogMin)
            {
                yogMax = yogMin;
            }
            SpawningSettings.YogIntervalMinSeconds = yogMin * 60f;
            SpawningSettings.YogIntervalMaxSeconds = yogMax * 60f;
            SpawningSettings.YogEscortCount = Mathf.Clamp(
                Config.Bind("Bosses", "YogEscortCount", 5,
                    "犹格每次登场携带的巨型自爆虫数量（默认 5，与犹格同侧出现）").Value, 0, 50);
            SpawningSettings.HasturFirstSpawnSeconds = Mathf.Clamp(
                Config.Bind("Bosses", "HasturFirstSpawnMinutes", 27f,
                    "哈斯塔首次固定出现的时间（开局第几分钟，默认 27；此前不刷）").Value, 0.1f, 180f) * 60f;
            SpawningSettings.HasturTimerSeconds = Mathf.Clamp(
                Config.Bind("Bosses", "HasturTimerMinutes", 27f,
                    "哈斯塔循环计时（分钟，默认 27；升级触发会重置该计时）").Value, 0.1f, 180f) * 60f;
            SpawningSettings.HasturLevelStep = Mathf.Clamp(
                Config.Bind("Bosses", "HasturLevelStep", 10,
                    "首次哈斯塔后玩家每升多少级刷 1 只并重置 27 分钟计时（默认 10）").Value, 1, 100);

            // ---------- Shub：莎布 30:00 后半血逃逸游走 ----------
            SpawningSettings.ShubHalfThreshold = Mathf.Clamp(
                Config.Bind("Shub", "HalfHealthThreshold", 0.5f,
                    "莎布触发逃跑的血量比例阈值（默认 0.5，即 ≤50% 时锁存）").Value, 0.05f, 1f);
            SpawningSettings.ShubEscapeDistance = Mathf.Clamp(
                Config.Bind("Shub", "EscapeDistance", 5.5f,
                    "莎布与玩家的安全距离（世界单位）：玩家近于此距离时莎布会加速反向游走（默认 5.5；屏幕半高约 7.2，能明显远离玩家并留出上下绕行通道）").Value, 0.5f, 20f);
            SpawningSettings.ShubRoamSpeed = Mathf.Clamp(
                Config.Bind("Shub", "RoamSpeed", 7f,
                    "莎布远离游走时的最大移速（默认 7，等于原版基础移速）").Value, 0.5f, 30f);
            SpawningSettings.ShubRoamViewMargin = Mathf.Clamp(
                Config.Bind("Shub", "RoamViewMargin", 1.1f,
                    "莎布游走目标点与屏幕边缘保持的世界单位留边（默认 1.1，约等于莎布半个身位，避免钻出画面；相机高度变化会自动适配）").Value, 0.05f, 5f);
            SpawningSettings.ShubBoomerKickRadius = Mathf.Clamp(
                Config.Bind("Shub", "BoomerKickRadius", 3f,
                    "莎布身边多近的 Boomer / BigBoomer 会被撞向玩家（默认 3）").Value, 0.5f, 15f);
            SpawningSettings.ShubBoomerKickSpeed = Mathf.Clamp(
                Config.Bind("Shub", "BoomerKickSpeed", 18f,
                    "莎布把身边 Boomer / BigBoomer 撞向玩家时赋予的移动速度（默认 18）").Value, 1f, 60f);
            SpawningSettings.ShubBoomerKickChargeFactor = Mathf.Clamp(
                Config.Bind("Shub", "BoomerKickChargeFactor", 0.5f,
                    "莎布踹自爆虫时冲锋初速相对原版战斗冲锋的比例（默认 0.5，同拖拽/时长下即冲锋距离减半）").Value, 0.05f, 2f);

            // 安装 Harmony 补丁：HordeSpawner 注入缺失普通怪、BossSpawner 修改无尽循环修格斯数量
            try
            {
                new Harmony(PluginGuid).PatchAll();
            }
            catch (Exception e)
            {
                Logger.LogError("[LMax的怪物和出怪] 安装 Harmony 补丁失败: " + e);
            }

            // 2.0.3：常驻根分两层（跨场景存活）：
            //   root（常驻）        —— 模板预热（表现层资产准备）+ 世界角色监听/模拟作用域总开关
            //   └─ 环境模拟作用域   —— 总导演 / 树后脑怪导演 / 树系统 / Boss 排期 / 莎布系统，仅本地权威（单机/房主）运行时激活；
            //                          房客副本世界由联机模组世界角色事件整体 SetActive(false)，各导演内部不再写联机判断。
            var root = new GameObject("LMax的怪物和出怪");
            DontDestroyOnLoad(root);
            // 资产预热不属于环境模拟：单机/房主/房客都常驻运行，保证房客端木偶/特效回放有模板可用
            root.AddComponent<EndlessForestTemplatePrewarm>();

            var simulationRoot = new GameObject("LMax环境模拟作用域（仅本地权威运行）");
            simulationRoot.transform.SetParent(root.transform, false);
            var brainDirector = simulationRoot.AddComponent<BrainTreeSpawnDirector>();
            brainDirector.Configure(
                SpawningSettings.BrainStartTimeSeconds,
                SpawningSettings.BrainSpawnIntervalSeconds,
                SpawningSettings.BrainMaxAlive,
                SpawningSettings.BrainEmergeDurationSeconds);
            // 总导演 Awake 会自动在同一模拟作用域节点上补齐 EndlessTreeSystem / EndlessBossDirector / ShubEscapeSystem
            simulationRoot.AddComponent<EndlessForestDirector>();

            var worldScope = root.AddComponent<WorldSimulationScope>();
            worldScope.Bind(simulationRoot);

            // 通过 LMaxCodex 的可选入口协议，把本模组的出没来源追加进怪物图鉴的「出没」行；Codex 未安装时静默跳过
            RegisterCodexSpawnSource();

            Logger.LogMessage("[LMax的怪物和出怪] Awake — 森林·无尽扩展 v" + PluginVersion + " armed");
        }

        // 用当前配置值生成来源说明文本，注册给对应怪物的图鉴条目
        void RegisterCodexSpawnSource()
        {
            try
            {
                float startMinutes = SpawningSettings.BrainStartTimeSeconds / 60f;
                float interval = SpawningSettings.BrainSpawnIntervalSeconds;
                int maxAlive = SpawningSettings.BrainMaxAlive;

                string startText = startMinutes >= 1f
                    ? startMinutes.ToString("0.##", CultureInfo.InvariantCulture) + " 分钟"
                    : Mathf.RoundToInt(startMinutes * 60f).ToString(CultureInfo.InvariantCulture) + " 秒";
                string intervalText = interval.ToString("0.##", CultureInfo.InvariantCulture) + " 秒";
                CodexBridge.AddSpawnSource("BrainMonster",
                    "LMax的怪物和出怪：森林·无尽开局 " + startText + "后，每 " + intervalText
                    + "从玩家附近的树后钻出（基础同时最多 " + maxAlive + " 只）；2.1.0 起单次数量 / 刷怪频率 / 同时在场上限随游戏时间线性增长（默认每分钟 +5%）");

                // 6 种原本不在森林·无尽里的普通怪：统一说明补入规则
                for (int i = 0; i < EndlessForestCatalog.MissingMonsterPrefabNames.Length; i++)
                {
                    CodexBridge.AddSpawnSource(EndlessForestCatalog.MissingMonsterPrefabNames[i],
                        "LMax的怪物和出怪：森林·无尽已补入出怪表，开局到 20 分钟按来源地图原时段混入，20 分钟后随每轮 10 分钟循环按 0.5 倍时间轴循环出现（基础数量与单波上限不变，运行时刷怪量 / 速度 / 上限再随时间线性增长）");
                }

                string treeThreshold = SpawningSettings.TreeKillThreshold.ToString(CultureInfo.InvariantCulture);
                string walkingBrainCount = SpawningSettings.WalkingTreeBrainCount.ToString(CultureInfo.InvariantCulture);
                string rhogogDelay = SpawningSettings.RhogogDelaySeconds.ToString("0.##", CultureInfo.InvariantCulture);
                CodexBridge.AddSpawnSource("PF_TreeMonster",
                    "LMax的怪物和出怪：森林·无尽树位无限刷新（4 块地 × 9 位共 36 棵）；累计砍死 "
                    + treeThreshold + " 棵触发剩余树变成行走的树");
                CodexBridge.AddSpawnSource("PF_WalkingTree",
                    "LMax的怪物和出怪：森林·无尽累计砍死 " + treeThreshold
                    + " 棵树后剩余活树变成行走的树，每棵出现时钻出 " + walkingBrainCount
                    + " 只脑怪（固定数量，不随时间成长）；树位补种时若场上还有行走的树，新树直接变成行走的树；罗戈格被击败时所有行走的树原地变回普通树");
                CodexBridge.AddSpawnSource("Rhogog",
                    "LMax的怪物和出怪：森林·无尽砍死第 " + treeThreshold + " 棵树后等 " + rhogogDelay
                    + " 秒并对齐到下一个整分钟出现；同场最多 1 只；每杀 1 只给玩家 1 个孢子花，并让场上所有行走的树原地变回普通树");

                string shoggoth = SpawningSettings.ShoggothPerLoop.ToString(CultureInfo.InvariantCulture);
                CodexBridge.AddSpawnSource("Shoggoth",
                    "LMax的怪物和出怪：森林·无尽每轮循环改为 " + shoggoth + " 只（保留 (0,10) 与 (15,-10) 两个出生点）");

                string reaperInterval = SpawningSettings.ReaperKillInterval.ToString(CultureInfo.InvariantCulture);
                CodexBridge.AddSpawnSource("PF_Reaper",
                    "LMax的怪物和出怪：森林·无尽每累计击杀 " + reaperInterval
                    + " 个敌方单位刷 1 只；登场直接对玩家造成 1–2 点伤害（可被信仰守护挡掉）");

                string yogMin = (SpawningSettings.YogIntervalMinSeconds / 60f).ToString("0.##", CultureInfo.InvariantCulture);
                string yogMax = (SpawningSettings.YogIntervalMaxSeconds / 60f).ToString("0.##", CultureInfo.InvariantCulture);
                string escorts = SpawningSettings.YogEscortCount.ToString(CultureInfo.InvariantCulture);
                CodexBridge.AddSpawnSource("PF_Yog",
                    "LMax的怪物和出怪：森林·无尽开局随机 " + yogMin + "–" + yogMax
                    + " 分钟首次出现，之后每次独立随机循环；登场携带 " + escorts
                    + " 只巨型自爆虫同侧出现");
                CodexBridge.AddSpawnSource("BigBoomer",
                    "LMax的怪物和出怪：森林·无尽 20 分钟后按原版循环时段出现；犹格登场时额外携带 " + escorts
                    + " 只巨型自爆虫（与犹格同侧）");

                string hasturFirst = (SpawningSettings.HasturFirstSpawnSeconds / 60f).ToString("0.##", CultureInfo.InvariantCulture);
                string hasturTimer = (SpawningSettings.HasturTimerSeconds / 60f).ToString("0.##", CultureInfo.InvariantCulture);
                string hasturStep = SpawningSettings.HasturLevelStep.ToString(CultureInfo.InvariantCulture);
                CodexBridge.AddSpawnSource("PF_HasturBoss",
                    "LMax的怪物和出怪：森林·无尽 " + hasturFirst + " 分钟首次出现，之后每升 " + hasturStep
                    + " 级刷 1 只并重置 " + hasturTimer + " 分钟；" + hasturTimer
                    + " 分钟到点清空小怪并把除罗戈格外的 Boss 变成哈斯塔（继承血量比例），场上哈斯塔全灭后才重新计 "
                    + hasturTimer + " 分钟");

                string shubHalf = (SpawningSettings.ShubHalfThreshold * 100f).ToString("0.##", CultureInfo.InvariantCulture);
                string shubDistance = SpawningSettings.ShubEscapeDistance.ToString("0.##", CultureInfo.InvariantCulture);
                string shubKickFactor = SpawningSettings.ShubBoomerKickChargeFactor.ToString("0.##", CultureInfo.InvariantCulture);
                CodexBridge.AddSpawnSource("ShubNiggurath",
                    "LMax的怪物和出怪：森林·无尽 30:00 后，任意莎布血量首次 ≤" + shubHalf
                    + "% 即永久远离玩家游走（保持约 " + shubDistance
                    + " 的安全距离并始终待在画面内）；身边有 Boomer / BigBoomer 时会播放完整蓄力动画与音效并发动短距离冲锋（冲锋距离为战斗状态的 "
                    + shubKickFactor + " 倍），只有冲锋撞到自爆虫时才把它踹向玩家");
            }
            catch (Exception e)
            {
                Logger.LogWarning("[LMax的怪物和出怪] 注册 LMaxCodex 出没来源失败: " + e);
            }
        }
    }
}