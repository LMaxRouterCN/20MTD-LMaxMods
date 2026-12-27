using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using BepInEx;
using BepInEx.Configuration;
using flanne;
using UnityEngine;
using UnityEngine.UI;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// LMax 的优化和修复 —— 当前功能：虚无状态附魔光效。
    ///
    /// 表现：当虚无符文触发、玩家进入「无限子弹 / 虚无」状态时，给武器精灵和准星盖上一层
    /// 紫黑色、带斜向闪光条带的动态滤镜（类似 Minecraft 附魔光效）；进入和退出都不是硬切，
    /// 而是一条横贯全屏的发光不规则波浪线从上往下扫过（进入时线以上变滤镜，退出时线以上还原），
    /// 扫描时长为可配置的 TransitionDuration 秒。
    ///
    /// 实现分层（每层只做一件事，互不耦合）：
    ///   1. EtherealGlintMath   —— 纯函数：光效颜色、波浪线形状、擦除覆盖率，不碰任何 Unity 场景对象。
    ///   2. SpritePixelCache    —— 把不可读的精灵贴图按 sprite.textureRect 拷成可读像素缓存在 CPU。
    ///   3. OverlaySurface      —— 一块 RawImage + 按 32px 分桶复用的 Texture2D，逐像素写入并提交。
    ///   4. WaveSweepGraphic    —— 自绘 UI 网格（按 12px 分段，48–192 段带状条）贴一张发光渐变纹理，绘制波浪线。
    ///   5. EtherealGlintLayers —— 负责把上面三者对齐到枪精灵 / 准星的屏幕矩形和画布层级。
    ///   6. EtherealGlintWatcher—— 状态机（Idle/Entering/Active/Exiting）与事件订阅，只做调度。
    ///
    /// 设计约束：
    ///   - 不加载自定义 Shader，也不 Harmony 改写原版逻辑；只监听 Ammo.infiniteAmmo.ToggleEvent。
    ///   - 贴图采样用屏幕空间逐像素反算（相机投影 → SpriteRenderer 本地空间 → SpriteBounds UV），
    ///     因此枪的旋转、翻转、缩放、换枪（包括 LMaxWeapons 的代码生成贴图）都能自动对齐。
    ///   - 叠加层分级：枪的滤镜走游戏主 Canvas 的第一个子节点（压在原版枪之上，但在 HUD、暂停菜单、
    ///     升级图鉴之下）；准星滤镜和波浪线共用同一个顶层 Overlay 画布——优先借挂比本模组 30000
    ///     更高的常驻 Overlay 画布（例如 LMaxCodex 画在最顶层的准星补绘层 32767，否则准星会被它盖住），
    ///     找不到时才回退到本模组自建的 30000 Overlay 画布，保证准星滤镜和波浪线始终可见。
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class OptimizationsAndFixesPlugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.lmaxrouter.mtd.optimizationsandfixes";
        public const string PluginName = "LMax Optimizations and Fixes";
        public const string PluginVersion = "1.0.1";

        /// <summary>进入/退出波浪扫过时长（秒），写在 BepInEx 配置文件里供玩家调整。</summary>
        internal static ConfigEntry<float> TransitionDuration;

        private void Awake()
        {
            // 配置自播种：没有配置文件时 BepInEx 会把默认值落盘成 LMaxOptimizationsAndFixes.cfg
            TransitionDuration = Config.Bind(
                "Glint",
                "TransitionDuration",
                0.6f,
                "虚无附魔光效进入/退出的波浪线扫过时长（秒）");

            // 光效查找表在进场时一次性预热，避免战斗中第一次进入虚无状态时卡一帧
            EtherealGlintMath.EnsureReady();

            // 常驻 Watcher：跨场景存活，自己追踪 PlayerController 的换场与销毁
            var root = new GameObject("LMaxOptimizationsAndFixes");
            DontDestroyOnLoad(root);
            var watcher = root.AddComponent<EtherealGlintWatcher>();
            watcher.Configure(Mathf.Clamp(TransitionDuration.Value, 0.1f, 3f));

            Logger.LogInfo(PluginName + " " + PluginVersion + " 已加载：虚无状态附魔光效（波浪线扫入/扫出）");
        }
    }

    /// <summary>
    /// 纯数学层：附魔光效着色、波浪线形状、擦除覆盖率。
    /// 不引用任何场景对象，参数与预览 GIF 的 Python 模拟完全一致，方便以后单独调参或复用。
    /// </summary>
    internal static class EtherealGlintMath
    {
        // —— 光效循环周期（秒）：预览 GIF 是 24 帧 × 60ms —— //
        public const float GlintCycleSeconds = 1.44f;

        // —— 波浪线参数（与 make_wave_test.py 一致）—— //
        public const float WaveHalfHeightScreenRatio = 0.075f; // 波浪线发光带半高（占屏幕高度比例）
        private const float WaveRiseFrom = -0.14f;              // 进入时起始位置（屏幕上方外）
        private const float WaveRiseTo = 1.14f;                 // 进入时结束位置（屏幕下方外）
        private const float WaveWobbleA = 0.035f;
        private const float WaveWobbleB = 0.020f;
        private const float WaveWobbleC = 0.011f;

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

        /// <summary>缓动：easy in-out sine，让波浪线起步和收尾都慢一点，不至于“啪”地冲出去。</summary>
        public static float EaseInOutSine(float p)
        {
            p = Mathf.Clamp01(p);
            return 0.5f - 0.5f * Mathf.Cos(p * Mathf.PI);
        }

        /// <summary>波浪线在屏幕横坐标 nx（0..1）、给定时间下的上下抖动（屏幕高度归一化，0=顶，1=底）。</summary>
        public static float Wobble(float nx, float timeSeconds)
        {
            return WaveWobbleA * Mathf.Sin(TAU * (1.15f * nx + 0.13f * timeSeconds) + 0.6f)
                 + WaveWobbleB * Mathf.Sin(TAU * (2.35f * nx - 0.19f * timeSeconds) + 1.7f)
                 + WaveWobbleC * Mathf.Sin(TAU * (4.70f * nx + 0.27f * timeSeconds) + 0.2f);
        }

        /// <summary>波浪线基准位置：progress 0→1 时从屏幕上方外移动到下方外（进入和退出同方向）。</summary>
        public static float BoundaryTopDown(float progress, float nx, float timeSeconds)
        {
            float baseY = Mathf.Lerp(WaveRiseFrom, WaveRiseTo, EaseInOutSine(progress));
            return baseY + Wobble(nx, timeSeconds);
        }

        /// <summary>
        /// 单个屏幕像素是否已被滤镜覆盖（0=保持原样，1=完全滤镜）。
        /// entering=true 时线以上被覆盖（波浪线往下扫入）；entering=false 时线以上被还原（波浪线往下扫退）。
        /// 用同一套 BoundaryTopDown 让逐像素边界和 WaveSweepGraphic 画出来的线严格重合。
        /// </summary>
        public static float Coverage(bool entering, float progress, float nx, float vt,
            float timeSeconds, float screenHeight)
        {
            float boundary = BoundaryTopDown(progress, nx, timeSeconds);
            float signed = entering ? (boundary - vt) : (vt - boundary);
            // 1.5 像素的平滑过渡，等效 preview 里的 smoothstep；像素中心重合时边界与波线一致
            return Mathf.Clamp01(signed * screenHeight / 1.5f + 0.5f);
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
    /// 波浪线自绘 Graphic：在 OnPopulateMesh 里生成一条横贯屏幕的 128 段带状网格，
    /// 顶点 Y 来自 EtherealGlintMath.BoundaryTopDown（和逐像素覆盖判定共用同一条边界），
    /// 贴一张 4×256 的纵向发光渐变贴图（中间近白、两侧紫色光晕淡出）。
    /// 不依赖任何图片资源或自定义 Shader，只用 Unity 自带 UI/Default 材质。
    /// </summary>
    internal sealed class WaveSweepGraphic : MaskableGraphic
    {
        private Texture2D _glowTex;
        private bool _showing;
        private float _progress;
        private float _time;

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

        public void ShowWave(float progress, float timeSeconds)
        {
            _progress = progress;
            _time = timeSeconds;
            if (!_showing)
            {
                _showing = true;
                if (!gameObject.activeSelf) gameObject.SetActive(true);
            }
            SetVerticesDirty();
        }

        public void HideWave()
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

            // 每 12px 一段，限制在 48..192 段，既贴合不规则波浪线又不浪费顶点
            int segments = Mathf.Clamp(Mathf.RoundToInt(r.width / 12f), 48, 192);
            float halfHeight = r.height * EtherealGlintMath.WaveHalfHeightScreenRatio;
            var vertexColor = new Color32(255, 255, 255, 235); // 255 * 0.92 ≈ preview 的 0.92 亮度

            for (int i = 0; i <= segments; i++)
            {
                float nx = i / (float)segments;
                float x = Mathf.Lerp(r.xMin, r.xMax, nx);
                // vt 以屏幕顶部为 0；本地坐标 y 轴向上，所以 y = Lerp(yMin, yMax, 1 - vt)
                float vt = EtherealGlintMath.BoundaryTopDown(_progress, nx, _time);
                float y = Mathf.Lerp(r.yMin, r.yMax, 1f - vt);
                vh.AddVert(new Vector3(x, y - halfHeight, 0f), vertexColor, new Vector2(0.5f, 0f));
                vh.AddVert(new Vector3(x, y + halfHeight, 0f), vertexColor, new Vector2(0.5f, 1f));
            }

            for (int i = 0; i < segments; i++)
            {
                int b = i * 2;
                vh.AddTriangle(b, b + 2, b + 1);
                vh.AddTriangle(b + 1, b + 2, b + 3);
            }
        }

        /// <summary>生成纵向发光带纹理：行方向对应波浪线的法向距离 d（屏幕高度归一化）。</summary>
        private static Texture2D BuildGlowTexture()
        {
            const int w = 4;
            const int h = 256;
            float halfExtent = EtherealGlintMath.WaveHalfHeightScreenRatio;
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
                float t = (y + 0.5f) / h;                     // 0 底 → 1 顶
                float d = Mathf.Abs(t * 2f - 1f) * halfExtent; // 距发光带中心的归一化距离
                float core = Mathf.Exp(-Mathf.Pow(d / 0.0075f, 2f));
                float halo = Mathf.Exp(-d / 0.022f) * 0.55f;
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
    /// 场景侧图层管理：定位枪/准星、逐像素生成叠加纹理、对齐到原屏幕矩形，以及管理波浪线画布。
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

        private Canvas _gunCanvas;          // 枪叠加层所在的游戏主 Canvas（ScreenSpaceCamera）
        private Image _cursorImage;         // ShootingCursor/CursorImage 上的 Image
        private RectTransform _cursorRect;
        private Canvas _cursorCanvas;

        private GameObject _waveCanvasGo;
        private Canvas _waveCanvas;
        private WaveSweepGraphic _waveGraphic;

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
            _waveGraphic = null;
        }

        public void HideAll()
        {
            _gunSurface.Hide();
            _cursorSurface.Hide();
            if (_waveGraphic != null) _waveGraphic.HideWave();
        }

        // ———————————————————— 每帧渲染入口 ————————————————————

        /// <summary>
        /// 渲染当前帧的滤镜和（过渡期的）波浪线。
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

                RenderGuns(pc, worldCam, active, entering, exiting, progress, timeSeconds);
                RenderCursor(active, entering, exiting, progress, timeSeconds);
                RenderWave(entering, exiting, progress, timeSeconds);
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

            int screenW = Screen.width;
            int screenH = Screen.height;

            if (ortho && _gunHits.Count == 1)
            {
                // 快速路径：单枪精灵时按行裁剪到旋转后的四边形内扫描，并直接用本地坐标增量，
                // 免去每像素矩阵乘法与命中判定（M.A.D.M.A.N. 的旋转大贴图约省一半像素）。
                RenderSingleGunHitFast(_gunHits[0], world00, stepX, stepY,
                    sx0, sy0, w, h, screenW, screenH, active, entering, exiting, progress, timeSeconds);
            }
            else
            {
                for (int py = 0; py < h; py++)
                {
                    int screenY = sy0 + py;
                    float vt = 1f - (screenY + 0.5f) / screenH; // 以屏幕顶部为 0 的纵坐标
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

                        // 滤镜完全激活时 cover 恒为 1；过渡期按波浪线边界逐像素擦除/覆盖
                        float cover = active
                            ? 1f
                            : EtherealGlintMath.Coverage(entering, progress,
                                (screenX + 0.5f) / screenW, vt, timeSeconds, screenH);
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
            int sx0, int sy0, int w, int h, int screenW, int screenH,
            bool active, bool entering, bool exiting, float progress, float timeSeconds)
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
                float vt = 1f - (screenY + 0.5f) / screenH;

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
                        cover = EtherealGlintMath.Coverage(entering, progress,
                            (screenX + 0.5f) / screenW, vt, timeSeconds, screenH);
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

            int screenW = Screen.width;
            int screenH = Screen.height;
            float alphaMul = img.color.a;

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
                float vt = 1f - (screenY + 0.5f) / screenH;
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
                        : EtherealGlintMath.Coverage(entering, progress,
                            (screenX + 0.5f) / screenW, vt, timeSeconds, screenH);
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
            // 准星叠加层与波浪线挂在同一个顶层 Overlay 画布（优先借挂 LMaxCodex 的准星补绘层 32767，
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
            // 同一画布里后画的兄弟节点在上：把波浪线挪到最后一个，保证波浪线扫过时能盖住准星滤镜
            if (_waveGraphic != null) _waveGraphic.transform.SetAsLastSibling();
            return true;
        }

        // ———————————————————— 波浪线画布 ————————————————————

        private void RenderWave(bool entering, bool exiting, float progress, float timeSeconds)
        {
            if (!entering && !exiting)
            {
                if (_waveGraphic != null) _waveGraphic.HideWave();
                return;
            }

            EnsureWaveLayer();
            if (_waveGraphic != null) _waveGraphic.ShowWave(progress, timeSeconds);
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
            // 快速路径：已有存活的宿主画布和波浪线时直接返回。
            // 以前这里每帧都会调用 FindTopOverlayHost() → Resources.FindObjectsOfTypeAll<Canvas>()，
            // 光效持续期间每帧全量扫描 Canvas 并分配数组，是开启光效后卡顿的主要来源。
            if (_waveCanvas != null && _waveGraphic != null && _waveCanvas.gameObject != null
                && _waveCanvas.gameObject.activeInHierarchy)
                return;

            // 借挂的宿主被销毁/禁用时，清掉遗留的旧波浪线，下面会重新选择宿主或建自建画布
            if (_waveCanvasGo == null && _waveGraphic != null && _waveGraphic.gameObject != null)
                UnityEngine.Object.Destroy(_waveGraphic.gameObject);

            // 优先借挂到外部更高的常驻 Overlay 画布（见 FindTopOverlayHost）
            Canvas host = FindTopOverlayHost();
            if (host != null)
            {
                if (_waveCanvas != host)
                {
                    if (_waveGraphic != null) _waveGraphic.transform.SetParent(host.transform, false);
                    if (_cursorSurface.Image != null) _cursorSurface.Image.transform.SetParent(host.transform, false);
                    if (_waveCanvasGo != null) UnityEngine.Object.Destroy(_waveCanvasGo);
                    _waveCanvasGo = null;
                    _waveCanvas = host;
                }
                if (_waveGraphic == null)
                {
                    // 已经借到顶层画布但本模组的波浪线还没建：直接建在顶层画布里
                    CreateWaveLine(host.transform);
                    // 同一画布里后画的兄弟节点在上：波浪线放在最后，扫过时盖住准星滤镜
                    _waveGraphic.transform.SetAsLastSibling();
                }
                return;
            }
            if (_waveCanvasGo != null && _waveGraphic != null && _waveCanvas != null) return;

            // 单独的 ScreenSpaceOverlay 画布：永远画在所有相机和游戏 UI 之上；
            // sortingOrder=30000 高于游戏主 Canvas（1），低于 LMaxLevelBoosts（32755）和 LMaxCodex（32760）
            _waveCanvasGo = new GameObject("LMaxOptimizationsWaveCanvas", typeof(RectTransform), typeof(Canvas));
            UnityEngine.Object.DontDestroyOnLoad(_waveCanvasGo);
            var canvas = _waveCanvasGo.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = WaveCanvasSortingOrder;
            _waveCanvas = canvas;
            CreateWaveLine(_waveCanvasGo.transform);

            // 新建的 Overlay Canvas 其 RectTransform 要到 Canvas 更新后才等于屏幕尺寸；
            // 立刻强制布局一次，避免过渡第一帧波浪线网格还按默认 100×100 尺寸生成。
            Canvas.ForceUpdateCanvases();
        }

        private void CreateWaveLine(Transform parent)
        {
            var lineGo = new GameObject("WaveLine", typeof(RectTransform), typeof(WaveSweepGraphic));
            lineGo.transform.SetParent(parent, false);
            var lrt = (RectTransform)lineGo.transform;
            lrt.anchorMin = Vector2.zero;
            lrt.anchorMax = Vector2.one;
            lrt.offsetMin = Vector2.zero;
            lrt.offsetMax = Vector2.zero;
            lrt.localScale = Vector3.one;
            lrt.localRotation = Quaternion.identity;

            _waveGraphic = lineGo.GetComponent<WaveSweepGraphic>();
            _waveGraphic.raycastTarget = false;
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
                        // 此时滤镜已铺满，退出波浪线从屏幕顶部往下扫，不会出现硬切跳变。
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
}