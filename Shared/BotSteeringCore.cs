using System.Collections.Generic;
using UnityEngine;

namespace LMaxBotCore
{
    // 走位求解器的纯数据输入：不依赖任何 Unity 组件引用，方便 LMaxAutoGame 与 LMaxLanCoop 人机共用同一套求解逻辑。
    internal struct BotEnemyInfo
    {
        public Vector2 Position; // 敌人碰撞体中心
        public Vector2 Velocity; // 敌人移动速度（取不到时为 zero）
        public float Radius;     // 敌人碰撞半径
    }

    internal struct BotProjectileInfo
    {
        public Vector2 Position;
        public Vector2 Velocity; // zero 表示静止危险区
        public float Radius;
    }

    internal struct BotObstacleInfo
    {
        public Vector2 Position;
        public float Radius;
    }

    internal struct BotHazardInfo
    {
        public Vector2 Position;
        public float Radius;
        public float Weight;
    }

    // 全部可调参数快照：由调用方（AutoGameSettings / 联机配置）填充，求解器本体不读任何静态配置。
    internal struct BotSteeringParams
    {
        public float BodyRadius;
        public float EnemyAvoidPadding;
        public float EnemyAvoidStrength;
        public float EnemyPredictionTime;
        public float OrbitDistance;
        public float OrbitStrength;
        public float StandoffStrength;
        public float ApproachStrength;
        public float PreferredRange;
        public float RangeHysteresis;
        public float EnemyDensityRadius;
        public float EnemyDensityStrength;
        public float ProjectileAvoidRadius;
        public float ProjectileClearance;
        public float ProjectileAvoidStrength;
        public float ObstacleClearance;
        public float ObstacleAvoidPadding;
        public float ObstacleAvoidStrength;
        public float HazardClearance;
        public float HazardAvoidStrength;
        public float PickupSeekRadius;
        public float PickupWeight;
        public float PickupMaxDanger;
        public float LeashRadius;
        public float LeashReturnRange;
        public float LeashStrength;
        // 救援模式参数（仅联机人机使用；AutoGame 传 false 时这些字段被忽略）
        public float RescueAttractStrength;
        public float RescueHoldRadius;
        public float RescueEnemyAvoidScale;
        public float RescueEnemyHardPadding;
    }

