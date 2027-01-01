using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using flanne;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 2.1.0：刷怪随时间线性成长。
    // 三层职责分开：
    //   1. 纯计算：给定基础值和时间，算出当前生效的数量 / 上限 / 间隔（不碰任何 Unity 场景对象）。
    //   2. 基础值登记：HordeSpawner.LoadSpawners 注入时把所有 SpawnSession 克隆一份并登记基础值，
    //      之后原地改写克隆体的 numPerSpawn / maximum / spawnCooldown，原版 MapData 资产保持不动。
    //   3. 应用层：每帧 HordeSpawner.Update 之前按 GameTimer.timer 重新计算当前活跃 SpawnSession 的缩放值；
    //      原版 Update 和 LMaxLanCoop 的多刷怪区 Update 都直接读取这些字段，自然共享同一套缩放，无需各自特判。
    internal static class SpawnTimeScaling
    {
        // SpawnSession 是普通 class，用 ConditionalWeakTable 绑定基础值：不新增字段、不污染对象，池/换局销毁后自动回收。
        private sealed class SessionBase
        {
            internal readonly int Amount;
            internal readonly int Cap;
            internal readonly float Cooldown;

            internal SessionBase(SpawnSession session)
            {
                Amount = session.numPerSpawn;
                Cap = session.maximum;
                Cooldown = session.spawnCooldown;
            }
        }

        private static readonly ConditionalWeakTable<SpawnSession, SessionBase> s_bases =
            new ConditionalWeakTable<SpawnSession, SessionBase>();

        private static readonly FieldInfo ActiveSpawnersField =
            typeof(HordeSpawner).GetField("activeSpawners", BindingFlags.Instance | BindingFlags.NonPublic);

        private static bool s_loggedApplyFailure;

        // 线性倍率：1 + 已过分钟数 × 每分钟增长率；0 分钟时为 1，之后随游戏计时严格线性上升。
        internal static float GetLinearMultiplier(float elapsedSeconds, float growthPerMinute)
        {
            float minutes = Mathf.Max(0f, elapsedSeconds) / 60f;
            return 1f + minutes * Mathf.Max(0f, growthPerMinute);
        }

        // 整数缩放：四舍五入（0.5 向上）后不小于基础值；基础值 <= 0 时保持原值。
        private static int ScaleInt(int baseValue, float elapsedSeconds, float growthPerMinute)
        {
            if (baseValue <= 0)
            {
                return baseValue;
            }
            float scaled = baseValue * GetLinearMultiplier(elapsedSeconds, growthPerMinute);
            int rounded = Mathf.FloorToInt(scaled + 0.5f);
            return rounded > baseValue ? rounded : baseValue;
        }

        // 单次刷出数量。
        internal static int ScaleAmount(int baseAmount, float elapsedSeconds)
        {
            return ScaleInt(baseAmount, elapsedSeconds, SpawningSettings.SpawnAmountGrowthPerMinute);
        }

        // 同时在场数量上限。
        internal static int ScaleCap(int baseCap, float elapsedSeconds)
        {
            return ScaleInt(baseCap, elapsedSeconds, SpawningSettings.SpawnCapGrowthPerMinute);
        }

        // 刷怪间隔：频率倍率线性增加，等价于间隔 = 基础间隔 / 频率倍率；基础间隔为 0（原版表里的特殊时段）保持 0。
        internal static float ScaleCooldown(float baseCooldown, float elapsedSeconds)
        {
            if (baseCooldown <= 0f)
            {
                return baseCooldown;
            }
            float multiplier = GetLinearMultiplier(elapsedSeconds, SpawningSettings.SpawnSpeedGrowthPerMinute);
            return multiplier > 0f ? baseCooldown / multiplier : baseCooldown;
        }

        // 登记一个 SpawnSession 的基础值（只登记第一次，后续更新不会把已缩放的值误当基础值）。
        internal static void RegisterBase(SpawnSession session)
        {
            if (session == null)
            {
                return;
            }
            SessionBase existing;
            if (!s_bases.TryGetValue(session, out existing))
            {
                s_bases.Add(session, new SessionBase(session));
            }
        }

        private static SessionBase GetOrRegisterBase(SpawnSession session)
        {
            SessionBase value;
            if (!s_bases.TryGetValue(session, out value))
            {
                value = new SessionBase(session);
                s_bases.Add(session, value);
            }
            return value;
        }

        // 把当前活跃 SpawnSession 的三项字段更新为当前时间的线性缩放值。
        // 只改本模组在 LoadSpawners 前缀里克隆并登记的会话；其它来源的会话若出现在列表里，会把当前值当作基础值登记后同样生效。
        internal static void ApplyToActiveSessions(HordeSpawner horde, float elapsedSeconds)
        {
            if (horde == null || ActiveSpawnersField == null)
            {
                return;
            }
            try
            {
                List<SpawnSession> active = ActiveSpawnersField.GetValue(horde) as List<SpawnSession>;
                if (active == null || active.Count == 0)
                {
                    return;
                }
                for (int i = 0; i < active.Count; i++)
                {
                    SpawnSession session = active[i];
                    if (session == null)
                    {
                        continue;
                    }
                    SessionBase baseValues = GetOrRegisterBase(session);
                    session.numPerSpawn = ScaleAmount(baseValues.Amount, elapsedSeconds);
                    session.maximum = ScaleCap(baseValues.Cap, elapsedSeconds);
                    session.spawnCooldown = ScaleCooldown(baseValues.Cooldown, elapsedSeconds);
                }
            }
            catch (System.Exception e)
            {
                // 反射字段缺失或异常时只记录一次，之后交还原版/联机逻辑，不拖垮每帧更新。
                if (!s_loggedApplyFailure)
                {
                    s_loggedApplyFailure = true;
                    Debug.LogWarning("[LMax的怪物和出怪] 刷怪时间缩放应用失败，已跳过: " + e);
                }
            }
        }
    }
}
