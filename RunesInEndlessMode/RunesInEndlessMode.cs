using System;
using BepInEx;
using HarmonyLib;
using flanne;

namespace RunesInEndlessMode
{
    // 无尽模式可用符文 / Runes in Endless Mode
    // 原版机制（已用 Cecil 确认）：无尽模式的 MapData.runesDisabled = true，
    // LoadoutInitializer.Start 里唯一一处读取 runesDisabled：为真就直接 return，整段跳过 Loadout.RuneSelection 的 RuneData.Apply(player)。
    // 本模组：在 Start 执行期间临时把 runesDisabled 置 false，让原版流程原样把玩家装备的符文应用上去；Start 结束后还原原值，
    // 不改动 ScriptableObject 资产数据本身，别处（以及以后版本）看到的仍是原版语义。
    [BepInPlugin(GUID, PluginName, Version)]
    public class RunesInEndlessModePlugin : BaseUnityPlugin
    {
        public const string GUID = "com.lmaxrouter.mtd.runesinendlessmode";
        public const string PluginName = "Runes in Endless Mode";
        public const string Version = "1.0.0";

        internal void Awake()
        {
            new Harmony(GUID).PatchAll();
            Logger.LogMessage("[RunesInEndlessMode] Awake — 无尽模式可用符文 armed");
        }
    }

    // 注意：LoadoutInitializer.Start 是 private 的实例方法，Harmony 按名字 "Start" 补丁即可。
    [HarmonyPatch(typeof(LoadoutInitializer), "Start")]
    internal static class EndlessRunesPatch
    {
        // Prefix：Start 走到 ldfld MapData::runesDisabled 之前把闸门临时放开。
        // __state 记录「这次是否真的改过」，Postfix 据此决定要不要还原。
        static void Prefix(out bool __state)
        {
            __state = false;
            try
            {
                var map = SelectedMap.MapData;
                if (map != null && map.runesDisabled)
                {
                    map.runesDisabled = false;
                    __state = true;
                    var runes = Loadout.RuneSelection;
                    UnityEngine.Debug.Log("[RunesInEndlessMode] 临时放开 runesDisabled（地图 " + map.name + "，已选符文 " + (runes != null ? runes.Count : 0) + " 个）");
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[RunesInEndlessMode] Prefix 失败: " + e);
            }
        }

        // Postfix：符文应用完毕后把 runesDisabled 还原成 true，保持原版资产语义。
        static void Postfix(bool __state)
        {
            if (!__state) return;
            try
            {
                var map = SelectedMap.MapData;
                if (map != null) map.runesDisabled = true;
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[RunesInEndlessMode] Postfix 失败: " + e);
            }
        }
    }
}