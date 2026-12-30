using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;
using flanne;
using LMaxShared;

namespace LMaxBalance
{
    /// <summary>
    /// 子弹大小对数递减曲线（平衡调整 1.1.0）—— 会改变原版玩法的部分放在这里：
    ///
    ///     f(x) = ln(1 + b * x) / ln(1 + b)
    ///
    /// x 是原版 ProjectileSize 属性算出来的原始倍率（无加成 x = 1），b 在共享常量源 Tuning.ProjectileSizeCurveB（默认 0.6）。
    /// 曲线纯公式放在 Shared/LMaxTuning.cs 的 ProjectileSizeCurveMath 里，优化和修复模组的描述修正编译同一份源码，
    /// 两个 DLL 之间没有程序集依赖。
    ///
    /// 这里只做两件会改变原版行为的事：
    ///   1. Gun.GetProjectileRecipe 后置：把 recipe.size 从原版属性倍率 x 改成 f(x)。
    ///      原版枪、M.A.D.M.A.N.（直接读 recipe.size）以及读取 recipe.size 的召唤/技能都会走曲线。
    ///   2. Projectile.size setter 前缀：原版把 size 硬钳在 0..5；曲线结果超过 5 时绕过上限直接调用虚方法 SetSize
    ///      （保留 ProjectileExplosive.SetSize 同步爆炸范围的分发），0..5 完全走原版路径。
    ///
    /// 升级选择界面的「子弹大小 +X%」描述修正不改变玩法行为，放在 LMaxOptimizationsAndFixes 的 DescriptionPatches 里。
    /// </summary>
    internal static class ProjectileSizeCurvePatches
    {
        // ====================================================================================
        // 1) Gun.GetProjectileRecipe 后置：recipe.size = f(recipe.size)
        // ====================================================================================
        [HarmonyPatch(typeof(Gun), nameof(Gun.GetProjectileRecipe))]
        private static class GetProjectileRecipePatch
        {
            private static void Postfix(ProjectileRecipe __result)
            {
                if (__result == null) return;
                __result.size = ProjectileSizeCurveMath.Apply(__result.size);
            }
        }

        // ====================================================================================
        // 2) Projectile.size setter 前缀：>5 时绕过原版 Clamp(0,5) 上限，0..5 保持原版行为
        // ====================================================================================
        [HarmonyPatch(typeof(Projectile), "set_size")]
        private static class ProjectileSizeSetterPatch
        {
            // 只在安装时反射查一次 protected 虚方法 Projectile.SetSize
            private static readonly MethodInfo SetSizeMethod = AccessTools.Method(typeof(Projectile), "SetSize");

            private static bool Prefix(Projectile __instance, float __0)
            {
                // 0..5 完全走原版 setter，避免影响任何正常范围的值
                if (__0 <= 5f) return true;

                // 找不到 SetSize 或实例异常时退回原版，让原版继续钳到 5，保证不崩
                if (__instance == null || SetSizeMethod == null) return true;

                try
                {
                    // 反射调用 protected SetSize 会按虚方法分发：ProjectileExplosive.SetSize 会同步 _explosionSize
                    SetSizeMethod.Invoke(__instance, new object[] { Mathf.Max(0f, __0) });
                    return false;   // 已执行 SetSize，跳过原版 setter 的 Clamp(0,5)
                }
                catch (Exception)
                {
                    return true;
                }
            }
        }
    }
}