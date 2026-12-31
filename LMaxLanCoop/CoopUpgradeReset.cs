using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.PerkSystem;
using flanne.Player;
using UnityEngine;

namespace LMaxLanCoop
{
    /// <summary>
    /// 玩家开局“裸装”状态快照与复活清空升级工具。
    /// 原版没有升级逆向/重置接口，因此：
    /// 1. 开工时记录 StatsHolder 全部 21 项 StatMod 的基础数值、XP 倍率、基础血量/护盾上限与玩家直属子物体；
    /// 2. 复活时对所有已装备 Powerup 的 effects/stackedEffects 调用 PerkEffect.UnEquip(player)；
    /// 3. 把属性重置回开局基线，清空升级列表，销毁开战后新增的直属子物体（召唤物/特效）；
    /// 4. 等级降低 5 级（最低 1 级）并把当前经验清零，不触发升级弹窗。
    /// </summary>
    internal sealed class CoopBuildBaseline
    {
        private const int StatCount = 21;

        private readonly int[] _flat = new int[StatCount];
        private readonly float[] _mult = new float[StatCount];
        private readonly float[] _reduction = new float[StatCount];
        private int _xpFlat;
        private float _xpMult;
        private float _xpReduction;
        private int _baseMaxHp;
        private int _maxHp;
        private int _maxShp;
        private int _baseShpHpCap; // 预留：目前 PlayerHealth 仅 maxSHP 字段控制护盾上限
        private readonly HashSet<int> _childIds = new HashSet<int>();

