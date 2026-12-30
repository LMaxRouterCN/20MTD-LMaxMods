using System;
using System.Collections.Generic;
using flanne;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 脑怪预制体目录：把原版 BrainMonster 预制体从已加载的 MapData（森林系地图的刷怪表）里找出来，
    // 复制成一个跨场景常驻的隐藏模板，供 ObjectPooler 每局重新建池时克隆。
    //
    // 为什么需要这层：
    //   - Endless_Forest 原版刷怪表本身就引用 BrainMonster，但对象池要等 HordeSpawner 初始化后才有；
    //   - 预制体资产在 sharedassets0.assets 里，没有走 Resources 目录，不能在运行时按名字直接 Resources.Load；
    //   - 但主菜单的地图选择界面持有所有 MapData，其中森林系地图的 spawnSessions 引用了 BrainMonster，
    //     所以扫描已加载的 MapData 就能拿到原版预制体引用，不需要自己复制美术资源或重造敌人逻辑。
    internal static class BrainPrefabCatalog
    {
        // 原版预制体 / 对象池里使用的名字（只作匹配和池 key，原版对象池字典的 key 就是 prefab.name）
        internal const string PrefabName = "BrainMonster";
        internal const string PoolKey = PrefabName;

        // 常驻隐藏模板：DontDestroyOnLoad + 永不激活，保证跨场景不随资产卸载丢失
        private static GameObject _template;
        // 模板上读出来的原版基础生命值（BrainMonster 序列化为 24），只读一次
        private static int _baseHealth = 24;

        internal static bool HasTemplate => _template != null;

        internal static GameObject Template => _template;

        internal static int BaseHealth => _baseHealth;

        /// <summary>
        /// 尝试从当前已加载的资产中找到原版脑怪预制体并生成常驻模板。
        /// 主菜单加载地图选择界面后就能成功；找不到时返回 false，由调用方低频重试。
        /// </summary>
        internal static bool TryAcquire()
        {
            if (_template != null)
            {
                return true;
            }

            GameObject prefab = FindPrefabAmongLoadedMaps();
            if (prefab == null)
            {
                prefab = FindLoadedPrefabAsset();
            }
            if (prefab == null)
            {
                return false;
            }

            try
            {
                // 立即克隆一份并转为 DontDestroyOnLoad 的隐藏模板：
                // 只实例化到隐藏这一步，同帧 SetActive(false)，不会执行 Start / 注册 AI，也不会跑任何逻辑。
                GameObject template = UnityEngine.Object.Instantiate(prefab);
                template.name = "LMaxBrainSpawnTemplate";
                UnityEngine.Object.DontDestroyOnLoad(template);
                template.SetActive(false);

                Health health = template.GetComponent<Health>();
                if (health != null && health.maxHP > 0)
                {
                    _baseHealth = health.maxHP;
                }
                _template = template;
                Debug.Log("[LMax的怪物和出怪] 已取得原版 " + PrefabName + " 预制体并建立常驻模板，基础生命值=" + _baseHealth);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 建立脑怪模板失败: " + e);
                return false;
            }
        }

        // 遍历已加载的 MapData：只要任意地图的普通 / 无尽刷怪表里引用了 BrainMonster 即可。
        // 不写死具体地图或下标，避免以后地图表顺序变化导致失效。
        private static GameObject FindPrefabAmongLoadedMaps()
        {
            MapData[] maps = Resources.FindObjectsOfTypeAll<MapData>();
            for (int i = 0; i < maps.Length; i++)
            {
                MapData map = maps[i];
                if (map == null)
                {
                    continue;
                }
                GameObject found = FindInSessions(map.spawnSessions);
                if (found != null)
                {
                    return found;
                }
                found = FindInSessions(map.endlessSpawnSessions);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        private static GameObject FindInSessions(List<SpawnSession> sessions)
        {
            if (sessions == null)
            {
                return null;
            }
            for (int i = 0; i < sessions.Count; i++)
            {
                SpawnSession session = sessions[i];
                if (session != null && session.monsterPrefab != null && session.monsterPrefab.name == PrefabName)
                {
                    return session.monsterPrefab;
                }
            }
            return null;
        }

        // 兜底：如果某个场景已经把预制体资产本身载入内存，按精确名字找（场景里的实例名会带 (Clone)，不会误拿）
        private static GameObject FindLoadedPrefabAsset()
        {
            GameObject[] objects = Resources.FindObjectsOfTypeAll<GameObject>();
            for (int i = 0; i < objects.Length; i++)
            {
                GameObject go = objects[i];
                if (go != null && go.name == PrefabName)
                {
                    return go;
                }
            }
            return null;
        }
    }
}