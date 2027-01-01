using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using HarmonyLib;
using UnityEngine;

namespace LMaxLanCoop
{
    // 0.8.3：多人普通怪刷怪区。
    // 背景：原版 HordeSpawner 只围绕地图里绑定的房主 playerTransform 刷普通怪，房客跑远后周围没有怪。
    // 设计：
    // - 仍然只有主机运行 HordeSpawner（房客本地刷怪保持禁用），主机按“每个存活玩家锚点”分别结算原版刷怪时段；
    // - 房主锚点固定保留，再加入所有已进入战斗且存活的真人房客代理体，每个锚点都按原版公式在自己的位置周围出怪；
    // - 每个锚点的在场上限独立计算：统计该锚点附近半径内的同池标签活跃怪物，达到 SpawnSession.maximum 就跳过该锚点，
    //   彼此远离时各自维持原版单人密度，靠近时自然共享同一片区域；
    // - BossSpawner 以及 LMaxMonstersAndSpawning 的 Boss / 环境导演不在本文件改动范围，继续以房主位置为准。
    internal sealed partial class CoopSession
    {
        // 收集主机侧普通怪刷怪锚点：房主本人保持原版一条；再追加所有已进入战斗且存活的真人房客代理体。
        // 人机（IsBot）不单独占刷怪区，避免主机本地人机远离时额外扩大普通怪总量。
        internal int CollectHordeSpawnAnchors(List<Transform> anchors)
        {
            if (anchors == null || !IsHostActive) return 0;
            PlayerController hostPlayer = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (hostPlayer != null) anchors.Add(hostPlayer.transform);
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m == null || m.IsHost || m.IsBot || !m.InBattleConnected || m.EndPoint == null) continue;
                if (m.LifeState != CoopLifeState.Alive || m.Avatar == null) continue;
                anchors.Add(m.Avatar.transform);
            }
            return anchors.Count;
        }
    }

    // 替换 HordeSpawner.Update：仅当房主战斗中且开启房客刷怪区、并且场上确实有至少一个存活房客锚点时接管；
    // 只有房主自己时交回原版 Update，保证单人/单人开房行为完全不变。
    [HarmonyPatch(typeof(HordeSpawner), "Update")]
    internal static class HordeSpawner_Update_SpawnZones_Patch
    {
        // 原版 HordeSpawner 的私有成员：通过反射复用原版 Spawn 方法本身，避免重写一份刷怪参数/对象池逻辑。
        private static readonly FieldInfo ActiveSpawnersField =
            typeof(HordeSpawner).GetField("activeSpawners", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PlayerTransformField =
            typeof(HordeSpawner).GetField("playerTransform", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo SpawnRadiusField =
            typeof(HordeSpawner).GetField("spawnRadius", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo SpawnMethod =
            typeof(HordeSpawner).GetMethod("Spawn", BindingFlags.Instance | BindingFlags.NonPublic);

        // 复用锚点列表，避免每个 HordeSpawner 每帧分配
        private static readonly List<Transform> s_anchors = new List<Transform>(8);
        private static int s_errorLogCount;

        private static bool Prefix(HordeSpawner __instance)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsHostActive || !LanCoopPlugin.ClientSpawnZones) return true;
            if (__instance == null || ActiveSpawnersField == null || PlayerTransformField == null
                || SpawnRadiusField == null || SpawnMethod == null) return true;
            try
            {
                s_anchors.Clear();
                int anchorCount = s.CollectHordeSpawnAnchors(s_anchors);
                // 只有房主锚点（没有存活房客）：交回原版 Update，逐行保持原版行为
                if (anchorCount <= 1) return true;
                RunMultiAnchorUpdate(__instance, s_anchors);
                return false;
            }
            catch (Exception ex)
            {
                if (s_errorLogCount < 4)
                {
                    s_errorLogCount++;
                    Exception root = ex is TargetInvocationException && ex.InnerException != null ? ex.InnerException : ex;
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][SpawnZone] 多刷怪区 Update 失败，本帧交回原版: " + root.Message);
                }
                return true;
            }
        }

        // 按原版 HordeSpawner.Update 的节拍推进每个活跃 SpawnSession：
        // 每个时段到点后依次为每个锚点检查该锚点附近的在场数量，未达上限就在该锚点周围刷一份原版数量。
        private static void RunMultiAnchorUpdate(HordeSpawner horde, List<Transform> anchors)
        {
            List<SpawnSession> sessions = ActiveSpawnersField.GetValue(horde) as List<SpawnSession>;
            if (sessions == null || sessions.Count == 0) return;
            ObjectPooler pooler = ObjectPooler.SharedInstance;
            if (pooler == null) return;

            float dt = Time.deltaTime;
            float spawnRadius = 10f;
            try { spawnRadius = Convert.ToSingle(SpawnRadiusField.GetValue(horde)); }
            catch { }
            if (float.IsNaN(spawnRadius) || float.IsInfinity(spawnRadius) || spawnRadius <= 0f) spawnRadius = 10f;
            // 每个刷怪区的在场数量统计半径按原版刷怪半径缩放；可在配置里调整
            float countRadius = Mathf.Max(1f, spawnRadius * Mathf.Max(1f, LanCoopPlugin.SpawnZoneCountRadiusMultiplier));

            for (int i = 0; i < sessions.Count; i++)
            {
                SpawnSession session = sessions[i];
                if (session == null || session.monsterPrefab == null) continue;
                session.timer -= dt;
                if (session.timer >= 0f) continue;

                string tag = session.monsterPrefab.name;
                int num = Mathf.FloorToInt((float)session.numPerSpawn * horde.spawnRateMulitplier);
                if (num > 0 && !string.IsNullOrEmpty(tag))
                {
                    for (int a = 0; a < anchors.Count; a++)
                    {
                        Transform anchor = anchors[a];
                        if (anchor == null) continue;
                        int activeNear = CountActiveNear(pooler, tag, anchor.position, countRadius);
                        if (activeNear >= session.maximum) continue;
                        for (int j = 0; j < num; j++)
                        {
                            SpawnAtAnchor(horde, anchor, tag, session.HP, session.isElite);
                        }
                    }
                }
                session.timer += session.spawnCooldown;
            }
        }

        // 统计锚点附近半径内、同一对象池标签的活跃怪物数量；池里还没有该标签时视为 0。
        private static int CountActiveNear(ObjectPooler pooler, string tag, Vector3 center, float radius)
        {
            List<GameObject> list;
            if (pooler == null || pooler.pooledObjectsDictionary == null
                || !pooler.pooledObjectsDictionary.TryGetValue(tag, out list) || list == null) return 0;
            float r2 = radius * radius;
            int count = 0;
            for (int i = 0; i < list.Count; i++)
            {
                GameObject go = list[i];
                if (go == null || !go.activeInHierarchy) continue;
                Vector3 p = go.transform.position;
                float dx = p.x - center.x;
                float dy = p.y - center.y;
                if (dx * dx + dy * dy <= r2) count++;
            }
            return count;
        }

        // 复用原版 HordeSpawner.Spawn(string tag, int HP, bool isElite)：临时把 playerTransform 指向目标锚点，
        // 让原版自己在锚点周围随机落点并套用精英/血量/对象池逻辑，调用完立即还原，避免污染其他调用。
        private static void SpawnAtAnchor(HordeSpawner horde, Transform anchor, string tag, int hp, bool isElite)
        {
            Transform prev = PlayerTransformField.GetValue(horde) as Transform;
            if (ReferenceEquals(prev, anchor))
            {
                SpawnMethod.Invoke(horde, new object[] { tag, hp, isElite });
                return;
            }
            try
            {
                PlayerTransformField.SetValue(horde, anchor);
                SpawnMethod.Invoke(horde, new object[] { tag, hp, isElite });
            }
            finally
            {
                try { PlayerTransformField.SetValue(horde, prev); }
                catch { }
            }
        }
    }
}
