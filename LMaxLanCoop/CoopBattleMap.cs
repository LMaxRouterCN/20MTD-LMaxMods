using System.Collections.Generic;
using flanne;
using UnityEngine;

namespace LMaxLanCoop
{
    /// <summary>
    /// 多人模式的“模式 + 地图”组合解析。
    /// 原版只有：标准模式可选三张地图；快速/无尽模式各自绑定单一 MapData。
    /// 多人允许任意组合，因此这里在运行时合成并缓存 MapData：
    /// - 标准 + 地图：直接使用原版 20M_* 资产；
    /// - 快速 + 森林：使用原版 10M_Forest；快速 + 其他地图：克隆对应标准地图并把时限改为 600 秒；
    /// - 无尽 + 森林：使用原版 Endless_Forest；
    /// - 无尽 + 其他地图：克隆 Endless_Forest 保留无尽循环配置，仅替换底图与首轮刷怪表。
    /// 注意：LMaxMonstersAndSpawning 的自定义无尽怪物只认 PF_EndlessForestMap，其他底图跑的是原版无尽循环。
    /// </summary>
    public static class CoopBattleMap
    {
        public const int ModeStandard = 0;
        public const int ModeQuick = 1;
        public const int ModeEndless = 2;

        public static readonly string[] ModeNames = { "标准模式", "快速模式", "无尽模式" };
        public static readonly string[] MapNames = { "森林", "神庙", "南瓜地" };
        // 地图索引常量，供界面与业务代码共用，避免散落魔数
        public const int MapForest = 0;
        public const int MapTemple = 1;
        public const int MapPumpkin = 2;
        private static readonly string[] MapKeys = { "Forest", "Temple", "Pumpkin" };

        private static readonly Dictionary<int, MapData> _resolved = new Dictionary<int, MapData>();
        private static readonly List<MapData> _runtimeCreated = new List<MapData>();
        private static bool _scanned;
        private static MapData _quickForest, _stdForest, _stdTemple, _stdPumpkin, _endlessForest;

        public static string ModeName(int modeIndex)
        {
            return ModeNames[Mathf.Clamp(modeIndex, 0, ModeNames.Length - 1)];
        }

        public static string MapName(int mapIndex)
        {
            return MapNames[Mathf.Clamp(mapIndex, 0, MapNames.Length - 1)];
        }

        public static void ResetCache()
        {
            // 场景切换不会销毁运行时 ScriptableObject（我们持有引用），但退出到标题后缓存仍可复用；
            // 若资源被卸载重建，这里提供重置入口（例如返回标题重新扫描）。
            _resolved.Clear();
            _runtimeCreated.Clear();
            _scanned = false;
            _quickForest = _stdForest = _stdTemple = _stdPumpkin = _endlessForest = null;
        }

        private static void Scan()
        {
            if (_scanned) return;
            _scanned = true;
            MapData[] all = Resources.FindObjectsOfTypeAll<MapData>();
            foreach (MapData m in all)
            {
                if (m == null) continue;
                string n = m.name ?? "";
                string prefab = m.mapPrefab != null ? m.mapPrefab.name : "";
                if (n == "10M_Forest") _quickForest = m;
                else if (n == "20M_Forest") _stdForest = m;
                else if (n == "20M_Temple") _stdTemple = m;
                else if (n == "20M_PumpkinPatch") _stdPumpkin = m;
                else if (n == "Endless_Forest") _endlessForest = m;
            }
            // 名字匹配失败时的兜底：按 prefab 与 endless 标志识别
            if (_stdForest == null || _stdTemple == null || _stdPumpkin == null || _endlessForest == null || _quickForest == null)
            {
                foreach (MapData m in all)
                {
                    if (m == null) continue;
                    string prefab = m.mapPrefab != null ? m.mapPrefab.name : "";
                    if (_endlessForest == null && m.endless && prefab == "PF_EndlessForestMap") _endlessForest = m;
                    else if (_stdTemple == null && prefab == "PF_TempleMap") _stdTemple = m;
                    else if (_stdPumpkin == null && prefab == "PF_PumpkinMap") _stdPumpkin = m;
                    else if (_stdForest == null && prefab == "PF_ForestMap" && !m.endless)
                    {
                        if (_quickForest == null && m.timeLimit <= 600f) _quickForest = m;
                        else _stdForest = m;
                    }
                }
            }
        }

