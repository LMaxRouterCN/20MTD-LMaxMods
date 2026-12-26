using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using flanne;
using flanne.PerkSystem;
using flanne.PerkSystem.Actions;
using UnityEngine;

namespace TomeOfGlassNoInstantKill
{
    [BepInPlugin(GUID, PluginName, Version)]
    public class TomeOfGlassPlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.tomeofglass.noinstantkill";
        public const string PluginName = "Tome of Glass - No Instant Kill";
        public const string Version = "1.0.0";

        internal void Awake()
        {
            new Harmony(GUID).PatchAll();
            Logger.LogMessage("[TomeOfGlass] Awake — 玻璃之书：不再秒杀，受到伤害 ×5");
        }
    }

    // 玻璃之书（Tome of Glass）的识别：原版效果链 = InstantTrigger → ApplyPlayerBuffAction → OnPlayerHurtTrigger → KillPlayerAction。
    // 全图鉴 167 个词条里只有它带 KillPlayerAction，所以「词条 effects 里有 KillPlayerAction」就是它，不依赖当前语言文本。
    internal static class TomeUtil
    {
        static readonly FieldInfo EffectsField = AccessTools.Field(typeof(Powerup), "effects");
        static readonly FieldInfo ActionField = AccessTools.Field(typeof(PerkEffect), "action");
        static readonly FieldInfo EquippedField = AccessTools.Field(typeof(flanne.PerkSystem.PlayerPerks), "_equippedPerks");

        internal static bool IsTomePowerup(Powerup p)
        {
            if (p == null || EffectsField == null) return false;
            var effects = EffectsField.GetValue(p) as PerkEffect[];
            if (effects == null) return false;
            for (int i = 0; i < effects.Length; i++)
            {
                var e = effects[i];
                if (e == null) continue;
                if (ActionField.GetValue(e) is KillPlayerAction) return true;
            }
            return false;
        }

        internal static bool PlayerHasTome()
        {
            var pc = PlayerController.Instance;
            if (pc == null || pc.playerPerks == null || EquippedField == null) return false;
            var list = EquippedField.GetValue(pc.playerPerks) as List<Powerup>;
            if (list == null) return false;
            for (int i = 0; i < list.Count; i++)
                if (IsTomePowerup(list[i])) return true;
            return false;
        }
    }

    // 1) 受伤 ×5：CheckCollision 里原本 TakeDamage(ai.damageToPlayer)，多数敌人是 1 点；有玻璃之书时放大 5 倍
    [HarmonyPatch(typeof(PlayerHealth), "TakeDamage")]
    internal static class TakeDamageX5
    {
        static void Prefix(PlayerHealth __instance, ref int damage)
        {
            try
            {
                if (damage <= 0) return;
                if (!TomeUtil.PlayerHasTome()) return;
                damage *= 5;
            }
            catch (Exception e) { Debug.LogWarning("[TomeOfGlass] TakeDamage prefix failed: " + e); }
        }
    }

    // 2) 不再秒杀：OnPlayerHurtTrigger → KillPlayerAction.Activate → PlayerHealth.AutoKill()（直接 hp=0）
    //    有玻璃之书时跳过它，伤害已经由上面的 TakeDamage 前缀按 5 倍结算；血量打到 0 仍会照常触发 onDeath
    [HarmonyPatch(typeof(KillPlayerAction), "Activate")]
    internal static class NoInstantKill
    {
        static bool Prefix()
        {
            try
            {
                if (TomeUtil.PlayerHasTome()) return false;
            }
            catch (Exception e) { Debug.LogWarning("[TomeOfGlass] KillPlayerAction prefix failed: " + e); }
            return true;
        }
    }

    // 3) 描述同步：原版「造成…双倍。但受到任何伤害会立即死亡。」→ 受伤变 5 倍
    [HarmonyPatch(typeof(Powerup), "get_description")]
    internal static class DescriptionPatch
    {
        const string ZhDesc = "造成的所有伤害都是双倍。但受到的伤害变为 5 倍。";
        const string EnDesc = "All damage dealt is doubled. Damage taken is multiplied by 5 instead of killing you instantly.";

        static void Postfix(Powerup __instance, ref string __result)
        {
            try
            {
                if (!TomeUtil.IsTomePowerup(__instance)) return;
                string name = __instance.nameString ?? "";
                bool zh = name.IndexOf("玻璃", StringComparison.Ordinal) >= 0
                          || (__result != null && __result.IndexOf("立即死亡", StringComparison.Ordinal) >= 0);
                __result = zh ? ZhDesc : EnDesc;
            }
            catch (Exception e) { Debug.LogWarning("[TomeOfGlass] description patch failed: " + e); }
        }
    }
}