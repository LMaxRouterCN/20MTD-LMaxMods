using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using UnityEngine;

namespace LMaxTestMap
{
    internal sealed class TestMonsterInfo
    {
        internal string PrefabName;
        internal string DisplayName;
        internal GameObject Template;
        internal int MaxHP;
        internal bool IsBoss;
        internal int SortGroup;
    }

    // 从当前已加载的标题界面资产里收集所有敌人预制体，并克隆成 DontDestroyOnLoad 的隐藏模板。
    // 关键原因：进入 Battle 场景后，地图选择界面加载过的原版 MapData / 怪物预制体可能被卸载；
    // 所以必须在标题页面阶段（点击「进入测试地图」之前）就把模板克隆出来常驻。
    internal static class TestMonsterCatalog
    {
        private static readonly List<TestMonsterInfo> _entries = new List<TestMonsterInfo>();
        private static readonly Dictionary<string, GameObject> _templates = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly Dictionary<string, GameObject> _foundPrefabs = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly HashSet<string> _bossNames = new HashSet<string>(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _chineseNames = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "BrainMonster", "脑怪" },
            { "Boomer", "自爆虫" },
            { "BigBoomer", "巨型自爆虫" },
            { "ShubNiggurath", "莎布" },
            { "Shoggoth", "修格斯" },
            { "PF_Reaper", "死神" },
            { "PF_Yog", "犹格" },
            { "PF_HasturBoss", "哈斯塔" },
            { "Rhogog", "罗戈格" },
            { "PF_WalkingTree", "行走的树" },
            { "PF_TreeMonster", "静止树" },
            { "PF_PumpkinMonster", "南瓜怪" },
            { "PF_GhostMonster", "幽灵" },
            { "PF_EyeBat", "眼蝠" },
            { "PF_WitchMonster", "女巫" },
            { "PF_SquidMonster", "鱿鱼怪" },
            { "PF_Cultist", "邪教徒" },
            { "PF_SpawnedBug", "虫" },
            { "PF_YogsBoomer", "犹格自爆虫" },
            { "PF_TentacleEnemy", "触手" },
        };
        private static bool _built;

        internal static bool IsBuilt
        {
            get { return _built && _entries.Count > 0; }
        }

        internal static IReadOnlyList<TestMonsterInfo> Entries
        {
            get { return _entries; }
        }

        internal static bool HasAny
        {
            get { return _entries.Count > 0; }
        }

        internal static void RebuildIfNeeded()
        {
            if (!_built)
            {
                Rebuild();
            }
        }

        // 允许重复调用：每次都会重新扫描已加载的地图 / 地图预制体 / 全局预制体，只把新发现的模板补进来。
        internal static bool Rebuild()
        {
            _foundPrefabs.Clear();

            try
            {
                ScanMapData();
                ScanForestSpawner();
                ScanLoadedEnemyPrefabs();
                BuildTemplatesAndEntries();
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的测试地图] 扫描怪物预制体失败: " + e);
            }

