using System.Collections;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using flanne;
using flanne.PerkSystem.Triggers;
using flanne.Player.Buffs;
using flanne.RuneSystem;
using LMaxShared;

namespace LMaxBalance
{
    /// <summary>
    /// 运行时行为补丁：只把原版组件的字段同步成共享常量源（Shared/LMaxTuning.cs）的常量，不复制原版逻辑。
    /// 描述修正已拆到 LMaxOptimizationsAndFixes；两边通过同一份共享常量源文件保持数值一致，DLL 之间不互相引用。
    /// </summary>
    internal static class BalancePatches
    {
        // ====================================================================================
        // 成长符文：经验倍率 +5%/阶（原版资产是 0.02）
        // ====================================================================================
        [HarmonyPatch(typeof(GrowthRune), "Init")]
        private static class GrowthRuneInitPatch
        {
            private static readonly FieldInfo XpField = AccessTools.Field(typeof(GrowthRune), "xpMultiplierPerLevel");
            private static readonly FieldInfo HpDropField = AccessTools.Field(typeof(GrowthRune), "levelPerHPDrop");

            private static void Prefix(GrowthRune __instance)
            {
                XpField?.SetValue(__instance, Tuning.GrowthXpPerLevel);
                HpDropField?.SetValue(__instance, Tuning.GrowthLevelsPerHpDrop);
            }
        }

        // ====================================================================================
        // 暖流：给予燃烧时回血几率 0.5%（原版资产是 0.0005）
        // ====================================================================================
        [HarmonyPatch(typeof(OnBurnTrigger), nameof(OnBurnTrigger.OnEquip))]
        private static class OnBurnTriggerEquipPatch
        {
            private static readonly FieldInfo ChanceField = AccessTools.Field(typeof(OnBurnTrigger), "chanceToTrigger");

            private static void Prefix(OnBurnTrigger __instance)
            {
                ChanceField?.SetValue(__instance, Tuning.SoothingWarmthChance);
            }
        }

        // ====================================================================================
        // 有希：冰霜蝴蝶对已冻结敌人造成子弹伤害 ×2（原版 FreezeOrHarm.damageAmount = 0）
        // PeriodicGameObjectActivator 目前只被 PF_FrostMoth 使用，所以可以直接在该组件激活时补伤害。
        // ====================================================================================
        [HarmonyPatch(typeof(PeriodicGameObjectActivator), "ActivateObject")]
        private static class FrostMothDamagePatch
        {
            private static readonly FieldInfo ObjField = AccessTools.Field(typeof(PeriodicGameObjectActivator), "obj");

            private static void Prefix(PeriodicGameObjectActivator __instance)
            {
                var target = ObjField?.GetValue(__instance) as GameObject;
                if (target == null) return;
                var freezeOrHarm = target.GetComponent<FreezeOrHarm>();
                if (freezeOrHarm == null) return;
                var player = PlayerController.Instance;
                if (player == null || player.gun == null) return;
                freezeOrHarm.damageAmount = Mathf.RoundToInt(player.gun.damage * Tuning.YukiFrozenDamageMultiplier);
            }
        }

        // ====================================================================================
        // 女忍：上限 20 层（原版预制体 maxTicks = 5），其余同层参数也统一从常量写入
        // ====================================================================================
        [HarmonyPatch(typeof(FireRateAndPierceOnNotHurt), "Start")]
        private static class KunoichiStartPatch
        {
            private static readonly FieldInfo FireRateField = AccessTools.Field(typeof(FireRateAndPierceOnNotHurt), "fireRateBoostPerTick");
            private static readonly FieldInfo PierceField = AccessTools.Field(typeof(FireRateAndPierceOnNotHurt), "pierceBoostPerTick");
            private static readonly FieldInfo SecsField = AccessTools.Field(typeof(FireRateAndPierceOnNotHurt), "secsPerTick");
            private static readonly FieldInfo MaxTicksField = AccessTools.Field(typeof(FireRateAndPierceOnNotHurt), "maxTicks");

            private static void Prefix(FireRateAndPierceOnNotHurt __instance)
            {
                FireRateField?.SetValue(__instance, Tuning.KunoichiFireRatePerTick);
                PierceField?.SetValue(__instance, Tuning.KunoichiPiercePerTick);
                SecsField?.SetValue(__instance, Tuning.KunoichiSecsPerTick);
                MaxTicksField?.SetValue(__instance, Tuning.KunoichiMaxTicks);
            }
        }

        // ====================================================================================
        // 超频效应（1）：燃烧伤害来自 PF_OverheatGun 的 BurnOnHitBelowAmmoThreshold（2 → 9，阈值 75%）
        // 这里把字段同步成常量，保证描述与运行时一致。
        // ====================================================================================
        [HarmonyPatch(typeof(BurnOnHitBelowAmmoThreshold), "Start")]
        private static class OverheatBurnThresholdPatch
        {
            private static void Prefix(BurnOnHitBelowAmmoThreshold __instance)
            {
                __instance.burnDamge = Tuning.OverheatBurnDamage;
                __instance.burnDamageBelowThreshold = Tuning.OverheatLowAmmoBurnDamage;
                __instance.percentThreshold = Tuning.OverheatLowAmmoThreshold;
            }
        }

        // ====================================================================================
        // 超频效应（2）：低弹药时自动装填大幅变慢（原版 RegenerateAmmoBuff 固定 0.2 秒/发，没有阈值判断）
        // 直接替换 OnAttach 启动的协程，保留原版 OnUnattach 的 StopCoroutine(_regenCoroutine) 语义。
        // ====================================================================================
        [HarmonyPatch(typeof(RegenerateAmmoBuff), nameof(RegenerateAmmoBuff.OnAttach))]
        private static class OverheatRegenerateAmmoPatch
        {
            private static readonly FieldInfo GunField = AccessTools.Field(typeof(RegenerateAmmoBuff), "gun");
            private static readonly FieldInfo AmmoField = AccessTools.Field(typeof(RegenerateAmmoBuff), "ammo");
            private static readonly FieldInfo CoroutineField = AccessTools.Field(typeof(RegenerateAmmoBuff), "_regenCoroutine");

            private static bool Prefix(RegenerateAmmoBuff __instance)
            {
                var player = PlayerController.Instance;
                if (player == null || player.gun == null || player.ammo == null) return true;

                GunField?.SetValue(__instance, player.gun);
                AmmoField?.SetValue(__instance, player.ammo);
                var co = RegenAmmoCR(player.gun, player.ammo);
                CoroutineField?.SetValue(__instance, co);
                player.ammo.StartCoroutine(co);
                return false;
            }

            // 与原版 RegenAmmoCR 完全同构，只多了一个“弹药比例 ≤ 阈值时把间隔乘上慢速倍率”的判断。
            private static IEnumerator RegenAmmoCR(Gun gun, Ammo ammo)
            {
                float timer = 0f;
                while (true)
                {
                    yield return null;
                    if (gun != null && ammo != null && !gun.isShooting && ammo.amount != 0)
                    {
                        float ratio = ammo.max > 0 ? (float)ammo.amount / ammo.max : 1f;
                        float interval = ratio <= Tuning.OverheatLowAmmoThreshold
                            ? Tuning.OverheatAutoReloadInterval * Tuning.OverheatLowAmmoIntervalMultiplier
                            : Tuning.OverheatAutoReloadInterval;
                        timer += Time.deltaTime;
                        if (timer > interval)
                        {
                            timer -= interval;
                            ammo.GainAmmo(Tuning.OverheatAmmoPerRegen);
                        }
                    }
                }
            }
        }
    }
}