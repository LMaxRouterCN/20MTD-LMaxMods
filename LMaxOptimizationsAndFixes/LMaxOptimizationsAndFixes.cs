using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using flanne;
using flanne.Core;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// LMax 的优化和修复 —— 当前功能：虚无状态附魔光效 + 升级选择慢动作渐停/渐恢复 + 选枪/选人界面描述溢出修复（含左下角操作提示）
    /// + 原版性能优化 + 升级/武器/角色/符文描述修正（从 LMaxBalance 挪入，不改玩法行为，见 DescriptionPatches.cs / DescriptionCatalog.cs）
    /// + 子弹大小曲线描述修正（不改变玩法，玩法曲线在 LMaxBalance）
    /// + 每实例独立窗口控制与窗口自由拖拽缩放（1.6.0；1.6.1 修复关闭/退出/切全屏时未恢复原窗口过程导致的退出崩溃，见 WindowControl.cs）
    /// + 1.6.2 高攻速开火音效：同一音效并发上限默认提升到 32 且达上限时抢占最早一路继续播新声音，不再丢弃新开火音效导致断断续续。
    ///
    /// 虚无附魔光效：当虚无符文触发、玩家进入「无限子弹 / 虚无」状态时，给武器精灵和准星盖上一层
    /// 紫黑色、带斜向闪光条带的动态滤镜（类似 Minecraft 附魔光效）；进入和退出都不是硬切：
    /// 人物中心会扩散出一个不规则的发光圆环，扫过整个武器后消散；准星上另有一个独立的小圆环，
    /// 以准星中心扩散覆盖准星后消散（进入时环内变滤镜，退出时环内还原），
    /// 过渡时长为可配置的 TransitionDuration 秒。
    ///
    /// 实现分层（每层只做一件事，互不耦合）：
    ///   1. EtherealGlintMath   —— 纯函数：光效颜色、环形波浪形状、擦除覆盖率，不碰任何 Unity 场景对象。
    ///   2. SpritePixelCache    —— 把不可读的精灵贴图按 sprite.textureRect 拷成可读像素缓存在 CPU。
    ///   3. OverlaySurface      —— 一块 RawImage + 按 32px 分桶复用的 Texture2D，逐像素写入并提交。
    ///   4. WaveRingGraphic     —— 自绘 UI 网格：人物环和准星环各自按 12px 弧长分段，贴发光渐变纹理画不规则圆环。
    ///   5. EtherealGlintLayers —— 负责把上面三者对齐到枪精灵 / 准星的屏幕矩形和画布层级。
    ///   6. EtherealGlintWatcher—— 状态机（Idle/Entering/Active/Exiting）与事件订阅，只做调度。
    ///
    /// 设计约束：
    ///   - 不加载自定义 Shader，也不 Harmony 改写原版逻辑；只监听 Ammo.infiniteAmmo.ToggleEvent。
    ///   - 枪的定位用屏幕空间逐像素反算：每帧缓存枪的 worldToLocal 矩阵，把屏幕像素增量映射为精灵本地坐标和 UV，
    ///     因此枪的旋转、翻转、缩放、换枪（包括 LMaxWeapons 的代码生成贴图）都能自动对齐。
    ///   - 叠加层分级：枪的滤镜走游戏主 Canvas 的第一个子节点（压在原版枪之上，但在 HUD、暂停菜单、
    ///     升级图鉴之下）；准星滤镜和环形波浪共用同一个顶层 Overlay 画布——优先借挂比本模组 30000
    ///     更高的常驻 Overlay 画布（例如 LMaxCodex 画在最顶层的准星补绘层 32767，否则准星会被它盖住），
    ///     找不到时才回退到本模组自建的 30000 Overlay 画布，保证准星滤镜和环形波浪始终可见。
    ///
    /// 升级慢动作过渡：PowerupMenuState / GunEvoMenuState 进入时原版会立刻 Pause 把时间倍率硬切到 0。
    /// 本模组用 Harmony 只挂入口：升级状态 Enter 打标记 → PauseController.Pause() 拦截该次暂停，
    /// 由常驻组件 LevelUpTimeDilationDriver 按 unscaledDeltaTime 把 Time.timeScale 平滑降到 0 后再调原版 Pause；
    /// 选完牌 UnPause 后同样从 0 平滑恢复到正常倍率。另外 OnConfirm / OnEvoClicked 后置会提前结束原版
    /// 选完后的 1 秒硬等待（菜单已经收起来了，硬等会让玩家感觉卡一下），只等 ResumeDelay 就开始渐恢复。
    /// 其它来源的暂停（ESC、宝箱、恶魔交易等）不受影响。
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class OptimizationsAndFixesPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.lmaxrouter.mtd.optimizationsandfixes";
        public const string PluginName = "LMax Optimizations and Fixes";
        public const string PluginVersion = "1.6.2";

        /// <summary>进入/退出环形波浪扩散时长（秒），写在 BepInEx 配置文件里供玩家调整。</summary>
        internal static ConfigEntry<float> TransitionDuration;

        /// <summary>升级三选一弹出时，周围时间从正常速度平滑降到暂停的时长（秒）；0 = 恢复原版直接暂停。</summary>
        internal static ConfigEntry<float> LevelUpSlowDownDuration;

        /// <summary>选完升级后，周围时间从暂停平滑恢复到正常速度的时长（秒）；0 = 恢复原版直接恢复。</summary>
        internal static ConfigEntry<float> LevelUpResumeDuration;

        /// <summary>选完升级后等菜单收起动画的延迟（秒），延迟结束才开始渐恢复；原版这里硬等 1 秒会让人感觉卡一下。</summary>
        internal static ConfigEntry<float> LevelUpResumeDelay;

        /// <summary>选枪/选人界面描述框：鼠标悬停或按住 Ctrl 时显示深绿外扩边框，并把描述范围向下展开的总高度倍数（默认 3 倍，即 40 → 120；1 = 关闭展开）。</summary>
        internal static ConfigEntry<float> DescriptionHoverHeightMultiplier;

        /// <summary>选枪/选人界面描述框滚轮一格滚动的画布单位数（悬停滚轮与 Ctrl+滚轮共用）。</summary>
        internal static ConfigEntry<float> DescriptionScrollWheelStep;

        /// <summary>按 Alt 弹出的描述大窗口字体比原描述字号大多少号（原版描述字号 9，默认 +1 → 10）。</summary>
        internal static ConfigEntry<float> DescriptionLargeWindowFontSizeBonus;

        /// <summary>AIController 群聚邻居物理查询每隔多少个物理帧刷新一次（1 = 关闭错峰缓存，走原版每帧查询）。</summary>
        internal static ConfigEntry<int> FlockNeighborRefreshFrames;

        /// <summary>原版静态爆炸改 Trigger 后，玩家被炸到时的径向击退初速度（世界单位/秒；0 = 不手写击退）。</summary>
        internal static ConfigEntry<float> ExplosionPlayerKnockbackSpeed;

        /// <summary>BurnOnWalk / ThunderGenerator 等物理范围查询复用的 Collider2D 缓冲大小。</summary>
        internal static ConfigEntry<int> OverlapBufferSize;

        /// <summary>音效池启动时预创建的 AudioSource 数量（之后按需自动增长）。</summary>
        internal static ConfigEntry<int> SoundPoolInitialSize;

        /// <summary>同一音效同时最多播放多少路（超过上限时抢占最早一路继续播新声音，避免高攻速开火音效断断续续；原版上限 10）。</summary>
        internal static ConfigEntry<int> SoundMaxConcurrentPerEffect;

        /// <summary>屏幕外敌人 Animator 剔除：true = 敌人 AIComponent.Start 时把 Animator.cullingMode 设为 CullCompletely。</summary>
        internal static ConfigEntry<bool> EnemyAnimatorOffscreenCulling;

        /// <summary>高速弹体扫掠防穿透：true = 在 MovePosition 前对非 AI 实心移动体做形状扫掠并夹到最早接触点。</summary>
        internal static ConfigEntry<bool> ProjectileSweptCollision;

        /// <summary>扫掠夹点到接触点后额外嵌入目标碰撞体的 skin 厚度（世界单位，必须略大于 0 才能保证产生 OnCollisionEnter2D）。</summary>
        internal static ConfigEntry<float> ProjectileSweepSkin;

        /// <summary>1.6.0 每实例独立窗口控制：本实例是否全屏（每个副本目录读自己的 cfg，互不影响）。</summary>
        internal static ConfigEntry<bool> WindowFullscreen;

        /// <summary>1.6.0 窗口化时的初始客户区宽度（像素）；拖拽结束/退出时若开启 RememberSize 会写回这个值。</summary>
        internal static ConfigEntry<int> WindowWidth;

        /// <summary>1.6.0 窗口化时的初始客户区高度（像素）；拖拽结束/退出时若开启 RememberSize 会写回这个值。</summary>
        internal static ConfigEntry<int> WindowHeight;

        /// <summary>1.6.0 窗口化时是否允许鼠标拖拽窗口边缘/四角自由改大小，并显示最大化按钮。</summary>
        internal static ConfigEntry<bool> WindowResizable;

        /// <summary>1.6.0 可拖拽窗口的最小客户区宽度（像素）。</summary>
        internal static ConfigEntry<int> WindowMinWidth;

        /// <summary>1.6.0 可拖拽窗口的最小客户区高度（像素）。</summary>
        internal static ConfigEntry<int> WindowMinHeight;

        /// <summary>1.6.0 拖拽结束/退出时是否把实际窗口大小写回 Width/Height，下次启动沿用。</summary>
        internal static ConfigEntry<bool> WindowRememberSize;

        // 给补丁代码读取的运行时属性：每次读取时做范围钳制，改 cfg 重进游戏即生效
        internal static int PerfFlockRefreshFrames => Mathf.Clamp(FlockNeighborRefreshFrames != null ? FlockNeighborRefreshFrames.Value : 4, 1, 16);
        internal static float PerfExplosionPlayerKnockbackSpeed => Mathf.Clamp(ExplosionPlayerKnockbackSpeed != null ? ExplosionPlayerKnockbackSpeed.Value : 30f, 0f, 100f);
        internal static int PerfOverlapBufferSize => Mathf.Clamp(OverlapBufferSize != null ? OverlapBufferSize.Value : 64, 8, 512);
        internal static int PerfSoundPoolInitialSize => Mathf.Clamp(SoundPoolInitialSize != null ? SoundPoolInitialSize.Value : 16, 0, 128);
        internal static int PerfSoundMaxConcurrentPerEffect => Mathf.Clamp(SoundMaxConcurrentPerEffect != null ? SoundMaxConcurrentPerEffect.Value : 32, 1, 128);
        internal static bool PerfEnemyAnimatorOffscreenCulling => EnemyAnimatorOffscreenCulling != null && EnemyAnimatorOffscreenCulling.Value;
        internal static bool PerfProjectileSweptCollision => ProjectileSweptCollision == null || ProjectileSweptCollision.Value;
        internal static float PerfProjectileSweepSkin => Mathf.Clamp(ProjectileSweepSkin != null ? ProjectileSweepSkin.Value : 0.01f, 0.0001f, 0.1f);

        private void Awake()
        {
            // 配置自播种：没有配置文件时 BepInEx 会把默认值落盘成 LMaxOptimizationsAndFixes.cfg
            TransitionDuration = Config.Bind(
                "Glint",
                "TransitionDuration",
                0.6f,
                "虚无附魔光效进入/退出的环形波浪扩散时长（秒）");

            // 升级选择慢动作过渡（默认 1.2s 平滑渐停、选完 0.2s 后开始 1.8s 平滑恢复；填 0 可关掉对应效果恢复原版）
            LevelUpSlowDownDuration = Config.Bind(
                "LevelUpSlowMotion",
                "SlowDownDuration",
                1.2f,
                "升级选择弹出时时间从正常速度平滑降到暂停的时长（秒），0 = 原版直接暂停");
            LevelUpResumeDuration = Config.Bind(
                "LevelUpSlowMotion",
                "ResumeDuration",
                1.8f,
                "选完升级后时间从暂停平滑恢复到正常速度的时长（秒），0 = 原版直接恢复");
            LevelUpResumeDelay = Config.Bind(
                "LevelUpSlowMotion",
                "ResumeDelay",
                0.2f,
                "选完升级后等待菜单收起动画的延迟（秒），之后才解除暂停并开始渐恢复；原版这里硬等 1 秒");

            // 选枪/选人界面描述溢出修复：默认框高 40，鼠标悬停或按住 Ctrl 时顶部固定、向下展开到 3 倍（120），
            // 深绿外扩边框在鼠标悬停或按住 Ctrl 时显示，普通收起状态不显示；滚轮一格滚 24 个画布单位（悬停滚轮与 Ctrl+滚轮共用），
            // 按 Ctrl+滚轮或鼠标悬停滚轮滚动描述，按 Alt 弹出大窗口用原字号 +1 完整显示描述。想恢复原版不展开把倍数填 1 即可。
            // 配置段落名沿用 GunDescriptionOverflow 保持旧 cfg 兼容，同时作用于选枪和选人两个界面。
            DescriptionHoverHeightMultiplier = Config.Bind(
                "GunDescriptionOverflow",
                "HoverHeightMultiplier",
                DescriptionOverflowConfig.DefaultHoverHeightMultiplier,
                "选枪/选人界面鼠标悬停或按住 Ctrl 时描述向下展开到的总高度倍数（默认 3 = 40→120；填 1 关闭展开）");
            DescriptionScrollWheelStep = Config.Bind(
                "GunDescriptionOverflow",
                "ScrollWheelStep",
                DescriptionOverflowConfig.DefaultScrollWheelStep,
                "选枪/选人界面描述滚轮一格滚动的画布单位数（默认 24；悬停滚轮与 Ctrl+滚轮共用）");
            DescriptionLargeWindowFontSizeBonus = Config.Bind(
                "GunDescriptionOverflow",
                "LargeWindowFontSizeBonus",
                DescriptionOverflowConfig.DefaultLargeWindowFontSizeBonus,
                "按 Alt 弹出的描述大窗口字号比原描述大多少号（原版描述字号 9，默认 +1 即 10）");
            DescriptionOverflowFactory.Configure(
                Mathf.Clamp(DescriptionHoverHeightMultiplier.Value, 1f, 6f),
                Mathf.Clamp(DescriptionScrollWheelStep.Value, 1f, 200f),
                Mathf.Clamp(DescriptionLargeWindowFontSizeBonus.Value, 0f, 6f));

            // 1.2.0 原版性能优化配置：全部自播种，想回退某一项有对应开关/阈值可调
            FlockNeighborRefreshFrames = Config.Bind(
                "Performance",
                "FlockNeighborRefreshFrames",
                4,
                "AIController 群聚邻居物理查询的错峰刷新间隔（物理帧）。1 = 关闭错峰缓存走原版每帧查询；默认 4 表示每个敌人每 4 个物理帧查一次，按 InstanceID 均匀错开");
            ExplosionPlayerKnockbackSpeed = Config.Bind(
                "Performance",
                "ExplosionPlayerKnockbackSpeed",
                30f,
                "原版静态爆炸改 Trigger 后玩家被炸到时的径向击退初速度（世界单位/秒，默认 30 同 LMaxWeapons；0 = 不手写击退）");
            OverlapBufferSize = Config.Bind(
                "Performance",
                "OverlapBufferSize",
                64,
                "BurnOnWalk / ThunderGenerator 物理范围查询复用的 Collider2D 缓冲大小（默认 64，超过会退回原版 All 分配路径）");
            SoundPoolInitialSize = Config.Bind(
                "Performance",
                "SoundPoolInitialSize",
                16,
                "音效池启动时预创建的 AudioSource 数量（默认 16，之后按需自动增长）");
            SoundMaxConcurrentPerEffect = Config.Bind(
                "Performance",
                "SoundMaxConcurrentPerEffect",
                32,
                "同一音效同时最多播放多少路（默认 32，原版为 10；达到上限时抢占最早的一路继续播放新声音而不是丢弃，避免攻速过快时开火音效断断续续；范围 1..128）");
            EnemyAnimatorOffscreenCulling = Config.Bind(
                "Performance",
                "EnemyAnimatorOffscreenCulling",
                true,
                "屏幕外敌人 Animator 剔除（默认开启）：敌人 AIComponent.Start 时把 Animator.cullingMode 设为 CullCompletely，屏幕外不再求值动画状态机；关闭 = 恢复原版 Animator 剔除设置");
            ProjectileSweptCollision = Config.Bind(
                "Performance",
                "ProjectileSweptCollision",
                true,
                "高速弹体扫掠防穿透（默认开启）：所有走 MoveSystem2D 的非 AI 实心移动体在 MovePosition 前做形状扫掠，夹到最早接触点让 Unity 照常产生 OnCollisionEnter2D；关闭 = 恢复原版离散移动");
            ProjectileSweepSkin = Config.Bind(
                "Performance",
                "ProjectileSweepSkin",
                0.01f,
                "扫掠夹点后额外嵌入目标碰撞体的 skin 厚度（世界单位，默认 0.01，钳制范围 0.0001..0.1；必须是正数才能保证物理步产生 OnCollisionEnter2D）");

            // 1.6.0 每实例独立窗口控制：每个游戏副本各自读取自己 BepInEx/config 下的这一节配置，
            // 不再依赖所有实例共享的 HKCU\Software\flanne\MinutesTillDawn。想开多个窗口化实例时，
            // 分别在各自副本的 cfg 里把 Fullscreen 设为 false 并按需改 Width/Height 即可。
            WindowFullscreen = Config.Bind(
                "Window",
                "Fullscreen",
                true,
                "本实例是否全屏（每个游戏副本读自己的 cfg，互不影响；默认 true 保持原版全屏；false = 窗口化并按 Width/Height 打开）");
            WindowWidth = Config.Bind(
                "Window",
                "Width",
                1280,
                "窗口化时的窗口客户区宽度（像素，默认 1280；实际使用时会夹在 MinWidth..7680 之间；开启 RememberSize 后拖拽结束/退出会自动写回）");
            WindowHeight = Config.Bind(
                "Window",
                "Height",
                720,
                "窗口化时的窗口客户区高度（像素，默认 720；实际使用时会夹在 MinHeight..4320 之间；开启 RememberSize 后拖拽结束/退出会自动写回）");
            WindowResizable = Config.Bind(
                "Window",
                "Resizable",
                true,
                "窗口化时允许鼠标拖拽窗口边缘/四角自由改大小并显示最大化按钮（默认开启）；false = 固定大小窗口");
            WindowMinWidth = Config.Bind(
                "Window",
                "MinWidth",
                640,
                "可拖拽窗口的最小客户区宽度（像素，默认 640，钳制范围 320..3840）");
            WindowMinHeight = Config.Bind(
                "Window",
                "MinHeight",
                360,
                "可拖拽窗口的最小客户区高度（像素，默认 360，钳制范围 180..2160）");
            WindowRememberSize = Config.Bind(
                "Window",
                "RememberSize",
                true,
                "拖拽结束或退出游戏时把当前窗口客户区大小写回本实例 cfg 的 Width/Height（默认开启；全屏或最大化时不覆盖）");

            // 1.3.0 子弹大小对数递减曲线配置已随玩法曲线挪到 LMaxBalance，
            // 参数 b 在 Shared/LMaxTuning.cs 的 Tuning.ProjectileSizeCurveB；这里只保留描述修正。

            // 光效查找表在进场时一次性预热，避免战斗中第一次进入虚无状态时卡一帧
            EtherealGlintMath.EnsureReady();

            // 常驻 Watcher：跨场景存活，自己追踪 PlayerController 的换场与销毁
            var root = new GameObject("LMaxOptimizationsAndFixes");
            DontDestroyOnLoad(root);
            var watcher = root.AddComponent<EtherealGlintWatcher>();
            watcher.Configure(Mathf.Clamp(TransitionDuration.Value, 0.1f, 3f));

            // 升级选择慢动作过渡：独立驱动组件 + Harmony 只挂原版暂停/恢复和进入升级状态的入口
            var levelUpDilation = root.AddComponent<LevelUpTimeDilationDriver>();
            levelUpDilation.Configure(
                Mathf.Clamp(LevelUpSlowDownDuration.Value, 0f, 2f),
                Mathf.Clamp(LevelUpResumeDuration.Value, 0f, 2f),
                Mathf.Clamp(LevelUpResumeDelay.Value, 0f, 0.8f));

            // 音效池：常驻驱动组件挂在根对象上，预创建 AudioSource 池并每帧回收播放完毕的池化音源
            root.AddComponent<SoundEffectPoolDriver>();
            SoundEffectRuntime.Configure(root.transform, PerfSoundPoolInitialSize, PerfSoundMaxConcurrentPerEffect);

            try
            {
                var harmony = new Harmony(PluginGuid);

                var pauseMethod = AccessTools.Method(typeof(PauseController), "Pause", Type.EmptyTypes);
                if (pauseMethod != null)
                    harmony.Patch(pauseMethod, prefix: new HarmonyMethod(typeof(LevelUpTimeDilationPatches), nameof(LevelUpTimeDilationPatches.PausePrefix)));
                else
                    Logger.LogWarning("[LMaxOptimizationsAndFixes] 找不到 PauseController.Pause()，升级慢动作渐停未启用");

                var unpauseMethod = AccessTools.Method(typeof(PauseController), "UnPause", Type.EmptyTypes);
                if (unpauseMethod != null)
                    harmony.Patch(unpauseMethod, postfix: new HarmonyMethod(typeof(LevelUpTimeDilationPatches), nameof(LevelUpTimeDilationPatches.UnPausePostfix)));
                else
                    Logger.LogWarning("[LMaxOptimizationsAndFixes] 找不到 PauseController.UnPause()，升级选完渐恢复未启用");

                var levelUpEnter = AccessTools.Method(typeof(PowerupMenuState), "Enter", Type.EmptyTypes);
                if (levelUpEnter != null)
                    harmony.Patch(levelUpEnter, prefix: new HarmonyMethod(typeof(LevelUpTimeDilationPatches), nameof(LevelUpTimeDilationPatches.LevelUpEnterPrefix)));
                else
                    Logger.LogWarning("[LMaxOptimizationsAndFixes] 找不到 PowerupMenuState.Enter，升级慢动作过渡未启用");

                // 20 级枪械进化选择也是升级流程的一环，走同一套渐停/渐恢复
                var gunEvoEnter = AccessTools.Method(typeof(GunEvoMenuState), "Enter", Type.EmptyTypes);
                if (gunEvoEnter != null)
                    harmony.Patch(gunEvoEnter, prefix: new HarmonyMethod(typeof(LevelUpTimeDilationPatches), nameof(LevelUpTimeDilationPatches.GunEvoEnterPrefix)));
                else
                    Logger.LogWarning("[LMaxOptimizationsAndFixes] 找不到 GunEvoMenuState.Enter，枪械进化选择慢动作过渡未启用");

                // 选完升级后原版还要硬等 1 秒才 UnPause / 回战斗状态（选完界面已经收起来了，玩起来像卡一下）；
                // 这里挂选择确认/进化点击的后置，提前收尾菜单并开始渐恢复。
                var powerupConfirm = AccessTools.Method(typeof(PowerupMenuState), "OnConfirm");
                if (powerupConfirm != null)
                    harmony.Patch(powerupConfirm, postfix: new HarmonyMethod(typeof(LevelUpTimeDilationPatches), nameof(LevelUpTimeDilationPatches.PowerupConfirmPostfix)));
                else
                    Logger.LogWarning("[LMaxOptimizationsAndFixes] 找不到 PowerupMenuState.OnConfirm，升级选完提前恢复未启用");

                var gunEvoClicked = AccessTools.Method(typeof(GunEvoMenuState), "OnEvoClicked");
                if (gunEvoClicked != null)
                    harmony.Patch(gunEvoClicked, postfix: new HarmonyMethod(typeof(LevelUpTimeDilationPatches), nameof(LevelUpTimeDilationPatches.GunEvoClickedPostfix)));
                else
                    Logger.LogWarning("[LMaxOptimizationsAndFixes] 找不到 GunEvoMenuState.OnEvoClicked，枪械进化选完提前恢复未启用");
            }
            catch (Exception e)
            {
                Logger.LogError("[LMaxOptimizationsAndFixes] 升级慢动作过渡补丁失败: " + e);
            }

            // 选枪/选人界面描述溢出修复：单独包一层 try，避免这里异常影响上面已有功能
            try
            {
                var harmony = new Harmony(PluginGuid + ".description");
                DescriptionOverflowPatches.Install(harmony);
            }
            catch (Exception e)
            {
                Logger.LogError("[LMaxOptimizationsAndFixes] 描述溢出修复补丁失败: " + e);
            }

            // 1.2.0 原版性能优化：敌人查询/AI 群聚错峰、音效池、伤害通知零分配、对象池索引、移动系统活跃注册表、
            // 零散 GC，以及所有原版静态爆炸/静态击退范围体 Trigger 化 + 手写击退。
            try
            {
                var harmony = new Harmony(PluginGuid + ".performance");
                PerformancePatches.Install(harmony);
            }
            catch (Exception e)
            {
                Logger.LogError("[LMaxOptimizationsAndFixes] 原版性能优化补丁失败: " + e);
            }

            // 1.4.0 描述修正：从 LMaxBalance 挪来的 Powerup/GunEvolution/CharacterData/RuneData/GunData
            // 描述 getter 后置（由共享常量源 Tuning 生成），以及子弹大小曲线的升级描述数值修正；全部不改变玩法行为。
            try
            {
                var harmony = new Harmony(PluginGuid + ".descriptions");
                DescriptionPatches.Install(harmony);
            }
            catch (Exception e)
            {
                Logger.LogError("[LMaxOptimizationsAndFixes] 描述修正补丁失败: " + e);
            }

            // 1.6.0 每实例独立窗口控制：按本实例 cfg 决定全屏/窗口化/尺寸/可拖拽缩放，并同步原版设置页中的对应入口。
            // 单独包 try，避免窗口 API 异常影响上面已有功能。
            try
            {
                var windowDriver = root.AddComponent<WindowControlDriver>();
                WindowControlRuntime.Initialize(
                    Config,
                    WindowFullscreen,
                    WindowWidth,
                    WindowHeight,
                    WindowResizable,
                    WindowMinWidth,
                    WindowMinHeight,
                    WindowRememberSize,
                    windowDriver);
                var windowHarmony = new Harmony(PluginGuid + ".window");
                WindowControlPatches.Install(windowHarmony);
                WindowControlRuntime.ApplyInitialConfig();
            }
            catch (Exception e)
            {
                Logger.LogError("[LMaxOptimizationsAndFixes] 窗口控制初始化失败: " + e);
            }

            Logger.LogInfo(PluginName + " " + PluginVersion + " 已加载：虚无状态附魔光效（人物环 / 准星环扩散）+ 升级选择慢动作渐停/渐恢复 + 选枪/选人描述溢出修复（悬停或 Ctrl 时深绿外扩边框 / 展开与滚轮 / 左下角操作提示 / Alt 大窗口）+ 原版性能优化（敌人查询 / AI 群聚错峰 / 音效池 / 伤害通知零分配 / 对象池索引 / 移动系统活跃注册表 / 零散 GC / 原版静态爆炸 Trigger 化）+ 高速弹体扫掠防穿透 + 常量同步的升级/武器/角色/符文描述修正 + 子弹大小曲线描述修正 + 每实例独立窗口控制（全屏 / 窗口化初始尺寸 / 自由拖拽缩放 / 记住大小）");
        }
    }

    /// <summary>
    /// 纯数学层：附魔光效着色、环形波浪形状、扩散覆盖率。
    /// 不引用任何场景对象，光效颜色参数与预览 GIF 的 Python 模拟一致，方便以后单独调参或复用。
    /// </summary>
    internal static class EtherealGlintMath
    {
        // —— 光效循环周期（秒）：预览 GIF 是 24 帧 × 60ms —— //
        public const float GlintCycleSeconds = 1.44f;

        // —— 环形波浪参数 —— //
        // 过渡前 78% 时间让环从中心扩散到完全覆盖目标，后 22% 时间光环继续微扩并淡出消散。
        public const float RingCoverProgress = 0.78f;
        // 圆环半径的相对起伏（角度方向的三组正弦叠加）；三组振幅之和必须小于 RingWobbleBound，
        // 这样扩散完成时即使最内凹处也能盖住目标，不会漏出一圈没染色的边缘。
        private const float RingWobbleA = 0.045f;
        private const float RingWobbleB = 0.028f;
        private const float RingWobbleC = 0.016f;
        private const float RingWobbleBound = 0.12f;

        // —— 参考分辨率与噪声网格 —— //
        private const float ReferenceHeight = 450f;
        private const float PatternPeriod = 240f;
        internal const int NoiseSize = 240;
        private static float[] s_noise;
        // 预乘 1024 的噪声强度系数 (0.90 + 0.22*nz)*1024，运行时省一次乘加
        internal static readonly float[] s_noiseScaled = new float[NoiseSize * NoiseSize];

        // 底色与闪光色带（与预览 GIF 相同）
        private static readonly Vector3 BaseDark = new Vector3(0.045f, 0.015f, 0.115f);
        private static readonly Vector3 BaseMid = new Vector3(0.38f, 0.165f, 0.78f);
        private static readonly Vector3 BaseBright = new Vector3(0.80f, 0.585f, 1.00f);
        private static readonly Vector3 GlintDark = new Vector3(0.10f, 0.03f, 0.28f);
        private static readonly Vector3 GlintMid = new Vector3(0.56f, 0.26f, 1.00f);
        private static readonly Vector3 GlintHi = new Vector3(0.98f, 0.88f, 1.00f);

        private const float TAU = 6.28318530718f;

        /// <summary>
        /// 圆环在角度 angle、给定时间下的相对半径起伏（-0.089..+0.089 左右）。
        /// 三组不同角频率的正弦叠加，让圆环看起来像不规则的水波而不是标准几何圆。
        /// </summary>
        public static float RingWobble(float angle, float timeSeconds)
        {
            return RingWobbleA * Mathf.Sin(3f * angle + 0.85f * timeSeconds + 0.6f)
                 + RingWobbleB * Mathf.Sin(5f * angle - 1.15f * timeSeconds + 2.1f)
                 + RingWobbleC * Mathf.Sin(8f * angle + 1.55f * timeSeconds + 4.2f);
        }

        /// <summary>
        /// 圆环基准半径（未叠加角度起伏）：progress 0→RingCoverProgress 时从 0 扩散到能完全盖住目标，
        /// 之后保持并略微外扩，供光环淡出消散。RingCoverage 和 WaveRingGraphic 共用同一基准。
        /// </summary>
        public static float RingBaseRadius(float progress, float targetRadius)
        {
            if (targetRadius <= 0.01f) return 0f;
            float p = Mathf.Clamp01(progress / RingCoverProgress);
            float eased = 1f - Mathf.Pow(1f - p, 3f); // ease-out cubic：起步快、接近目标时放缓
            // 除以最小起伏系数，保证最内凹处也能摸到 targetRadius
            float coverBase = targetRadius / (1f - RingWobbleBound);
            float fade = Mathf.Clamp01((progress - RingCoverProgress) / (1f - RingCoverProgress));
            coverBase *= 1f + 0.05f * fade; // 消散阶段再向外散开一点
            return coverBase * eased;
        }

        /// <summary>圆环在给定基准半径、角度处的实际半径（含波浪起伏）。</summary>
        public static float RingRadius(float baseRadius, float angle, float timeSeconds)
        {
            return baseRadius * (1f + RingWobble(angle, timeSeconds));
        }

        /// <summary>圆环可见度：覆盖目标前保持全亮，覆盖完成后在剩余过渡时间里淡出到 0。</summary>
        public static float RingAlpha(float progress)
        {
            float t = Mathf.Clamp01((progress - RingCoverProgress) / (1f - RingCoverProgress));
            return 1f - t * t * (3f - 2f * t);
        }

        /// <summary>
        /// 单个屏幕像素是否已被滤镜覆盖（0=保持原样，1=完全滤镜）。
        /// entering=true 时环内被覆盖（波浪环从中心向外扫入）；entering=false 时环内被还原（波浪环向外扫退）。
        /// 这里用和 WaveRingGraphic 完全相同的 RingRadius 计算边界，保证逐像素分界与画出来的环严格重合。
        /// 参数均为屏幕像素坐标（左下原点）。
        /// </summary>
        public static float RingCoverage(bool entering, float screenX, float screenY, float baseRadius,
            float centerX, float centerY, float timeSeconds)
        {
            if (baseRadius <= 0.001f)
                return entering ? 0f : 1f;
            float dx = screenX - centerX;
            float dy = screenY - centerY;
            float dist = Mathf.Sqrt(dx * dx + dy * dy);
            float angle = Mathf.Atan2(dy, dx);
            float radius = RingRadius(baseRadius, angle, timeSeconds);
            float signed = entering ? (radius - dist) : (dist - radius);
            // 1.5 像素的平滑过渡（等效 smoothstep）；像素中心重合时边界与环线一致
            return Mathf.Clamp01(signed / 1.5f + 0.5f);
        }

        /// <summary>
        /// 生成低频可平铺噪声（240×240），让闪光条带产生“流动的云雾”感而不是死板的直条。
        /// 用固定种子的周期盒式模糊三次实现，不依赖任何外部资源。
        /// </summary>
        private static void EnsureNoise()
        {
            if (s_noise != null) return;

            const int n = NoiseSize;
            var rng = new System.Random(20261227);
            var a = new float[n * n];
            for (int i = 0; i < a.Length; i++) a[i] = (float)(rng.NextDouble() * 2.0 - 1.0);

            var b = new float[n * n];
            for (int pass = 0; pass < 3; pass++)
            {
                BoxBlurPeriodic(a, b, n, 1);
                var tmp = a; a = b; b = tmp;
            }

            // 归一化到均值 0、标准差约 0.55，使 0.90 + 0.22 * nz 的幅度与预览一致
            double mean = 0;
            for (int i = 0; i < a.Length; i++) mean += a[i];
            mean /= a.Length;
            double varSum = 0;
            for (int i = 0; i < a.Length; i++)
            {
                a[i] -= (float)mean;
                varSum += a[i] * a[i];
            }
            float std = Mathf.Sqrt((float)(varSum / a.Length));
            float scale = std > 1e-5f ? 0.55f / std : 1f;
            for (int i = 0; i < a.Length; i++) a[i] *= scale;

            s_noise = a;
        }

        /// <summary>循环边界盒式模糊（半径 r）。</summary>
        private static void BoxBlurPeriodic(float[] src, float[] dst, int n, int r)
        {
            int size = r * 2 + 1;
            float invArea = 1f / (size * size);
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float sum = 0f;
                    for (int dy = -r; dy <= r; dy++)
                    {
                        int yy = (y + dy + n) % n;
                        for (int dx = -r; dx <= r; dx++)
                        {
                            int xx = (x + dx + n) % n;
                            sum += src[yy * n + xx];
                        }
                    }
                    dst[y * n + x] = sum * invArea;
                }
            }
        }

        // —— 高频采样预计算表 —— //
        // g(s,v) 去掉噪声后对 (s,v) 是周期函数（周期均为 1 的整数分之一），
        // 所以启动时把 512×512 的原始 g 表和「源亮度 × g → 最终颜色」的二维调色板一次算好，
        // 运行时每像素只做查表和几次乘法，去掉逐像素的 Sin/Cos/Exp/Pow。
        internal const int RawLutSize = 512;
        internal const int RawLutShift = 9;
        internal const int RawLutMask = RawLutSize - 1;
        internal const int ColorGSteps = 512;
        internal const int ColorGShift = 9;
        // 以下查找表/预乘噪声供同程序集的光栅化快路径直接读取（避免逐像素方法调用）
        internal static readonly float[] s_rawLut = new float[RawLutSize * RawLutSize];
        internal static readonly Color32[] s_palette = new Color32[256 * ColorGSteps];
        // raw * 噪声系数 * 1024 → 量化后的 g 列索引（0..511），把 clamp 和量化也烘焙进去
        internal static readonly ushort[] s_giByVal = new ushort[2048];
        private static bool s_ready;
        // 噪声行列索引缓存：屏幕尺寸不变时每帧不用逐像素 FloorToInt/取模
        private static int[] s_noiseColX;
        private static int[] s_noiseRowY;
        private static int s_noiseCacheW;
        private static int s_noiseCacheH;
        private static float s_noiseCacheInvScale;

        /// <summary>
        /// 预计算光效查找表。第一次调用会做一次 512×512 的数学计算（约几万次三角函数），
        /// 在插件 Awake 时提前调用，避免光效第一次触发时卡一帧。
        /// </summary>
        public static void EnsureReady()
        {
            if (s_ready) return;
            EnsureNoise();
            BuildRawLut();
            BuildPalette();
            BuildSamplingTables();
            s_ready = true;
        }

        /// <summary>预计算噪声强度系数（乘 1024）和 raw → g 列索引的量化映射表。</summary>
        private static void BuildSamplingTables()
        {
            for (int i = 0; i < s_noise.Length; i++)
                s_noiseScaled[i] = (0.90f + 0.22f * s_noise[i]) * 1024f;
            for (int i = 0; i < s_giByVal.Length; i++)
            {
                float val = i / 1024f; // 索引 = raw * 噪声系数 * 1024
                float norm = (val - 0.06f) * (1f / 0.92f);
                if (norm <= 0f) norm = 0f;
                else if (norm >= 1f) norm = 1f;
                s_giByVal[i] = (ushort)(norm * (ColorGSteps - 1) + 0.5f);
            }
        }

        /// <summary>预计算原始光带强度 g(s,v)（未乘噪声、未做 Pow 映射）。</summary>
        private static void BuildRawLut()
        {
            for (int y = 0; y < RawLutSize; y++)
            {
                float v = (y + 0.5f) / RawLutSize;
                // 与 v 有关的几个 Sin 只依赖行，提到内层循环外
                float sinV1 = Mathf.Sin(TAU * (v + 0.10f));
                float sinV2 = Mathf.Sin(TAU * (v + 0.55f));
                float sinV3 = Mathf.Sin(TAU * (v * 2f + 0.25f));
                float sinSlow = Mathf.Sin(TAU * v);
                int row = y << RawLutShift;
                for (int x = 0; x < RawLutSize; x++)
                {
                    float s = (x + 0.5f) / RawLutSize;
                    float p1 = TAU * (s + 0.15f * sinV1);
                    float p2 = TAU * (s * 2f + 0.24f * sinV2 + 0.37f);
                    float p3 = TAU * (s * 4f + 0.34f * sinV3 + 0.66f);
                    float sp1 = Mathf.Exp(4.6f * (Mathf.Cos(p1) - 1f));
                    float sp2 = Mathf.Exp(5.4f * (Mathf.Cos(p2) - 1f));
                    float sp3 = Mathf.Exp(5.0f * (Mathf.Cos(p3) - 1f));
                    float slow = 0.66f + 0.34f * Mathf.Cos(TAU * (s + 0.5f + 0.15f * sinSlow));
                    s_rawLut[row | x] = (0.62f * sp1 + 0.42f * sp2 + 0.30f * sp3) * slow;
                }
            }
        }

        /// <summary>
        /// 预计算最终颜色调色板：行索引 = 源贴图亮度量化值（0..255），列索引 = 映射后的 g 量化值（0..511）。
        /// 与原 ComputeGlintRgb 后半段公式逐项一致，只是把 Pow/Lerp 全部提前算好。
        /// </summary>
        private static void BuildPalette()
        {
            for (int lumIdx = 0; lumIdx < 256; lumIdx++)
            {
                float lum = lumIdx / 255f;
                float l = Mathf.Pow(Mathf.Clamp01(lum), 0.78f);
                float bt1 = Mathf.Clamp01(l * 1.9f);
                float bt2 = Mathf.Clamp01((l - 0.52f) * 2.1f);
                Vector3 baseCol = Vector3.Lerp(Vector3.Lerp(BaseDark, BaseMid, bt1), BaseBright, bt2);
                float lumFactor = 0.62f + 0.55f * Mathf.Pow(Mathf.Clamp01(lum), 0.6f);
                int rowBase = lumIdx << ColorGShift;
                for (int gi = 0; gi < ColorGSteps; gi++)
                {
                    float g = gi / (float)(ColorGSteps - 1);
                    float gt1 = Mathf.Clamp01(g * 1.75f);
                    float gt2 = Mathf.Clamp01((g - 0.52f) * 2.3f);
                    Vector3 glintCol = Vector3.Lerp(Vector3.Lerp(GlintDark, GlintMid, gt1), GlintHi, gt2);
                    float glintStrength = Mathf.Pow(g, 1.15f) * lumFactor;
                    Vector3 outCol = baseCol * ((0.58f + 0.62f * g) * 0.90f) + glintCol * (glintStrength * 0.72f);
                    s_palette[rowBase | gi] = new Color32(
                        (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(outCol.x) * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(outCol.y) * 255f), 0, 255),
                        (byte)Mathf.Clamp(Mathf.RoundToInt(Mathf.Clamp01(outCol.z) * 255f), 0, 255),
                        255);
                }
            }
        }

        /// <summary>构建/复用噪声列、行索引缓存（xref/yDownRef 经缩放后向下取整并模 240）。</summary>
        private static void EnsureNoiseAxes(int screenW, int screenH, float invScale)
        {
            if (s_noiseColX != null && s_noiseCacheW == screenW && s_noiseCacheH == screenH
                && Mathf.Abs(s_noiseCacheInvScale - invScale) < 1e-7f)
                return;
            if (s_noiseColX == null || s_noiseColX.Length != screenW) s_noiseColX = new int[screenW];
            if (s_noiseRowY == null || s_noiseRowY.Length != screenH) s_noiseRowY = new int[screenH];
            for (int x = 0; x < screenW; x++)
                s_noiseColX[x] = Mathf.FloorToInt((x + 0.5f) * invScale) % NoiseSize;
            for (int y = 0; y < screenH; y++)
                s_noiseRowY[y] = Mathf.FloorToInt((screenH - (y + 0.5f)) * invScale) % NoiseSize;
            s_noiseCacheW = screenW;
            s_noiseCacheH = screenH;
            s_noiseCacheInvScale = invScale;
        }

        /// <summary>
        /// 每帧复用的一帧采样器：Begin 一次算好相位、坐标步长和噪声索引；
        /// 之后每像素 Sample 只做几次加乘与查表。非线程安全，只在主线程每帧使用。
        /// </summary>
        public sealed class GlintFrame
        {
            // 供同程序集的光栅化快路径读取（Begin 后只读）：本帧坐标基准/步长和逐像素噪声索引
            internal float S0, V0;
            internal float DSx, DVx;
            internal float DSy, DVy;
            internal int[] NoiseCols;
            internal int[] NoiseRows;

            /// <summary>按当前 unscaledTime 与屏幕尺寸准备一帧参数（屏幕坐标原点在左下）。</summary>
            public void Begin(float timeSeconds, int screenW, int screenH)
            {
                EnsureReady();
                float scale = screenHeightToScale(screenH);
                float invScale = 1f / scale;
                EnsureNoiseAxes(screenW, screenH, invScale);

                float phase = Mathf.Repeat(timeSeconds / GlintCycleSeconds, 1f);
                int noiseOx = Mathf.RoundToInt(phase * NoiseSize) % NoiseSize;

                // 把本帧的噪声偏移加到列/行索引上，逐像素直接查表，不再做取模和分支
                if (NoiseCols == null || NoiseCols.Length != screenW) NoiseCols = new int[screenW];
                if (NoiseRows == null || NoiseRows.Length != screenH) NoiseRows = new int[screenH];
                for (int x = 0; x < screenW; x++)
                {
                    int c = s_noiseColX[x] + noiseOx;
                    if (c >= NoiseSize) c -= NoiseSize;
                    NoiseCols[x] = c;
                }
                for (int y = 0; y < screenH; y++)
                {
                    int r = s_noiseRowY[y] + noiseOx;
                    if (r >= NoiseSize) r -= NoiseSize;
                    NoiseRows[y] = r;
                }

                // 像素 (sx,sy) 的参考坐标：xref=(sx+0.5)*invScale，yDownRef=(screenH-(sy+0.5))*invScale。
                // 屏幕坐标到 s/v 是线性的，因此从 (0,0) 的像素中心起算基准，再加逐像素步长。
                float xref0 = 0.5f * invScale;
                float yDown0 = (screenH - 0.5f) * invScale;
                S0 = (xref0 * 0.62f + yDown0 * 0.78f) / PatternPeriod - phase;
                V0 = (-xref0 * 0.78f + yDown0 * 0.62f) / PatternPeriod;
                DSx = 0.62f * invScale / PatternPeriod;
                DVx = -0.78f * invScale / PatternPeriod;
                DSy = -0.78f * invScale / PatternPeriod;
                DVy = -0.62f * invScale / PatternPeriod;
            }

            /// <summary>用预计算表把单个源像素着色成紫黑附魔色（alpha 由调用方决定）。</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public Color32 Sample(Color32 src, int screenX, int screenY)
            {
                float s = S0 + screenX * DSx + screenY * DSy;
                float v = V0 + screenX * DVx + screenY * DVy;
                // 加 16384(=32*512) 把负坐标平移成整数，再用 & 511 等价于向下取整后模 512
                int lx = ((int)(s * RawLutSize + 16384f)) & RawLutMask;
                int ly = ((int)(v * RawLutSize + 16384f)) & RawLutMask;
                float raw = s_rawLut[(ly << RawLutShift) | lx];

                float scaled = raw * s_noiseScaled[NoiseRows[screenY] * NoiseSize + NoiseCols[screenX]];
                int vi = (int)scaled;
                if (vi >= 2048) vi = 2047;
                int gi = s_giByVal[vi];

                int lum = (int)(0.2126f * src.r + 0.7152f * src.g + 0.0722f * src.b + 0.5f);
                if (lum < 0) lum = 0;
                else if (lum > 255) lum = 255;
                return s_palette[(lum << ColorGShift) | gi];
            }
        }

        /// <summary>与预览脚本 scale = screenH / 450 保持一致；异常尺寸时退化为 1。</summary>
        private static float screenHeightToScale(int screenH)
        {
            float scale = screenH / ReferenceHeight;
            return scale > 0.01f ? scale : 1f;
        }
    }

    /// <summary>
    /// 精灵像素读取缓存：把 Sprite 对应 textureRect 拷成 CPU 可读的 RGBA 数组。
    /// 原版枪/准星贴图多为不可读（isReadable=false），所以统一走 GPU 子区域 Blit → ReadPixels，
    /// 只拷贝精灵真正用到的区域（不是整张图集），并按 Sprite 实例 ID 缓存，换场景时清空。
    /// </summary>
    internal sealed class SpritePixelCache
    {
        internal sealed class Entry
        {
            public Sprite sprite;
            public int width;
            public int height;
            public Color32[] pixels;
            // 每个像素的源贴图亮度量化值（0..255），着色快路径直接做调色板行索引，省去逐像素亮度加权
            public byte[] lums;
        }

        /// <summary>预计算每个像素的亮度（与光效公式相同的 0.2126R + 0.7152G + 0.0722B 四舍五入）。</summary>
        private static byte[] BuildLums(Color32[] pixels)
        {
            var lums = new byte[pixels.Length];
            for (int i = 0; i < pixels.Length; i++)
            {
                Color32 p = pixels[i];
                int lum = (int)(0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b + 0.5f);
                if (lum < 0) lum = 0;
                else if (lum > 255) lum = 255;
                lums[i] = (byte)lum;
            }
            return lums;
        }

        private readonly Dictionary<int, Entry> _cache = new Dictionary<int, Entry>();
        private bool _warned;

        public void Clear()
        {
            _cache.Clear();
        }

        public bool TryGet(Sprite sprite, out Entry entry)
        {
            entry = null;
            if (sprite == null) return false;
            int id = sprite.GetInstanceID();
            if (_cache.TryGetValue(id, out entry) && entry != null && entry.sprite == sprite)
                return entry.pixels != null && entry.pixels.Length > 0;

            entry = ReadSprite(sprite);
            if (entry == null) return false;
            _cache[id] = entry;
            return true;
        }

        private Entry ReadSprite(Sprite sprite)
        {
            Texture2D tex = sprite.texture;
            if (tex == null) return null;
            Rect tr = sprite.textureRect;
            int w = Mathf.RoundToInt(tr.width);
            int h = Mathf.RoundToInt(tr.height);
            if (w <= 0 || h <= 0) return null;

            try
            {
                if (tex.isReadable)
                {
                    // 贴图本身可读（例如 LMaxWeapons 代码生成的贴图），直接裁剪 textureRect 区域
                    Color32[] full = tex.GetPixels32();
                    var cropped = new Color32[w * h];
                    int tw = tex.width;
                    int x0 = Mathf.RoundToInt(tr.x);
                    int y0 = Mathf.RoundToInt(tr.y);
                    for (int y = 0; y < h; y++)
                    {
                        int srcRow = (y0 + y) * tw + x0;
                        int dstRow = y * w;
                        for (int x = 0; x < w; x++)
                            cropped[dstRow + x] = full[srcRow + x];
                    }
                    return new Entry { sprite = sprite, width = w, height = h, pixels = cropped, lums = BuildLums(cropped) };
                }

                // 不可读贴图：把 textureRect 子区域 Blit 到临时 RT，再 ReadPixels 读回
                RenderTexture rt = RenderTexture.GetTemporary(
                    w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default);
                rt.filterMode = FilterMode.Point;
                RenderTexture prev = RenderTexture.active;
                Graphics.Blit(
                    tex, rt,
                    new Vector2(tr.width / tex.width, tr.height / tex.height),
                    new Vector2(tr.x / tex.width, tr.y / tex.height));
                RenderTexture.active = rt;

                var tmp = new Texture2D(w, h, TextureFormat.RGBA32, false);
                tmp.ReadPixels(new Rect(0f, 0f, w, h), 0, 0);
                Color32[] pixels = tmp.GetPixels32();

                RenderTexture.active = prev;
                RenderTexture.ReleaseTemporary(rt);
                UnityEngine.Object.Destroy(tmp);

                return new Entry { sprite = sprite, width = w, height = h, pixels = pixels, lums = BuildLums(pixels) };
            }
            catch (Exception e)
            {
                if (!_warned)
                {
                    _warned = true;
                    Debug.LogWarning("[LMaxOptimizationsAndFixes] 读取精灵贴图失败（将跳过该精灵）：" + e.Message);
                }
                return null;
            }
        }

        /// <summary>按归一化 UV（0..1，左下为原点）采样，越界返回透明。</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static Color32 Sample(Entry e, float u, float v, bool flipX, bool flipY)
        {
            if (e == null || e.pixels == null) return default(Color32);
            // Unity Sprite 的 flipX/flipY 只改渲染，不改 bounds；采样时手动翻转 UV
            if (flipX) u = 1f - u;
            if (flipY) v = 1f - v;
            if (u < 0f || u >= 1f || v < 0f || v >= 1f) return default(Color32);
            int x = Mathf.Clamp((int)(u * e.width), 0, e.width - 1);
            int y = Mathf.Clamp((int)(v * e.height), 0, e.height - 1);
            return e.pixels[y * e.width + x];
        }
    }

    /// <summary>
    /// 一块可复用的屏幕空间叠加表面：一个 RawImage + 按 32px 分桶尺寸复用的 Texture2D。
    /// 每帧 Begin(屏幕区域) → SetPixel(逐像素写颜色) → Commit(上传纹理并设置 uvRect/位置)。
    /// 分桶的意义：窗口/枪精灵尺寸每帧有小幅抖动时不用反复 new Texture2D，避免 GC 和显存碎片。
    /// </summary>
    internal sealed class OverlaySurface
    {
        private const int BucketStep = 32;

        public RawImage Image;
        private Texture2D _tex;
        private Color32[] _buffer;
        private int _bucketW, _bucketH;
        private int _w, _h, _x0, _y0;

        public int Width => _w;
        public int Height => _h;
        public int OriginX => _x0;
        public int OriginY => _y0;
        // 仅在 Begin 成功之后、Commit 之前有效：供热路径直接写像素缓冲（避免逐像素 SetPixel 方法调用）
        internal Color32[] RawBuffer => _buffer;
        internal int RawStride => _bucketW;

        public bool Begin(int originX, int originY, int width, int height)
        {
            if (Image == null || width <= 0 || height <= 0) return false;
            _x0 = originX; _y0 = originY; _w = width; _h = height;

            int bw = Mathf.Max(BucketStep, ((width + BucketStep - 1) / BucketStep) * BucketStep);
            int bh = Mathf.Max(BucketStep, ((height + BucketStep - 1) / BucketStep) * BucketStep);
            if (_tex == null || bw != _bucketW || bh != _bucketH)
            {
                DestroyTexture();
                _bucketW = bw; _bucketH = bh;
                _tex = new Texture2D(bw, bh, TextureFormat.RGBA32, false);
                _tex.name = "LMaxEtherealGlintSurface";
                _tex.wrapMode = TextureWrapMode.Clamp;
                _tex.filterMode = FilterMode.Point;
                _tex.hideFlags = HideFlags.HideAndDontSave;
                _buffer = new Color32[bw * bh];
            }
            Array.Clear(_buffer, 0, _buffer.Length);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetPixel(int relX, int relY, Color32 color)
        {
            if ((uint)relX >= (uint)_w || (uint)relY >= (uint)_h) return;
            _buffer[relY * _bucketW + relX] = color;
        }

        public void Commit()
        {
            if (_tex == null || Image == null) return;
            _tex.SetPixels32(_buffer);
            _tex.Apply(false, false);
            // texture / uvRect 赋值会让 RawImage 标脏并触发 Canvas 重建；只在引用或尺寸变化时才设置，
            // 之后每帧仅更新纹理内容即可显示新像素。
            if (Image.texture != _tex) Image.texture = _tex;
            // 只用分桶纹理左上角 w×h 的有效区域，避免把分桶空白也画出去
            Rect uv = new Rect(0f, 0f, _w / (float)_bucketW, _h / (float)_bucketH);
            if (Image.uvRect != uv) Image.uvRect = uv;
        }

        public void Hide()
        {
            if (Image != null && Image.gameObject.activeSelf)
                Image.gameObject.SetActive(false);
        }

        public void Show()
        {
            if (Image != null && !Image.gameObject.activeSelf)
                Image.gameObject.SetActive(true);
        }

        /// <summary>销毁 RawImage 所在的场景对象（换场景时调用；旧画布里的对象若已被 Unity 销毁则为空）。</summary>
        public void DestroyImage()
        {
            if (Image != null)
                UnityEngine.Object.Destroy(Image.gameObject);
            Image = null;
        }

        public void DestroyTexture()
        {
            if (_tex != null)
                UnityEngine.Object.Destroy(_tex);
            _tex = null;
            _buffer = null;
            _bucketW = _bucketH = 0;
            _w = _h = 0;
        }
    }

    /// <summary>
    /// 环形波浪自绘 Graphic：在 OnPopulateMesh 里为「人物→武器」和「准星」各生成一个不规则的圆环带状网格，
    /// 环半径来自 EtherealGlintMath.RingBaseRadius / RingRadius（和逐像素覆盖判定共用同一套边界），
    /// 贴一张 4×256 的横向发光渐变贴图（中间近白、两侧紫色光晕淡出）。
    /// 两个环各自独立扩散、各自消散，不依赖任何图片资源或自定义 Shader，只用 Unity 自带 UI/Default 材质。
    /// </summary>
    internal sealed class WaveRingGraphic : MaskableGraphic
    {
        private struct RingSpec
        {
            public bool visible;
            public float centerX, centerY; // 屏幕像素坐标（左下原点）
            public float targetRadius;     // 需要覆盖的最大半径（到目标最远角点的距离 + 留白）
        }

        private Texture2D _glowTex;
        private bool _showing;
        private float _progress;
        private float _time;
        private RingSpec _gunRing;
        private RingSpec _cursorRing;

        public override Texture mainTexture
        {
            get { return _glowTex != null ? (Texture)_glowTex : base.mainTexture; }
        }

        protected override void Awake()
        {
            base.Awake();
            raycastTarget = false;
            _glowTex = BuildGlowTexture();
        }

        protected override void OnDestroy()
        {
            if (_glowTex != null) Destroy(_glowTex);
            _glowTex = null;
            base.OnDestroy();
        }

        public void ShowRings(float progress, float timeSeconds,
            bool hasGunRing, float gunCenterX, float gunCenterY, float gunTargetRadius,
            bool hasCursorRing, float cursorCenterX, float cursorCenterY, float cursorTargetRadius)
        {
            _progress = progress;
            _time = timeSeconds;
            _gunRing = new RingSpec
            {
                visible = hasGunRing,
                centerX = gunCenterX,
                centerY = gunCenterY,
                targetRadius = gunTargetRadius
            };
            _cursorRing = new RingSpec
            {
                visible = hasCursorRing,
                centerX = cursorCenterX,
                centerY = cursorCenterY,
                targetRadius = cursorTargetRadius
            };
            if (!_showing)
            {
                _showing = true;
                if (!gameObject.activeSelf) gameObject.SetActive(true);
            }
            SetVerticesDirty();
        }

        public void HideRings()
        {
            if (!_showing) return;
            _showing = false;
            if (gameObject.activeSelf) gameObject.SetActive(false);
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();
            if (!_showing) return;

            Rect r = rectTransform.rect;
            if (r.width <= 0.01f || r.height <= 0.01f) return;

            int screenW = Screen.width;
            int screenH = Screen.height;
            if (screenW <= 0 || screenH <= 0) return;

            float alpha = EtherealGlintMath.RingAlpha(_progress);
            if (alpha <= 0.001f) return;

            // 屏幕像素 → 画布本地坐标的比例（兼容 CanvasScaler 缩放）
            float scaleX = r.width / screenW;
            float scaleY = r.height / screenH;
            AddRing(vh, r, scaleX, scaleY, _gunRing, alpha);
            AddRing(vh, r, scaleX, scaleY, _cursorRing, alpha);
        }

        private void AddRing(VertexHelper vh, Rect r, float scaleX, float scaleY, RingSpec ring, float alpha)
        {
            if (!ring.visible || ring.targetRadius <= 0.01f) return;

            float baseRadius = EtherealGlintMath.RingBaseRadius(_progress, ring.targetRadius);
            if (baseRadius < 0.5f) return;

            // 发光带半宽按环半径自适应：小准星环细一些、武器环宽一些，但都限制在 11..26px
            float halfWidth = Mathf.Clamp(baseRadius * 0.16f, 11f, 26f);
            halfWidth = Mathf.Min(halfWidth, baseRadius * 0.9f);

            // 每 12px 周长一段，限制在 48..144 段
            int segments = Mathf.Clamp(Mathf.CeilToInt((2f * Mathf.PI * baseRadius) / 12f), 48, 144);
            byte alphaByte = (byte)Mathf.Clamp(Mathf.RoundToInt(235f * alpha), 0, 255);
            if (alphaByte == 0) return;
            Color32 vertexColor = new Color32(255, 255, 255, alphaByte);

            int baseVertex = vh.currentVertCount;
            for (int i = 0; i <= segments; i++)
            {
                // 最后一段回到角度 0，保证首尾顶点位置和波浪相位完全重合
                float angle = i == segments ? 0f : (2f * Mathf.PI * i / segments);
                float radius = EtherealGlintMath.RingRadius(baseRadius, angle, _time);
                float cos = Mathf.Cos(angle);
                float sin = Mathf.Sin(angle);
                float innerRadius = Mathf.Max(0.01f, radius - halfWidth);
                float outerRadius = radius + halfWidth;

                float innerX = ring.centerX + cos * innerRadius;
                float innerY = ring.centerY + sin * innerRadius;
                float outerX = ring.centerX + cos * outerRadius;
                float outerY = ring.centerY + sin * outerRadius;

                vh.AddVert(new Vector3(r.xMin + innerX * scaleX, r.yMin + innerY * scaleY, 0f),
                    vertexColor, new Vector2(0.5f, 0f));
                vh.AddVert(new Vector3(r.xMin + outerX * scaleX, r.yMin + outerY * scaleY, 0f),
                    vertexColor, new Vector2(0.5f, 1f));
            }

            for (int i = 0; i < segments; i++)
            {
                int b = baseVertex + i * 2;
                vh.AddTriangle(b, b + 2, b + 1);
                vh.AddTriangle(b + 1, b + 2, b + 3);
            }
        }

        /// <summary>生成横向发光带纹理：行方向对应环带法向距离（环内侧→环外侧）。</summary>
        private static Texture2D BuildGlowTexture()
        {
            const int w = 4;
            const int h = 256;
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false);
            tex.name = "LMaxEtherealWaveGlow";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;
            tex.hideFlags = HideFlags.HideAndDontSave;

            var pixels = new Color32[w * h];
            Vector3 coreColor = new Vector3(1.00f, 0.95f, 1.00f);
            Vector3 haloColor = new Vector3(0.62f, 0.30f, 1.00f);
            for (int y = 0; y < h; y++)
            {
                float t = (y + 0.5f) / h;                       // 0 环内侧 → 1 环外侧
                float nd = Mathf.Abs(t * 2f - 1f);              // 0 带中心 → 1 带边缘
                // 与旧版全屏波浪线相同的发光剖面：中心窄亮核 + 两侧紫色光晕
                float core = Mathf.Exp(-Mathf.Pow(nd / 0.10f, 2f));
                float halo = Mathf.Exp(-nd / 0.293f) * 0.55f;
                float alpha = Mathf.Clamp01(core * 0.95f + halo);
                Vector3 col = Vector3.Lerp(haloColor, coreColor, Mathf.Clamp01(core));
                var c = new Color32(
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(col.x) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(col.y) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(col.z) * 255f),
                    (byte)Mathf.RoundToInt(alpha * 255f));
                for (int x = 0; x < w; x++) pixels[y * w + x] = c;
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, false);
            return tex;
        }
    }

    /// <summary>
    /// 场景侧图层管理：定位枪/准星、逐像素生成叠加纹理、对齐到原屏幕矩形，以及管理环形波浪画布。
    /// 所有定位都在屏幕像素空间完成（左下原点），因此不受 UI CanvasScaler 缩放影响。
    /// </summary>
    internal sealed class EtherealGlintLayers
    {
        private const int WaveCanvasSortingOrder = 30000;

        private readonly OverlaySurface _gunSurface = new OverlaySurface();
        private readonly OverlaySurface _cursorSurface = new OverlaySurface();
        private readonly SpritePixelCache _pixels = new SpritePixelCache();
        // 每帧复用的光效采样器（准备好相位/坐标步长/噪声索引后逐像素查表）
        private readonly EtherealGlintMath.GlintFrame _glintFrame = new EtherealGlintMath.GlintFrame();

        // 本帧两个独立扩散环的参数（屏幕像素，左下原点）：
        // 人物环以人物中心为圆心、覆盖整个武器；准星环以准星中心为圆心、覆盖准星本身。
        private bool _hasGunRing;
        private float _gunRingCenterX, _gunRingCenterY, _gunRingTargetRadius;
        private bool _hasCursorRing;
        private float _cursorRingCenterX, _cursorRingCenterY, _cursorRingTargetRadius;

        private Canvas _gunCanvas;          // 枪叠加层所在的游戏主 Canvas（ScreenSpaceCamera）
        private Image _cursorImage;         // ShootingCursor/CursorImage 上的 Image
        private RectTransform _cursorRect;
        private Canvas _cursorCanvas;

        private GameObject _waveCanvasGo;
        private Canvas _waveCanvas;
        private WaveRingGraphic _ringGraphic;

        // 每帧复用的采样结果容器，避免反复分配 List
        private sealed class GunSpriteHit
        {
            public SpriteRenderer renderer;
            public SpritePixelCache.Entry pixels;
            // 每帧只取一次 worldToLocal 矩阵，逐像素用矩阵乘法，避免每像素调用 Unity 的 Transform.InverseTransformPoint
            public Matrix4x4 worldToLocal;
            // 本地包围盒上下界与倒数直接展开成 float，内层循环不再走 Bounds 属性访问
            public float localMinX, localMaxX, localMinY, localMaxY;
            public float invLocalWidth, invLocalHeight;
            public float minX, maxX, minY, maxY;
            public bool flipX, flipY;
            public float alpha;
            public int sortOrder;
        }

        private readonly List<GunSpriteHit> _gunHits = new List<GunSpriteHit>();
        private readonly Vector3[] _cornerBuffer = new Vector3[4];
        private bool _warnedRender;

        // ———————————————————— 图层生命周期 ————————————————————

        public void DetachScene()
        {
            HideAll();
            _gunSurface.DestroyImage();
            _gunSurface.DestroyTexture();
            _cursorSurface.DestroyImage();
            _cursorSurface.DestroyTexture();
            _pixels.Clear();
            _gunCanvas = null;
            _cursorImage = null;
            _cursorRect = null;
            _cursorCanvas = null;
        }

        public void DestroyAll()
        {
            DetachScene();
            if (_waveCanvasGo != null) UnityEngine.Object.Destroy(_waveCanvasGo);
            _waveCanvasGo = null;
            _waveCanvas = null;
            _ringGraphic = null;
        }

        public void HideAll()
        {
            _gunSurface.Hide();
            _cursorSurface.Hide();
            if (_ringGraphic != null) _ringGraphic.HideRings();
        }

        // ———————————————————— 每帧渲染入口 ————————————————————

        /// <summary>
        /// 渲染当前帧的滤镜和（过渡期的）环形波浪。
        /// entering / exiting 二选一或都不选（Active）；progress 0..1；timeSeconds 用 Time.unscaledTime。
        /// </summary>
        public void Render(bool entering, bool exiting, bool active, float progress, float timeSeconds)
        {
            try
            {
                if (!active && !entering && !exiting)
                {
                    HideAll();
                    return;
                }

                PlayerController pc = PlayerController.Instance;
                Camera worldCam = Camera.main;
                if (pc == null || worldCam == null)
                {
                    HideAll();
                    return;
                }

                // 一帧只准备一次光效采样参数（相位、坐标步长、噪声行列缓存），枪和准星共用
                _glintFrame.Begin(timeSeconds, Screen.width, Screen.height);

                // 每帧重新定位两个环；对应目标不存在时该环不显示
                _hasGunRing = false;
                _hasCursorRing = false;

                RenderGuns(pc, worldCam, active, entering, exiting, progress, timeSeconds);
                RenderCursor(active, entering, exiting, progress, timeSeconds);
                RenderRings(entering, exiting, progress, timeSeconds);
            }
            catch (Exception e)
            {
                if (!_warnedRender)
                {
                    _warnedRender = true;
                    Debug.LogWarning("[LMaxOptimizationsAndFixes] 渲染虚无附魔光效时出错（已跳过本帧）：" + e);
                }
            }
        }

        // ———————————————————— 枪叠加层 ————————————————————

        private void RenderGuns(PlayerController pc, Camera worldCam, bool active, bool entering, bool exiting,
            float progress, float timeSeconds)
        {
            ShootingCursor sc = ShootingCursor.Instance;
            Canvas canvas = sc != null ? sc.GetComponentInParent<Canvas>() : null;
            Gun gun = pc.gun;

            if (canvas == null || gun == null)
            {
                _gunSurface.Hide();
                return;
            }
            _gunHits.Clear();
            float ux0 = float.MaxValue, uy0 = float.MaxValue;
            float ux1 = float.MinValue, uy1 = float.MinValue;

            // 人物环圆心：人物中心投影到屏幕；同时记录武器所有角点到圆心的最大距离，
            // 环扩散到这个距离就算完整盖住武器，之后开始消散。
            Vector3 playerScreen = worldCam.WorldToScreenPoint(pc.transform.position);
            float ringCenterX = playerScreen.x;
            float ringCenterY = playerScreen.y;
            float maxRadiusSq = 0f;

            List<SpriteRenderer> sprites = gun.gunSprites;
            if (sprites != null)
            {
                for (int i = 0; i < sprites.Count; i++)
                {
                    SpriteRenderer sr = sprites[i];
                    if (!IsRenderableSpriteRenderer(sr)) continue;
                    Sprite sprite = sr.sprite;
                    if (!_pixels.TryGet(sprite, out SpritePixelCache.Entry pixels)) continue;

                    // 用精灵本地包围盒的 8 个角投影到屏幕，得到旋转/翻转/缩放后的屏幕 AABB
                    Bounds b = sprite.bounds;
                    Vector3 c = b.center, e = b.extents;
                    float minX = float.MaxValue, minY = float.MaxValue;
                    float maxX = float.MinValue, maxY = float.MinValue;
                    for (int k = 0; k < 8; k++)
                    {
                        Vector3 local = c + new Vector3(
                            (k & 1) == 0 ? -e.x : e.x,
                            (k & 2) == 0 ? -e.y : e.y,
                            (k & 4) == 0 ? -e.z : e.z);
                        // 先把三维包围盒投影到 XY 平面：正交相机下可以直接用 localToWorld 再投影
                        Vector3 screen = worldCam.WorldToScreenPoint(sr.transform.TransformPoint(local));
                        if (screen.x < minX) minX = screen.x;
                        if (screen.x > maxX) maxX = screen.x;
                        if (screen.y < minY) minY = screen.y;
                        if (screen.y > maxY) maxY = screen.y;
                        // 记录到人物中心的最远距离（用平方比较，循环外再开方）
                        float rdx = screen.x - ringCenterX;
                        float rdy = screen.y - ringCenterY;
                        float d2 = rdx * rdx + rdy * rdy;
                        if (d2 > maxRadiusSq) maxRadiusSq = d2;
                    }

                    if (maxX < 0f || minX > Screen.width || maxY < 0f || minY > Screen.height) continue;

                    _gunHits.Add(new GunSpriteHit
                    {
                        renderer = sr,
                        pixels = pixels,
                        worldToLocal = sr.transform.worldToLocalMatrix,
                        localMinX = b.min.x, localMaxX = b.max.x,
                        localMinY = b.min.y, localMaxY = b.max.y,
                        invLocalWidth = b.size.x > 1e-6f ? 1f / b.size.x : 0f,
                        invLocalHeight = b.size.y > 1e-6f ? 1f / b.size.y : 0f,
                        minX = minX, maxX = maxX, minY = minY, maxY = maxY,
                        flipX = sr.flipX,
                        flipY = sr.flipY,
                        alpha = sr.color.a,
                        sortOrder = sr.sortingOrder
                    });
                    if (minX < ux0) ux0 = minX;
                    if (minY < uy0) uy0 = minY;
                    if (maxX > ux1) ux1 = maxX;
                    if (maxY > uy1) uy1 = maxY;
                }
            }

            if (_gunHits.Count == 0)
            {
                _gunSurface.Hide();
                return;
            }
            _hasGunRing = true;
            _gunRingCenterX = ringCenterX;
            _gunRingCenterY = ringCenterY;
            // +6px 留白，让发光环完全越过武器边缘后才进入消散阶段
            _gunRingTargetRadius = Mathf.Sqrt(maxRadiusSq) + 6f;

            int sx0 = Mathf.Clamp(Mathf.FloorToInt(ux0), 0, Screen.width);
            int sy0 = Mathf.Clamp(Mathf.FloorToInt(uy0), 0, Screen.height);
            int sx1 = Mathf.Clamp(Mathf.CeilToInt(ux1), 0, Screen.width);
            int sy1 = Mathf.Clamp(Mathf.CeilToInt(uy1), 0, Screen.height);
            int w = sx1 - sx0;
            int h = sy1 - sy0;
            if (w <= 0 || h <= 0)
            {
                _gunSurface.Hide();
                return;
            }

            if (!EnsureGunSurface(canvas))
            {
                _gunSurface.Hide();
                return;
            }
            if (!_gunSurface.Begin(sx0, sy0, w, h))
            {
                _gunSurface.Hide();
                return;
            }

            // 正交相机下相邻像素的世界坐标是线性步进，先算一次步长避免每像素调用 ScreenToWorldPoint
            bool ortho = worldCam.orthographic;
            Vector3 world00 = worldCam.ScreenToWorldPoint(new Vector3(sx0 + 0.5f, sy0 + 0.5f, 0f));
            Vector3 stepX = Vector3.zero;
            Vector3 stepY = Vector3.zero;
            if (ortho)
            {
                stepX = worldCam.ScreenToWorldPoint(new Vector3(sx0 + 1.5f, sy0 + 0.5f, 0f)) - world00;
                stepY = worldCam.ScreenToWorldPoint(new Vector3(sx0 + 0.5f, sy0 + 1.5f, 0f)) - world00;
            }

            // 人物环本帧基准半径（过渡期与 WaveRingGraphic 共用），active 时不参与覆盖计算
            float ringBaseRadius = active ? 0f
                : EtherealGlintMath.RingBaseRadius(progress, _gunRingTargetRadius);

            if (ortho && _gunHits.Count == 1)
            {
                // 快速路径：单枪精灵时按行裁剪到旋转后的四边形内扫描，并直接用本地坐标增量，
                // 免去每像素矩阵乘法与命中判定（M.A.D.M.A.N. 的旋转大贴图约省一半像素）。
                RenderSingleGunHitFast(_gunHits[0], world00, stepX, stepY,
                    sx0, sy0, w, h, active, entering, timeSeconds, ringBaseRadius);
            }
            else
            {
                for (int py = 0; py < h; py++)
                {
                    int screenY = sy0 + py;
                    Vector3 rowWorld = ortho ? world00 + stepY * py : Vector3.zero;

                    for (int px = 0; px < w; px++)
                    {
                        int screenX = sx0 + px;
                        Vector3 world = ortho
                            ? rowWorld + stepX * px
                            : worldCam.ScreenToWorldPoint(new Vector3(screenX + 0.5f, screenY + 0.5f, 0f));

                        // 在所有枪精灵里找最上层（sortingOrder 最大）且不含透明像素的那个
                        Color32 src = default(Color32);
                        bool hit = false;
                        int bestOrder = int.MinValue;
                        float alphaMul = 1f;

                        for (int i = 0; i < _gunHits.Count; i++)
                        {
                            GunSpriteHit g = _gunHits[i];
                            if (screenX + 0.5f < g.minX || screenX + 0.5f > g.maxX ||
                                screenY + 0.5f < g.minY || screenY + 0.5f > g.maxY)
                                continue;

                            // 用每帧缓存好的 worldToLocal 矩阵做纯托管矩阵乘法，替代逐像素调用 Unity Transform 接口
                            Vector3 local = g.worldToLocal.MultiplyPoint3x4(world);
                            if (local.x < g.localMinX || local.x > g.localMaxX ||
                                local.y < g.localMinY || local.y > g.localMaxY)
                                continue;

                            float u = (local.x - g.localMinX) * g.invLocalWidth;
                            float v = (local.y - g.localMinY) * g.invLocalHeight;
                            Color32 sampled = SpritePixelCache.Sample(g.pixels, u, v, g.flipX, g.flipY);
                            if (sampled.a == 0) continue;

                            if (g.sortOrder >= bestOrder)
                            {
                                bestOrder = g.sortOrder;
                                src = sampled;
                                alphaMul = g.alpha;
                                hit = true;
                            }
                        }

                        if (!hit) continue;

                        // 滤镜完全激活时 cover 恒为 1；过渡期按人物扩散环的边界逐像素擦除/覆盖
                        float cover = active
                            ? 1f
                            : EtherealGlintMath.RingCoverage(entering,
                                screenX + 0.5f, screenY + 0.5f, ringBaseRadius,
                                _gunRingCenterX, _gunRingCenterY, timeSeconds);
                        if (cover <= 0.001f) continue;

                        float outA = (src.a / 255f) * alphaMul * cover;
                        if (outA <= 0.001f) continue;

                        Color32 rgb = _glintFrame.Sample(src, screenX, screenY);
                        int outByte = (int)(outA * 255f + 0.5f);
                        if (outByte > 255) outByte = 255;
                        _gunSurface.SetPixel(px, py, new Color32(rgb.r, rgb.g, rgb.b, (byte)outByte));
                    }
                }
            }

            _gunSurface.Commit();
            PlaceFullScreenRect(_gunSurface.Image, canvas, sx0, sy0, w, h);
            _gunSurface.Show();
        }

        /// <summary>
        /// 单枪精灵快速路径：正交相机下把屏幕像素增量映射到精灵本地坐标，
        /// 每行只扫描落在精灵旋转四边形内的像素并逐像素着色。
        /// </summary>
        private void RenderSingleGunHitFast(GunSpriteHit g, Vector3 world00, Vector3 stepX, Vector3 stepY,
            int sx0, int sy0, int w, int h,
            bool active, bool entering, float timeSeconds, float ringBaseRadius)
        {
            // 把「屏幕像素 → 世界坐标（线性）」复合到「世界 → 精灵本地」矩阵上，每帧只算一次；
            // 逐像素只需要本地坐标直线增量，不用再做矩阵乘法。
            Vector3 local0 = g.worldToLocal.MultiplyPoint3x4(world00);
            Vector3 localStepX = g.worldToLocal.MultiplyVector(stepX);
            Vector3 localStepY = g.worldToLocal.MultiplyVector(stepY);

            // 把查找表和本帧采样参数全取到局部变量：下面逐像素循环全部内联，避免旧 Mono JIT 不内联大方法带来的调用开销
            float[] rawLut = EtherealGlintMath.s_rawLut;
            Color32[] palette = EtherealGlintMath.s_palette;
            float[] noiseScaled = EtherealGlintMath.s_noiseScaled;
            ushort[] giByVal = EtherealGlintMath.s_giByVal;
            EtherealGlintMath.GlintFrame gf = _glintFrame;
            int[] noiseCols = gf.NoiseCols;
            int[] noiseRows = gf.NoiseRows;
            float gS0 = gf.S0, gV0 = gf.V0;
            float gDSx = gf.DSx, gDVx = gf.DVx;
            float gDSy = gf.DSy, gDVy = gf.DVy;
            const int lutSize = EtherealGlintMath.RawLutSize;
            const int lutShift = EtherealGlintMath.RawLutShift;
            const int lutMask = EtherealGlintMath.RawLutMask;
            const int noiseSize = EtherealGlintMath.NoiseSize;

            SpritePixelCache.Entry entry = g.pixels;
            Color32[] srcPixels = entry.pixels;
            byte[] srcLums = entry.lums;
            int texW = entry.width, texH = entry.height;
            // flipX/flipY 转成乘加系数，避免逐像素分支
            float uSign = g.flipX ? -1f : 1f, uOff = g.flipX ? 1f : 0f;
            float vSign = g.flipY ? -1f : 1f, vOff = g.flipY ? 1f : 0f;
            float minLX = g.localMinX, minLY = g.localMinY;
            float invLW = g.invLocalWidth, invLH = g.invLocalHeight;
            float gunAlpha = g.alpha;
            Color32[] outBuf = _gunSurface.RawBuffer;
            int outStride = _gunSurface.RawStride;

            for (int py = 0; py < h; py++)
            {
                int screenY = sy0 + py;
                // 当前屏幕行第 0 个像素中心对应的本地坐标
                float rowLX = local0.x + py * localStepY.x;
                float rowLY = local0.y + py * localStepY.y;

                // 求该行落在精灵本地包围盒（旋转后的屏幕四边形）内的 px 区间，
                // 跳过旋转 AABB 四角的空白，只扫真正属于枪贴图的那一段。
                float lo = 0f, hi = (float)(w - 1);
                if (!ClipRowSpan(rowLX, localStepX.x, minLX, g.localMaxX, ref lo, ref hi)) continue;
                if (!ClipRowSpan(rowLY, localStepX.y, minLY, g.localMaxY, ref lo, ref hi)) continue;
                if (lo > hi) continue;

                int pxStart = Mathf.Max(0, Mathf.CeilToInt(lo - 0.001f));
                int pxEnd = Mathf.Min(w - 1, Mathf.FloorToInt(hi + 0.001f));
                if (pxStart > pxEnd) continue;

                int screenXStart = sx0 + pxStart;
                // 三个线性量从该行第一个有效像素起算，之后逐像素累加步长
                float sAcc = gS0 + screenXStart * gDSx + screenY * gDSy;
                float vAcc = gV0 + screenXStart * gDVx + screenY * gDVy;
                float localX = rowLX + pxStart * localStepX.x;
                float localY = rowLY + pxStart * localStepX.y;
                int noiseRowOffset = noiseRows[screenY] * noiseSize;
                int outRowBase = py * outStride;

                for (int px = pxStart; px <= pxEnd; px++)
                {
                    float u = (localX - minLX) * invLW * uSign + uOff;
                    float v = (localY - minLY) * invLH * vSign + vOff;
                    float s = sAcc;
                    float vv = vAcc;
                    localX += localStepX.x;
                    localY += localStepX.y;
                    sAcc += gDSx;
                    vAcc += gDVx;

                    if (u < 0f || u >= 1f || v < 0f || v >= 1f) continue;
                    int tx = (int)(u * texW);
                    if (tx >= texW) tx = texW - 1;
                    int ty = (int)(v * texH);
                    if (ty >= texH) ty = texH - 1;
                    int pidx = ty * texW + tx;
                    Color32 src = srcPixels[pidx];
                    if (src.a == 0) continue;

                    int screenX = sx0 + px;
                    float cover = 1f;
                    if (!active)
                    {
                        cover = EtherealGlintMath.RingCoverage(entering,
                            screenX + 0.5f, screenY + 0.5f, ringBaseRadius,
                            _gunRingCenterX, _gunRingCenterY, timeSeconds);
                        if (cover <= 0.001f) continue;
                    }
                    // 0..255 值域的最终 alpha；原式先 /255 再 *255，这里直接合并
                    float outAlpha = src.a * gunAlpha * cover;
                    if (outAlpha < 0.5f) continue; // 四舍五入后为 0，与清空后的透明像素一致

                    // 以下即 GlintFrame.Sample 的内联版（查表 + 量化索引）
                    int lx = ((int)(s * lutSize + 16384f)) & lutMask;
                    int ly = ((int)(vv * lutSize + 16384f)) & lutMask;
                    float raw = rawLut[(ly << lutShift) | lx];
                    float scaled = raw * noiseScaled[noiseRowOffset + noiseCols[screenX]];
                    int vi = (int)scaled;
                    if (vi >= 2048) vi = 2047;
                    int gi = giByVal[vi];
                    int lum = srcLums[pidx];
                    Color32 rgb = palette[(lum << EtherealGlintMath.ColorGShift) | gi];

                    int outByte = (int)(outAlpha + 0.5f);
                    if (outByte > 255) outByte = 255;
                    outBuf[outRowBase + px] = new Color32(rgb.r, rgb.g, rgb.b, (byte)outByte);
                }
            }
        }

        /// <summary>
        /// 把一维参数区间 [lo,hi] 裁剪到满足 min ≤ rowStart + t*step ≤ max 的部分；无解返回 false。
        /// 用于按行求旋转矩形在屏幕行上的有效像素范围（step≈0 时退化为整行命中/不命中）。
        /// </summary>
        private static bool ClipRowSpan(float rowStart, float step, float min, float max, ref float lo, ref float hi)
        {
            if (step > -1e-7f && step < 1e-7f)
                return rowStart >= min && rowStart <= max;
            float t1 = (min - rowStart) / step;
            float t2 = (max - rowStart) / step;
            if (t1 > t2)
            {
                float tmp = t1;
                t1 = t2;
                t2 = tmp;
            }
            if (t1 > lo) lo = t1;
            if (t2 < hi) hi = t2;
            return lo <= hi;
        }

        private static bool IsRenderableSpriteRenderer(SpriteRenderer sr)
        {
            return sr != null && sr.enabled && sr.gameObject.activeInHierarchy
                && sr.sprite != null && sr.color.a > 0.003f;
        }

        private bool EnsureGunSurface(Canvas canvas)
        {
            if (_gunSurface.Image != null && _gunSurface.Image.transform.parent == canvas.transform)
            {
                _gunCanvas = canvas;
                return true;
            }

            _gunSurface.DestroyImage();
            _gunCanvas = canvas;

            var go = new GameObject("LMaxEtherealGunGlint", typeof(RectTransform), typeof(RawImage));
            var rt = (RectTransform)go.transform;
            rt.SetParent(canvas.transform, false);
            // 放在主 Canvas 最底层子节点：画在游戏世界（枪）之上，但在原版 HUD、暂停菜单、升级图鉴之下
            rt.SetAsFirstSibling();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;

            var raw = go.GetComponent<RawImage>();
            raw.raycastTarget = false;
            raw.texture = null;
            raw.color = Color.white;
            go.SetActive(false);
            _gunSurface.Image = raw;
            return true;
        }

        // ———————————————————— 准星叠加层 ————————————————————

        private void RenderCursor(bool active, bool entering, bool exiting, float progress, float timeSeconds)
        {
            ShootingCursor sc = ShootingCursor.Instance;
            if (sc == null)
            {
                _cursorSurface.Hide();
                return;
            }

            if (_cursorImage == null || _cursorImage.transform.parent != sc.transform)
            {
                Transform t = sc.transform.Find("CursorImage");
                _cursorImage = t != null ? t.GetComponent<Image>() : null;
                _cursorRect = t as RectTransform;
                if (_cursorImage != null)
                    _cursorCanvas = _cursorImage.GetComponentInParent<Canvas>();
            }

            Image img = _cursorImage;
            RectTransform rt = _cursorRect;
            if (img == null || rt == null || !img.gameObject.activeInHierarchy || !img.enabled)
            {
                _cursorSurface.Hide();
                return;
            }
            Sprite sprite = img.sprite;
            if (sprite == null || !_pixels.TryGet(sprite, out SpritePixelCache.Entry pixels))
            {
                _cursorSurface.Hide();
                return;
            }

            Canvas canvas = _cursorCanvas;
            Camera uiCam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay)
                ? canvas.worldCamera
                : null;

            // 用 UI RectTransform 的四个世界角点换算屏幕 AABB（兼容 CanvasScaler 的非整数缩放）
            rt.GetWorldCorners(_cornerBuffer);
            float minX = float.MaxValue, minY = float.MaxValue;
            float maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector2 p = RectTransformUtility.WorldToScreenPoint(uiCam, _cornerBuffer[i]);
                if (p.x < minX) minX = p.x;
                if (p.x > maxX) maxX = p.x;
                if (p.y < minY) minY = p.y;
                if (p.y > maxY) maxY = p.y;
            }

            // 准星环圆心：准星屏幕矩形中心；目标半径取矩形外接圆加少量留白，并设 48px 下限让环足够显眼
            float cursorCx = (minX + maxX) * 0.5f;
            float cursorCy = (minY + maxY) * 0.5f;
            float cursorHalfW = (maxX - minX) * 0.5f;
            float cursorHalfH = (maxY - minY) * 0.5f;
            float cursorHalfDiag = Mathf.Sqrt(cursorHalfW * cursorHalfW + cursorHalfH * cursorHalfH);
            int sx0 = Mathf.Clamp(Mathf.FloorToInt(minX), 0, Screen.width);
            int sy0 = Mathf.Clamp(Mathf.FloorToInt(minY), 0, Screen.height);
            int sx1 = Mathf.Clamp(Mathf.CeilToInt(maxX), 0, Screen.width);
            int sy1 = Mathf.Clamp(Mathf.CeilToInt(maxY), 0, Screen.height);
            int w = sx1 - sx0;
            int h = sy1 - sy0;
            if (w <= 0 || h <= 0)
            {
                _cursorSurface.Hide();
                return;
            }
            _hasCursorRing = true;
            _cursorRingCenterX = cursorCx;
            _cursorRingCenterY = cursorCy;
            _cursorRingTargetRadius = Mathf.Max(cursorHalfDiag + 6f, 48f);

            if (!EnsureCursorSurface())
            {
                _cursorSurface.Hide();
                return;
            }
            if (!_cursorSurface.Begin(sx0, sy0, w, h))
            {
                _cursorSurface.Hide();
                return;
            }

            float alphaMul = img.color.a;
            // 准星环本帧基准半径（与 WaveRingGraphic 共用），active 时不参与覆盖计算
            float ringBaseRadius = active ? 0f
                : EtherealGlintMath.RingBaseRadius(progress, _cursorRingTargetRadius);

            // 屏幕坐标 → RectTransform 本地坐标是线性映射：每帧只调用 3 次
            // ScreenPointToLocalPointInRectangle 求出原点与两个屏幕像素步长，
            // 逐像素只需向量加减乘法，替代原先每像素一次昂贵 UI 射线/矩阵换算。
            Rect rect = rt.rect;
            if (rect.width <= 0.001f || rect.height <= 0.001f)
            {
                _cursorSurface.Hide();
                return;
            }
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rt, new Vector2(sx0 + 0.5f, sy0 + 0.5f), uiCam, out Vector2 local00)
                || !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rt, new Vector2(sx0 + 1.5f, sy0 + 0.5f), uiCam, out Vector2 local10)
                || !RectTransformUtility.ScreenPointToLocalPointInRectangle(
                    rt, new Vector2(sx0 + 0.5f, sy0 + 1.5f), uiCam, out Vector2 local01))
            {
                _cursorSurface.Hide();
                return;
            }
            Vector2 localStepX = local10 - local00;
            Vector2 localStepY = local01 - local00;
            float invRectW = 1f / rect.width;
            float invRectH = 1f / rect.height;

            for (int py = 0; py < h; py++)
            {
                int screenY = sy0 + py;
                Vector2 localRow = local00 + localStepY * py;
                for (int px = 0; px < w; px++)
                {
                    int screenX = sx0 + px;
                    Vector2 local = localRow + localStepX * px;
                    float u = (local.x - rect.xMin) * invRectW;
                    float v = (local.y - rect.yMin) * invRectH;
                    if (u < 0f || u >= 1f || v < 0f || v >= 1f) continue;

                    Color32 src = SpritePixelCache.Sample(pixels, u, v, false, false);
                    if (src.a == 0) continue;

                    float cover = active
                        ? 1f
                        : EtherealGlintMath.RingCoverage(entering,
                            screenX + 0.5f, screenY + 0.5f, ringBaseRadius,
                            _cursorRingCenterX, _cursorRingCenterY, timeSeconds);
                    if (cover <= 0.001f) continue;

                    float outA = (src.a / 255f) * alphaMul * cover;
                    if (outA <= 0.001f) continue;

                    Color32 rgb = _glintFrame.Sample(src, screenX, screenY);
                    int outByte = (int)(outA * 255f + 0.5f);
                    if (outByte > 255) outByte = 255;
                    _cursorSurface.SetPixel(px, py, new Color32(rgb.r, rgb.g, rgb.b, (byte)outByte));
                }
            }

            _cursorSurface.Commit();
            // 准星叠加层与环形波浪挂在同一个顶层 Overlay 画布（优先借挂 LMaxCodex 的准星补绘层 32767，
            // 找不到时回退到本模组自建的 30000 画布；详见 EnsureWaveLayer / FindTopOverlayHost）：
            // 主 Canvas 里 ShootingCursor 的 Image 会被 LMaxCodex 的 cursorGhost 盖住，放在更高层才显示得出来。
            PlaceFullScreenRect(_cursorSurface.Image, _waveCanvas, sx0, sy0, w, h);
            _cursorSurface.Show();
        }

        private bool EnsureCursorSurface()
        {
            EnsureWaveLayer();
            if (_waveCanvas == null) return false;
            if (_cursorSurface.Image != null && _cursorSurface.Image.transform.parent == _waveCanvas.transform)
                return true;

            _cursorSurface.DestroyImage();
            var go = new GameObject("LMaxEtherealCursorGlint", typeof(RectTransform), typeof(RawImage));
            var rt = (RectTransform)go.transform;
            rt.SetParent(_waveCanvas.transform, false);
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
            rt.localScale = Vector3.one;
            rt.localRotation = Quaternion.identity;

            var raw = go.GetComponent<RawImage>();
            raw.raycastTarget = false;
            raw.texture = null;
            raw.color = Color.white;
            go.SetActive(false);
            _cursorSurface.Image = raw;
            // 同一画布里后画的兄弟节点在上：把环形波浪挪到最后一个，保证环扩散时能盖住准星滤镜
            if (_ringGraphic != null) _ringGraphic.transform.SetAsLastSibling();
            return true;
        }

        // ———————————————————— 环形波浪画布 ————————————————————

        private void RenderRings(bool entering, bool exiting, float progress, float timeSeconds)
        {
            if (!entering && !exiting)
            {
                if (_ringGraphic != null) _ringGraphic.HideRings();
                return;
            }

            EnsureWaveLayer();
            if (_ringGraphic != null)
            {
                // 人物环和准星环各自独立：各自以自己的圆心扩散到覆盖自己的目标，然后消散
                _ringGraphic.ShowRings(progress, timeSeconds,
                    _hasGunRing, _gunRingCenterX, _gunRingCenterY, _gunRingTargetRadius,
                    _hasCursorRing, _cursorRingCenterX, _cursorRingCenterY, _cursorRingTargetRadius);
            }
        }

        /// <summary>
        /// 找比我们（30000）层级更高的常驻 Overlay 画布，例如 LMaxCodex 的准星补绘层（32767）。
        /// 那是同作者另一个模组用来把准星画到 ESC 菜单之上的，它会盖住本模组挂在 30000 上的准星滤镜，
        /// 所以检测到后把本模组的叠加层借挂到它下面（排在最后 = 画在最上面）。
        /// </summary>
        private Canvas FindTopOverlayHost()
        {
            Canvas best = null;
            Canvas[] all = Resources.FindObjectsOfTypeAll<Canvas>();
            for (int i = 0; i < all.Length; i++)
            {
                Canvas c = all[i];
                if (c == null || c.gameObject == _waveCanvasGo) continue;
                if (!c.gameObject.activeInHierarchy) continue;
                if (c.renderMode != RenderMode.ScreenSpaceOverlay) continue;
                if (c.sortingOrder <= WaveCanvasSortingOrder) continue;
                if (best == null || c.sortingOrder > best.sortingOrder) best = c;
            }
            return best;
        }

        private void EnsureWaveLayer()
        {
            // 快速路径：已有存活的宿主画布和环形波浪时直接返回。
            // 以前这里每帧都会调用 FindTopOverlayHost() → Resources.FindObjectsOfTypeAll<Canvas>()，
            // 光效持续期间每帧全量扫描 Canvas 并分配数组，是开启光效后卡顿的主要来源。
            if (_waveCanvas != null && _ringGraphic != null && _waveCanvas.gameObject != null
                && _waveCanvas.gameObject.activeInHierarchy)
                return;

            // 借挂的宿主被销毁/禁用时，清掉遗留的旧环形波浪，下面会重新选择宿主或建自建画布
            if (_waveCanvasGo == null && _ringGraphic != null && _ringGraphic.gameObject != null)
                UnityEngine.Object.Destroy(_ringGraphic.gameObject);

            // 优先借挂到外部更高的常驻 Overlay 画布（见 FindTopOverlayHost）
            Canvas host = FindTopOverlayHost();
            if (host != null)
            {
                if (_waveCanvas != host)
                {
                    if (_ringGraphic != null) _ringGraphic.transform.SetParent(host.transform, false);
                    if (_cursorSurface.Image != null) _cursorSurface.Image.transform.SetParent(host.transform, false);
                    if (_waveCanvasGo != null) UnityEngine.Object.Destroy(_waveCanvasGo);
                    _waveCanvasGo = null;
                    _waveCanvas = host;
                }
                if (_ringGraphic == null)
                {
                    // 已经借到顶层画布但本模组的环形波浪还没建：直接建在顶层画布里
                    CreateWaveRing(host.transform);
                    // 同一画布里后画的兄弟节点在上：环形波浪放在最后，扩散时盖住准星滤镜
                    _ringGraphic.transform.SetAsLastSibling();
                }
                return;
            }
            if (_waveCanvasGo != null && _ringGraphic != null && _waveCanvas != null) return;

            // 单独的 ScreenSpaceOverlay 画布：永远画在所有相机和游戏 UI 之上；
            // sortingOrder=30000 高于游戏主 Canvas（1），低于 LMaxLevelBoosts（32755）和 LMaxCodex（32760）
            _waveCanvasGo = new GameObject("LMaxOptimizationsWaveCanvas", typeof(RectTransform), typeof(Canvas));
            UnityEngine.Object.DontDestroyOnLoad(_waveCanvasGo);
            var canvas = _waveCanvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = WaveCanvasSortingOrder;
            _waveCanvas = canvas;
            CreateWaveRing(_waveCanvasGo.transform);

            // 新建的 Overlay Canvas 其 RectTransform 要到 Canvas 更新后才等于屏幕尺寸；
            // 立刻强制布局一次，避免过渡第一帧环形波浪网格还按默认 100×100 尺寸生成。
            Canvas.ForceUpdateCanvases();
        }

        private void CreateWaveRing(Transform parent)
        {
            var lineGo = new GameObject("WaveRing", typeof(RectTransform), typeof(WaveRingGraphic));
            lineGo.transform.SetParent(parent, false);
            var lrt = (RectTransform)lineGo.transform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = Vector2.zero;
            lrt.offsetMax = Vector2.zero;
            lrt.localScale = Vector3.one;
            lrt.localRotation = Quaternion.identity;

            _ringGraphic = lineGo.GetComponent<WaveRingGraphic>();
            _ringGraphic.raycastTarget = false;
        }

        // ———————————————————— 屏幕矩形 → UI 本地矩形 ————————————————————

        /// <summary>
        /// 把屏幕像素矩形（x0,y0,w,h；左下原点）摆到目标 Canvas 的左上锚点 RawImage 上。
        /// 用 ScreenPointToLocalPointInRectangle 换算左下/右上两点，自动适配任意 CanvasScaler。
        /// </summary>
        private static void PlaceFullScreenRect(RawImage image, Canvas canvas, int x0, int y0, int w, int h)
        {
            RectTransform canvasRt = canvas.transform as RectTransform;
            RectTransform rt = image.rectTransform;
            if (canvasRt == null) return;
            Camera cam = canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;

            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRt, new Vector2(x0, y0), cam, out Vector2 localBL);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(
                canvasRt, new Vector2(x0 + w, y0 + h), cam, out Vector2 localTR);

            // ScreenPointToLocalPointInRectangle 返回的是以 canvas pivot（通常居中）为原点的本地坐标，
            // 而下面把 RawImage 锚在父级左下角（anchor 0,0），所以要减掉 canvas rect 的左下角坐标。
            Vector2 canvasMin = canvasRt.rect.min;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.zero;
            rt.pivot = Vector2.zero;
            rt.anchoredPosition = localBL - canvasMin;
            rt.sizeDelta = new Vector2(localTR.x - localBL.x, localTR.y - localBL.y);
        }
    }

    /// <summary>
    /// 常驻 Watcher：跟踪 PlayerController 与 Ammo.infiniteAmmo.ToggleEvent，
    /// 用状态机驱动进入/保持/退出三个阶段的动画进度。所有时间用 unscaledDeltaTime，
    /// 因此暂停菜单里（timeScale=0）过渡照样能走完，不会卡在中间。
    /// </summary>
    internal sealed class EtherealGlintWatcher : MonoBehaviour
    {
        private enum Phase
        {
            Idle,
            Entering,
            Active,
            Exiting
        }

        private float _transitionDuration = 0.6f;
        private PlayerController _trackedPlayer;
        private Ammo _trackedAmmo;
        private BoolToggle _trackedToggle;
        private bool _wanted;      // 目标状态：infiniteAmmo 当前是否为 true
        private bool _loggedBind;
        private bool _warnedUpdate;
        private Phase _phase = Phase.Idle;
        private float _progress;
        private readonly EtherealGlintLayers _layers = new EtherealGlintLayers();

        public void Configure(float transitionDuration)
        {
            _transitionDuration = Mathf.Max(0.05f, transitionDuration);
        }

        private void Update()
        {
            try
            {
                PlayerController pc = PlayerController.Instance;
                if (!ReferenceEquals(pc, _trackedPlayer))
                {
                    DetachPlayer();
                    _trackedPlayer = pc;
                    if (pc != null) TryBind(pc);
                }

                if (_trackedPlayer == null)
                {
                    if (_phase != Phase.Idle) ResetToIdle();
                    _layers.HideAll();
                    return;
                }

                // Ammo 在 Start 里才初始化 infiniteAmmo，所以没绑上就每帧轻量重试（对象引用比较，无分配）
                if (_trackedAmmo == null || _trackedAmmo.infiniteAmmo == null)
                    TryBind(_trackedPlayer);
                else if (!ReferenceEquals(_trackedAmmo.infiniteAmmo, _trackedToggle))
                    RebindToggle();

                if (_trackedToggle == null)
                {
                    _layers.HideAll();
                    return;
                }

                // 目标状态由 infiniteAmmo 的当前值与 ToggleEvent 共同驱动（事件里也会同步刷新 _wanted）
                _wanted = _trackedToggle.value;

                AdvanceState();
                if (_phase == Phase.Idle)
                {
                    _layers.HideAll();
                    return;
                }

                _layers.Render(
                    entering: _phase == Phase.Entering,
                    exiting: _phase == Phase.Exiting,
                    active: _phase == Phase.Active,
                    progress: _progress,
                    timeSeconds: Time.unscaledTime);
            }
            catch (Exception e)
            {
                if (!_warnedUpdate)
                {
                    _warnedUpdate = true;
                    Debug.LogWarning("[LMaxOptimizationsAndFixes] Watcher 更新异常（后续将静默跳过）：" + e);
                }
            }
        }

        private void TryBind(PlayerController pc)
        {
            if (pc == null) return;
            Ammo ammo = pc.ammo;
            if (ammo == null || ammo.infiniteAmmo == null) return;
            if (!ReferenceEquals(ammo, _trackedAmmo))
            {
                _trackedAmmo = ammo;
            }
            RebindToggle();
        }

        private void RebindToggle()
        {
            BoolToggle toggle = _trackedAmmo != null ? _trackedAmmo.infiniteAmmo : null;
            if (ReferenceEquals(toggle, _trackedToggle)) return;

            if (_trackedToggle != null)
                _trackedToggle.ToggleEvent -= OnInfiniteAmmoToggled;

            _trackedToggle = toggle;
            if (_trackedToggle == null) return;

            _trackedToggle.ToggleEvent += OnInfiniteAmmoToggled;
            _wanted = _trackedToggle.value;

            if (!_loggedBind)
            {
                _loggedBind = true;
                Debug.Log("[LMaxOptimizationsAndFixes] 已接入虚无状态检测（Ammo.infiniteAmmo.ToggleEvent）");
            }
        }

        /// <summary>事件回调只记录目标值，不直接改阶段；阶段推进全交给 Update 状态机，避免回调里重入渲染。</summary>
        private void OnInfiniteAmmoToggled(object sender, bool value)
        {
            _wanted = value;
        }

        private void AdvanceState()
        {
            float dt = Time.unscaledDeltaTime;
            switch (_phase)
            {
                case Phase.Idle:
                    if (_wanted)
                    {
                        _phase = Phase.Entering;
                        _progress = 0f;
                    }
                    break;

                case Phase.Entering:
                    _progress += dt / _transitionDuration;
                    if (_progress >= 1f)
                    {
                        _progress = 1f;
                        _phase = Phase.Active;
                        // 若进入过程中虚无就结束了，交给下一帧 Active 分支立刻转 Exiting：
                        // 此时滤镜已铺满，退出时环形波浪从人物中心向外扩散还原，不会出现硬切跳变。
                    }
                    break;

                case Phase.Active:
                    if (!_wanted)
                    {
                        _phase = Phase.Exiting;
                        _progress = 0f;
                    }
                    break;

                case Phase.Exiting:
                    _progress += dt / _transitionDuration;
                    if (_progress >= 1f)
                    {
                        _progress = 0f;
                        _phase = Phase.Idle;
                    }
                    break;
            }
        }

        private void ResetToIdle()
        {
            _phase = Phase.Idle;
            _progress = 0f;
        }

        private void DetachPlayer()
        {
            if (_trackedToggle != null)
            {
                _trackedToggle.ToggleEvent -= OnInfiniteAmmoToggled;
                _trackedToggle = null;
            }
            _trackedAmmo = null;
            _wanted = false;
            ResetToIdle();
            _layers.DetachScene();
        }

        private void OnDestroy()
        {
            DetachPlayer();
            _layers.DestroyAll();
        }
    }

    /// <summary>
    /// 升级选择慢动作过渡的阶段（只在驱动组件内部使用）：
    /// Idle → SlowingDown（时间平滑降到 0）→ PausedBySelection（调原版 Pause 真正暂停）→ Resuming（选完后时间从 0 平滑恢复）→ Idle。
    /// </summary>
    internal enum LevelUpDilationPhase
    {
        Idle,
        SlowingDown,
        PausedBySelection,
        Resuming,
    }

    /// <summary>
    /// 纯计算层：慢动作时间倍率曲线。smoothstep 首尾导数为 0，时间倍率起落都没有硬拐点。
    /// </summary>
    internal static class LevelUpDilationMath
    {
        /// <summary>把进度 t（0..1）经 smoothstep 缓动后，在 from 与 to 之间插值。</summary>
        public static float Evaluate(float from, float to, float t)
        {
            t = Mathf.Clamp01(t);
            float eased = t * t * (3f - 2f * t);
            return from + (to - from) * eased;
        }
    }

    /// <summary>
    /// 升级三选一 / 枪械进化选择的慢动作过渡驱动（挂在常驻 DontDestroyOnLoad 物体上）。
    ///
    /// 原版 PowerupMenuState.Enter / GunEvoMenuState.Enter 第一行就调 PauseController.Pause()：
    /// 直接把 Time.timeScale 设 0，周围瞬间定格。本组件把这一步接住：
    ///   - Pause 前缀看到「刚进入升级状态」标记 → 不调原版 Pause，改为按 unscaledDeltaTime 把 Time.timeScale 平滑降到 0
    ///     （期间 isPaused 仍为 false，敌人 / 弹幕 / 计时器都以减速状态继续运行，玩家也能看到自己动作变慢）；
    ///   - 降到 0 后再调用原版 Pause()，让 _isPaused=true、Time.timeScale=0，与所有依赖 PauseController.isPaused 的系统完全一致；
    ///   - UnPause 后置：原版已经把 isPaused 置回 false（输入恢复）并瞬间把 timeScale 设回 1，这里把它接成 0 → 目标倍率平滑抬升，
    ///     所以选完升级后是慢动作逐渐恢复，而不是瞬间恢复；
    ///   - 其它来源的暂停（ESC 暂停菜单、宝箱、恶魔交易等）完全不受影响，照原版瞬间暂停。
    ///
    /// 计算（LevelUpDilationMath）和调度（本组件 Update）分离；时长由配置文件 [LevelUpSlowMotion] 控制，填 0 退回原版硬暂停/硬恢复。
    /// </summary>
    internal sealed class LevelUpTimeDilationDriver : MonoBehaviour
    {
        internal static LevelUpTimeDilationDriver Instance;

        private LevelUpDilationPhase _phase = LevelUpDilationPhase.Idle;
        private float _slowDownDuration = 1.2f;
        private float _resumeDuration = 1.8f;
        private float _resumeDelay = 0.2f;
        private float _progress;
        private float _fromScale = 1f;       // 本次渐停起点倍率（通常是 1）
        private float _targetScale = 1f;     // 恢复正常时最终要回到的时间倍率
        private bool _selectionEnterPending; // 升级状态 Enter 前缀置位，等同一调用栈里的 Pause() 消费
        private bool _allowNativePause;      // 本组件渐停到 0 后放行自己那一次原版 Pause()
        private PauseController _controller;
        private Coroutine _pendingExitRoutine; // 选完升级后等菜单收起动画、提前收尾并开始渐恢复的协程

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(Instance, this)) Instance = null;
            // 插件卸载 / 场景销毁时如果还停在过渡中，把时间倍率还原，别让游戏永久卡在慢动作或 0
            if (_phase == LevelUpDilationPhase.SlowingDown || _phase == LevelUpDilationPhase.Resuming)
                Time.timeScale = _targetScale;
        }

        public void Configure(float slowDownDuration, float resumeDuration, float resumeDelay)
        {
            _slowDownDuration = Mathf.Max(0f, slowDownDuration);
            _resumeDuration = Mathf.Max(0f, resumeDuration);
            _resumeDelay = Mathf.Max(0f, resumeDelay);
        }

        /// <summary>PowerupMenuState.Enter / GunEvoMenuState.Enter 前缀调用：标记接下来那次 Pause() 属于升级选择。</summary>
        public static void BeginSelection()
        {
            if (Instance == null) return;
            Instance.CancelPendingExit();
            Instance._selectionEnterPending = true;
        }

        /// <summary>PowerupMenuState.OnConfirm 后置：提前收尾选牌并开始渐恢复，不等原版那 1 秒硬暂停。</summary>
        public static void AfterPowerupConfirm(PowerupMenuState state)
        {
            try { if (Instance != null) Instance.HandlePowerupConfirm(state); }
            catch (Exception e) { Debug.LogWarning("[LMaxOptimizationsAndFixes] 升级选完提前收尾异常：" + e); }
        }

        /// <summary>GunEvoMenuState.OnEvoClicked 后置：等进化装备完成后提前回战斗状态并开始渐恢复。</summary>
        public static void AfterGunEvoClicked(GunEvoMenuState state)
        {
            try { if (Instance != null) Instance.HandleGunEvoClicked(state); }
            catch (Exception e) { Debug.LogWarning("[LMaxOptimizationsAndFixes] 枪械进化选完提前收尾异常：" + e); }
        }

        private void CancelPendingExit()
        {
            if (_pendingExitRoutine != null)
            {
                StopCoroutine(_pendingExitRoutine);
                _pendingExitRoutine = null;
            }
        }

        /// <summary>PauseController.Pause() 前缀：返回 false 表示拦下原版立即暂停，改走慢动作渐停。</summary>
        public static bool BeforePause(PauseController pc)
        {
            try { return Instance == null ? true : Instance.HandleBeforePause(pc); }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxOptimizationsAndFixes] 升级慢动作渐停异常，退回原版暂停：" + e);
                return true;
            }
        }

        /// <summary>PauseController.UnPause() 后置：如果刚结束的是升级选择的暂停，把瞬间恢复改成慢动作渐恢复。</summary>
        public static void AfterUnPause(PauseController pc)
        {
            try { if (Instance != null) Instance.HandleAfterUnPause(pc); }
            catch (Exception e) { Debug.LogWarning("[LMaxOptimizationsAndFixes] 升级慢动作渐恢复异常：" + e); }
        }

        private bool HandleBeforePause(PauseController pc)
        {
            // 自己渐停到 0 后触发的那次原版 Pause：清标记并放行
            if (_allowNativePause)
            {
                _allowNativePause = false;
                return true;
            }

            if (_selectionEnterPending)
            {
                _selectionEnterPending = false;
                CancelPendingExit();
                // 时长设为 0 或当前本来就停了：直接让原版立即暂停
                if (_slowDownDuration <= 0f || Time.timeScale <= 0f)
                {
                    _phase = LevelUpDilationPhase.Idle;
                    return true;
                }

                // 上一次「恢复」还没走完又触发升级：保留原目标倍率，不能把当前半速当成目标
                if (_phase != LevelUpDilationPhase.Resuming)
                    _targetScale = Time.timeScale > 0f ? Time.timeScale : 1f;
                _fromScale = Time.timeScale;
                _progress = 0f;
                _controller = pc;
                _phase = LevelUpDilationPhase.SlowingDown;
                return false;   // 拦下原版立即暂停，Update 里平滑降到 0 后再调原版 Pause()
            }

            // 其它来源的暂停（ESC 暂停菜单 / 宝箱 / 恶魔交易等）：如果打断了我们的过渡，立刻放弃过渡并把时间控制权还给原版
            if (_phase == LevelUpDilationPhase.SlowingDown || _phase == LevelUpDilationPhase.Resuming)
                _phase = LevelUpDilationPhase.Idle;
            return true;
        }

        private void HandleAfterUnPause(PauseController pc)
        {
            if (_phase != LevelUpDilationPhase.PausedBySelection)
            {
                // 渐停途中被别的方式解除暂停（极端情况）：取消渐停，避免之后又补一次 Pause
                if (_phase == LevelUpDilationPhase.SlowingDown) _phase = LevelUpDilationPhase.Idle;
                return;
            }

            // 原版 UnPause 已经把 _isPaused 置回 false，并且瞬间把 Time.timeScale 设回了目标倍率；
            // 恢复时长填 0 就保留原版的瞬间恢复，否则在这里接住，从 0 开始平滑抬升。
            if (_resumeDuration <= 0f)
            {
                _phase = LevelUpDilationPhase.Idle;
                return;
            }
            _controller = pc;
            _fromScale = 0f;
            _progress = 0f;
            _phase = LevelUpDilationPhase.Resuming;
            Time.timeScale = 0f;
        }

        /// <summary>
        /// 选了升级三选一之后：原版 OnConfirm 启动的 EndLevelUpAnimationCR 已经在 StartCoroutine 时同步执行完
        /// 隐藏菜单、关监听、触发收起动画，然后停在 WaitForSecondsRealtime(1f) 上等 1 秒才 UnPause/回 CombatState。
        /// 选完界面其实 0.2 秒左右就收起来了，多出来的近 1 秒硬暂停就是「卡一下」的来源。
        /// 这里停掉那个协程（它的所有 UI 收尾已经做完了），由驱动等 ResumeDelay 后自己 UnPause + 回战斗状态，
        /// UnPause 后置会把时间倍率从 0 平滑抬回正常值。
        /// </summary>
        private void HandlePowerupConfirm(PowerupMenuState state)
        {
            if (state == null) return;
            // 渐停时间拉长后，可能玩家在菜单刚弹出、时间还没完全降到 0 时就点了升级：先把渐停收尾成原版暂停
            if (_phase == LevelUpDilationPhase.SlowingDown) EnterNativeSelectionPause();
            if (_phase != LevelUpDilationPhase.PausedBySelection) return;
            var gc = state.GetComponentInParent<GameController>();
            if (gc == null) return;
            // 停掉原版末尾 1s 等待，避免它稍后再 UnPause 一次或重复 ChangeState
            state.StopAllCoroutines();
            CancelPendingExit();
            _pendingExitRoutine = StartCoroutine(FinishPowerupSelectionCR(state, gc));
        }

        private IEnumerator FinishPowerupSelectionCR(PowerupMenuState state, GameController gc)
        {
            if (_resumeDelay > 0f) yield return new WaitForSecondsRealtime(_resumeDelay);
            else yield return null;
            _pendingExitRoutine = null;
            // 期间可能已切场景/死亡/退出：只有当前仍是这个升级状态才继续收尾
            if (gc == null || gc.CurrentState != state) yield break;

            if (PauseController.SharedInstance != null) PauseController.SharedInstance.UnPause();
            if (gc.playerHealth != null && gc.playerHealth.hp != 0)
                gc.ChangeState<CombatState>();
            else
                gc.ChangeState<PlayerDeadState>();
        }

        /// <summary>
        /// 20 级枪械进化选择：原版 EndGunEvoAnimationCR 是「收起面板 → 0.2 秒 → 结束进化动画并装备进化 →
        /// 再硬等 1 秒 → ChangeState&lt;CombatState&gt;()」。这里保留前半段动画和装备逻辑，
        /// 等装备完成（0.2 秒 + 一帧，留 0.3 秒余量）后停掉剩余 1 秒等待，提前 ChangeState（Exit 里会 UnPause 触发渐恢复）。
        /// </summary>
        private void HandleGunEvoClicked(GunEvoMenuState state)
        {
            if (state == null) return;
            // 同上：菜单显示时若渐停还没完成，先收尾成原版暂停
            if (_phase == LevelUpDilationPhase.SlowingDown) EnterNativeSelectionPause();
            if (_phase != LevelUpDilationPhase.PausedBySelection) return;
            var gc = state.GetComponentInParent<GameController>();
            if (gc == null) return;
            CancelPendingExit();
            _pendingExitRoutine = StartCoroutine(FinishGunEvoSelectionCR(state, gc));
        }

        private IEnumerator FinishGunEvoSelectionCR(GunEvoMenuState state, GameController gc)
        {
            // 0.2s 是原版面板收起等待 + 1 帧给 Equip(evo)，至少等 0.3s 保证进化已装备；ResumeDelay 若更大则一起生效
            float wait = Mathf.Max(_resumeDelay, 0.3f);
            yield return new WaitForSecondsRealtime(wait);
            _pendingExitRoutine = null;
            if (gc == null || gc.CurrentState != state) yield break;

            // 停掉原版协程尾部那 1 秒等待及其 ChangeState，避免重复切换状态
            state.StopAllCoroutines();
            gc.ChangeState<CombatState>();
        }

        /// <summary>
        /// 结束渐停阶段：把时间倍率定格在 0 并放行一次原版 Pause()，
        /// 让 _isPaused 翻转、所有依赖 PauseController.isPaused 的系统真正进入暂停。
        /// 正常由 Update 在渐停进度到 1 时调用；玩家在菜单刚弹出就抢点时可提前收尾。
        /// </summary>
        private void EnterNativeSelectionPause()
        {
            _progress = 1f;
            Time.timeScale = 0f;
            _phase = LevelUpDilationPhase.PausedBySelection;
            if (_controller == null)
            {
                // 暂停控制器丢了（场景销毁等）：别把新场景卡在 0，直接恢复目标倍率退出过渡
                Time.timeScale = _targetScale;
                _phase = LevelUpDilationPhase.Idle;
                return;
            }
            // 放行这一次原版 Pause()：翻转 _isPaused，让所有检查 isPaused 的系统进入暂停状态
            _allowNativePause = true;
            _controller.Pause();
            _allowNativePause = false;
        }

        private void Update()
        {
            switch (_phase)
            {
                case LevelUpDilationPhase.SlowingDown:
                {
                    _progress += Time.unscaledDeltaTime / Mathf.Max(0.0001f, _slowDownDuration);
                    if (_progress >= 1f)
                    {
                        EnterNativeSelectionPause();
                    }
                    else
                    {
                        Time.timeScale = LevelUpDilationMath.Evaluate(_fromScale, 0f, Mathf.Clamp01(_progress));
                    }
                    break;
                }

                case LevelUpDilationPhase.Resuming:
                {
                    _progress += Time.unscaledDeltaTime / Mathf.Max(0.0001f, _resumeDuration);
                    if (_progress >= 1f)
                    {
                        Time.timeScale = _targetScale;
                        _phase = LevelUpDilationPhase.Idle;
                    }
                    else
                    {
                        Time.timeScale = LevelUpDilationMath.Evaluate(0f, _targetScale, Mathf.Clamp01(_progress));
                    }
                    break;
                }
            }
        }
    }

    /// <summary>
    /// Harmony 挂点（只挂入口，不重写原版方法体）：
    ///   - PowerupMenuState.Enter / GunEvoMenuState.Enter 前缀：标记本次 Pause 属于升级选择；
    ///   - PauseController.Pause() 前缀：升级选择时改为慢动作渐停，其它来源原样放行；
    ///   - PauseController.UnPause() 后置：暂停由升级选择产生时，把瞬间恢复改成慢动作渐恢复。
    /// </summary>
    internal static class LevelUpTimeDilationPatches
    {
        public static void LevelUpEnterPrefix() => LevelUpTimeDilationDriver.BeginSelection();

        public static void GunEvoEnterPrefix() => LevelUpTimeDilationDriver.BeginSelection();

        public static bool PausePrefix(PauseController __instance) => LevelUpTimeDilationDriver.BeforePause(__instance);

        public static void UnPausePostfix(PauseController __instance) => LevelUpTimeDilationDriver.AfterUnPause(__instance);

        public static void PowerupConfirmPostfix(PowerupMenuState __instance) => LevelUpTimeDilationDriver.AfterPowerupConfirm(__instance);

        public static void GunEvoClickedPostfix(GunEvoMenuState __instance) => LevelUpTimeDilationDriver.AfterGunEvoClicked(__instance);
    }
}