            _built = true;
            return _entries.Count > 0;
        }

        private static void ScanMapData()
        {
            MapData[] maps = Resources.FindObjectsOfTypeAll<MapData>();
            for (int i = 0; i < maps.Length; i++)
            {
                MapData map = maps[i];
                if (map == null || map.name == TestMapSettings.TestMapName)
                {
                    continue;
                }
                ScanSessions(map.spawnSessions);
                ScanSessions(map.endlessSpawnSessions);
                ScanBosses(map.bossSpawns);
                ScanBosses(map.endlessBossSpawn);
            }
        }

        private static void ScanSessions(List<SpawnSession> sessions)
        {
            if (sessions == null)
            {
                return;
            }
            for (int i = 0; i < sessions.Count; i++)
            {
                SpawnSession s = sessions[i];
                if (s != null && s.monsterPrefab != null)
                {
                    AddFound(s.monsterPrefab);
                }
            }
        }

        private static void ScanBosses(List<BossSpawn> bosses)
        {
            if (bosses == null)
            {
                return;
            }
            for (int i = 0; i < bosses.Count; i++)
            {
                BossSpawn b = bosses[i];
                if (b != null && b.bossPrefab != null)
                {
                    AddFound(b.bossPrefab);
                    _bossNames.Add(b.bossPrefab.name);
                }
            }
        }

        private static void ScanForestSpawner()
        {
            // 森林地图预制体上的 ForestMapRhogogSpawner 持有 Rhogog / PF_WalkingTree 两个私有引用，
            // 它们不在常规刷怪表里，只能反射取出来。
            ForestMapRhogogSpawner[] spawners = Resources.FindObjectsOfTypeAll<ForestMapRhogogSpawner>();
            for (int i = 0; i < spawners.Length; i++)
            {
                ForestMapRhogogSpawner spawner = spawners[i];
                if (spawner == null)
                {
                    continue;
                }
                try
                {
                    const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                    FieldInfo rhogogField = typeof(ForestMapRhogogSpawner).GetField("rhogogPrefab", flags);
                    FieldInfo walkingField = typeof(ForestMapRhogogSpawner).GetField("walkingTreePrefab", flags);
                    GameObject rhogog = rhogogField != null ? rhogogField.GetValue(spawner) as GameObject : null;
                    GameObject walking = walkingField != null ? walkingField.GetValue(spawner) as GameObject : null;
                    if (rhogog != null)
                    {
                        AddFound(rhogog);
                        _bossNames.Add(rhogog.name);
                    }
                    if (walking != null)
                    {
                        AddFound(walking);
                        _bossNames.Add(walking.name);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[LMax的测试地图] 读取森林地图 Rhogog/WalkingTree 引用失败: " + e.Message);
                }
            }
        }

        private static void ScanLoadedEnemyPrefabs()
        {
            // 兜底：凡是已加载、不在任何场景里的预制体资产，只要带 Health + AIComponent 且带敌方标签，就纳入候选。
            GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
            for (int i = 0; i < all.Length; i++)
            {
                GameObject go = all[i];
                if (go == null || go.scene.IsValid() || string.IsNullOrEmpty(go.name))
                {
                    continue;
                }
                if (_foundPrefabs.ContainsKey(go.name) || _templates.ContainsKey(go.name))
                {
                    continue;
                }
                if (go.GetComponent<Health>() == null || go.GetComponent<AIComponent>() == null)
                {
                    continue;
                }
                string tag = GetTagSafe(go);
                if (tag == "Enemy" || tag == "EnemyChampion" || tag == "Boss")
                {
                    AddFound(go);
                    if (tag == "EnemyChampion" || tag == "Boss")
                    {
                        _bossNames.Add(go.name);
                    }
                }
            }
        }

        private static void AddFound(GameObject prefab)
        {
            if (prefab == null || string.IsNullOrEmpty(prefab.name))
            {
                return;
            }
            if (_templates.ContainsKey(prefab.name))
            {
                return;
            }
            if (!_foundPrefabs.ContainsKey(prefab.name))
            {
                _foundPrefabs[prefab.name] = prefab;
            }
        }

        private static void BuildTemplatesAndEntries()
        {
            foreach (KeyValuePair<string, GameObject> kv in _foundPrefabs)
            {
                string name = kv.Key;
                GameObject prefab = kv.Value;
                if (prefab == null || _templates.ContainsKey(name))
                {
                    continue;
                }
                try
                {
                    GameObject template = UnityEngine.Object.Instantiate(prefab);
                    template.name = name;
                    UnityEngine.Object.DontDestroyOnLoad(template);
                    template.SetActive(false);
                    _templates[name] = template;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[LMax的测试地图] 克隆怪物模板失败 " + name + ": " + e.Message);
                }
            }

            _entries.Clear();
            foreach (KeyValuePair<string, GameObject> kv in _templates)
            {
                string name = kv.Key;
                GameObject template = kv.Value;
                if (template == null)
                {
                    continue;
                }
                Health health = template.GetComponent<Health>();
                int maxHP = health != null ? health.maxHP : 0;
                bool isBoss = _bossNames.Contains(name)
                    || name.StartsWith("ShubNiggurath", StringComparison.Ordinal)
                    || name.StartsWith("Rhogog", StringComparison.Ordinal)
                    || name.StartsWith("PF_WalkingTree", StringComparison.Ordinal)
                    || name.StartsWith("PF_Reaper", StringComparison.Ordinal)
                    || name.StartsWith("PF_Yog", StringComparison.Ordinal)
                    || name.StartsWith("PF_HasturBoss", StringComparison.Ordinal)
                    || name.StartsWith("Shoggoth", StringComparison.Ordinal)
                    || maxHP >= 1000;
                int sortGroup = 2;
                if (name == "ShubNiggurath" || name == "Boomer" || name == "BigBoomer")
                {
                    sortGroup = 0; // 莎布发射自爆虫测试直接放最前面
                }
                else if (isBoss)
                {
                    sortGroup = 1;
                }
                string chinese;
                string display = _chineseNames.TryGetValue(name, out chinese)
                    ? chinese + " " + name
                    : name;
                _entries.Add(new TestMonsterInfo
                {
                    PrefabName = name,
                    DisplayName = display,
                    Template = template,
                    MaxHP = Mathf.Max(1, maxHP),
                    IsBoss = isBoss,
                    SortGroup = sortGroup,
                });
            }
            _entries.Sort((a, b) =>
            {
                int c = a.SortGroup.CompareTo(b.SortGroup);
                if (c != 0)
                {
                    return c;
                }
                return string.CompareOrdinal(a.PrefabName, b.PrefabName);
            });
        }

        internal static TestMonsterInfo Find(string prefabName)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                if (_entries[i].PrefabName == prefabName)
                {
                    return _entries[i];
                }
            }
            return null;
        }

        private static string GetTagSafe(GameObject go)
        {
            try
            {
                return go.tag;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }
    }
}