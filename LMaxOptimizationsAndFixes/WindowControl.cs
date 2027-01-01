using System;
using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using BepInEx.Configuration;
using BepInEx.Logging;
using flanne;
using flanne.UI;
using HarmonyLib;
using TMPro;
using UnityEngine;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>窗口控制专用日志源：走 BepInEx 日志，随模组日志一起落盘。</summary>
    internal static class WindowLog
    {
        private static readonly ManualLogSource s_log = BepInEx.Logging.Logger.CreateLogSource("LMax Optimizations and Fixes");

        public static void Info(string message) => s_log.LogInfo(message);
        public static void Warn(string message) => s_log.LogWarning(message);
        public static void Error(string message) => s_log.LogError(message);
    }

    /// <summary>
    /// 每实例独立窗口控制（1.6.0）：
    ///   - 每个游戏副本各自读取自己目录下 BepInEx/config 的 [Window] 配置，决定本实例全屏还是窗口化、初始尺寸、是否可拖拽缩放、最小尺寸以及退出时是否记住大小；
    ///   - 不再依赖 HKCU\Software\flanne\MinutesTillDawn 里所有实例共享的 PlayerPrefs：启动时按本实例配置应用窗口，
    ///     打开原版设置页时临时让原版 Refresh 读取本实例配置（结束后还原共享 PlayerPrefs 原值），不会把别的实例带偏；
    ///   - 窗口化时通过 Win32 给游戏窗口补上 WS_THICKFRAME | WS_MAXIMIZEBOX，让鼠标拖拽窗口边缘/四角可自由改大小、
    ///     标题栏可最大化/双击最大化；再用 SetWindowLongPtr 子类化 WndProc，在 WM_GETMINMAXINFO 里限制最小客户区尺寸，
    ///     在 WM_EXITSIZEMOVE 拖拽结束时把实际大小写回本实例 cfg 的 Width/Height；
    ///   - 原版设置页里的全屏开关、分辨率循环按钮仍然可用：点击后会更新本实例 cfg 并立即生效（只改本实例，不同步共享注册表）。
    ///
    /// 分层：
    ///   - Native            纯 Win32 P/Invoke 与委托声明，不依赖 Unity；
    ///   - WindowControlRuntime  配置解析、窗口模式应用、样式维护、尺寸记忆、设置页同步；
    ///   - WindowControlPatches  Harmony 只挂 OptionsSetter 的 Refresh / SetResolution / OnClickFullscreen / OnClickResolution 入口；
    ///   - WindowControlDriver   常驻组件，只在 OnApplicationQuit 做一次兜底尺寸保存，不逐帧轮询。
    /// </summary>
    internal static class WindowControlRuntime
    {
        // —— 配置项允许范围（防止手改 cfg 写出荒唐值导致窗口消失或爆显存）——
        private const int MinAllowedWidth = 320;
        private const int MinAllowedHeight = 180;
        private const int MaxAllowedWidth = 7680;
        private const int MaxAllowedHeight = 4320;

        private static ConfigFile s_configFile;
        private static ConfigEntry<bool> s_fullscreen;
        private static ConfigEntry<int> s_width;
        private static ConfigEntry<int> s_height;
        private static ConfigEntry<bool> s_resizable;
        private static ConfigEntry<int> s_minWidth;
        private static ConfigEntry<int> s_minHeight;
        private static ConfigEntry<bool> s_rememberSize;
        private static WindowControlDriver s_driver;
        private static bool s_enabled;

        // 第一次成功把配置应用到窗口前为 false；之后打开设置页不再覆盖玩家拖拽/最大化的当前大小
        private static bool s_initialized;

        // 原版 OptionsSetter.Refresh 执行期间为 true：窗口化分支里的 SetResolution 前缀据此跳过实际改分辨率
        private static bool s_inRefresh;
        private static bool s_refreshWasFullscreen;
        private static int s_savedRefreshFullscreenPref;
        private static int s_savedRefreshResolutionPref;

        // 点击全屏/分辨率按钮前快照共享 PlayerPrefs，后置还原，避免污染其它实例
        private static bool s_clickFullscreenBefore;
        private static int s_savedClickFullscreenPref;
        private static int s_savedClickResolutionPref;

        // 原版 OptionsSetter 私有字段缓存（只用于更新分辨率文字和读取当前预设尺寸，不重写原版逻辑）
        private static FieldInfo s_resolutionTmpField;
        private static FieldInfo s_resolutionLabelField;
        private static FieldInfo s_resolutionKeyField;
        private static FieldInfo s_supportedResolutionsField;
        private static FieldInfo s_resolutionIndexField;
        private static bool s_reflectionReady;

        // —— Win32 窗口句柄 / 样式 / 子类化状态 ——
        private static IntPtr s_cachedHwnd;
        private static IntPtr s_subclassHwnd;
        private static IntPtr s_oldWndProc;
        private static Native.WindowProc s_windowProcDelegate;
        private static int s_cachedChromeWidth = 16;
        private static int s_cachedChromeHeight = 39;
        private static bool s_wndProcErrorLogged;

        internal static bool Enabled => s_enabled && s_fullscreen != null;

        /// <summary>配置里的有效最小宽度（限制在合理范围，防止比 320 还小）。</summary>
        internal static int ResolvedMinWidth => Mathf.Clamp(s_minWidth != null ? s_minWidth.Value : 640, MinAllowedWidth, 3840);

        /// <summary>配置里的有效最小高度（限制在合理范围，防止比 180 还小）。</summary>
        internal static int ResolvedMinHeight => Mathf.Clamp(s_minHeight != null ? s_minHeight.Value : 360, MinAllowedHeight, 2160);

        /// <summary>配置里的有效窗口宽度（不小于最小宽度，不大于 7680）。</summary>
        internal static int ResolvedWidth => Mathf.Clamp(s_width != null ? s_width.Value : 1280, ResolvedMinWidth, MaxAllowedWidth);

        /// <summary>配置里的有效窗口高度（不小于最小高度，不大于 4320）。</summary>
        internal static int ResolvedHeight => Mathf.Clamp(s_height != null ? s_height.Value : 720, ResolvedMinHeight, MaxAllowedHeight);

        /// <summary>由插件 Awake 在配置 Bind 完成后调用，注入配置项、常驻组件并缓存反射字段。</summary>
        internal static void Initialize(
            ConfigFile configFile,
            ConfigEntry<bool> fullscreen,
            ConfigEntry<int> width,
            ConfigEntry<int> height,
            ConfigEntry<bool> resizable,
            ConfigEntry<int> minWidth,
            ConfigEntry<int> minHeight,
            ConfigEntry<bool> rememberSize,
            WindowControlDriver driver)
        {
            s_configFile = configFile;
            s_fullscreen = fullscreen;
            s_width = width;
            s_height = height;
            s_resizable = resizable;
            s_minWidth = minWidth;
            s_minHeight = minHeight;
            s_rememberSize = rememberSize;
            s_driver = driver;
            s_enabled = true;
            CacheReflection();
        }

        /// <summary>启动时尽早按本实例配置应用窗口；此时还没拿到窗口句柄就留给标题页首次 Refresh 再应用。</summary>
        internal static void ApplyInitialConfig()
        {
            if (!Enabled) return;
            try
            {
                IntPtr hwnd = ResolveGameWindow();
                if (hwnd == IntPtr.Zero)
                {
                    WindowLog.Warn("[Window] 启动时还没找到游戏窗口，将在标题页首次刷新时再应用窗口配置");
                    return;
                }

                if (s_fullscreen.Value)
                    ApplyFullscreen();
                else
                    ApplyWindowedConfigured();

                s_initialized = true;
                WindowLog.Info("[Window] 已应用本实例窗口配置：" + DescribeCurrentConfig());
            }
            catch (Exception e)
            {
                WindowLog.Error("[Window] 启动应用窗口配置失败：" + e);
            }
        }

        /// <summary>重启/退出游戏时兜底保存窗口大小（拖拽结束已经保存过一次，这里覆盖最大化恢复等边界情况）。</summary>
        internal static void OnApplicationQuit()
        {
            // 关键：Unity 退出流程会销毁窗口，必须先把窗口过程恢复成原版 WndProc，
            // 否则 DestroyWindow 的 WM_DESTROY / WM_NCDESTROY 还会回调已随退出流程失效的托管委托，导致进程退出时崩溃
            RemoveWindowSubclass();
            if (!Enabled) return;
            try
            {
                if (s_fullscreen.Value || Screen.fullScreen) return;
                IntPtr hwnd = ResolveGameWindow();
                if (hwnd == IntPtr.Zero || Native.IsZoomed(hwnd)) return;
                int w, h;
                if (TryGetClientSize(hwnd, out w, out h))
                    RememberWindowSize(w, h);
            }
            catch (Exception e)
            {
                WindowLog.Warn("[Window] 退出时保存窗口大小失败：" + e);
            }
        }

        /// <summary>插件/组件销毁时的最终兜底：确保托管窗口过程被卸掉（OnApplicationQuit 已卸时为空操作）。</summary>
        internal static void Shutdown()
        {
            RemoveWindowSubclass();
        }

        // —— 原版设置页 harmony 回调实现（由 WindowControlPatches 转发）——

        internal static void HandleRefreshPrefix(OptionsSetter setter)
        {
            if (!Enabled) return;
            s_inRefresh = true;
            s_refreshWasFullscreen = Screen.fullScreen;

            // 快照共享 PlayerPrefs，临时让原版 Refresh 按本实例配置刷新文字和按钮状态；Postfix 会立即还原
            s_savedRefreshFullscreenPref = PlayerPrefs.GetInt("Fullscreen", 1);
            s_savedRefreshResolutionPref = PlayerPrefs.GetInt("ResolutionIndex", 0);
            PlayerPrefs.SetInt("Fullscreen", s_fullscreen.Value ? 1 : 0);
            PlayerPrefs.SetInt("ResolutionIndex", FindNearestSupportedIndex(setter));
        }

        internal static bool HandleSetResolutionPrefix()
        {
            if (!Enabled) return true;
            // 只有 Refresh 内部（窗口化分支）才跳过原版预设分辨率应用：
            // 打开设置页只刷新界面，不能把玩家刚拖拽好的窗口打回 800x450 之类的预设大小；
            // 玩家点分辨率按钮时 s_inRefresh 为 false，原版照常执行，再由点击后置写回本实例配置。
            return !s_inRefresh;
        }

        internal static void HandleRefreshPostfix(OptionsSetter setter)
        {
            s_inRefresh = false;
            if (!Enabled) return;
            try
            {
                // 还原共享 PlayerPrefs 原值，确保本实例打开设置页不会改变其它实例或未装模组时的共享状态
                PlayerPrefs.SetInt("Fullscreen", s_savedRefreshFullscreenPref);
                PlayerPrefs.SetInt("ResolutionIndex", s_savedRefreshResolutionPref);

                if (s_fullscreen.Value)
                {
                    // 全屏配置：原版 Refresh 内部已经按临时 Fullscreen=1 调过全屏；这里只兜底外部切回窗口化的情况
                    RemoveWindowSubclass();
                    if (!s_initialized || !Screen.fullScreen)
                        ApplyFullscreen();
                }
                else
                {
                    if (!s_initialized || s_refreshWasFullscreen || Screen.fullScreen)
                    {
                        // 首次应用，或之前是全屏（例如 Alt+Enter/外部切换）：按本实例配置回到窗口化初始尺寸
                        ApplyWindowedConfigured();
                        UpdateResolutionText(setter, ResolvedWidth, ResolvedHeight);
                    }
                    else
                    {
                        // 已经窗口化：保持当前拖拽后的大小/最大化状态，只补回样式与准确的分辨率文字
                        EnsureResizableStyle();
                        UpdateResolutionText(setter);
                    }
                }

                s_initialized = true;
            }
            catch (Exception e)
            {
                s_inRefresh = false;
                WindowLog.Error("[Window] 刷新设置页窗口状态失败：" + e);
            }
        }

        internal static void HandleClickFullscreenPrefix()
        {
            if (!Enabled) return;
            s_clickFullscreenBefore = Screen.fullScreen;
            s_savedClickFullscreenPref = PlayerPrefs.GetInt("Fullscreen", 1);
        }

        internal static void HandleClickFullscreenPostfix(OptionsSetter setter)
        {
            if (!Enabled) return;
            try
            {
                // 原版 OnClickFullscreen 已经把共享 Fullscreen 改了，这里还原，只把新状态写进本实例 cfg
                PlayerPrefs.SetInt("Fullscreen", s_savedClickFullscreenPref);
                bool desiredFullscreen = !s_clickFullscreenBefore;
                s_fullscreen.Value = desiredFullscreen;
                s_initialized = true;

                if (desiredFullscreen)
                {
                    ApplyFullscreen();
                }
                else
                {
                    // 原版切窗口化时会先应用它自己的预设尺寸；这里紧接着用本实例配置的尺寸覆盖（同一帧最后一次 SetResolution 生效）
                    ApplyWindowedConfigured();
                    UpdateResolutionText(setter, ResolvedWidth, ResolvedHeight);
                }

                SaveConfig();
                WindowLog.Info("[Window] 设置页切换窗口模式 → " + DescribeCurrentConfig());
            }
            catch (Exception e)
            {
                WindowLog.Error("[Window] 设置页切换窗口模式失败：" + e);
            }
        }

        internal static void HandleClickResolutionPrefix()
        {
            if (!Enabled) return;
            s_savedClickResolutionPref = PlayerPrefs.GetInt("ResolutionIndex", 0);
        }

        internal static void HandleClickResolutionPostfix(OptionsSetter setter)
        {
            if (!Enabled) return;
            try
            {
                // 原版 OnClickResolution 会把共享 ResolutionIndex 改掉，这里还原
                PlayerPrefs.SetInt("ResolutionIndex", s_savedClickResolutionPref);

                if (s_fullscreen.Value)
                {
                    // 全屏下分辨率按钮原本应禁用；若被直接调用，保持全屏，不切到窗口化预设
                    ApplyFullscreen();
                    return;
                }

                Vector2Int preset = ReadSelectedResolution(setter);
                if (preset.x <= 0 || preset.y <= 0)
                    preset = new Vector2Int(ResolvedWidth, ResolvedHeight);

                s_width.Value = Mathf.Clamp(preset.x, ResolvedMinWidth, MaxAllowedWidth);
                s_height.Value = Mathf.Clamp(preset.y, ResolvedMinHeight, MaxAllowedHeight);
                s_initialized = true;
                ApplyWindowedConfigured();
                UpdateResolutionText(setter, s_width.Value, s_height.Value);
                SaveConfig();
                WindowLog.Info(string.Format("[Window] 设置页切换分辨率 → {0}x{1}", s_width.Value, s_height.Value));
            }
            catch (Exception e)
            {
                WindowLog.Error("[Window] 设置页切换分辨率失败：" + e);
            }
        }

        // —— 窗口应用与 Win32 样式/子类化 ——

        private static void ApplyFullscreen()
        {
            // 切全屏前先卸掉窗口化用的窗口过程子类，避免全屏状态下仍挂着托管 WndProc（退出时同样会崩）
            RemoveWindowSubclass();
            Resolution current = Screen.currentResolution;
            Screen.SetResolution(current.width, current.height, true);
        }

        private static void ApplyWindowedConfigured()
        {
            int w = ResolvedWidth;
            int h = ResolvedHeight;
            Screen.SetResolution(w, h, false);
            // 先立即尝试一次，Unity 真正提交分辨率可能在本帧末重置样式，再由协程补两次
            EnsureResizableStyle();
            ScheduleEnsureResizableAfterFrame();
        }

        private static void ScheduleEnsureResizableAfterFrame()
        {
            if (s_driver == null || !s_resizable.Value) return;
            s_driver.StartCoroutine(EnsureResizableAfterFrameCR());
        }

        private static IEnumerator EnsureResizableAfterFrameCR()
        {
            // 等 Unity 在本帧末处理 Screen.SetResolution 并重建窗口样式；这是事件后的生命周期等待，不是定时轮询
            yield return null;
            if (!Enabled || s_fullscreen.Value || Screen.fullScreen) yield break;
            EnsureResizableStyle();
            yield return null;
            if (!Enabled || s_fullscreen.Value || Screen.fullScreen) yield break;
            EnsureResizableStyle();
        }

        /// <summary>窗口化且开启 Resizable 时，给窗口加上可拖拽边框和最大化按钮，并安装最小尺寸子类。</summary>
        private static bool EnsureResizableStyle()
        {
            if (!Enabled) return false;
            if (!s_resizable.Value)
            {
                RemoveWindowSubclass();
                return false;
            }
            // 全屏或全屏↔窗口过渡的帧里不动样式，避免改坏全屏窗口；如果之前装过窗口过程子类也一并卸掉
            if (s_fullscreen.Value || Screen.fullScreen)
            {
                RemoveWindowSubclass();
                return false;
            }

            IntPtr hwnd = ResolveGameWindow();
            if (hwnd == IntPtr.Zero) return false;

            try
            {
                long style = Native.GetWindowLongPtr(hwnd, Native.GWL_STYLE).ToInt64();
                long desired = style | Native.WS_THICKFRAME | Native.WS_MAXIMIZEBOX;
                if (desired != style)
                {
                    Native.SetWindowLongPtr(hwnd, Native.GWL_STYLE, new IntPtr(desired));
                    Native.SetWindowPos(
                        hwnd,
                        IntPtr.Zero,
                        0,
                        0,
                        0,
                        0,
                        Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE | Native.SWP_FRAMECHANGED);
                }

                InstallWindowSubclass(hwnd);
                UpdateCachedChrome(hwnd);
                return true;
            }
            catch (Exception e)
            {
                WindowLog.Warn("[Window] 应用可拖拽窗口样式失败：" + e);
                return false;
            }
        }

        /// <summary>子类化 Unity 主窗口 WndProc：处理最小尺寸限制和拖拽结束保存尺寸，其余消息原样链回原窗口过程。</summary>
        private static void InstallWindowSubclass(IntPtr hwnd)
        {
            if (s_subclassHwnd == hwnd && s_oldWndProc != IntPtr.Zero) return;

            if (s_windowProcDelegate == null)
                s_windowProcDelegate = WindowProcImpl;

            IntPtr newProc = Marshal.GetFunctionPointerForDelegate(s_windowProcDelegate);
            IntPtr oldProc = Native.SetWindowLongPtr(hwnd, Native.GWLP_WNDPROC, newProc);
            if (oldProc == IntPtr.Zero)
            {
                int err = Marshal.GetLastWin32Error();
                WindowLog.Warn("[Window] 安装窗口消息子类失败（最小尺寸限制不可用，但拖拽缩放不受影响），Win32=" + err);
                return;
            }

            s_subclassHwnd = hwnd;
            s_oldWndProc = oldProc;
        }

        /// <summary>
        /// 恢复原版窗口过程。仅当当前窗口过程仍指向我们的托管委托时才恢复，
        /// 避免万一有其它代码在我们之后又子类化窗口时把别人的链打断。
        /// </summary>
        private static void RemoveWindowSubclass()
        {
            IntPtr hwnd = s_subclassHwnd;
            IntPtr oldProc = s_oldWndProc;
            s_subclassHwnd = IntPtr.Zero;
            s_oldWndProc = IntPtr.Zero;
            if (hwnd == IntPtr.Zero || oldProc == IntPtr.Zero) return;

            try
            {
                if (!Native.IsWindow(hwnd)) return;
                IntPtr ourProc = s_windowProcDelegate != null
                    ? Marshal.GetFunctionPointerForDelegate(s_windowProcDelegate)
                    : IntPtr.Zero;
                IntPtr current = Native.GetWindowLongPtr(hwnd, Native.GWLP_WNDPROC);
                if (ourProc != IntPtr.Zero && current == ourProc)
                    Native.SetWindowLongPtr(hwnd, Native.GWLP_WNDPROC, oldProc);
            }
            catch (Exception e)
            {
                WindowLog.Warn("[Window] 恢复原窗口过程失败：" + e);
            }
        }

        private static IntPtr WindowProcImpl(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
        {
            // 关闭/销毁窗口前必须第一时间把窗口过程换回原版：
            // 1) 点叉（WM_CLOSE）后 Unity 会销毁窗口，后续 WM_DESTROY / WM_NCDESTROY 不再回调托管代码；
            // 2) 即便窗口因其它原因直接销毁（WM_DESTROY），也先摘掉钩子再转发给原窗口过程作为兜底。
            if ((msg == Native.WM_CLOSE || msg == Native.WM_DESTROY) && hWnd == s_subclassHwnd)
            {
                IntPtr oldProc = s_oldWndProc;
                RemoveWindowSubclass();
                if (oldProc != IntPtr.Zero)
                    return Native.CallWindowProc(oldProc, hWnd, msg, wParam, lParam);
                return IntPtr.Zero;
            }

            if (msg == Native.WM_GETMINMAXINFO && lParam != IntPtr.Zero)
            {
                // 先让 Unity/DefWindowProc 填好默认 MINMAXINFO（它们会把 ptMinTrackSize 重置成 128x128 之类的默认值），
                // 再覆盖最小拖拽外框尺寸；顺序反过来会被原窗口过程覆盖掉
                IntPtr result = s_oldWndProc != IntPtr.Zero
                    ? Native.CallWindowProc(s_oldWndProc, hWnd, msg, wParam, lParam)
                    : IntPtr.Zero;
                try
                {
                    var info = (Native.MINMAXINFO)Marshal.PtrToStructure(lParam, typeof(Native.MINMAXINFO));
                    int chromeW, chromeH;
                    GetChromeSizeForMinTrack(hWnd, out chromeW, out chromeH);
                    info.ptMinTrackSize.X = ResolvedMinWidth + chromeW;
                    info.ptMinTrackSize.Y = ResolvedMinHeight + chromeH;
                    Marshal.StructureToPtr(info, lParam, false);
                }
                catch (Exception e)
                {
                    if (!s_wndProcErrorLogged)
                    {
                        s_wndProcErrorLogged = true;
                        WindowLog.Warn("[Window] 窗口消息回调异常：" + e);
                    }
                }
                return result;
            }

            try
            {
                if (msg == Native.WM_EXITSIZEMOVE && hWnd == s_subclassHwnd)
                {
                    // 鼠标拖拽边框/标题栏结束时立即把最终客户区大小写回本实例 cfg（移动窗口但尺寸没变时内部会直接跳过）
                    RememberWindowSizeFromResize();
                }
            }
            catch (Exception e)
            {
                // 原生回调里绝不能把异常抛回 Win32；只记一次，避免拖动时刷屏
                if (!s_wndProcErrorLogged)
                {
                    s_wndProcErrorLogged = true;
                    WindowLog.Warn("[Window] 窗口消息回调异常：" + e);
                }
            }

            if (s_oldWndProc != IntPtr.Zero)
                return Native.CallWindowProc(s_oldWndProc, hWnd, msg, wParam, lParam);
            return IntPtr.Zero;
        }

        private static void RememberWindowSizeFromResize()
        {
            if (!Enabled || !s_rememberSize.Value || s_fullscreen.Value) return;
            if (Screen.fullScreen) return;

            IntPtr hwnd = ResolveGameWindow();
            if (hwnd == IntPtr.Zero || Native.IsZoomed(hwnd)) return;
            int w, h;
            if (!TryGetClientSize(hwnd, out w, out h)) return;
            RememberWindowSize(w, h);
        }

        private static void RememberWindowSize(int w, int h)
        {
            if (!Enabled || !s_rememberSize.Value) return;
            w = Mathf.Clamp(w, ResolvedMinWidth, MaxAllowedWidth);
            h = Mathf.Clamp(h, ResolvedMinHeight, MaxAllowedHeight);
            if (s_width.Value == w && s_height.Value == h) return;

            s_width.Value = w;
            s_height.Value = h;
            SaveConfig();
            WindowLog.Info(string.Format("[Window] 已记住本实例窗口大小：{0}x{1}", w, h));
        }

        private static void UpdateCachedChrome(IntPtr hwnd)
        {
            int chromeW, chromeH;
            if (TryComputeChromeSize(hwnd, out chromeW, out chromeH))
            {
                s_cachedChromeWidth = chromeW;
                s_cachedChromeHeight = chromeH;
            }
        }

        private static void GetChromeSizeForMinTrack(IntPtr hwnd, out int chromeW, out int chromeH)
        {
            // 窗口处于普通状态时按当前真实边框重算；最大化/全屏时用最近一次普通窗口缓存（防止最大化负边距把最小尺寸算歪）
            int cw, ch;
            if (!Native.IsZoomed(hwnd) && TryComputeChromeSize(hwnd, out cw, out ch))
            {
                s_cachedChromeWidth = cw;
                s_cachedChromeHeight = ch;
            }
            chromeW = s_cachedChromeWidth;
            chromeH = s_cachedChromeHeight;
        }

        private static bool TryComputeChromeSize(IntPtr hwnd, out int chromeW, out int chromeH)
        {
            chromeW = 0;
            chromeH = 0;
            if (hwnd == IntPtr.Zero) return false;
            Native.RECT wr, cr;
            if (!Native.GetWindowRect(hwnd, out wr) || !Native.GetClientRect(hwnd, out cr)) return false;
            int cw = (wr.Right - wr.Left) - (cr.Right - cr.Left);
            int ch = (wr.Bottom - wr.Top) - (cr.Bottom - cr.Top);
            // 只接受合理的边框厚度（正常 Win10/11 约 16+39 像素；异常值比如显示器切换瞬间则继续用缓存）
            if (cw < 0 || ch < 0 || cw > 256 || ch > 256) return false;
            chromeW = cw;
            chromeH = ch;
            return true;
        }

        private static bool TryGetClientSize(IntPtr hwnd, out int w, out int h)
        {
            w = 0;
            h = 0;
            if (hwnd == IntPtr.Zero) return false;
            Native.RECT rc;
            if (!Native.GetClientRect(hwnd, out rc)) return false;
            w = rc.Right - rc.Left;
            h = rc.Bottom - rc.Top;
            return w > 0 && h > 0;
        }

        /// <summary>找到当前游戏进程主窗口：优先缓存句柄，其次当前线程的活动窗口/线程窗口里客户区最大的可见顶层窗口。</summary>
        private static IntPtr ResolveGameWindow()
        {
            if (s_cachedHwnd != IntPtr.Zero && IsGameWindowCandidate(s_cachedHwnd))
                return s_cachedHwnd;

            IntPtr best = IntPtr.Zero;
            long bestArea = -1;

            Action<IntPtr> consider = candidate =>
            {
                if (!IsGameWindowCandidate(candidate)) return;
                Native.RECT rc;
                if (!Native.GetClientRect(candidate, out rc)) return;
                long area = (long)(rc.Right - rc.Left) * (rc.Bottom - rc.Top);
                if (area > bestArea)
                {
                    bestArea = area;
                    best = candidate;
                }
            };

            consider(Native.GetActiveWindow());

            Native.EnumWindowsProc enumProc = (h, l) =>
            {
                consider(h);
                return true;
            };
            Native.EnumThreadWindows(Native.GetCurrentThreadId(), enumProc, IntPtr.Zero);
            GC.KeepAlive(enumProc);

            s_cachedHwnd = best;
            return best;
        }

        private static bool IsGameWindowCandidate(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !Native.IsWindow(hwnd) || !Native.IsWindowVisible(hwnd)) return false;
            if (Native.GetWindow(hwnd, Native.GW_OWNER) != IntPtr.Zero) return false;
            Native.RECT rc;
            if (!Native.GetClientRect(hwnd, out rc)) return false;
            return rc.Right - rc.Left > 0 && rc.Bottom - rc.Top > 0;
        }

        // —— 原版 OptionsSetter 文字与预设读取 ——

        private static void CacheReflection()
        {
            try
            {
                s_resolutionTmpField = AccessTools.Field(typeof(OptionsSetter), "resolutionTMP");
                s_resolutionLabelField = AccessTools.Field(typeof(OptionsSetter), "resolutionLabel");
                s_resolutionKeyField = AccessTools.Field(typeof(LocalizedString), "key");
                s_supportedResolutionsField = AccessTools.Field(typeof(OptionsSetter), "SupportedResolutions");
                s_resolutionIndexField = AccessTools.Field(typeof(OptionsSetter), "_resolutionIndex");
                s_reflectionReady =
                    s_resolutionTmpField != null &&
                    s_resolutionLabelField != null &&
                    s_resolutionKeyField != null &&
                    s_supportedResolutionsField != null &&
                    s_resolutionIndexField != null;
                if (!s_reflectionReady)
                    WindowLog.Warn("[Window] OptionsSetter 私有字段反射不完整，设置页分辨率文字会保持原版预设显示");
            }
            catch (Exception e)
            {
                s_reflectionReady = false;
                WindowLog.Warn("[Window] 缓存 OptionsSetter 反射字段失败：" + e);
            }
        }

        private static int FindNearestSupportedIndex(OptionsSetter setter)
        {
            if (!s_reflectionReady || setter == null) return 0;
            try
            {
                var resolutions = s_supportedResolutionsField.GetValue(setter) as Vector2Int[];
                if (resolutions == null || resolutions.Length == 0) return 0;

                int targetW = ResolvedWidth;
                int targetH = ResolvedHeight;
                int bestIndex = 0;
                long bestScore = long.MaxValue;
                for (int i = 0; i < resolutions.Length; i++)
                {
                    long dx = resolutions[i].x - targetW;
                    long dy = resolutions[i].y - targetH;
                    long score = dx * dx + dy * dy;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestIndex = i;
                    }
                }
                return bestIndex;
            }
            catch
            {
                return 0;
            }
        }

        private static Vector2Int ReadSelectedResolution(OptionsSetter setter)
        {
            if (!s_reflectionReady || setter == null) return Vector2Int.zero;
            try
            {
                var resolutions = s_supportedResolutionsField.GetValue(setter) as Vector2Int[];
                if (resolutions == null || resolutions.Length == 0) return Vector2Int.zero;
                int index = Convert.ToInt32(s_resolutionIndexField.GetValue(setter));
                if (index < 0 || index >= resolutions.Length) return Vector2Int.zero;
                return resolutions[index];
            }
            catch
            {
                return Vector2Int.zero;
            }
        }

        /// <summary>把设置页的分辨率文字更新为当前真实窗口客户区大小（自由拖拽后不再显示原版预设值）。</summary>
        private static void UpdateResolutionText(OptionsSetter setter, int explicitWidth = 0, int explicitHeight = 0)
        {
            if (!s_reflectionReady || setter == null) return;
            try
            {
                var tmp = s_resolutionTmpField.GetValue(setter) as TMP_Text;
                if (tmp == null) return;

                int w = explicitWidth;
                int h = explicitHeight;
                if (w <= 0 || h <= 0)
                {
                    if (!TryGetClientSize(ResolveGameWindow(), out w, out h))
                    {
                        w = Screen.width;
                        h = Screen.height;
                    }
                }
                if (w <= 0 || h <= 0) return;

                object label = s_resolutionLabelField.GetValue(setter);
                string key = label != null ? s_resolutionKeyField.GetValue(label) as string : null;
                if (string.IsNullOrEmpty(key)) return;
                tmp.text = LocalizationSystem.GetLocalizedValue(key) + " " + w + "x" + h;
            }
            catch (Exception e)
            {
                WindowLog.Warn("[Window] 更新设置页分辨率文字失败：" + e);
            }
        }

        private static void SaveConfig()
        {
            try
            {
                if (s_configFile != null)
                    s_configFile.Save();
            }
            catch (Exception e)
            {
                WindowLog.Warn("[Window] 保存窗口配置失败：" + e);
            }
        }

        private static string DescribeCurrentConfig()
        {
            if (s_fullscreen.Value)
                return "全屏（跟随显示器当前分辨率）";
            return string.Format(
                "窗口化 {0}x{1}，可拖拽={2}，最小 {3}x{4}，记住大小={5}",
                ResolvedWidth,
                ResolvedHeight,
                s_resizable.Value,
                ResolvedMinWidth,
                ResolvedMinHeight,
                s_rememberSize.Value);
        }

        /// <summary>纯 Win32 声明：不引用 Unity 对象，方便以后窗口功能独立复用。</summary>
        private static class Native
        {
            public const int GWL_STYLE = -16;
            public const int GWLP_WNDPROC = -4;
            public const int GW_OWNER = 4;

            public const long WS_MAXIMIZEBOX = 0x00010000L;
            public const long WS_THICKFRAME = 0x00040000L;

            public const int SWP_NOSIZE = 0x0001;
            public const int SWP_NOMOVE = 0x0002;
            public const int SWP_NOZORDER = 0x0004;
            public const int SWP_NOACTIVATE = 0x0010;
            public const int SWP_FRAMECHANGED = 0x0020;

            public const uint WM_DESTROY = 0x0002;
            public const uint WM_CLOSE = 0x0010;
            public const uint WM_GETMINMAXINFO = 0x0024;
            public const uint WM_EXITSIZEMOVE = 0x0232;

            [StructLayout(LayoutKind.Sequential)]
            public struct RECT
            {
                public int Left;
                public int Top;
                public int Right;
                public int Bottom;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct POINT
            {
                public int X;
                public int Y;
            }

            [StructLayout(LayoutKind.Sequential)]
            public struct MINMAXINFO
            {
                public POINT ptReserved;
                public POINT ptMaxSize;
                public POINT ptMaxPosition;
                public POINT ptMinTrackSize;
                public POINT ptMaxTrackSize;
            }

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate IntPtr WindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

            [UnmanagedFunctionPointer(CallingConvention.Winapi)]
            public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

            [DllImport("kernel32.dll")]
            public static extern uint GetCurrentThreadId();

            [DllImport("user32.dll")]
            public static extern IntPtr GetActiveWindow();

            [DllImport("user32.dll")]
            public static extern bool EnumThreadWindows(uint dwThreadId, EnumWindowsProc lpfn, IntPtr lParam);

            [DllImport("user32.dll")]
            public static extern bool IsWindow(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern bool IsWindowVisible(IntPtr hWnd);

            [DllImport("user32.dll")]
            public static extern IntPtr GetWindow(IntPtr hWnd, int uCmd);

            [DllImport("user32.dll")]
            public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

            [DllImport("user32.dll")]
            public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

            [DllImport("user32.dll")]
            public static extern bool IsZoomed(IntPtr hWnd);

            [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW", SetLastError = true)]
            private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

            [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
            private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

            [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW", SetLastError = true)]
            private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

            [DllImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
            private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

            [DllImport("user32.dll", SetLastError = true)]
            public static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

            [DllImport("user32.dll", EntryPoint = "CallWindowProcW")]
            public static extern IntPtr CallWindowProc(IntPtr lpPrevWndFunc, IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

            public static IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex)
            {
                return IntPtr.Size == 8
                    ? GetWindowLongPtr64(hWnd, nIndex)
                    : new IntPtr(GetWindowLong32(hWnd, nIndex));
            }

            public static IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong)
            {
                return IntPtr.Size == 8
                    ? SetWindowLongPtr64(hWnd, nIndex, dwNewLong)
                    : new IntPtr(SetWindowLong32(hWnd, nIndex, dwNewLong.ToInt32()));
            }
        }
    }

    /// <summary>
    /// 窗口控制 Harmony 挂点：只挂原版 OptionsSetter 的四个入口，不重写 Refresh/SetResolution 方法体。
    ///   - Refresh：执行前把本实例窗口状态临时写入 PlayerPrefs 让原版 UI 按本实例状态刷新，执行后还原共享值并应用本实例配置；
    ///   - SetResolution：跳过 Refresh 内部的预设分辨率切换，按住玩家拖拽后的窗口大小；
    ///   - OnClickFullscreen / OnClickResolution：点击后写回本实例 cfg、立即应用并持久化，同时还原共享 PlayerPrefs。
    /// </summary>
    internal static class WindowControlPatches
    {
        public static void Install(Harmony harmony)
        {
            var refresh = AccessTools.Method(typeof(OptionsSetter), "Refresh", Type.EmptyTypes);
            if (refresh != null)
            {
                harmony.Patch(
                    refresh,
                    prefix: new HarmonyMethod(typeof(WindowControlPatches), nameof(RefreshPrefix)),
                    postfix: new HarmonyMethod(typeof(WindowControlPatches), nameof(RefreshPostfix)));
            }
            else
            {
                WindowLog.Warn("[Window] 找不到 OptionsSetter.Refresh，设置页窗口同步不会生效");
            }

            var setResolution = AccessTools.Method(typeof(OptionsSetter), "SetResolution", new[] { typeof(int) });
            if (setResolution != null)
            {
                harmony.Patch(
                    setResolution,
                    prefix: new HarmonyMethod(typeof(WindowControlPatches), nameof(SetResolutionPrefix)));
            }
            else
            {
                WindowLog.Warn("[Window] 找不到 OptionsSetter.SetResolution，打开设置页时可能把窗口重置成预设大小");
            }

            var clickFullscreen = AccessTools.Method(typeof(OptionsSetter), "OnClickFullscreen", Type.EmptyTypes);
            if (clickFullscreen != null)
            {
                harmony.Patch(
                    clickFullscreen,
                    prefix: new HarmonyMethod(typeof(WindowControlPatches), nameof(OnClickFullscreenPrefix)),
                    postfix: new HarmonyMethod(typeof(WindowControlPatches), nameof(OnClickFullscreenPostfix)));
            }
            else
            {
                WindowLog.Warn("[Window] 找不到 OptionsSetter.OnClickFullscreen，设置页全屏按钮不会写回本实例 cfg");
            }

            var clickResolution = AccessTools.Method(typeof(OptionsSetter), "OnClickResolution", Type.EmptyTypes);
            if (clickResolution != null)
            {
                harmony.Patch(
                    clickResolution,
                    prefix: new HarmonyMethod(typeof(WindowControlPatches), nameof(OnClickResolutionPrefix)),
                    postfix: new HarmonyMethod(typeof(WindowControlPatches), nameof(OnClickResolutionPostfix)));
            }
            else
            {
                WindowLog.Warn("[Window] 找不到 OptionsSetter.OnClickResolution，设置页分辨率按钮不会写回本实例 cfg");
            }
        }

        public static void RefreshPrefix(OptionsSetter __instance) => WindowControlRuntime.HandleRefreshPrefix(__instance);

        public static void RefreshPostfix(OptionsSetter __instance) => WindowControlRuntime.HandleRefreshPostfix(__instance);

        public static bool SetResolutionPrefix() => WindowControlRuntime.HandleSetResolutionPrefix();

        public static void OnClickFullscreenPrefix() => WindowControlRuntime.HandleClickFullscreenPrefix();

        public static void OnClickFullscreenPostfix(OptionsSetter __instance) => WindowControlRuntime.HandleClickFullscreenPostfix(__instance);

        public static void OnClickResolutionPrefix() => WindowControlRuntime.HandleClickResolutionPrefix();

        public static void OnClickResolutionPostfix(OptionsSetter __instance) => WindowControlRuntime.HandleClickResolutionPostfix(__instance);
    }

    /// <summary>常驻组件：只在退出时卸掉窗口钩子并兜底保存窗口大小，不参与逐帧轮询。</summary>
    public sealed class WindowControlDriver : MonoBehaviour
    {
        private void OnApplicationQuit()
        {
            WindowControlRuntime.OnApplicationQuit();
        }

        private void OnDestroy()
        {
            // 退出流程或插件卸载时的最终兜底：确保不再保留指向托管委托的窗口过程
            WindowControlRuntime.Shutdown();
        }
    }
}
