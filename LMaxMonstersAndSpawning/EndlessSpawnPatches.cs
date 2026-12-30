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
        private static ObjectPooler _prewarmedPooler;
        private static bool _loggedInjection;
        private static bool _loggedShoggothFilter;

        // 把 6 种缺失普通怪的源地图时段克隆后追加到传进来的刷怪表
        private static List<SpawnSession> BuildInjectedSessionList(List<SpawnSession> baseList, bool endlessLoop, MapData endlessMap)
        {
            List<SpawnSession> result = new List<SpawnSession>();
            if (baseList != null)
            {
                result.AddRange(baseList);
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
                    // 让 startTime / duration / spawnCooldown 都同步缩放；maximum / numPerSpawn / HP 不变。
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
                result.Add(clone);
            }
            return result;
        }

        // 提前用少量对象建立缺失怪的对象池，避免原版 SpawnerLifeCycleCR 首次调用 AddObject(..., 1000) 时同帧克隆上千对象造成卡顿；
        // 后续原版 AddObject 会因为 key 已存在而自动跳过 1000 只的初始化，不够时由 shouldExpand=true 按需扩容。
        private static void PrewarmMissingMonsterPools()
        {
            ObjectPooler pooler = ObjectPooler.SharedInstance;
            if (pooler == null || ReferenceEquals(pooler, _prewarmedPooler))
            {
                return;
            }
            _prewarmedPooler = pooler;
            int amount = Mathf.Clamp(SpawningSettings.MissingMonsterPoolPrewarm, 2, 1000);
            for (int i = 0; i < EndlessForestCatalog.MissingMonsterPrefabNames.Length; i++)
            {
                string name = EndlessForestCatalog.MissingMonsterPrefabNames[i];
                GameObject template = EndlessForestCatalog.GetTemplate(name);
                if (template != null)
                {
                    pooler.AddObject(name, template, amount, true);
                }
            }
        }

        [HarmonyPatch(typeof(HordeSpawner), nameof(HordeSpawner.LoadSpawners))]
        internal static class HordeSpawnerLoadSpawnersPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ref List<SpawnSession> spawnSessions)
            {
                try
                {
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
                    // 即使没有缺失出怪表也保留原列表引用，避免无意义重建
                    if (injected.Count > spawnSessions.Count)
                    {
                        spawnSessions = injected;
                    }

                    PrewarmMissingMonsterPools();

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

        [HarmonyPatch(typeof(BossSpawner), nameof(BossSpawner.LoadSpawners))]
        internal static class BossSpawnerLoadSpawnersPatch
        {
            [HarmonyPrefix]
            private static void Prefix(ref List<BossSpawn> spawners)
            {
                try
                {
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