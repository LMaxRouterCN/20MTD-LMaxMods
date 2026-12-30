using BepInEx;
using HarmonyLib;

namespace LMaxBalance
{
    /// <summary>
    /// LMax 的平衡调整（原名 LMax Balance and Descriptions，1.1.1 起缩短为 LMax Balance；只放会改变原版玩法的部分）。
    ///
    /// 职责边界：
    ///   - 本模组：修改原版玩法行为 —— 成长符文 +5%/阶、暖流 0.5%、有希冻结追加伤害 = 子弹伤害 ×2、
    ///     女忍上限 20 层、超频效应低弹药自动装填变慢、子弹大小对数递减曲线（含移除 5 倍上限）。
    ///   - 描述修正（Tuning 拼装 + getter 补丁）不改变玩法行为，已挪到 LMaxOptimizationsAndFixes；
    ///     两个模组通过 Shared/LMaxTuning.cs 源码级共享常量，不互相引用 DLL。
    ///
    /// 实现分层：
    ///   - Shared/LMaxTuning.cs：共享数值常量与子弹大小曲线纯公式，本 DLL 与优化修复 DLL 各自编译一份。
    ///   - BalancePatches：把原版组件字段/协程同步为常量（行为补丁，Harmony 自动安装）。
    ///   - ProjectileSizeCurve：子弹大小曲线的两个会改行为的挂点（Harmony 自动安装）。
    /// </summary>
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class BalancePlugin : BaseUnityPlugin
    {
        // 1.1.1 起改名：LMaxBalance → LMaxBalance（描述修正已拆到 LMaxOptimizationsAndFixes，本模组只管会改变玩法的平衡调整）
        public const string PluginGuid = "com.lmaxrouter.mtd.balance";
        public const string PluginName = "LMax Balance";
        public const string PluginVersion = "1.1.1";

        internal static BalancePlugin Instance;

        private void Awake()
        {
            Instance = this;

            // PatchAll 会安装本程序集里所有带 HarmonyPatch 的补丁：
            // BalancePatches（成长/暖流/有希/女忍/超频效应）和 ProjectileSizeCurve（子弹大小对数曲线 + 移除 5 倍上限）。
            // 描述修正已挪到 LMaxOptimizationsAndFixes，不在这里安装。
            new Harmony(PluginGuid).PatchAll();
            Logger.LogInfo(PluginName + " " + PluginVersion + " loaded.");
        }
    }
}