        private static MapData BaseForMap(int mapIndex)
        {
            Scan();
            switch (mapIndex)
            {
                case 1: return _stdTemple;
                case 2: return _stdPumpkin;
                default: return _stdForest;
            }
        }

        /// <summary>解析模式+地图对应的 MapData；不可用时返回 null。</summary>
        public static MapData Resolve(int modeIndex, int mapIndex)
        {
            modeIndex = Mathf.Clamp(modeIndex, 0, 2);
            mapIndex = Mathf.Clamp(mapIndex, 0, 2);
            int key = modeIndex * 10 + mapIndex;
            MapData cached;
            if (_resolved.TryGetValue(key, out cached) && cached != null) return cached;

            Scan();
            MapData result = null;
            if (modeIndex == ModeStandard)
            {
                result = BaseForMap(mapIndex);
            }
            else if (modeIndex == ModeQuick)
            {
                if (mapIndex == 0) result = _quickForest;
                else
                {
                    MapData b = BaseForMap(mapIndex);
                    if (b != null)
                    {
                        result = CloneMap(b);
                        result.name = "CoopQuick_" + MapKeys[mapIndex];
                        result.timeLimit = 600f;
                        result.achievementsDisabled = true;
                        _runtimeCreated.Add(result);
                    }
                }
            }
            else if (modeIndex == ModeEndless)
            {
                if (mapIndex == 0) result = _endlessForest;
                else
                {
                    MapData b = BaseForMap(mapIndex);
                    if (b != null && _endlessForest != null)
                    {
                        result = CloneMap(_endlessForest);
                        result.name = "CoopEndless_" + MapKeys[mapIndex];
                        result.mapPrefab = b.mapPrefab;
                        result.nameStringID = b.nameStringID;
                        result.descriptionStringID = b.descriptionStringID;
                        result.spawnSessions = b.spawnSessions;
                        result.bossSpawns = b.bossSpawns;
                        result.runesDisabled = b.runesDisabled;
                        result.darknessDisabled = b.darknessDisabled;
                        result.achievementsDisabled = b.achievementsDisabled;
                        result.numPowerupsRepeat = b.numPowerupsRepeat;
                        _runtimeCreated.Add(result);
                    }
                }
            }

            if (result != null) _resolved[key] = result;
            return result;
        }

        private static MapData CloneMap(MapData src)
        {
            MapData m = ScriptableObject.CreateInstance<MapData>();
            m.nameStringID = src.nameStringID;
            m.descriptionStringID = src.descriptionStringID;
            m.mapPrefab = src.mapPrefab;
            m.achievementsDisabled = src.achievementsDisabled;
            m.darknessDisabled = src.darknessDisabled;
            m.runesDisabled = src.runesDisabled;
            m.numPowerupsRepeat = src.numPowerupsRepeat;
            m.timeLimit = src.timeLimit;
            m.spawnSessions = src.spawnSessions;
            m.bossSpawns = src.bossSpawns;
            m.endless = src.endless;
            m.endlessLoopTime = src.endlessLoopTime;
            m.endlessSpawnSessions = src.endlessSpawnSessions;
            m.endlessBossSpawn = src.endlessBossSpawn;
            return m;
        }

        /// <summary>把组合写入 SelectedMap，供 Battle 场景的 MapInitializer 使用。</summary>
        public static bool ApplyToSelected(int modeIndex, int mapIndex)
        {
            MapData m = Resolve(modeIndex, mapIndex);
            if (m == null) return false;
            SelectedMap.MapData = m;
            return true;
        }
    }
}
