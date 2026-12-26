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
    // 玩家在游戏里每升一级（XP 满了自动升级、弹出三选一的那一刻），
    // 移速（MoveSpeed）、射速（FireRate）、子弹伤害（BulletDamage）各再 ×1.05（乘 105%）。
    // 只动原版属性修正器（flanne.StatMod 的倍率加成），不碰任何资产、不改游戏逻辑，新开一局属性自然重置。
    [BepInPlugin(GUID, PluginName, Version)]
    public class LevelBoostsPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.levelboosts";
        public const string PluginName = "LMax Level Boosts";
        public const string Version = "1.0.0";

        internal void Awake()
        {
            // 常驻承载物体：跨场景存活，监听组件挂上去即可
            var go = new GameObject("LMaxLevelBoosts");
            UnityEngine.Object.DontDestroyOnLoad(go);
            go.AddComponent<LevelBoostWatcher>();
            Logger.LogMessage("[LMaxLevelBoosts] Awake — 等级增益 armed");
        }
    }

    // 升级监听器：每局找到玩家的 PlayerXP 后订阅 OnLevelChanged；每升一级把三条属性倍率 ×1.05
    internal sealed class LevelBoostWatcher : MonoBehaviour
    {
        const float BoostPerLevel = 1.05f;   // 每级乘 105%
        // StatMod._multiplierBonus 是私有字段，读它才知道当前倍率是多少（StatMod 没暴露 getter）
        static readonly FieldInfo MultBonusField = AccessTools.Field(typeof(StatMod), "_multiplierBonus");
        PlayerXP subscribed;   // 本局已订阅的 PlayerXP；换局 / 回主菜单后自动换订阅（新一局是新的 PlayerXP 实例）

        void Update()
        {
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null) { subscribed = null; return; }   // 不在局内（主菜单 / 结算后）不订阅
                var xp = pc.GetComponent<PlayerXP>();
                if (xp == null) xp = pc.GetComponentInChildren<PlayerXP>(true);
                if (xp == null) return;
                if (ReferenceEquals(xp, subscribed)) return;
                subscribed = xp;
                // PlayerXP.Awake 里直接把 level 设成 1（不发事件），所以之后每次 OnLevelChanged 都是真的升了一级
                xp.OnLevelChanged.AddListener(OnLevelChanged);
            }
            catch (Exception e) { Debug.LogWarning("[LMaxLevelBoosts] Update failed: " + e); }
        }

        // 升级回调：参数是新等级
        void OnLevelChanged(int newLevel)
        {
            try
            {
                var pc = PlayerController.Instance;
                if (pc == null || pc.stats == null) return;
                BoostStat(pc.stats, StatType.MoveSpeed);      // 移速
                BoostStat(pc.stats, StatType.FireRate);        // 射速（攻速）
                BoostStat(pc.stats, StatType.BulletDamage);    // 子弹伤害
            }
            catch (Exception e) { Debug.LogWarning("[LMaxLevelBoosts] OnLevelChanged failed: " + e); }
        }

        // 把一条属性的倍率再乘 1.05：
        // 原版 StatMod.Modify(x) = (x + flatBonus) * (1 + _multiplierBonus) * _multiplierReduction，
        // 想让 (1 + bonus) 变成 (1 + bonus) * 1.05，只要 AddMultiplierBonus((1 + bonus) * 0.05) —— 连乘，等级越高滚得越快。
        static void BoostStat(StatsHolder stats, StatType type)
        {
            var mod = stats[type];
            if (mod == null) return;
            float bonus = MultBonusField != null ? (float)MultBonusField.GetValue(mod) : 0f;
            mod.AddMultiplierBonus((1f + bonus) * (BoostPerLevel - 1f));
        }
    }
}