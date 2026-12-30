using System.Collections.Generic;
using UnityEngine;

namespace LMaxAutoGame
{
    // 走位求解器的输入：单个敌人的世界坐标位置（碰撞体中心）、当前速度与碰撞半径。
    // 只描述“威胁”，不含任何 Unity 组件引用，方便 AutoGameSteering 做纯数学计算。
    internal struct AutoGameEnemyInfo
    {
        public Vector2 Position;
        public Vector2 Velocity;
        public float Radius;
        public float SurfaceDistance; // 敌人体表到玩家的距离（中心距 - 半径）
        public float CenterDistance;
    }

    // 走位求解器的输入：单个敌方弹幕/ hazard 的位置与速度（取不到速度时为 zero）。
    internal struct AutoGameProjectileInfo
    {
        public Vector2 Position;
        public Vector2 Velocity;
    }

    // 纯函数走位求解器：输入当前威胁与目标点，输出归一化的移动方向。
    // 力的组成（全部可配置）：
    //   1. 敌人排斥（越近越强，按敌人速度做位置预测）；
    //   2. 绕最近敌人的切向绕行（贴脸时形成绕圈而不是停住等死）；
    //   3. 敌方弹幕的横向闪避（按弹道最近点提前侧移）；
    //   4. 安全时吸经验球；
    //   5. 缰绳：离开局点超过 LeashRadius 后拉回，防止一路跑到地图边界。
    internal static class AutoGameSteering
    {
        internal static Vector2 Solve(List<AutoGameEnemyInfo> enemies, List<AutoGameProjectileInfo> projectiles,
            Vector2 playerPos, Vector2 anchor, bool hasPickup, Vector2 pickupPos, int orbitSign)
        {
            Vector2 move = Vector2.zero;
            float danger = 0f;               // 0~1，当前感受到的最大压力，用于决定是否分心捡经验球
            int nearestIndex = -1;
            float nearestSurface = float.PositiveInfinity;

            // ---------- 1/2. 敌人：预测位置排斥 + 找最近敌人 ----------
            if (enemies != null)
            {
                float padding = Mathf.Max(0.01f, AutoGameSettings.EnemyAvoidPadding);
                float prediction = AutoGameSettings.EnemyPredictionTime;
                for (int i = 0; i < enemies.Count; i++)
                {
                    AutoGameEnemyInfo e = enemies[i];
                    Vector2 predicted = e.Position + e.Velocity * prediction;
                    Vector2 away = playerPos - predicted;
                    float dist = away.magnitude;
                    float surface = dist - e.Radius;

                    if (surface < nearestSurface)
                    {
                        nearestSurface = surface;
                        nearestIndex = i;
                    }

                    float reach = e.Radius + padding;
                    if (dist >= reach || dist <= 1e-5f) continue;

                    // closeness: 0（刚好在排斥边缘）→ 1（贴脸/重叠）
                    float closeness = Mathf.Clamp01(1f - surface / padding);
                    if (closeness <= 0f) continue;

                    float weight = closeness * closeness * AutoGameSettings.EnemyAvoidStrength + closeness * 0.35f;
                    move += (away / dist) * weight;
                    if (closeness > danger) danger = closeness;
                }

                // 绕最近敌人切向移动：距离越近权重越大，同时保留排斥分量，形成螺旋绕行
                if (nearestIndex >= 0 && nearestSurface < AutoGameSettings.OrbitDistance && AutoGameSettings.OrbitStrength > 0f)
                {
                    AutoGameEnemyInfo e = enemies[nearestIndex];
                    Vector2 radial = playerPos - e.Position;
                    if (radial.sqrMagnitude > 1e-5f)
                    {
                        radial.Normalize();
                        Vector2 tangent = new Vector2(-radial.y, radial.x) * (orbitSign >= 0 ? 1f : -1f);
                        float orbitRange = Mathf.Max(0.01f, AutoGameSettings.OrbitDistance);
                        float t = Mathf.Clamp01(1f - Mathf.Max(0f, nearestSurface) / orbitRange);
                        move += tangent * (AutoGameSettings.OrbitStrength * (0.35f + 0.65f * t));
                    }
                }

                // 被多方向敌人包围时各方向排斥力可能正好抵消：保底朝远离最近敌人的方向推一把
                if (nearestIndex >= 0 && nearestSurface < AutoGameSettings.EnemyAvoidPadding && move.sqrMagnitude < 0.04f)
                {
                    Vector2 away = playerPos - enemies[nearestIndex].Position;
                    if (away.sqrMagnitude < 1e-5f)
                    {
                        away = new Vector2(orbitSign >= 0 ? 1f : -1f, 0f);
                    }
                    move += away.normalized * 1.5f;
                }
            }

            // ---------- 3. 敌方弹幕闪避 ----------
            if (projectiles != null && AutoGameSettings.ProjectileAvoidStrength > 0f)
            {
                float avoidRadius = Mathf.Max(0.1f, AutoGameSettings.ProjectileAvoidRadius);
                float clearance = Mathf.Max(0.05f, AutoGameSettings.ProjectileClearance);
                float strength = AutoGameSettings.ProjectileAvoidStrength;
                for (int i = 0; i < projectiles.Count; i++)
                {
                    AutoGameProjectileInfo p = projectiles[i];
                    Vector2 toPlayer = playerPos - p.Position;
                    float dist = toPlayer.magnitude;
                    if (dist > avoidRadius) continue;

                    float speedSq = p.Velocity.sqrMagnitude;
                    if (speedSq > 0.01f)
                    {
                        // 弹道参数方程 p(t) = pos + vel * t，求离玩家最近的时间点 t
                        float t = Vector2.Dot(toPlayer, p.Velocity) / speedSq;
                        if (t < -0.05f || t > 1.4f) continue; // 已经飞过，或 1.4 秒内都碰不到
                        float tt = Mathf.Clamp(t, 0f, 1.4f);
                        Vector2 closest = p.Position + p.Velocity * tt;
                        Vector2 miss = playerPos - closest;
                        float missDist = miss.magnitude;

                        if (missDist < clearance)
                        {
                            float closeness = 1f - missDist / clearance;         // 0~1
                            float timeFactor = Mathf.Clamp01(1f - tt / 1.4f);    // 越马上到越急
                            Vector2 dodgeDir;
                            if (missDist > 0.05f)
                            {
                                dodgeDir = miss / missDist;                       // 往弹道偏离玩家的一侧闪
                            }
                            else
                            {
                                // 玩家几乎正好在弹道正中央：按绕行方向垂直弹道侧移
                                Vector2 perp = new Vector2(-p.Velocity.y, p.Velocity.x).normalized;
                                dodgeDir = perp * (orbitSign >= 0 ? 1f : -1f);
                            }
                            move += dodgeDir * (strength * (0.35f + closeness) * (0.35f + timeFactor));
                            float pressure = closeness * timeFactor;
                            if (pressure > danger) danger = pressure;
                        }

                        // 贴脸弹体再补一点直接远离，避免站在弹体/爆点上
                        if (dist < 1.2f && dist > 1e-4f)
                        {
                            move += (-toPlayer / dist) * ((1f - dist / 1.2f) * 0.8f);
                        }
                    }
                    else
                    {
                        // 静止 hazard（地雷、爆炸区、毒圈等）：在检测半径内直接远离
                        float reach = Mathf.Max(1.2f, clearance);
                        if (dist < reach && dist > 1e-4f)
                        {
                            move += (-toPlayer / dist) * ((1f - dist / reach) * 1.5f);
                        }
                    }
                }
            }

            // ---------- 4. 安全时吸经验球 ----------
            if (hasPickup && AutoGameSettings.PickupWeight > 0f && danger < AutoGameSettings.PickupMaxDanger)
            {
                Vector2 toPickup = pickupPos - playerPos;
                float pd = toPickup.magnitude;
                if (pd > 0.05f && pd < AutoGameSettings.PickupSeekRadius)
                {
                    float distanceFactor = Mathf.Clamp01(0.35f + 0.65f * (1f - pd / Mathf.Max(0.01f, AutoGameSettings.PickupSeekRadius)));
                    float dangerFactor = 1f - danger / Mathf.Max(0.01f, AutoGameSettings.PickupMaxDanger);
                    move += (toPickup / pd) * (AutoGameSettings.PickupWeight * distanceFactor * Mathf.Clamp01(dangerFactor));
                }
            }

            // ---------- 5. 缰绳：离开局点太远时拉回 ----------
            if (AutoGameSettings.LeashStrength > 0f)
            {
                Vector2 toAnchor = anchor - playerPos;
                float anchorDist = toAnchor.magnitude;
                if (anchorDist > AutoGameSettings.LeashRadius && anchorDist > 1e-4f)
                {
                    float over = anchorDist - AutoGameSettings.LeashRadius;
                    float weight = AutoGameSettings.LeashStrength * Mathf.Clamp(over / Mathf.Max(0.2f, AutoGameSettings.LeashReturnRange), 0f, 1.5f);
                    move += (toAnchor / anchorDist) * weight;
                }
            }

            if (move.sqrMagnitude < 1e-5f) return Vector2.zero;
            return move.normalized;
        }
    }
}
