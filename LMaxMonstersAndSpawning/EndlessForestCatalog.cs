using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.PerkSystem;
using flanne.PerkSystem.Actions;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 森林·无尽扩展用到的原版预制体 / 出怪表快照目录。
    //
    // 关键点：南瓜田、神殿等源地图的 MapData 和预制体只在主菜单的地图选择界面加载；
    // 进入游戏场景后它们可能已被卸载。因此本目录在常驻导演的预热阶段（主菜单时）就把
    // 需要的预制体克隆成 DontDestroyOnLoad 的隐藏模板，并把源地图出怪表复制成纯数据快照。
    internal sealed class SourceSessionEntry
    {
        internal SpawnSession Session;
        internal float SourceTimeLimit;
    }

    internal static class EndlessForestCatalog
    {
        // 需要从南瓜田 / 神殿补进森林·无尽的 6 种普通怪
        internal static readonly string[] MissingMonsterPrefabNames =
        {
            "PF_PumpkinMonster",
            "PF_GhostMonster",
            "PF_EyeBat",
            "PF_WitchMonster",
            "PF_SquidMonster",
            "PF_Cultist",
        };

        // 需要常驻模板的核心预制体：6 种缺失普通怪 + 巨型自爆虫 + 3 个特殊 Boss + 罗戈格 + 行走的树
        internal static readonly string[] CorePrefabNames =
        {
            "PF_PumpkinMonster",
            "PF_GhostMonster",
            "PF_EyeBat",
            "PF_WitchMonster",
            "PF_SquidMonster",
            "PF_Cultist",
            "BigBoomer",
            "PF_Reaper",
            "PF_Yog",
            "PF_HasturBoss",
            "Rhogog",
            "PF_WalkingTree",
        };

        private static readonly Dictionary<string, GameObject> Templates =
            new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static readonly Dictionary<string, float> BaseSpecialCooldowns =
            new Dictionary<string, float>(StringComparer.Ordinal);
        private static readonly Dictionary<string, int> BossBaseHP =
            new Dictionary<string, int>(StringComparer.Ordinal);
        private static readonly HashSet<string> CapturedSourceMaps =
            new HashSet<string>(StringComparer.Ordinal);
        private static readonly HashSet<string> WarnedMissing =
            new HashSet<string>(StringComparer.Ordinal);

        private static readonly List<SourceSessionEntry> MissingSessions =
            new List<SourceSessionEntry>();
        private static bool _missingSessionsCaptured;

        private static GameObject _sporeFlowerTemplate;
        private static float _nextSporeAcquireRealtime;
        private static int _bigBoomerHP = 20000;
        private static bool _loggedCoreReady;
        private static float _nextWarmupDiagTime;
        private static int _lastWarmupDiagHash;

        static EndlessForestCatalog()
        {
            // 原版 BossSpawn 表里的基准血量兜底（预制体自身 Health 值被 BossSpawner 覆盖，例如 PF_HasturBoss 预制体只有 2500）。
            // 预热阶段如果扫描到了对应 MapData 的 bossSpawns，会以源表 maxHP 覆盖；这里保证极端情况下不拿到错误的小血量。
            BossBaseHP["PF_Reaper"] = 35000;
            BossBaseHP["PF_Yog"] = 10000;
            BossBaseHP["PF_HasturBoss"] = 30000;
        }

        internal static bool HasTemplate(string prefabName)
        {
            GameObject go;
            return Templates.TryGetValue(prefabName, out go) && go != null;
        }

        internal static GameObject GetTemplate(string prefabName)
        {
            GameObject go;
            if (Templates.TryGetValue(prefabName, out go) && go != null)
            {
                return go;
            }
            return null;
        }

        internal static IReadOnlyList<SourceSessionEntry> GetMissingSessionEntries()
        {
            // 保持只读视图；调用方只克隆，不直接修改快照
            return MissingSessions;
        }

        internal static int GetBigBoomerHP()
        {
            return Mathf.Max(1, _bigBoomerHP);
        }

        internal static float GetBaseSpecialCooldown(string prefabName)
        {
            float v;
            if (BaseSpecialCooldowns.TryGetValue(prefabName, out v) && v > 0f)
            {
                return v;
            }
            GameObject template = GetTemplate(prefabName);
            if (template != null)
            {
                AIComponent ai = template.GetComponent<AIComponent>();
                if (ai != null && ai.specialCooldown > 0f)
                {
                    BaseSpecialCooldowns[prefabName] = ai.specialCooldown;
                    return ai.specialCooldown;
                }
            }
            return 1f;
        }

        internal static int GetBossBaseHP(string prefabName)
        {
            int hp;
            if (BossBaseHP.TryGetValue(prefabName, out hp) && hp > 0)
            {
                return hp;
            }
            GameObject template = GetTemplate(prefabName);
            if (template != null)
            {
                Health h = template.GetComponent<Health>();
                if (h != null && h.maxHP > 0)
                {
                    return h.maxHP;
                }
            }
            return 1;
        }

        // 寻找 / 建立孢子花模板；只在需要发奖励时（罗戈格死亡）调用，找不到时返回 null 由调用方下次重试
        internal static GameObject GetSporeFlowerTemplate()
        {
            if (_sporeFlowerTemplate != null)
            {
                return _sporeFlowerTemplate;
            }
            TryAcquireSporeFlowerTemplate();
            return _sporeFlowerTemplate;
        }

        // 预热入口：主菜单与游戏内都可以反复调用，低频（由调用方节流）且成本低
        internal static bool TryAcquireCore()
        {
            try
            {
                ScanLoadedMaps();
                ScanForestMapSpawner();
                ScanExactLoadedPrefabs();

                // 源地图快照至少捕获 2 张（南瓜田 + 神殿）且 12 个核心模板齐全才算预热完成
                bool allTemplates = true;
                for (int i = 0; i < CorePrefabNames.Length; i++)
                {
                    if (!HasTemplate(CorePrefabNames[i]))
                    {
                        allTemplates = false;
                        break;
                    }
                }
                _missingSessionsCaptured = CapturedSourceMaps.Count >= 2 && MissingSessions.Count > 0;
                bool ready = allTemplates && _missingSessionsCaptured;
                if (ready && !_loggedCoreReady)
                {
                    _loggedCoreReady = true;
                    Debug.Log("[LMax的怪物和出怪] 森林·无尽扩展核心预制体与源地图出怪表快照已就绪（缺失普通怪="
                        + MissingSessions.Count + " 条，核心模板=" + CorePrefabNames.Length + " 个）");
                }
                else if (!ready && Time.unscaledTime >= _nextWarmupDiagTime)
                {
                    // 预热诊断：每 5 秒最多打印一次，状态变化才输出，避免日志刷屏
                    _nextWarmupDiagTime = Time.unscaledTime + 5f;
                    int loadedMaps = Resources.FindObjectsOfTypeAll<MapData>().Length;
                    List<string> missing = new List<string>();
                    for (int i = 0; i < CorePrefabNames.Length; i++)
                    {
                        if (!HasTemplate(CorePrefabNames[i]))
                        {
                            missing.Add(CorePrefabNames[i]);
                        }
                    }
                    string missingText = missing.Count == 0 ? "无" : string.Join(",", missing.ToArray());
                    string diag = loadedMaps + "|" + CapturedSourceMaps.Count + "|" + MissingSessions.Count + "|" + missingText;
                    int hash = diag.GetHashCode();
                    if (hash != _lastWarmupDiagHash)
                    {
                        _lastWarmupDiagHash = hash;
                        Debug.Log("[LMax的怪物和出怪] 预热等待中：已加载MapData=" + loadedMaps
                            + "，已捕获源地图=" + CapturedSourceMaps.Count
                            + "，缺失怪会话=" + MissingSessions.Count
                            + "，缺模板=" + missingText);
                    }
                }
                return ready;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 预热扩展预制体失败: " + e);
                return false;
            }
        }

        private static void ScanLoadedMaps()
        {
            MapData[] maps = Resources.FindObjectsOfTypeAll<MapData>();
            for (int i = 0; i < maps.Length; i++)
            {
                MapData map = maps[i];
                if (map == null)
                {
                    continue;
                }

                string mapKey = !string.IsNullOrEmpty(map.name) ? map.name : (map.mapPrefab != null ? map.mapPrefab.name : "?");
                bool isPumpkin = (map.mapPrefab != null && map.mapPrefab.name == "PF_PumpkinMap") || mapKey == "20M_PumpkinPatch";
                bool isTemple = (map.mapPrefab != null && map.mapPrefab.name == "PF_TempleMap") || mapKey == "20M_Temple";

                // 先扫描刷怪表与 Boss 表里的核心预制体
                ScanSessionTemplates(map.spawnSessions);
                ScanSessionTemplates(map.endlessSpawnSessions);
                ScanBossTemplates(map.bossSpawns);
                ScanBossTemplates(map.endlessBossSpawn);

                // 记录无尽原版 BigBoomer 的 HP（犹格随从使用同一规格）
                if (map.endless && map.endlessSpawnSessions != null)
                {
                    for (int j = 0; j < map.endlessSpawnSessions.Count; j++)
                    {
                        SpawnSession s = map.endlessSpawnSessions[j];
                        if (s != null && s.monsterPrefab != null && s.monsterPrefab.name == "BigBoomer" && s.HP > 0)
                        {
                            _bigBoomerHP = s.HP;
                        }
                    }
                }

                // 捕获源地图（南瓜田 / 神殿）的缺失普通怪出怪表
                if ((isPumpkin || isTemple) && map.spawnSessions != null && !CapturedSourceMaps.Contains(mapKey))
                {
                    float sourceLimit = map.timeLimit > 0f ? map.timeLimit : 1200f;
                    for (int j = 0; j < map.spawnSessions.Count; j++)
                    {
                        SpawnSession s = map.spawnSessions[j];
                        if (s == null || s.monsterPrefab == null || !IsMissingMonsterName(s.monsterPrefab.name))
                        {
                            continue;
                        }
                        GameObject template = EnsureTemplate(s.monsterPrefab);
                        SpawnSession clone = CloneSession(s);
                        if (template != null)
                        {
                            clone.monsterPrefab = template;
                        }
                        MissingSessions.Add(new SourceSessionEntry
                        {
                            Session = clone,
                            SourceTimeLimit = sourceLimit,
                        });
                    }
                    CapturedSourceMaps.Add(mapKey);
                }
            }
        }

        private static bool IsMissingMonsterName(string name)
        {
            for (int i = 0; i < MissingMonsterPrefabNames.Length; i++)
            {
                if (name == MissingMonsterPrefabNames[i])
                {
                    return true;
                }
            }
            return false;
        }

        private static void ScanSessionTemplates(List<SpawnSession> sessions)
        {
            if (sessions == null)
            {
                return;
            }
            for (int i = 0; i < sessions.Count; i++)
            {
                SpawnSession s = sessions[i];
                if (s == null || s.monsterPrefab == null)
                {
                    continue;
                }
                string name = s.monsterPrefab.name;
                if (IsCorePrefabName(name) && !HasTemplate(name))
                {
                    EnsureTemplate(s.monsterPrefab);
                }
            }
        }

        private static void ScanBossTemplates(List<BossSpawn> bosses)
        {
            if (bosses == null)
            {
                return;
            }
            for (int i = 0; i < bosses.Count; i++)
            {
                BossSpawn b = bosses[i];
                if (b == null || b.bossPrefab == null)
                {
                    continue;
                }
                string name = b.bossPrefab.name;
                if (name == "PF_Reaper" || name == "PF_Yog" || name == "PF_HasturBoss")
                {
                    // BossSpawner 会用 BossSpawn.maxHP 覆盖预制体血量（例如 PF_Yog 是 10000 而非预制体默认值）
                    if (b.maxHP > 0)
                    {
                        BossBaseHP[name] = b.maxHP;
                    }
                    if (!HasTemplate(name))
                    {
                        EnsureTemplate(b.bossPrefab);
                    }
                }
            }
        }

        private static void ScanForestMapSpawner()
        {
            // 森林地图预制体上的 ForestMapRhogogSpawner 持有 Rhogog / PF_WalkingTree 两个私有引用
            if (HasTemplate("Rhogog") && HasTemplate("PF_WalkingTree"))
            {
                return;
            }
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
                    if (rhogog != null && !HasTemplate(rhogog.name))
                    {
                        EnsureTemplate(rhogog);
                    }
                    if (walking != null && !HasTemplate(walking.name))
                    {
                        EnsureTemplate(walking);
                    }
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[LMax的怪物和出怪] 读取 ForestMapRhogogSpawner 预制体引用失败: " + e.Message);
                }
            }
        }

        private static void ScanExactLoadedPrefabs()
        {
            // 兜底：如果某个核心预制体已经作为资产加载进内存，按精确名找（只取 prefab 资产，不取场景实例）
            if (AllCoreTemplatesPresent())
            {
                return;
            }
            GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
            for (int i = 0; i < all.Length; i++)
            {
                GameObject go = all[i];
                if (go == null || !IsCorePrefabName(go.name) || HasTemplate(go.name))
                {
                    continue;
                }
                if (go.scene.IsValid())
                {
                    continue;
                }
                EnsureTemplate(go);
            }
        }

        private static bool AllCoreTemplatesPresent()
        {
            for (int i = 0; i < CorePrefabNames.Length; i++)
            {
                if (!HasTemplate(CorePrefabNames[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool IsCorePrefabName(string name)
        {
            for (int i = 0; i < CorePrefabNames.Length; i++)
            {
                if (name == CorePrefabNames[i])
                {
                    return true;
                }
            }
            return false;
        }

        private static GameObject EnsureTemplate(GameObject prefab)
        {
            if (prefab == null)
            {
                return null;
            }
            string name = prefab.name;
            GameObject existing = GetTemplate(name);
            if (existing != null)
            {
                return existing;
            }
            try
            {
                GameObject template = UnityEngine.Object.Instantiate(prefab);
                // 保持原版名字：对象池克隆出来的实例名会是 "PF_HasturBoss(Clone)" 等，
                // 后续按名字前缀识别 Boss / 树时不会失效。
                template.name = name;
                UnityEngine.Object.DontDestroyOnLoad(template);
                template.SetActive(false);
                Templates[name] = template;

                AIComponent ai = template.GetComponent<AIComponent>();
                if (ai != null && ai.specialCooldown > 0f)
                {
                    BaseSpecialCooldowns[name] = ai.specialCooldown;
                }
                Health h = template.GetComponent<Health>();
                if (h != null && h.maxHP > 0 && !BossBaseHP.ContainsKey(name))
                {
                    BossBaseHP[name] = h.maxHP;
                }
                return template;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 创建模板失败 " + name + ": " + e.Message);
                return null;
            }
        }

        // 供 EndlessTreeSystem 在进入游戏后把场景中的第一棵静态树克隆成常驻模板（场景树资产不一定能按名字找到 prefab）
        internal static GameObject RegisterTemplateFromInstance(string prefabName, GameObject instance)
        {
            if (instance == null)
            {
                return GetTemplate(prefabName);
            }
            GameObject existing = GetTemplate(prefabName);
            if (existing != null)
            {
                return existing;
            }
            try
            {
                GameObject template = UnityEngine.Object.Instantiate(instance);
                template.name = prefabName;
                template.transform.position = Vector3.zero;
                template.transform.rotation = Quaternion.identity;
                UnityEngine.Object.DontDestroyOnLoad(template);
                template.SetActive(false);
                Templates[prefabName] = template;
                AIComponent ai = template.GetComponent<AIComponent>();
                if (ai != null && ai.specialCooldown > 0f)
                {
                    BaseSpecialCooldowns[prefabName] = ai.specialCooldown;
                }
                Health h = template.GetComponent<Health>();
                if (h != null && h.maxHP > 0 && !BossBaseHP.ContainsKey(prefabName))
                {
                    BossBaseHP[prefabName] = h.maxHP;
                }
                return template;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 克隆场景实例为模板失败 " + prefabName + ": " + e.Message);
                return null;
            }
        }

        private static void TryAcquireSporeFlowerTemplate()
        {
            if (_sporeFlowerTemplate != null)
            {
                return;
            }
            // 失败时隔 2 秒再扫，避免每帧扫描全部已加载对象
            if (Time.unscaledTime < _nextSporeAcquireRealtime)
            {
                return;
            }
            _nextSporeAcquireRealtime = Time.unscaledTime + 2f;
            try
            {
                // 1) 直接找已加载的 SporeFlower 组件（主菜单升级池 / 游戏内可能加载过）
                SporeFlower[] flowers = Resources.FindObjectsOfTypeAll<SporeFlower>();
                for (int i = 0; i < flowers.Length; i++)
                {
                    SporeFlower f = flowers[i];
                    if (f == null || f.gameObject == null)
                    {
                        continue;
                    }
                    if (f.gameObject.scene.IsValid())
                    {
                        continue; // 跳过场景里已经挂着的实例
                    }
                    _sporeFlowerTemplate = EnsureNamedTemplate(f.gameObject, f.gameObject.name);
                    if (_sporeFlowerTemplate != null)
                    {
                        return;
                    }
                }

                // 2) 扫描已加载的 Powerup 资产：孢子花升级通过 PerkEffect.action = AttachPrefabToPlayerAction 挂到玩家身上。
                //    注意 AttachPrefabToPlayerAction 是普通可序列化类（不是 UnityEngine.Object），不能 FindObjectsOfTypeAll，
                //    只能通过已加载的 Powerup 实例反射它的 effects / stackedEffects -> action.prefab。
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
                FieldInfo effectsField = typeof(Powerup).GetField("effects", flags);
                FieldInfo stackedField = typeof(Powerup).GetField("stackedEffects", flags);
                FieldInfo actionField = typeof(PerkEffect).GetField("action", flags);
                FieldInfo prefabField = typeof(AttachPrefabToPlayerAction).GetField("prefab", flags);
                Powerup[] powerups = Resources.FindObjectsOfTypeAll<Powerup>();
                for (int i = 0; i < powerups.Length; i++)
                {
                    Powerup powerup = powerups[i];
                    if (powerup == null)
                    {
                        continue;
                    }
                    if (TryExtractSporeFlowerFromEffects(effectsField, stackedField, actionField, prefabField, powerup))
                    {
                        return;
                    }
                }

                // 3) 兜底：按 prefab 资产精确名找
                GameObject[] all = Resources.FindObjectsOfTypeAll<GameObject>();
                for (int i = 0; i < all.Length; i++)
                {
                    GameObject go = all[i];
                    if (go != null && go.name == "PF_SporeFlower" && !go.scene.IsValid())
                    {
                        _sporeFlowerTemplate = EnsureNamedTemplate(go, go.name);
                        if (_sporeFlowerTemplate != null)
                        {
                            return;
                        }
                    }
                }

                WarnMissingOnce("PF_SporeFlower");
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 查找 PF_SporeFlower 模板失败: " + e.Message);
            }
        }

        // 从一个 Powerup 的 effects / stackedEffects 中找挂载 PF_SporeFlower 的 AttachPrefabToPlayerAction
        private static bool TryExtractSporeFlowerFromEffects(FieldInfo effectsField, FieldInfo stackedField,
            FieldInfo actionField, FieldInfo prefabField, Powerup powerup)
        {
            if (actionField == null || prefabField == null)
            {
                return false;
            }
            for (int pass = 0; pass < 2; pass++)
            {
                FieldInfo listField = pass == 0 ? effectsField : stackedField;
                if (listField == null)
                {
                    continue;
                }
                Array effects = listField.GetValue(powerup) as Array;
                if (effects == null)
                {
                    continue;
                }
                for (int i = 0; i < effects.Length; i++)
                {
                    PerkEffect effect = effects.GetValue(i) as PerkEffect;
                    if (effect == null)
                    {
                        continue;
                    }
                    AttachPrefabToPlayerAction attach = actionField.GetValue(effect) as AttachPrefabToPlayerAction;
                    if (attach == null)
                    {
                        continue;
                    }
                    GameObject prefab = prefabField.GetValue(attach) as GameObject;
                    if (prefab != null && prefab.name.IndexOf("SporeFlower", StringComparison.Ordinal) >= 0)
                    {
                        _sporeFlowerTemplate = EnsureNamedTemplate(prefab, prefab.name);
                        if (_sporeFlowerTemplate != null)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        private static GameObject EnsureNamedTemplate(GameObject prefab, string templateName)
        {
            if (prefab == null)
            {
                return null;
            }
            GameObject existing = GetTemplate(templateName);
            if (existing != null)
            {
                return existing;
            }
            try
            {
                GameObject template = UnityEngine.Object.Instantiate(prefab);
                template.name = templateName;
                UnityEngine.Object.DontDestroyOnLoad(template);
                template.SetActive(false);
                Templates[templateName] = template;
                return template;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 创建命名模板失败 " + templateName + ": " + e.Message);
                return null;
            }
        }

        internal static void WarnMissingOnce(string key)
        {
            if (WarnedMissing.Add(key))
            {
                Debug.LogWarning("[LMax的怪物和出怪] 尚未取得模板: " + key + "（稍后低频重试）");
            }
        }

        internal static SpawnSession CloneSession(SpawnSession src)
        {
            if (src == null)
            {
                return null;
            }
            return new SpawnSession
            {
                monsterPrefab = src.monsterPrefab,
                HP = src.HP,
                maximum = src.maximum,
                numPerSpawn = src.numPerSpawn,
                spawnCooldown = src.spawnCooldown,
                startTime = src.startTime,
                duration = src.duration,
                isElite = src.isElite,
                timer = 0f,
            };
        }
    }
}