    // 纯函数走位求解器：输入敌人、弹幕、树木等障碍、爆炸危险区与当前目标，输出归一化的移动方向。
    // 分层结构：
    //   1. 战术意图（move）：敌人体表规避、稀疏区移动、理想射程带（太近后撤/太远接近）、切向绕行、安全时捡经验、缰绳；
    //   2. 硬安全（safety）：贴脸敌人、敌方弹幕、静止危险区、树木障碍、爆炸/范围伤害预警，任何模式都不能忽略；
    //   3. 救援模式：关闭稀疏/绕行/射程带，只保留硬安全 + 朝倒地队友的强吸引；已到施救半径内则只保留硬安全，站定施救。
    internal static class BotSteering
    {
        internal static Vector2 Solve(List<BotEnemyInfo> enemies, List<BotProjectileInfo> projectiles,
            List<BotObstacleInfo> obstacles, List<BotHazardInfo> hazards,
            Vector2 playerPos, Vector2 anchor, bool hasPickup, Vector2 pickupPos,
            bool rescueActive, Vector2 rescuePos, int orbitSign, BotSteeringParams p)
        {
            Vector2 move = Vector2.zero;   // 战术移动意图
            Vector2 safety = Vector2.zero; // 硬安全回避
            float danger = 0f;             // 0~1，用于决定是否分心捡经验球与调试
            float bodyRadius = Mathf.Max(0.05f, p.BodyRadius);
            int sign = orbitSign >= 0 ? 1 : -1;

            int nearestIndex = -1;
            float nearestSurface = float.PositiveInfinity;
            Vector2 nearestCenter = Vector2.zero;
            Vector2 nearestAway = Vector2.zero;

            // ---------- 1. 敌人规避 / 最近目标 ----------
            if (enemies != null)
            {
                float padding = Mathf.Max(0.05f, p.EnemyAvoidPadding);
                float prediction = Mathf.Max(0f, p.EnemyPredictionTime);
                float softScale = rescueActive ? 0f : 1f;
                float hardPadding = Mathf.Max(0.05f, p.RescueEnemyHardPadding);
                for (int i = 0; i < enemies.Count; i++)
                {
                    BotEnemyInfo e = enemies[i];
                    // 最近目标按当前位置计算，保持索敌稳定
                    Vector2 curAway = playerPos - e.Position;
                    float curDist = curAway.magnitude;
                    float surfaceNow = curDist - e.Radius;
                    if (surfaceNow < nearestSurface)
                    {
                        nearestSurface = surfaceNow;
                        nearestIndex = i;
                        nearestCenter = e.Position;
                        nearestAway = curAway;
                    }

                    // 硬安全：贴身接触回避（救援模式也保留，避免为了救人直接撞进怪堆送血）
                    if (curDist > 1e-5f)
                    {
                        float hardReach = e.Radius + bodyRadius + hardPadding;
                        if (curDist < hardReach)
                        {
                            float hc = Mathf.Clamp01(1f - Mathf.Max(0f, curDist - e.Radius - bodyRadius) / hardPadding);
                            safety += (curAway / curDist) * (p.EnemyAvoidStrength * (0.8f + 1.2f * hc));
                            if (hc > danger) danger = hc;
                        }
                    }

                    if (softScale <= 0f) continue;
                    Vector2 predicted = e.Position + e.Velocity * prediction;
                    Vector2 away = playerPos - predicted;
                    float dist = away.magnitude;
                    if (dist <= 1e-5f) continue;
                    float surface = dist - e.Radius;
                    if (dist >= e.Radius + padding) continue;
                    float closeness = Mathf.Clamp01(1f - surface / padding);
                    if (closeness <= 0f) continue;
                    float weight = (closeness * closeness * p.EnemyAvoidStrength + closeness * 0.35f) * softScale;
                    move += (away / dist) * weight;
                    if (closeness > danger) danger = closeness;
                }
            }

            // ---------- 2. 非救援模式：稀疏区 + 理想射程带 + 绕行 ----------
            if (!rescueActive)
            {
                // 往敌人稀少的方向移动：对感知半径内所有敌人求加权远离向量，归一化后叠加，避免只盯着最近一个敌人被包夹
                if (enemies != null && p.EnemyDensityRadius > 0.1f && p.EnemyDensityStrength > 0f)
                {
                    Vector2 densityAway = Vector2.zero;
                    float densityRadius = p.EnemyDensityRadius;
                    float prediction = Mathf.Max(0f, p.EnemyPredictionTime);
                    float maxT = 0f; // 离密度圈边界最近的权重，用来让稀疏方向力在边界平滑衰减到 0，避免在半径边缘来回抖动
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        BotEnemyInfo e = enemies[i];
                        Vector2 predicted = e.Position + e.Velocity * prediction;
                        Vector2 away = playerPos - predicted;
                        float dist = away.magnitude;
                        if (dist <= 1e-4f || dist >= densityRadius) continue;
                        float t = 1f - dist / densityRadius;
                        if (t > maxT) maxT = t;
                        densityAway += (away / dist) * (t * t);
                    }
                    if (densityAway.sqrMagnitude > 1e-6f && maxT > 0f)
                    {
                        // 方向由密度加权决定，强度乘 maxT 随最近敌人接近密度圈边界平滑归零（不再一进入半径就满力反转走位）
                        move += densityAway.normalized * (p.EnemyDensityStrength * Mathf.Clamp01(maxT));
                    }
                }

                if (nearestIndex >= 0)
                {
                    float preferred = Mathf.Max(0.1f, p.PreferredRange);
                    float hysteresis = Mathf.Max(0f, p.RangeHysteresis);
                    if (p.StandoffStrength > 0f && nearestSurface < preferred - hysteresis)
                    {
                        // 太近：在还能打到的前提下尽量拉开
                        Vector2 away = nearestAway.sqrMagnitude > 1e-5f ? nearestAway.normalized : new Vector2(sign, 0f);
                        float closeness = Mathf.Clamp01(1f - Mathf.Max(0f, nearestSurface) / Mathf.Max(0.1f, preferred));
                        move += away * (p.StandoffStrength * (0.45f + 0.55f * closeness));
                    }
                    else if (p.ApproachStrength > 0f && nearestSurface > preferred + hysteresis)
                    {
                        // 太远（打不到）：向最近敌人靠近，直到回到射程带
                        Vector2 toEnemy = -nearestAway;
                        if (toEnemy.sqrMagnitude > 1e-5f) move += toEnemy.normalized * p.ApproachStrength;
                    }

                    // 绕最近敌人的切向绕行：距离越近权重越大，和排斥/稀疏方向叠加形成螺旋走位
                    if (p.OrbitStrength > 0f && nearestSurface < p.OrbitDistance)
                    {
                        Vector2 radial = nearestAway;
                        if (radial.sqrMagnitude > 1e-5f)
                        {
                            radial.Normalize();
                            Vector2 tangent = new Vector2(-radial.y, radial.x) * sign;
                            float orbitRange = Mathf.Max(0.01f, p.OrbitDistance);
                            float t = Mathf.Clamp01(1f - Mathf.Max(0f, nearestSurface) / orbitRange);
                            move += tangent * (p.OrbitStrength * (0.35f + 0.65f * t));
                        }
                    }

                    // 被多方向敌人包围时排斥力可能正好抵消：保底朝远离最近敌人的方向推一把
                    if (nearestSurface < p.EnemyAvoidPadding && move.sqrMagnitude < 0.04f)
                    {
                        Vector2 away = nearestAway;
                        if (away.sqrMagnitude < 1e-5f) away = new Vector2(sign, 0f);
                        move += away.normalized * 1.5f;
                    }
                }
            }

