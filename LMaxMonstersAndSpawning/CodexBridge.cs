using System;
using System.Reflection;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 与 LMaxCodex 的可选软对接（不引用 LMaxCodex.dll，对方未安装或未加载时全部静默跳过）。
    // 协议入口：LMaxCodex.MonsterCodexApi（public static，参数全为 string）
    //   RegisterMonster(key, name, description, group)
    //   AddSpawnSource(key, source)
    //   Refresh()
    internal static class CodexBridge
    {
        const string ApiTypeName = "LMaxCodex.MonsterCodexApi";
        const string AssemblyName = "LMaxCodex";

        static bool resolved;
        static MethodInfo addSpawnSourceMethod;
        static MethodInfo registerMonsterMethod;

        // 首次调用时通过反射解析 LMaxCodex 的入口协议类型与方法；找不到就保持 no-op
        static void Resolve()
        {
            if (resolved) return;
            resolved = true;
            try
            {
                Type apiType = Type.GetType(ApiTypeName + ", " + AssemblyName, false);
                if (apiType == null)
                {
                    var assemblies = AppDomain.CurrentDomain.GetAssemblies();
                    for (int i = 0; i < assemblies.Length; i++)
                    {
                        var asm = assemblies[i];
                        if (asm == null) continue;
                        if (!string.Equals(asm.GetName().Name, AssemblyName, StringComparison.OrdinalIgnoreCase)) continue;
                        apiType = asm.GetType(ApiTypeName, false);
                        if (apiType != null) break;
                    }
                }
                if (apiType == null) return;
                const BindingFlags flags = BindingFlags.Public | BindingFlags.Static;
                addSpawnSourceMethod = apiType.GetMethod(
                    "AddSpawnSource", flags, null, new[] { typeof(string), typeof(string) }, null);
                registerMonsterMethod = apiType.GetMethod(
                    "RegisterMonster", flags, null,
                    new[] { typeof(string), typeof(string), typeof(string), typeof(string) }, null);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 解析 LMaxCodex 入口协议失败: " + e);
            }
        }

        // 给指定怪物追加一条「出没」来源说明（例如本模组的森林·无尽树后出怪）
        internal static void AddSpawnSource(string key, string source)
        {
            Resolve();
            if (addSpawnSourceMethod == null) return;
            try { addSpawnSourceMethod.Invoke(null, new object[] { key, source }); }
            catch (Exception e) { Debug.LogWarning("[LMax的怪物和出怪] 注册图鉴出没来源失败: " + e); }
        }

        // 注册/覆盖怪物条目的中文名、介绍、分组；本模组暂时用不到，保留给后续新增怪物时调用
        internal static void RegisterMonster(string key, string name, string description, string group)
        {
            Resolve();
            if (registerMonsterMethod == null) return;
            try { registerMonsterMethod.Invoke(null, new object[] { key, name, description, group }); }
            catch (Exception e) { Debug.LogWarning("[LMax的怪物和出怪] 注册图鉴怪物词条失败: " + e); }
        }
    }
}