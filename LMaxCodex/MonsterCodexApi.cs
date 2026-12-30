using System;

namespace LMaxCodex
{
    // 怪物图鉴入口协议（跨模组可选对接，版本 1）。
    //
    // 设计目标：让任何模组（包括「LMax的怪物和出怪」）不用引用 LMaxCodex.dll，也能通过反射或直接调用补全图鉴信息；
    // LMaxCodex 不依赖任何调用方，调用方缺席或 Codex 缺席都互不影响。
    //
    // 发现规则：LMaxCodex 会扫描运行时所有「同一 GameObject 上同时带 AIComponent + Health」的 prefab/对象，
    // 按 CleanName(根物体名) 去重后自动生成基础条目；本协议只负责在这些动态发现结果之上补充人工元数据。
    //
    // 协议方法（均为 public static，参数全部是 string，方便反射调用）：
    //   RegisterMonster(string key, string name, string description, string group)
    //       - key：代码内注册名（prefab 根物体名，实例后缀会自动清理）
    //       - name：中文名；传空字符串 = 保留已有值 / 未知时只显示注册名
    //       - description：介绍文案；传空字符串 = 保留已有值 / 不编造介绍
    //       - group：分组（普通敌人 / 精英敌人 / Boss / 召唤物 / 隐藏事件 / 其他）；传空 = 保留已有值
    //       重复调用按字段非空覆盖，同 key 后写入的字段生效。
    //   AddSpawnSource(string key, string source)
    //       - 给指定怪物的「出没」行追加一条模组来源说明，自动去重；
    //       - 即使该怪物不在原版 MapData 出怪表里，只要注册过来源，也会显示这一行。
    //   Refresh()
    //       - 让缓存失效并在下次打开图鉴时重新扫描；模组在运行时才加载新的怪物 prefab 后调用。
    //
    // 反射示例（调用方无需编译引用 LMaxCodex.dll）：
    //   var t = Type.GetType("LMaxCodex.MonsterCodexApi, LMaxCodex");
    //   t?.GetMethod("AddSpawnSource")?.Invoke(null, new object[] { "BrainMonster", "LMax的怪物和出怪：..." });
    public static class MonsterCodexApi
    {
        /// <summary>协议版本号，便于以后不兼容扩展时识别。</summary>
        public const string ProtocolVersion = "1";

        /// <summary>注册或覆盖一个怪物条目的中文名 / 介绍 / 分组。</summary>
        public static void RegisterMonster(string key, string name, string description, string group)
        {
            CodexMonsters.RegisterMetadata(key, name, description, group);
        }

        /// <summary>给指定怪物的「出没」行追加一条模组来源说明（自动去重）。</summary>
        public static void AddSpawnSource(string key, string source)
        {
            CodexMonsters.AddExtraSpawnSource(key, source);
        }

        /// <summary>标记怪物图鉴缓存失效，下次打开第 5 页时重新扫描运行时 prefab 与地图数据。</summary>
        public static void Refresh()
        {
            CodexMonsters.Invalidate();
        }
    }
}