        private static readonly FieldInfo StatsDataField = typeof(StatsHolder).GetField("_data", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo FlatField = typeof(StatMod).GetField("_flatBonus", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo MultField = typeof(StatMod).GetField("_multiplierBonus", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ReductionField = typeof(StatMod).GetField("_multiplierReduction", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo StatChangedEventField = typeof(StatMod).GetField("ChangedEvent", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo XpField = typeof(PlayerXP).GetField("xp", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo LevelBackingField = typeof(PlayerXP).GetField("<level>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly PropertyInfo XpToLevelProp = typeof(PlayerXP).GetProperty("xpToLevel", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EquippedPerksField = typeof(PlayerPerks).GetField("_equippedPerks", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PowerupEffectsField = typeof(Powerup).GetField("effects", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PowerupStackedEffectsField = typeof(Powerup).GetField("stackedEffects", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PlayerHealthBaseMaxHpField = typeof(PlayerHealth).GetField("_baseMaxHP", BindingFlags.Instance | BindingFlags.NonPublic);

        public static CoopBuildBaseline Capture(PlayerController p)
        {
            if (p == null) return null;
            CoopBuildBaseline b = new CoopBuildBaseline();
            try
            {
                if (p.stats != null && StatsDataField != null)
                {
                    StatMod[] data = StatsDataField.GetValue(p.stats) as StatMod[];
                    if (data != null)
                    {
                        int n = Math.Min(StatCount, data.Length);
                        for (int i = 0; i < n; i++)
                        {
                            StatMod m = data[i];
                            if (m == null) continue;
                            b._flat[i] = (int)FlatField.GetValue(m);
                            b._mult[i] = (float)MultField.GetValue(m);
                            b._reduction[i] = (float)ReductionField.GetValue(m);
                        }
                    }
                }
                PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
                if (xp != null && xp.xpMultiplier != null)
                {
                    b._xpFlat = (int)FlatField.GetValue(xp.xpMultiplier);
                    b._xpMult = (float)MultField.GetValue(xp.xpMultiplier);
                    b._xpReduction = (float)ReductionField.GetValue(xp.xpMultiplier);
                }
                if (p.playerHealth != null)
                {
                    b._baseMaxHp = p.playerHealth.baseMaxHP;
                    b._maxHp = p.playerHealth.maxHP;
                    b._maxShp = p.playerHealth.maxSHP;
                    b._baseShpHpCap = p.playerHealth.baseMaxHP;
                }
                Transform t = p.transform;
                for (int i = 0; i < t.childCount; i++)
                {
                    Transform c = t.GetChild(i);
                    if (c != null) b._childIds.Add(c.gameObject.GetInstanceID());
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 捕获开局基线失败: " + ex.Message);
            }
            return b;
        }

        /// <summary>复活惩罚：掉 dropLevels 级（最低 1 级）、清空经验与全部升级、恢复开局属性、1 血 0 盾复活。</summary>
        public void ApplyRevivePenalty(PlayerController p, int dropLevels, int reviveHp)
        {
            if (p == null) return;
            try
            {
                // 0.4.7：复活清空升级时，还没选的暂存升级（含 20 级枪械进化）也一起清掉，避免复活后多出升级。
                CoopBattleMenu.ClearLocalPendingForRevive();
                ClearPerks(p);
                RestoreStats(p);
                DropLevelsAndResetXp(p, dropLevels);
                if (p.playerHealth != null)
                {
                    p.playerHealth.baseMaxHP = _baseMaxHp;
                    p.playerHealth.maxHP = Mathf.Max(1, _maxHp);
                    p.playerHealth.maxSHP = _maxShp;
                    p.playerHealth.hp = 1;
                    p.playerHealth.shp = 0;
                    if (p.playerHealth.onHealthChangedTo != null) p.playerHealth.onHealthChangedTo.Invoke(p.playerHealth.hp);
                    if (p.playerHealth.onMaxHPChangedTo != null) p.playerHealth.onMaxHPChangedTo.Invoke(p.playerHealth.maxHP);
                    if (p.playerHealth.onHealed != null) p.playerHealth.onHealed.Invoke();
                }
                CleanupNewRootChildren(p);
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 复活清空升级失败: " + ex.Message);
            }
        }

        private void ClearPerks(PlayerController p)
        {
            PlayerPerks perks = p.playerPerks;
            if (perks == null || EquippedPerksField == null) return;
            List<Powerup> equipped = EquippedPerksField.GetValue(perks) as List<Powerup>;
            if (equipped == null) return;
            for (int i = 0; i < equipped.Count; i++)
            {
                Powerup pu = equipped[i];
                if (pu == null) continue;
                try
                {
                    UnequipArray(p, PowerupEffectsField, pu);
                    UnequipArray(p, PowerupStackedEffectsField, pu);
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] UnEquip perk failed: " + ex.Message);
                }
            }
            equipped.Clear();
        }

        private static void UnequipArray(PlayerController p, FieldInfo field, Powerup pu)
        {
            if (field == null) return;
            PerkEffect[] arr = field.GetValue(pu) as PerkEffect[];
            if (arr == null) return;
            for (int i = 0; i < arr.Length; i++)
            {
                PerkEffect eff = arr[i];
                if (eff != null) eff.UnEquip(p);
            }
        }

        private void RestoreStats(PlayerController p)
        {
            if (p.stats != null && StatsDataField != null)
            {
                StatMod[] data = StatsDataField.GetValue(p.stats) as StatMod[];
                if (data != null)
                {
                    int n = Math.Min(StatCount, data.Length);
                    for (int i = 0; i < n; i++)
                    {
                        StatMod m = data[i];
                        if (m == null) continue;
                        FlatField.SetValue(m, _flat[i]);
                        MultField.SetValue(m, _mult[i]);
                        ReductionField.SetValue(m, _reduction[i]);
                        // 触发监听者刷新（例如 StatModHealth 重新计算 maxHP）
                        EventHandler ev = StatChangedEventField != null ? StatChangedEventField.GetValue(m) as EventHandler : null;
                        if (ev != null) ev.Invoke(m, EventArgs.Empty);
                    }
                }
            }
            PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
            if (xp != null && xp.xpMultiplier != null)
            {
                FlatField.SetValue(xp.xpMultiplier, _xpFlat);
                MultField.SetValue(xp.xpMultiplier, _xpMult);
                ReductionField.SetValue(xp.xpMultiplier, _xpReduction);
                EventHandler ev = StatChangedEventField != null ? StatChangedEventField.GetValue(xp.xpMultiplier) as EventHandler : null;
                if (ev != null) ev.Invoke(xp.xpMultiplier, EventArgs.Empty);
            }
        }

        private static void DropLevelsAndResetXp(PlayerController p, int dropLevels)
        {
            PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
            if (xp == null) return;
            int curLevel = xp.level;
            int newLevel = Mathf.Max(1, curLevel - Mathf.Max(1, dropLevels));
            if (LevelBackingField != null) LevelBackingField.SetValue(xp, newLevel);
            if (XpField != null) XpField.SetValue(xp, 0f);
            float toNext = 0f;
            if (XpToLevelProp != null)
            {
                try { toNext = (float)XpToLevelProp.GetValue(xp, null); } catch { }
            }
            if (xp.OnXPToLevelChanged != null) xp.OnXPToLevelChanged.Invoke(toNext);
            if (xp.OnXPChanged != null) xp.OnXPChanged.Invoke(0f);
            // 不触发 OnLevelChanged，避免原版触发升级弹窗/掉落血包等连锁逻辑
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 复活惩罚：等级 " + curLevel + " -> " + newLevel + "，升级与经验已清空");
        }

        private void CleanupNewRootChildren(PlayerController p)
        {
            Transform t = p.transform;
            for (int i = t.childCount - 1; i >= 0; i--)
            {
                Transform c = t.GetChild(i);
                if (c == null) continue;
                if (_childIds.Contains(c.gameObject.GetInstanceID())) continue;
                // 不碰联机代理相关对象（一般不在玩家根下，兜底保护）
                if (c.gameObject.name.StartsWith("NetProxy", StringComparison.Ordinal)) continue;
                UnityEngine.Object.Destroy(c.gameObject);
            }
        }
    }
}
