using System;
using System.Reflection;
using flanne;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 本模组「森林·无尽」扩展的全部可调数值（由 MonstersAndSpawningPlugin.Awake 从 BepInEx 配置写入）。
    // 各子系统只读这里的静态字段，避免把玩法数值硬编码进逻辑或散落在多个 MonoBehaviour 里。
    internal static class SpawningSettings
    {
        // ---------- 树后脑怪（原有功能） ----------
        internal static float BrainStartTimeSeconds = 300f;
        internal static float BrainSpawnIntervalSeconds = 4f;
        internal static int BrainMaxAlive = 50;
        internal static float BrainEmergeDurationSeconds = 0.8f;

        // ---------- 树无限刷新 / 行走的树 / 罗戈格 ----------
        internal static int TreeKillThreshold = 12;
        internal static int WalkingTreeBrainCount = 5;
        internal static float WalkingTreeBrainReleaseIntervalSeconds = 0.12f;
        internal static float RhogogDelaySeconds = 60f;

        // ---------- 原版出怪表注入 / 修格斯数量 ----------
        internal static int ShoggothPerLoop = 2;
        internal static int MissingMonsterPoolPrewarm = 64;

        // ---------- 死神 ----------
        internal static int ReaperKillInterval = 5000;

        // ---------- 犹格 ----------
        internal static float YogIntervalMinSeconds = 600f;   // 10 分钟
        internal static float YogIntervalMaxSeconds = 1200f;  // 20 分钟
        internal static int YogEscortCount = 5;

        // ---------- 哈斯塔 ----------
        internal static float HasturFirstSpawnSeconds = 1620f;  // 27 分钟
        internal static float HasturTimerSeconds = 1620f;       // 27 分钟循环
        internal static int HasturLevelStep = 10;

        // ---------- 莎布（30:00 后半血以下远离玩家游走） ----------
        internal static float ShubHalfThreshold = 0.5f;
        internal static float ShubEscapeDistance = 5.5f;   // 玩家近于此距离时莎布会加速反向游走（屏幕半高约 7.2 世界单位，保证明显远离）
        internal static float ShubRoamSpeed = 7f;          // 最大游走速度（等于原版基础移速 7）
        internal static float ShubRoamViewMargin = 1.1f;   // 游走目标点与屏幕边缘的世界单位留边（约等于莎布半个身位）
        internal static float ShubBoomerKickRadius = 3f;
        internal static float ShubBoomerKickSpeed = 18f;
        internal static float ShubBoomerKickChargeFactor = 0.5f;  // 踹虫冲锋初速相对原版战斗冲锋的比例（同拖拽/时长下即距离减半）

        internal static void ResetDefaults()
        {
            // 仅用于兜底：如果插件入口没有经过 Configure（例如脚本重载），保证字段不是 0
            BrainStartTimeSeconds = 300f;
            BrainSpawnIntervalSeconds = 4f;
            BrainMaxAlive = 50;
            BrainEmergeDurationSeconds = 0.8f;
            TreeKillThreshold = 12;
            WalkingTreeBrainCount = 5;
            WalkingTreeBrainReleaseIntervalSeconds = 0.12f;
            RhogogDelaySeconds = 60f;
            ShoggothPerLoop = 2;
            MissingMonsterPoolPrewarm = 64;
            ReaperKillInterval = 5000;
            YogIntervalMinSeconds = 600f;
            YogIntervalMaxSeconds = 1200f;
            YogEscortCount = 5;
            HasturFirstSpawnSeconds = 1620f;
            HasturTimerSeconds = 1620f;
            HasturLevelStep = 10;
            ShubHalfThreshold = 0.5f;
            ShubEscapeDistance = 5.5f;
            ShubRoamSpeed = 7f;
            ShubRoamViewMargin = 1.1f;
            ShubBoomerKickRadius = 3f;
            ShubBoomerKickSpeed = 18f;
            ShubBoomerKickChargeFactor = 0.5f;
        }
    }

    // 判断当前是否处于「森林·无尽」：只有 Endless_Forest 才启用本模组的全部扩展改动
    internal static class EndlessRunContext
    {
        internal const string EndlessForestPrefabName = "PF_EndlessForestMap";
        internal const string EndlessForestMapName = "Endless_Forest";
        internal const string TestMapName = "LMaxTestMap";

        // LMax的测试地图会复用 PF_EndlessForestMap 作为底图，但它是独立模组运行时动态创建的 MapData，
        // 名为 LMaxTestMap。测试地图里只允许莎布逃逸游走系统运行，其余无尽扩展（树/Boss/脑怪/刷怪表注入）必须让路。
        internal static bool IsTestMap()
        {
            try
            {
                MapData map = SelectedMap.MapData;
                return map != null && map.name == TestMapName;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool IsEndlessForestMap()
        {
            try
            {
                MapData map = SelectedMap.MapData;
                if (map == null || !map.endless)
                {
                    return false;
                }
                // 测试地图共享 PF_EndlessForestMap 底图，但不算 Endless_Forest：排除掉以免触发补怪/修格斯数量补丁。
                if (IsTestMap())
                {
                    return false;
                }
                if (map.mapPrefab != null && map.mapPrefab.name == EndlessForestPrefabName)
                {
                    return true;
                }
                // 兜底：某些情况下 mapPrefab 可能尚未加载，按 MapData 资产名判断
                return map.name == EndlessForestMapName;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal static bool IsEndlessForestRun(GameTimer timer)
        {
            return timer != null && timer.endless && IsEndlessForestMap();
        }

        // 测试地图局：只驱动莎布逃逸游走系统（ShubEscapeSystem），不驱动树系统 / Boss 排期 / 脑怪导演。
        internal static bool IsTestMapRun(GameTimer timer)
        {
            return timer != null && timer.endless && IsTestMap();
        }

        // 0.8.1 联机兼容：可选反射接入 LMaxLanCoop.CoopWorldAuthority.IsClientDriven()，不引用联机程序集。
        // 联机房客的战斗世界由主机权威驱动，本地原版静态树 / 刷怪器会被联机模组禁用；
        // 如果本地怪物导演继续运行，会把那批被禁用的场景树误判为“砍死”，提前在房客本地刷出罗戈格等假 Boss。
        private static Func<bool> _coopClientDrivenProbe;
        private static bool _coopProbeScanned;
        private static float _nextCoopProbeAt;

        internal static bool IsCoopClientDriven()
        {
            if (_coopClientDrivenProbe == null)
            {
                // 未安装联机模组时不会找到类型：每 2 秒低频重试即可（联机程序集一定先于战斗场景加载）
                if (!_coopProbeScanned || Time.unscaledTime >= _nextCoopProbeAt)
                {
                    _coopProbeScanned = true;
                    _nextCoopProbeAt = Time.unscaledTime + 2f;
                    try
                    {
                        Type gateType = Type.GetType("LMaxLanCoop.CoopWorldAuthority, LMaxLanCoop", false);
                        if (gateType != null)
                        {
                            MethodInfo method = gateType.GetMethod("IsClientDriven", BindingFlags.Public | BindingFlags.Static, null, Type.EmptyTypes, null);
                            if (method != null && method.ReturnType == typeof(bool))
                            {
                                _coopClientDrivenProbe = (Func<bool>)method.CreateDelegate(typeof(Func<bool>));
                            }
                        }
                    }
                    catch (Exception)
                    {
                        _coopClientDrivenProbe = null;
                    }
                }
                if (_coopClientDrivenProbe == null)
                {
                    return false;
                }
            }
            try
            {
                return _coopClientDrivenProbe();
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}