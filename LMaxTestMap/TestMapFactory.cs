using System.Collections.Generic;
using flanne;
using UnityEngine;

namespace LMaxTestMap
{
    // 运行时生成一张名为 LMaxTestMap 的 MapData：
    //   - 底图直接复用 Endless_Forest 的 PF_EndlessForestMap（森林地块 + 树 + 世界滚动）；
    //   - 清空所有原版刷怪表 / Boss 表，测试地图不会自动刷怪；
    //   - 保持 endless = true，这样 LMax的怪物和出怪 的莎布逃逸游走系统能按测试地图名识别并只驱动 ShubEscapeSystem。
    internal static class TestMapFactory
    {
        internal static MapData CreateTestMap()
        {
            MapData source = FindEndlessForestSource();
            if (source == null)
            {
                Debug.LogWarning("[LMax的测试地图] 找不到 Endless_Forest 的 MapData，无法创建测试地图");
                return null;
            }

            MapData map = ScriptableObject.CreateInstance<MapData>();
            map.name = TestMapSettings.TestMapName;
            map.nameStringID = source.nameStringID;
            map.descriptionStringID = source.descriptionStringID;
            map.mapPrefab = source.mapPrefab;
            map.achievementsDisabled = true; // 测试地图不参与成就
            map.darknessDisabled = source.darknessDisabled;
            map.runesDisabled = source.runesDisabled;
            map.numPowerupsRepeat = source.numPowerupsRepeat;
            map.timeLimit = source.timeLimit > 0f ? source.timeLimit : 1200f;
            map.spawnSessions = new List<SpawnSession>();
            map.bossSpawns = new List<BossSpawn>();
            map.endless = true;
            map.endlessLoopTime = source.endlessLoopTime > 0f ? source.endlessLoopTime : 600f;
            map.endlessSpawnSessions = new List<SpawnSession>();
            map.endlessBossSpawn = new List<BossSpawn>();
            return map;
        }

        private static MapData FindEndlessForestSource()
        {
            MapData[] maps = Resources.FindObjectsOfTypeAll<MapData>();
            MapData fallback = null;
            for (int i = 0; i < maps.Length; i++)
            {
                MapData m = maps[i];
                if (m == null || m.name == TestMapSettings.TestMapName)
                {
                    continue;
                }
                if (m.name == "Endless_Forest")
                {
                    return m;
                }
                if (fallback == null && m.mapPrefab != null && m.mapPrefab.name == "PF_EndlessForestMap")
                {
                    fallback = m;
                }
            }
            return fallback;
        }
    }
}