            // ---------- 3. 救援模式：朝倒地目标靠近；进入施救半径后只保留硬安全 ----------
            bool insideRescueHold = false;
            if (rescueActive)
            {
                Vector2 toRescue = rescuePos - playerPos;
                float rescueDist = toRescue.magnitude;
                float hold = Mathf.Max(0.15f, p.RescueHoldRadius);
                if (rescueDist <= hold)
                {
                    insideRescueHold = true;
                }
                else if (rescueDist > 1e-4f)
                {
                    move += (toRescue / rescueDist) * Mathf.Max(0.1f, p.RescueAttractStrength);
                }
            }

            // ---------- 4. 敌方弹幕闪避（EnemyProjectile 层） ----------
            if (projectiles != null && p.ProjectileAvoidStrength > 0f)
            {
                float avoidRadius = Mathf.Max(0.1f, p.ProjectileAvoidRadius);
                float clearanceBase = Mathf.Max(0.05f, p.ProjectileClearance);
                float strength = p.ProjectileAvoidStrength;
                for (int i = 0; i < projectiles.Count; i++)
                {
                    BotProjectileInfo pr = projectiles[i];
                    float prRadius = Mathf.Max(0f, pr.Radius);
                    Vector2 toPlayer = playerPos - pr.Position;
                    float dist = toPlayer.magnitude;
                    if (dist > avoidRadius + prRadius) continue;
                    float speedSq = pr.Velocity.sqrMagnitude;
                    if (speedSq > 0.01f)
                    {
                        float t = Vector2.Dot(toPlayer, pr.Velocity) / speedSq;
                        if (t >= -0.05f && t <= 1.4f)
                        {
                            float tt = Mathf.Clamp(t, 0f, 1.4f);
                            Vector2 closest = pr.Position + pr.Velocity * tt;
                            Vector2 miss = playerPos - closest;
                            float missDist = miss.magnitude;
                            float clearance = clearanceBase + prRadius + bodyRadius * 0.5f;
                            if (missDist < clearance)
                            {
                                float closeness = 1f - missDist / clearance;
                                float timeFactor = Mathf.Clamp01(1f - tt / 1.4f);
                                Vector2 dodgeDir;
                                if (missDist > 0.05f) dodgeDir = miss / missDist;
                                else
                                {
                                    Vector2 perp = new Vector2(-pr.Velocity.y, pr.Velocity.x);
                                    if (perp.sqrMagnitude < 1e-5f) perp = new Vector2(sign, 0f);
                                    dodgeDir = perp.normalized * sign;
                                }
                                safety += dodgeDir * (strength * (0.35f + closeness) * (0.35f + timeFactor));
                                float pressure = closeness * timeFactor;
                                if (pressure > danger) danger = pressure;
                            }
                        }
                        // 贴脸弹体再补一点直接远离，避免站在弹体路径上
                        float bodyReach = prRadius + bodyRadius + 0.35f;
                        if (dist < bodyReach && dist > 1e-4f)
                        {
                            safety += (-toPlayer / dist) * ((1f - dist / bodyReach) * 1.2f);
                        }
                    }
                    else
                    {
                        // 静止 hazard（地雷、爆炸区、毒圈等）：在检测半径内直接远离
                        float reach = Mathf.Max(1.2f, prRadius + bodyRadius + clearanceBase);
                        if (dist < reach && dist > 1e-4f)
                        {
                            float closeness = 1f - dist / reach;
                            safety += (-toPlayer / dist) * (closeness * 1.8f);
                            if (closeness > danger) danger = closeness;
                        }
                    }
                }
            }

