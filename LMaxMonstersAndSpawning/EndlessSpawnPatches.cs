using System;
using System.Collections.Generic;
using flanne;
using HarmonyLib;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // Harmony 注入层：
    //   1. HordeSpawner.LoadSpawners —— 只在 Endless_Forest 中把南瓜田/神殿的 6 种缺失普通怪
    //      追加进开局与循环刷怪表；循环轮次按 endlessLoopTime / 源地图 timeLimit 压缩时间轴。
    //   2. BossSpawner.LoadSpawners —— 只在 Endless_Forest 的循环 Boss 表中把修格斯数量从 3 限制到配置值（默认 2）。
    // 这里不修改原 MapData 列表本身，而是用 ref 替换成本次调用的临时列表，避免污染原版资产。
    internal static class EndlessSpawnPatches
    {
        // 2.0.3：原 _prewarmedPooler 与 PrewarmMissingMonsterPools 已移入常驻的 EndlessForestTemplatePrewarm（表现层资产准备），
        // 使本补丁只负责“本地权威世界”的出怪表规则注入；房客副本世界由 WorldSimulationScope.IsReplicaWorld 跳过。
        private static bool _loggedInjection;
        private static bool _loggedShoggothFilter;

        // 把传进来的基础刷怪表与 6 种缺失普通怪源时段全部克隆成独立的 SpawnSession 并登记基础值，
        // 2.1.0 起原版 HordeSpawner.Update 每次执行前会按时间线性改写这些克隆体的数量 / 速度 / 上限，
        // 不能直接改 map.spawnSessions / map.endlessSpawnSessions 里的原版资产对象。
        private static List<SpawnSession> BuildInjectedSessionList(List<SpawnSession> baseList, bool endlessLoop, MapData endlessMap)
        {
            List<SpawnSession> result = new List<SpawnSession>();
            if (baseList != null)
            {
                for (int i = 0; i < baseList.Count; i++)
                {
                    SpawnSession source = baseList[i];
                    if (source == null)
                    {
                        continue;
                    }
                    SpawnSession baseClone = EndlessForestCatalog.CloneSession(source);
                    SpawnTimeScaling.RegisterBase(baseClone);
                    result.Add(baseClone);
                }
            }

            IReadOnlyList<SourceSessionEntry> entries = EndlessForestCatalog.GetMissingSessionEntries();
            for (int i = 0; i < entries.Count; i++)
            {
                SourceSessionEntry entry = entries[i];
                if (entry == null || entry.Session == null || entry.Session.monsterPrefab == null)
                {
                    continue;
                }
                SpawnSession clone = EndlessForestCatalog.CloneSession(entry.Session);
                if (endlessLoop)
                {
                    // 20 分钟后每轮 10 分钟：按 无尽循环时长 / 源地图 20 分钟 的比例整体压缩时间轴，
                    // 让 startTime / duration / spawnCooldown 都同步缩放；maximum / numPerSpawn / HP 的基础值不变
                    // （运行时还会叠加 SpawnTimeScaling 的随时间线性成长）。
                    float sourceLimit = entry.SourceTimeLimit > 0f ? entry.SourceTimeLimit : 1200f;
                    float scale = endlessMap != null && endlessMap.endlessLoopTime > 0f
                        ? endlessMap.endlessLoopTime / sourceLimit
                        : 0.5f;
                    if (scale <= 0f)
                    {
                        scale = 0.5f;
                    }
                    clone.startTime *= scale;
                    clone.duration *= scale;
                    clone.spawnCooldown *= scale;
                    clone.timer = 0f;
                }
                // 登记的是压缩后的基础值：时间缩放只在这个基础值之上继续线性增长。
                SpawnTimeScaling.RegisterBase(clone);
                result.Add(clone);
            }
            return result;
        }

        [HarmonyPatch(typeof(HordeSpawner), nameof(HordeSpawner.LoadSpawners))]
        internal static class HordeSpawnerLoadSpawnersPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ref List<SpawnSession> spawnSessions)
            {
                try
                {
                    // 2.0.3：房客副本世界不修改本地刷怪表；权威出怪由主机运行，对象池模板由 EndlessForestTemplatePrewarm 在两端统一预热
                    if (WorldSimulationScope.IsReplicaWorld)
                    {
                        return;
                    }
                    if (spawnSessions == null)
                    {
                        return;
                    }
                    MapData map = SelectedMap.MapData;
                    if (map == null || !map.endless || !EndlessRunContext.IsEndlessForestMap())
                    {
                        return;
                    }
                    bool opening = ReferenceEquals(spawnSessions, map.spawnSessions);
                    bool endlessLoop = ReferenceEquals(spawnSessions, map.endlessSpawnSessions);
                    if (!opening && !endlessLoop)
                    {
                        return;
                    }

                    // 热路径兜底：如果预热阶段刚好还没拿到源地图快照，这里再试一次（拿到就缓存）
                    EndlessForestCatalog.TryAcquireCore();

                    List<SpawnSession> injected = BuildInjectedSessionList(spawnSessions, endlessLoop, map);
                    // 2.1.0：森林·无尽里即使没有新增缺失怪也使用克隆表，保证原版 MapData 资产里的 SpawnSession 不被运行时缩放改写。
                    spawnSessions = injected;

                    if (!_loggedInjection)
                    {
                        _loggedInjection = true;
                        Debug.Log("[LMax的怪物和出怪] 已向森林·无尽 " + (endlessLoop ? "循环" : "开局")
                            + "刷怪表追加缺失普通怪时段；总时段数 " + spawnSessions.Count);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[LMax的怪物和出怪] HordeSpawner.LoadSpawners 注入失败: " + e);
                }
            }
        }

        // 2.1.0：在 HordeSpawner.Update 执行前刷新当前活跃 SpawnSession 的时间缩放字段。
        // 必须排在 LMaxLanCoop 的 HordeSpawner.Update 前缀（多刷怪区接管）之前：
        // Harmony 中前面的前缀返回 false 会跳过后续前缀，而联机的多刷怪区 Update 也直接读 SpawnSession 字段，
        // 所以这里只做“改字段”并放行，无论后面走原版 Update 还是联机多锚点 Update 都拿到缩放后的值。
        [HarmonyPatch(typeof(HordeSpawner), "Update")]
        internal static class HordeSpawnerUpdateTimeScalingPatch
        {
            [HarmonyPriority(Priority.First)]
            [HarmonyBefore("com.lmaxrouter.mtd.lancoop")]
            [HarmonyPrefix]
            private static void Prefix(HordeSpawner __instance)
            {
                try
                {
                    if (WorldSimulationScope.IsReplicaWorld)
                    {
                        return;
                    }
                    GameTimer timer = GameTimer.SharedInstance;
                    if (!EndlessRunContext.IsEndlessForestRun(timer))
                    {
                        return;
                    }
                    SpawnTimeScaling.ApplyToActiveSessions(__instance, timer.timer);
                }
                catch (Exception e)
                {
                    // 缩放逻辑自身已有一次性的失败日志；这里兜底避免 Update 前缀异常影响原版/联机出怪。
                    Debug.LogWarning("[LMax的怪物和出怪] HordeSpawner.Update 时间缩放前缀失败: " + e);
                }
            }
        }

        [HarmonyPatch(typeof(BossSpawner), nameof(BossSpawner.LoadSpawners))]
        internal static class BossSpawnerLoadSpawnersPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ref List<BossSpawn> spawners)
            {
                try
                {
                    // 2.0.3：房客副本世界不修改本地 Boss 刷怪表（由主机权威运行）
                    if (WorldSimulationScope.IsReplicaWorld)
                    {
                        return;
                    }
                    if (spawners == null)
                    {
                        return;
                    }
                    MapData map = SelectedMap.MapData;
                    if (map == null || !map.endless || !EndlessRunContext.IsEndlessForestMap())
                    {
                        return;
                    }
                    // 只改无尽循环 Boss 表；开局 15:00 的那一只修格斯保持原样
                    if (!ReferenceEquals(spawners, map.endlessBossSpawn))
                    {
                        return;
                    }

                    int limit = Mathf.Max(1, SpawningSettings.ShoggothPerLoop);
                    int originalCount = spawners.Count;
                    int seenShoggoth = 0;
                    bool changed = false;
                    List<BossSpawn> filtered = new List<BossSpawn>(spawners.Count);
                    for (int i = 0; i < spawners.Count; i++)
                    {
                        BossSpawn b = spawners[i];
                        if (b != null && b.bossPrefab != null && b.bossPrefab.name == "Shoggoth")
                        {
                            if (seenShoggoth >= limit)
                            {
                                changed = true;
                                continue;
                            }
                            seenShoggoth++;
                        }
                        filtered.Add(b);
                    }
                    if (changed)
                    {
                        spawners = filtered;
                    }
                    if (!_loggedShoggothFilter)
                    {
                        _loggedShoggothFilter = true;
                        Debug.Log("[LMax的怪物和出怪] 森林·无尽循环 Boss 表修格斯数量限制: 保留 " + seenShoggoth
                            + " 只 / 原表 " + originalCount + " 项，过滤后 " + spawners.Count + " 项");
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[LMax的怪物和出怪] BossSpawner.LoadSpawners 修格斯过滤失败: " + e);
                }
            }
        }
    }
}