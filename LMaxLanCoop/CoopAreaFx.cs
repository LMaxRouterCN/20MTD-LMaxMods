using flanne;
using HarmonyLib;
using UnityEngine;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.8.1：挂在主机侧 EnemyAreaProjectile 上的同步标记，记录本次范围弹体广播给房客的
    /// 指示圈 / 爆炸回放标识与落点，供命中时发送对应结束与爆炸特效。
    /// 只存在于主机本地对象，不参与快照，也不会在房客端创建。
    /// </summary>
    internal sealed class CoopAreaProjectileSync : MonoBehaviour
    {
        internal int IndicatorFxId;
        internal int DamageFxId;
        internal string IndicatorPrefabName;
        internal string DamagePrefabName;
        internal Vector2 TargetPos;
        internal bool ImpactSent;
    }

    // 0.8.1：原版 EnemyAreaProjectile（罗戈格等敌人的范围落点弹体）直接 Instantiate、不走对象池，
    // 不会被池化特效监听或弹体快照捕获；这里在主机调用 TargetPos 时广播落点指示圈给房客。
    [HarmonyPatch(typeof(EnemyAreaProjectile), nameof(EnemyAreaProjectile.TargetPos))]
    internal static class EnemyAreaProjectile_TargetPos_Patch
    {
        private static void Postfix(EnemyAreaProjectile __instance, Vector2 pos, float duration)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：只有房主战斗需要广播范围弹体落点圈；单人/其他阶段跳过 helper 调用
            if (s != null && s.IsHostActive) s.OnHostEnemyAreaProjectileStarted(__instance, pos, duration);
        }
    }

    // 0.8.1：落点到达瞬间（原版生成伤害预制体前）广播爆炸视觉并结束指示圈；只做视觉回放，伤害仍由主机权威判定。
    [HarmonyPatch(typeof(EnemyAreaProjectile), "OnTargetReached")]
    internal static class EnemyAreaProjectile_OnTargetReached_Patch
    {
        private static void Prefix(EnemyAreaProjectile __instance)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：同上，只有房主战斗需要广播爆炸视觉
            if (s != null && s.IsHostActive) s.OnHostEnemyAreaProjectileImpact(__instance);
        }
    }
}
