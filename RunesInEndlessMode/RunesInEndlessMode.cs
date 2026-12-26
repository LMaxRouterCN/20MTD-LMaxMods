using System;
using System.Reflection;
using BepInEx;
using HarmonyLib;
using flanne;
using flanne.UI;
using TMPro;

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
        public const string Version = "1.0.2";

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

    // 模式选择界面的描述文字：ToggleGroupMenu<MapData> 选中项一变就调 MapDescription.Refresh()，
    // 里面只做 descriptionTMP.text = data.description。Postfix 里把「符文不可用」那个模式（runesDisabled=true）的描述里
    // 最后那一句（「符文不可用。」/「Runes disabled.」等）换成模组文案，前面的得分/多次升级说明原样保留。
    [HarmonyPatch(typeof(MapDescription), "Refresh")]
    internal static class EndlessDescriptionPatch
    {
        internal const string NewSentence = "[RunesInEndlessMode]: 无尽模式中符文依然可用!";
        static readonly FieldInfo DescTmpF = AccessTools.Field(typeof(MapDescription), "descriptionTMP");

        // 原版中文："挑战更高得分吧！<br>升级可以多次选择!<br>符文不可用。"
        // 只替换最后一句：有 <br> 就按最后一段换；没有就找「符文不可用」/ "Runes disabled" 位置；都找不到才整段换
        internal static string ReplaceLastSentence(string original)
        {
            if (string.IsNullOrEmpty(original)) return NewSentence;
            const string br = "<br>";
            int idx = original.LastIndexOf(br, StringComparison.OrdinalIgnoreCase);
            if (idx >= 0) return original.Substring(0, idx + br.Length) + NewSentence;
            int z = original.IndexOf("符文不可用", StringComparison.Ordinal);
            if (z >= 0) return original.Substring(0, z) + NewSentence;
            int e = original.IndexOf("Runes disabled", StringComparison.OrdinalIgnoreCase);
            if (e >= 0) return original.Substring(0, e) + NewSentence;
            return NewSentence;
        }

        static void Postfix(MapDescription __instance)
        {
            try
            {
                var data = __instance.data;
                if (data == null || !data.runesDisabled) return;
                var tmp = DescTmpF != null ? DescTmpF.GetValue(__instance) as TMP_Text : null;
                if (tmp != null) tmp.text = ReplaceLastSentence(data.description);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning("[RunesInEndlessMode] 描述替换失败: " + e);
            }
        }
    }
}