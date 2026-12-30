using System;
using System.Reflection;
using HarmonyLib;
using flanne;
using flanne.RuneSystem;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// 描述 getter 的后置补丁（不改变原版玩法行为）：
    ///   - 按资产名命中时用 DescriptionCatalog（由共享常量源 Tuning 拼装）替换整段文本，未列出资产保持原版文本；
    ///     原版 Powerup/GunEvolution 用 Mathf.FloorToInt 显示负百分比少 1% 的 bug 也一并修掉。
    ///   - Powerup / GunEvolution 的描述替换后再走 ProjectileSizeDescriptionCorrection，把「子弹大小 +X%」按
    ///     子弹大小对数曲线改写成当前玩家当前状态下的实际边际增益。
    ///
    /// 以前这段描述补丁挂在 LMaxBalance 的 PatchAll 上；按“平衡调整改行为、优化修复不改行为”的拆分，
    /// 挪到本模组并改为 Install 手动安装（优先最后执行，确保覆盖掉其它模组已替换的描述）。
    /// </summary>
    internal static class DescriptionPatches
    {
        internal static void Install(Harmony harmony)
        {
            PatchGetter(harmony, typeof(Powerup), "description", nameof(PowerupDescriptionPostfix));
            PatchGetter(harmony, typeof(GunEvolution), "description", nameof(GunEvolutionDescriptionPostfix));
            PatchGetter(harmony, typeof(CharacterData), "description", nameof(CharacterDescriptionPostfix));
            PatchGetter(harmony, typeof(RuneData), "description", nameof(RuneDescriptionPostfix));
            PatchGetter(harmony, typeof(GunData), "description", nameof(GunDataDescriptionPostfix));
        }

        private static void PatchGetter(Harmony harmony, Type type, string propertyName, string postfixName)
        {
            MethodInfo getter = AccessTools.PropertyGetter(type, propertyName);
            MethodInfo postfix = typeof(DescriptionPatches).GetMethod(postfixName, BindingFlags.Static | BindingFlags.NonPublic);
            if (getter == null || postfix == null) return;

            harmony.Patch(
                getter,
                postfix: new HarmonyMethod(postfix)
                {
                    priority = Priority.Last
                });
        }

        private static void PowerupDescriptionPostfix(Powerup __instance, ref string __result)
        {
            if (__instance == null) return;
            string desc = DescriptionCatalog.Powerup(__instance.name);
            if (desc != null) __result = desc;
            __result = ProjectileSizeDescriptionCorrection.Rewrite(
                __result,
                ProjectileSizeDescriptionCorrection.GetPowerupStatChanges(__instance));
        }

        private static void GunEvolutionDescriptionPostfix(GunEvolution __instance, ref string __result)
        {
            if (__instance == null) return;
            string desc = DescriptionCatalog.GunEvolution(__instance.name);
            if (desc != null) __result = desc;
            __result = ProjectileSizeDescriptionCorrection.Rewrite(
                __result,
                ProjectileSizeDescriptionCorrection.GetGunEvolutionStatChanges(__instance));
        }

        private static void CharacterDescriptionPostfix(CharacterData __instance, ref string __result)
        {
            if (__instance == null) return;
            string desc = DescriptionCatalog.Character(__instance.name);
            if (desc != null) __result = desc;
        }

        private static void RuneDescriptionPostfix(RuneData __instance, ref string __result)
        {
            if (__instance == null) return;
            string desc = DescriptionCatalog.Rune(__instance.name);
            if (desc != null) __result = desc;
        }

        private static void GunDataDescriptionPostfix(GunData __instance, ref string __result)
        {
            if (__instance == null) return;
            string desc = DescriptionCatalog.GunData(__instance.name);
            if (desc != null) __result = desc;
        }
    }
}