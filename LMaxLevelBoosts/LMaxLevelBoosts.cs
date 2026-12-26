using System;
using System.Reflection;
using BepInEx;
using flanne;
using flanne.Player;
using HarmonyLib;
using UnityEngine;

namespace LMaxLevelBoosts
{
    // LMax 的等级增益 / LMax Level Boosts
    // 玩家在游戏里等级每比上一级大一级（升级），移速（MoveSpeed）、射速（FireRate）、子弹伤害（BulletDamage）就再 ×1.02；
    // 等级降回去（降级）就除回去（×1.02 的倒数）——保证「等级每高一级，这三项乘 102%」。
    // 只动原版属性修正器（flanne.StatMod 的倍率加成），不碰任何资产、不改游戏逻辑，新开一局属性自然重置。
    [BepInPlugin(GUID, PluginName, Version)]
    public class LevelBoostsPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.levelboosts";
        public const string PluginName = "LMax Level Boosts";
        public const string Version = "1.1.0";

        internal void Awake()
        {
            // 常驻承载物体：跨场景存活，监听组件挂上去即可
            var go = new GameObject("LMaxLevelBoosts");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<LevelBoostWatcher>();
            Logger.LogMessage("[LMaxLevelBoosts] Awake — 等级增益 armed");
        }
    }

    // 等级监听器：每帧盯住玩家的 PlayerXP.level，和上次结算的等级一比——
    // 升了几级就把三条属性倍率连乘几次 1.02，降了几级就连除几次（×1.02^(-n)）。
    // 不用 OnLevelChanged 事件：它只在升级时触发（GainXP 里），降级不会发，轮询等级本身升级降级都覆盖。
    internal sealed class LevelBoostWatcher : MonoBehaviour
    {
        const float FactorPerLevel = 1.02f;   // 每比上一级大一级，乘 102%
        // StatMod._multiplierBonus 是私有字段，读它才知道当前总倍率是多少（StatMod 没暴露 getter）
        static readonly FieldInfo MultBonusField = AccessTools.Field(typeof(StatMod), "_multiplierBonus");
        PlayerXP tracked;   // 本局正在盯的 PlayerXP（换局 / 回主菜单后自动换）
        int lastLevel;      // 上次结算时的等级（开局初值 = 当前等级，不补乘）

        void Update()
        {
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null) { tracked = null; return; }   // 不在局内（主菜单 / 结算后）不盯
                var xp = pc.GetComponent<PlayerXP>();
                if (xp == null) xp = pc.GetComponentInChildren<PlayerXP>(true);
                if (xp == null) return;
                if (!ReferenceEquals(xp, tracked))
                {
                    // 新开一局是新的 PlayerXP：只记下当前等级当基准，不动属性
                    tracked = xp;
                    lastLevel = xp.level;
                    return;
                }
                int level = xp.level;
                int step = level - lastLevel;
                if (step == 0) return;   // 等级没变
                lastLevel = level;
                if (pc.stats == null) return;
                // 升 n 级：ratio = 1.02^n；降 n 级：ratio = 1.02^(-n)（乘回去，正好抵消之前乘的）
                float ratio = Mathf.Pow(FactorPerLevel, step);
                ApplyRatio(pc.stats, StatType.MoveSpeed, ratio);      // 移速
                ApplyRatio(pc.stats, StatType.FireRate, ratio);        // 射速（攻速）
                ApplyRatio(pc.stats, StatType.BulletDamage, ratio);    // 子弹伤害
                Debug.Log("[LMaxLevelBoosts] 等级 " + (level - step) + " -> " + level + "，移速/射速/子弹伤害倍率 ×" + ratio);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxLevelBoosts] Update failed: " + e); }
        }

        // 把一条属性的当前总倍率 (1 + _multiplierBonus) 乘 ratio：
        // 原版 StatMod.Modify(x) = (x + flatBonus) * (1 + _multiplierBonus) * _multiplierReduction，
        // 新总倍率 = (1 + bonus) * ratio → 需要追加的增量 delta = (1 + bonus) * (ratio - 1)，AddMultiplierBonus(delta) 即可。
        static void ApplyRatio(StatsHolder stats, StatType type, float ratio)
        {
            var mod = stats[type];
            if (mod == null) return;
            float bonus = MultBonusField != null ? (float)MultBonusField.GetValue(mod) : 0f;
            mod.AddMultiplierBonus((1f + bonus) * (ratio - 1f));
        }
    }
}