            // ---------- 5. 爆炸 / 范围伤害预警（Harmful、HarmfulToPlayer 标签、EnemyAreaProjectile 落点） ----------
            if (hazards != null && p.HazardAvoidStrength > 0f)
            {
                float hazardClearance = Mathf.Max(0f, p.HazardClearance);
                for (int i = 0; i < hazards.Count; i++)
                {
                    BotHazardInfo h = hazards[i];
                    float reach = Mathf.Max(0.1f, h.Radius) + hazardClearance + bodyRadius;
                    Vector2 away = playerPos - h.Position;
                    float dist = away.magnitude;
                    if (dist >= reach) continue;
                    float closeness = Mathf.Clamp01(1f - dist / reach);
                    Vector2 dir;
                    if (dist > 1e-4f) dir = away / dist;
                    else dir = new Vector2(sign, 0f);
                    float weight = h.Weight > 0f ? h.Weight : 1f;
                    safety += dir * (p.HazardAvoidStrength * weight * (0.7f + 1.3f * closeness));
                    float pressure = Mathf.Clamp01(closeness * 1.25f);
                    if (pressure > danger) danger = pressure;
                }
            }

            // ---------- 6. 树木/静态障碍物：径向推开 + 朝障碍物方向时叠加切向绕开 ----------
            if (obstacles != null && p.ObstacleAvoidStrength > 0f)
            {
                Vector2 intentHint = rescueActive ? (insideRescueHold ? Vector2.zero : move) : move;
                float obstacleClearance = Mathf.Max(0f, p.ObstacleClearance);
                float obstaclePadding = Mathf.Max(0f, p.ObstacleAvoidPadding);
                float obstacleBand = Mathf.Max(0.05f, obstacleClearance + obstaclePadding);
                for (int i = 0; i < obstacles.Count; i++)
                {
                    BotObstacleInfo o = obstacles[i];
                    float reach = Mathf.Max(0.05f, o.Radius) + bodyRadius + obstacleClearance + obstaclePadding;
                    Vector2 away = playerPos - o.Position;
                    float dist = away.magnitude;
                    if (dist >= reach) continue;
                    float solidDist = dist - o.Radius - bodyRadius;
                    float closeness = solidDist <= 0f ? 1f : Mathf.Clamp01(1f - solidDist / obstacleBand);
                    if (closeness <= 0f) continue;
                    Vector2 radial = dist > 1e-4f ? away / dist : new Vector2(sign, 0f);
                    Vector2 tangent = new Vector2(-radial.y, radial.x) * sign;
                    float toward = 0f;
                    if (intentHint.sqrMagnitude > 1e-4f) toward = Vector2.Dot(intentHint.normalized, -radial);
                    float tangentWeight = Mathf.Clamp01(toward + 0.15f) * closeness * 0.85f;
                    safety += radial * (p.ObstacleAvoidStrength * (0.75f + 1.25f * closeness))
                              + tangent * (p.ObstacleAvoidStrength * tangentWeight);
                }
            }

            // ---------- 7. 安全时吸经验球（救援模式不捡） ----------
            if (!rescueActive && hasPickup && p.PickupWeight > 0f && danger < p.PickupMaxDanger)
            {
                Vector2 toPickup = pickupPos - playerPos;
                float pd = toPickup.magnitude;
                if (pd > 0.05f && pd < p.PickupSeekRadius)
                {
                    float distanceFactor = Mathf.Clamp01(0.35f + 0.65f * (1f - pd / Mathf.Max(0.01f, p.PickupSeekRadius)));
                    float dangerFactor = 1f - danger / Mathf.Max(0.01f, p.PickupMaxDanger);
                    move += (toPickup / pd) * (p.PickupWeight * distanceFactor * Mathf.Clamp01(dangerFactor));
                }
            }

            // ---------- 8. 合并硬安全 + 缰绳 ----------
            if (rescueActive && insideRescueHold)
            {
                // 已经在施救位置：只保留爆炸/弹幕/障碍/贴身的硬安全；没有硬安全就站定施救
                if (safety.sqrMagnitude < 0.015f) return Vector2.zero;
                return safety.normalized;
            }

            move += safety;

            if (!rescueActive && p.LeashStrength > 0f)
            {
                Vector2 toAnchor = anchor - playerPos;
                float anchorDist = toAnchor.magnitude;
                if (anchorDist > p.LeashRadius && anchorDist > 1e-4f)
                {
                    float over = anchorDist - p.LeashRadius;
                    float weight = p.LeashStrength * Mathf.Clamp(over / Mathf.Max(0.2f, p.LeashReturnRange), 0f, 1.5f);
                    move += (toAnchor / anchorDist) * weight;
                }
            }

            if (move.sqrMagnitude < 1e-5f) return Vector2.zero;
            return move.normalized;
        }
    }
}
