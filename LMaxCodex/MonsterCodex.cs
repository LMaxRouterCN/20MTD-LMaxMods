using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using flanne;
using UnityEngine;

namespace LMaxCodex
{
    // ============ 怪物图鉴：原版怪物静态词条 + 运行时数据聚合 ============
    // 设计原则：
    // 1. 注册名、中文名、介绍、分组是静态知识（原版没有怪物介绍文案，必须手写），放在 Defs 里；
    // 2. 生命、移速、加速、触发距离、冷却、出没地图/时间/实战生命全部从原版活对象读取：
    //    AIComponent / Health 来自 Resources.FindObjectsOfTypeAll（标题界面即可扫到全部 prefab），
    //    MapData.SpawnSession / BossSpawn 来自 Resources.FindObjectsOfTypeAll<MapData>()；
    // 3. 后续原版或平衡模组改了数值/出怪表，图鉴不需要改代码就会跟着变；
    // 4. 图标用游戏原版 Sprite 离线抽取成 PNG 嵌进 DLL（部分 prefab 的主 SpriteRenderer 由 Animator 驱动、
    //    静态 sprite 为 null，例如 Boomer / PF_YogsBoomer，运行时直接取 prefab 图标会拿不到）。
    internal sealed class MonsterDef
    {
        internal string Key;        // 代码内注册名（prefab 根 GameObject 名字，去掉场景实例的 " (n)" 后缀）
        internal string Name;       // 自取中文名
        internal string Group;      // 普通 / 精英 / Boss / 召唤物 / 隐藏
        internal string Desc;       // 手写介绍（含机制与关键数值）
        internal string SpawnHint;  // 覆盖出怪表摘要（召唤物 / 森林隐藏事件等不在 MapData 里的来源）
    }

    internal sealed class MonsterInfo
    {
        internal MonsterDef Def;
        internal bool HasPrefab;
        internal int BaseHp;            // prefab 上的 Health.maxHP（普通出怪会被 HordeSpawner 覆盖，只有召唤物/隐藏单位用它）
        internal float Speed;           // AIComponent.baseMaxMoveSpeed
        internal float Acceleration;    // AIComponent.baseAcceleration
        internal float TriggerRadius;   // sqrt(AIComponent.specialRangeSqr)，没有特殊技为 0
        internal float Cooldown;        // AIComponent.specialCooldown
        internal string StatsLine;      // 运行时拼装：生命/移速/加速/触发距离/冷却
        internal string SpawnLine;      // 运行时拼装：出没地图/波次/实战生命/模组来源
        internal Sprite RuntimeIcon;    // 没有嵌入 PNG 时的兜底图标：从已发现 prefab 的 SpriteRenderer 取
    }

    internal static class CodexMonsters
    {
        internal static List<MonsterInfo> All = new List<MonsterInfo>();
        internal static bool Cached;

        internal static readonly List<MonsterDef> Defs = new List<MonsterDef>
        {
            // ---------- 普通敌人 ----------
            new MonsterDef
            {
                Key = "BrainMonster", Name = "脑怪", Group = "普通敌人",
                Desc = "最基础的追击怪，没有特殊技能，只会朝玩家方向持续加速靠近。单只威胁很低，但常常成群出现，被围住时容易连续吃到接触伤害。森林·无尽的模组扩展中，从开局 5 分钟后还会每 4 秒从玩家附近的树后钻出（基础同时最多 50 只，单次数量 / 频率 / 上限随游戏时间线性增长，默认每分钟 +5%，数值可在模组配置里调整）。",
            },
            new MonsterDef
            {
                Key = "PF_SquidMonster", Name = "鱿鱼怪", Group = "普通敌人",
                Desc = "神殿地图最常见的基础杂兵，没有特殊能力，靠稳定追击和数量消耗走位空间。血量和脑怪同档，适合用穿透或范围伤害成片清理。森林·无尽中已由模组按神殿原时段补入出怪表：开局到 20 分钟按原时段混入，20 分钟后随每轮 10 分钟循环按 0.5 倍时间轴循环出现。",
            },
            new MonsterDef
            {
                Key = "Lamprey", Name = "盲鳗", Group = "普通敌人",
                Desc = "没有特殊技能的快速冲锋怪，移速比脑怪更快，后期会成片涌来。血量偏低，但数量堆起来后会迅速封住退路。",
            },
            new MonsterDef
            {
                Key = "Boomer", Name = "自爆虫", Group = "普通敌人",
                Desc = "贴近到约 1.3 格内会先闪烁并发出警告音 0.5 秒，随后自爆。不要让它贴脸；血量低、数量多，提前在安全距离点掉最省事。",
            },
            new MonsterDef
            {
                Key = "BigBoomer", Name = "巨型自爆虫", Group = "普通敌人",
                Desc = "缓慢逼近的重型自爆虫，进入约 2 格范围后会闪烁蓄爆 1.5 秒，爆炸范围比普通自爆虫大得多。神殿 2 分钟后开始成对出现；森林·无尽开局 20 分钟内只有原版循环外的补入怪，20 分钟后按原版循环时段出现；犹格在森林·无尽登场时还会额外携带 5 只巨型自爆虫从同侧出现。血厚且移速慢，适合边退边打。",
            },
            new MonsterDef
            {
                Key = "EyeMonster", Name = "眼球怪", Group = "普通敌人",
                Desc = "远程炮台型敌人：进入约 6 格范围后会停下并转向玩家，每 5 秒射出一发速度 2 的眼球弹；离开射程后才会重新追击。利用走位骗弹后贴脸输出即可。",
            },
            new MonsterDef
            {
                Key = "PF_Cultist", Name = "邪教徒", Group = "普通敌人",
                Desc = "远程点射怪：进入约 4.5 格范围后每 5 秒朝玩家方向连开 3 枪，每枪间隔 0.5 秒。单发弹速不快，但三连发会封住直线走位。森林·无尽中已由模组按神殿原时段补入出怪表：开局到 20 分钟按原时段混入，20 分钟后随每轮 10 分钟循环按 0.5 倍时间轴循环出现。",
            },
            new MonsterDef
            {
                Key = "PF_EyeBat", Name = "眼蝠", Group = "普通敌人",
                Desc = "南瓜田的飞行射手：进入约 4.5 格范围后每 4 秒射出一发直线弹。移速快且会和女巫、南瓜怪混编，也会被死神在近身时召唤出来。森林·无尽中已由模组按南瓜田原时段补入出怪表：开局到 20 分钟按原时段混入，20 分钟后随每轮 10 分钟循环按 0.5 倍时间轴循环出现。",
            },
            new MonsterDef
            {
                Key = "PF_GhostMonster", Name = "幽灵", Group = "普通敌人",
                Desc = "无视同伴拥挤、直线穿行的追击怪，没有特殊技能。移速与脑怪相当但不会互相让位，所以包围成形得更快。森林·无尽中已由模组按南瓜田原时段补入出怪表：开局到 20 分钟按原时段混入，20 分钟后随每轮 10 分钟循环按 0.5 倍时间轴循环出现。",
            },
            new MonsterDef
            {
                Key = "PF_PumpkinMonster", Name = "南瓜怪", Group = "普通敌人",
                Desc = "南瓜田的基础杂兵，只会直线追击。单只没有威胁，后期波次会以极高密度铺满场地，考验范围清场能力。森林·无尽中已由模组按南瓜田原时段补入出怪表：开局到 20 分钟按原时段混入，20 分钟后随每轮 10 分钟循环按 0.5 倍时间轴循环出现。",
            },
            new MonsterDef
            {
                Key = "PF_WitchMonster", Name = "女巫", Group = "普通敌人",
                Desc = "没有特殊技能的慢速怪，但加速度很高，一旦起步就很难甩开。常与南瓜怪、眼蝠混编，负责在前排消耗火力。森林·无尽中已由模组按南瓜田原时段补入出怪表：开局到 20 分钟按原时段混入，20 分钟后随每轮 10 分钟循环按 0.5 倍时间轴循环出现。",
            },

            // ---------- 精英敌人（出怪表中的精英波，非 Boss） ----------
            new MonsterDef
            {
                Key = "ElderBrain", Name = "远古脑魔", Group = "精英敌人",
                Desc = "定期刷新在精英波里的巨型脑怪，只会追击，没有特殊技能。生命远高于杂兵且体型很大，靠近后的压迫感主要来自堵路，建议用单体爆发尽早清掉。",
            },
            new MonsterDef
            {
                Key = "SpawnerMonster", Name = "孵化者", Group = "精英敌人",
                Desc = "会缓慢旋转逼近的母巢型精英：进入约 5 格范围后每 2 秒前摇 0.2 秒并从周身 6 个出生点各召出 1 只孵化幼体（一次 6 只）。自身血量极高、移速慢，放着不管会很快把场地塞满，必须优先集火。",
            },
            new MonsterDef
            {
                Key = "WingedMonster", Name = "翼魔", Group = "精英敌人",
                Desc = "精英波里的高速飞行怪：移速 6、无视同伴拥挤，没有特殊技能。它不耍花招，但血厚且直线速度极快，走位空间被压缩时最容易撞上。",
            },

            // ---------- Boss ----------
            new MonsterDef
            {
                Key = "ShubNiggurath", Name = "莎布·尼古拉丝", Group = "Boss",
                Desc = "森林10 / 森林20 / 南瓜田的 5 分钟 Boss，森林·无尽开局 5 分钟与之后每轮循环 5 分钟也会出现。进入约 5.5 格范围后锁定玩家，蓄力 0.75 秒再以速度 20 沿直线猛冲，冷却 3 秒；冲撞前有明确的抬手动作，横向闪开即可。森林·无尽 30:00 后，任意莎布只要受伤跌到 50% 生命以下就会永久转为逃逸模式：不再冲撞玩家，沿原版行走动作在画面内随机游走并始终保持安全距离（回血也不会退出）；身边出现普通自爆虫 / 巨型自爆虫时会播放完整蓄力动画与音效并发动半距离冲锋，只有冲锋撞到自爆虫时才把它踹向玩家。",
            },
            new MonsterDef
            {
                Key = "Shoggoth", Name = "修格斯", Group = "Boss",
                Desc = "森林 20 分钟与无尽模式的后期 Boss，会一边旋转一边缓慢逼近。进入约 5 格范围后前摇 0.5 秒并释放激光，冷却 2 秒；自身移速慢，但激光覆盖范围很广，不要贴脸绕圈。森林·无尽中每轮循环由 3 只缩减为 2 只（保留 (0,10) 与 (15,-10) 两个出生点），开局 15:00 那一只保持原版不变。",
            },
            new MonsterDef
            {
                Key = "PF_Reaper", Name = "死神", Group = "Boss",
                Desc = "南瓜田 15 分钟 Boss，移速 15 直线高速追击。进入约 3 格范围后每 4 秒前摇 0.5 秒，连续两次从身旁的 2 个出生点召出眼蝠（共 4 只）；本体跑得比大多数敌人快，先清小怪再拉扯本体。森林·无尽中改为击杀里程碑 Boss：每累计击杀 5000 个敌方单位（含小怪、精英、召唤物、行走的树与所有 Boss，静止树不计）刷 1 只，跨多阈值会连续刷出；死神登场瞬间直接对玩家造成 1–2 点伤害，可被信仰守护的一次吸收挡掉。",
            },
            new MonsterDef
            {
                Key = "PF_Yog", Name = "犹格", Group = "Boss",
                Desc = "神殿 5 分钟 Boss，移速 15、会高速贴近玩家。进入约 3 格范围后每 4 秒前摇 0.5 秒，从 3 个喷口连续喷 3 批犹格自爆体（每批每个喷口 1 只，共 9 只）；喷出时带速度 5 的向外初速度，随后折返追人。森林·无尽中开局独立随机 10–20 分钟首次出现，之后每刷完一只立刻重新独立随机 10–20 分钟；每次登场都会携带 5 只巨型自爆虫，与犹格同方向（玩家右侧）出现。",
            },
            new MonsterDef
            {
                Key = "PF_HasturBoss", Name = "哈斯塔", Group = "Boss",
                Desc = "神殿 15 分钟 Boss，登场瞬间清空场上所有其他敌人。进入约 5.5 格范围后每 8 秒按固定顺序循环：在玩家周围约 3 格连续召出 3 根触手（间隔 0.25 秒）→ 蓄力 0.75 秒后以速度 20 冲撞 → 身前连续生成 5 发滞留弹幕（间隔 0.5 秒）→ 再召一轮触手；每个阶段之间间隔 1.5 秒。森林·无尽中 27:00 固定首次出现，27 分钟前不刷；之后玩家每升 10 级刷 1 只并重置 27 分钟计时（升级触发的只清空非 Boss 敌人，不做 Boss 转换）。27 分钟到点的登场会清空全部非 Boss 敌人（含召唤物、脑怪、行走的树，静止树除外），并把场上除罗戈格外的所有 Boss 变成哈斯塔、按原 Boss 当前血量比例继承新血上限下的生命；事件后 27 分钟计时暂停，直到场上没有任何哈斯塔（后续升级刷出的也算）才从 0 重新计时，清场击杀会正常计入 5000 击杀数。",
            },

            // ---------- 召唤物（只由特定敌人 / Boss 生成，不占出怪表） ----------
            new MonsterDef
            {
                Key = "PF_YogsBoomer", Name = "犹格自爆体", Group = "召唤物",
                SpawnHint = "召唤：由犹格（PF_Yog）在近身时从喷口喷出，不直接出现在出怪表",
                Desc = "犹格喷出的高速自爆体，行为与普通自爆虫一致：进入约 1.3 格范围后闪烁 0.5 秒自爆。单只血量不高，但会成群从多个方向包夹，优先清出缺口。",
            },
            new MonsterDef
            {
                Key = "PF_SpawnedBug", Name = "孵化幼体", Group = "召唤物",
                SpawnHint = "召唤：由孵化者（SpawnerMonster）每 2 秒前摇 0.2 秒后从 6 个出生点各生成 1 只（一次 6 只），不直接出现在出怪表",
                Desc = "孵化者一次产出的高速幼体，无视同伴拥挤直扑玩家，血量在杂兵里相当厚（400）。一次就是 6 只，优先打掉母体才是根治办法。",
            },
            new MonsterDef
            {
                Key = "PF_TentacleEnemy", Name = "哈斯塔触手", Group = "召唤物",
                SpawnHint = "召唤：由哈斯塔（PF_HasturBoss）在玩家周围约 3 格处召出，每次 3 根、每根间隔 0.25 秒，不直接出现在出怪表",
                Desc = "哈斯塔召出的固定触手，自身不能移动。玩家进入约 3 格范围后蓄力 1.2 秒并放出激光，冷却 5 秒；被召出时会 3 根一批出现在玩家附近。",
            },

            // ---------- 隐藏事件单位 ----------
            new MonsterDef
            {
                Key = "PF_TreeMonster", Name = "森林之树", Group = "隐藏事件",
                SpawnHint = "场景与模组：森林10 / 森林20 的森林地图中成片分布；森林·无尽由模组接管树位（4 块地 × 9 位 = 36 棵），树木被砍后不会在原地下次立即补种，而是等所在 Tile 被 WorldScroller 搬到前方时无限刷新；场上有活着的行走的树时，新补种的树会直接变成行走的树",
                Desc = "森林地图里静止不动的原始树木，不会移动也不会伤害玩家（玩家靠近时只会播放闪烁动画）。生命 45000。森林10 / 森林20 砍倒任意一棵就会触发原版隐藏事件；森林·无尽中改为累计砍死 12 棵树后，把剩余活树全部变成行走的树（每棵出现时从树里钻出 15 只脑怪，固定数量不随时间成长），并在第 12 棵死亡起等 60 秒再对齐到下一个整分钟刷罗戈格；累计砍树数归零，等行走的树全死光或罗戈格被击败后补种恢复普通树，再砍满 12 棵可再次触发。",
            },
            new MonsterDef
            {
                Key = "PF_WalkingTree", Name = "行走的树", Group = "隐藏事件",
                SpawnHint = "触发：森林10 / 森林20 砍倒任意一棵树后原地生成；森林·无尽累计砍死 12 棵静止树后，剩余活树全部变成行走的树，之后 Tile 轮转补种时只要场上还有活着的行走的树，新树也直接生成行走的树；罗戈格被击败时场上所有行走的树原地变回普通树",
                Desc = "森林10 / 森林20 隐藏事件的产物；森林·无尽的 12 棵树事件产物。单棵生命高达 45000，没有特殊技能，会缓慢向玩家挪动。森林·无尽中每棵行走的树出现时都会从树里钻出 15 只脑怪（固定数量，不随时间成长）；行走的树全部死亡或罗戈格被击败后，树位补种恢复普通树，再次砍满 12 棵可重新触发。",
            },
            new MonsterDef
            {
                Key = "Rhogog", Name = "罗戈格", Group = "隐藏事件",
                SpawnHint = "触发：森林10 / 森林20 砍倒任意一棵树后倒计时剩 1 秒出现；森林·无尽砍死第 12 棵树后等 60 秒并对齐到下一个整分钟出现，同场最多 1 只，位置在玩家右侧约 20 格；每击杀 1 只给玩家挂 1 个孢子花奖励，并把场上所有行走的树原地变回普通树",
                Desc = "森林10 / 森林20 的隐藏 Boss，生命 150000。每 1 秒前摇 0.2 秒，先朝玩家当前位置投 1 发落点弹，再向自身周围 2～11 格随机砸下 50 发延迟 0.7～1.3 秒的弹幕。森林·无尽中作为 12 棵树事件的延迟 Boss：同场唯一；若场上已有罗戈格，新的延迟预约会等旧的死后立刻接上，旧的击杀奖励照常发放；每只被击杀都永久给玩家挂 1 个孢子花（可叠加），同时让场上所有行走的树原地变回普通树并结束行走阶段。",
            },
        };

        // ---------- 模组入口协议（MonsterCodexApi）写入的覆盖层与额外出没来源 ----------
        // 覆盖层只记录调用方显式提供的非空字段；缓存重建时按 key 与静态 Defs 合并，优先级：模组注册 > 静态 Defs > 自动发现。
        static readonly Dictionary<string, MonsterDef> MetadataOverrides = new Dictionary<string, MonsterDef>(StringComparer.Ordinal);
        static readonly Dictionary<string, List<string>> ExtraSpawnSources = new Dictionary<string, List<string>>(StringComparer.Ordinal);

        // MonsterCodexApi.RegisterMonster 的实现：按字段非空覆盖，重复调用后写入的非空字段生效
        internal static void RegisterMetadata(string key, string name, string description, string group)
        {
            key = CleanName((key ?? "").Trim());
            if (string.IsNullOrEmpty(key)) return;
            MonsterDef def;
            if (!MetadataOverrides.TryGetValue(key, out def))
            {
                def = new MonsterDef { Key = key };
                MetadataOverrides[key] = def;
            }
            if (!string.IsNullOrEmpty(name)) def.Name = name.Trim();
            if (!string.IsNullOrEmpty(description)) def.Desc = description.Trim();
            if (!string.IsNullOrEmpty(group)) def.Group = group.Trim();
            Cached = false;   // 下次打开第 5 页时重建（MonstersVersion 在 Cache 内递增）
        }

        // MonsterCodexApi.AddSpawnSource 的实现：追加一条模组出没来源，完全相同的文本只保留一条
        internal static void AddExtraSpawnSource(string key, string source)
        {
            key = CleanName((key ?? "").Trim());
            source = (source ?? "").Trim();
            if (string.IsNullOrEmpty(key) || string.IsNullOrEmpty(source)) return;
            List<string> list;
            if (!ExtraSpawnSources.TryGetValue(key, out list))
            {
                list = new List<string>();
                ExtraSpawnSources[key] = list;
            }
            if (list.Contains(source)) return;
            list.Add(source);
            Cached = false;
        }

        // MonsterCodexApi.Refresh 的实现
        internal static void Invalidate()
        {
            Cached = false;
        }

        // 清掉场景实例名后缀，例如 "PF_TreeMonster (12)" → "PF_TreeMonster"
        internal static string CleanName(string n)
        {
            if (string.IsNullOrEmpty(n)) return "";
            int i = n.LastIndexOf(" (", StringComparison.Ordinal);
            if (i > 0 && n.EndsWith(")", StringComparison.Ordinal)) return n.Substring(0, i);
            return n;
        }

        // 从运行中的原版 + 模组数据重新聚合全部怪物信息（标题界面缓存好；入口协议或 Refresh 可使其失效后重扫）
        internal static void Cache(bool force = false)
        {
            if (Cached && !force) return;
            try
            {
                // 1) 动态发现：扫描所有挂 AIComponent 的对象，只保留同一 GameObject 上同时带 Health 的，
                //    自然过滤掉 Boss 场地四角等无生命占位体（EnemyBL/BR/TL/TR）；按 CleanName 去重。
                //    同名冲突时优先保留不活跃于场景的 prefab 资产，避免运行中实例的倍率改写污染图鉴数值。
                var prefabs = new Dictionary<string, AIComponent>(StringComparer.Ordinal);
                foreach (var ai in Resources.FindObjectsOfTypeAll<AIComponent>())
                {
                    if (ai == null || ai.gameObject == null) continue;
                    if (ai.GetComponent<Health>() == null) continue;
                    string key = CleanName(ai.gameObject.name);
                    if (string.IsNullOrEmpty(key)) continue;
                    AIComponent existing;
                    if (prefabs.TryGetValue(key, out existing))
                    {
                        bool oldIsAsset = existing == null || existing.gameObject == null || !existing.gameObject.activeInHierarchy;
                        bool newIsAsset = !ai.gameObject.activeInHierarchy;
                        if (oldIsAsset || !newIsAsset) continue;
                    }
                    prefabs[key] = ai;
                }

                // 2) 收集全部 MapData（标题界面即可拿到 5 张地图资产），按固定地图顺序排
                var maps = new List<MapData>();
                foreach (var m in Resources.FindObjectsOfTypeAll<MapData>())
                {
                    if (m == null || maps.Contains(m)) continue;
                    maps.Add(m);
                }
                maps.Sort((a, b) => MapRank(a.name).CompareTo(MapRank(b.name)));

                // 3) 合并词条：静态 Defs → 模组 RegisterMonster 覆盖/新增 → 动态发现但没登记的自动条目
                var defs = new List<MonsterDef>();
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < Defs.Count; i++)
                {
                    var merged = MergeOverride(Defs[i]);
                    defs.Add(merged);
                    seenKeys.Add(merged.Key);
                }
                foreach (var kv in MetadataOverrides)
                {
                    if (seenKeys.Contains(kv.Key)) continue;
                    var ov = kv.Value;
                    defs.Add(new MonsterDef
                    {
                        Key = kv.Key,
                        Name = ov.Name ?? "",
                        Group = string.IsNullOrEmpty(ov.Group) ? "其他" : ov.Group,
                        Desc = ov.Desc ?? "",
                        SpawnHint = ov.SpawnHint ?? "",
                    });
                    seenKeys.Add(kv.Key);
                }
                foreach (var key in prefabs.Keys)
                {
                    if (seenKeys.Contains(key)) continue;
                    defs.Add(new MonsterDef { Key = key, Name = "", Group = "其他", Desc = "", SpawnHint = "" });
                    seenKeys.Add(key);
                }

                // 4) 逐个词条拼装运行时数值与出没摘要；没有嵌入图标的动态条目用 prefab 的 SpriteRenderer 兜底
                var list = new List<MonsterInfo>(defs.Count);
                for (int i = 0; i < defs.Count; i++)
                {
                    var def = defs[i];
                    var info = new MonsterInfo { Def = def };
                    AIComponent ai;
                    if (prefabs.TryGetValue(def.Key, out ai))
                    {
                        info.HasPrefab = true;
                        var h = ai.GetComponent<Health>();
                        if (h != null) info.BaseHp = h.maxHP;
                        info.Speed = ai.baseMaxMoveSpeed;
                        info.Acceleration = ai.baseAcceleration;
                        info.Cooldown = ai.specialCooldown;
                        info.TriggerRadius = ai.specialSO != null && ai.specialRangeSqr > 0f
                            ? Mathf.Sqrt(ai.specialRangeSqr) : 0f;
                        var sr = ai.GetComponentInChildren<SpriteRenderer>(true);
                        if (sr != null) info.RuntimeIcon = sr.sprite;
                    }
                    info.SpawnLine = BuildSpawnLine(def, maps);
                    info.StatsLine = BuildStatsLine(info);
                    list.Add(info);
                }

                // 5) 稳定排序：按分组顺序排，同组内静态 Defs 保持原顺序，自动/模组新增条目排在后面并按 key 排序
                var manualOrder = new Dictionary<string, int>(StringComparer.Ordinal);
                for (int i = 0; i < Defs.Count; i++) manualOrder[Defs[i].Key] = i;
                list.Sort((a, b) =>
                {
                    int ga = GroupRank(a.Def.Group), gb = GroupRank(b.Def.Group);
                    if (ga != gb) return ga.CompareTo(gb);
                    if (ga >= 5)
                    {
                        int gc = string.CompareOrdinal(a.Def.Group ?? "", b.Def.Group ?? "");
                        if (gc != 0) return gc;
                    }
                    int oa, ob;
                    if (!manualOrder.TryGetValue(a.Def.Key, out oa)) oa = int.MaxValue;
                    if (!manualOrder.TryGetValue(b.Def.Key, out ob)) ob = int.MaxValue;
                    if (oa != ob) return oa.CompareTo(ob);
                    return string.CompareOrdinal(a.Def.Key, b.Def.Key);
                });

                All = list;
                Cached = true;
                CodexData.MonstersVersion++;   // 页面缓存版本号：下次 EnsurePage(4) 才发现需要重铺
                Debug.Log("[LMaxCodex] monster codex cached: " + All.Count + " entries, prefabs=" + prefabs.Count + ", maps=" + maps.Count);
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMaxCodex] monster codex cache failed: " + e);
            }
        }

        // 把模组通过 MonsterCodexApi.RegisterMonster 写入的覆盖字段合并到静态 Defs 上（空字段不覆盖）
        static MonsterDef MergeOverride(MonsterDef baseDef)
        {
            MonsterDef ov;
            if (!MetadataOverrides.TryGetValue(baseDef.Key, out ov) || ov == null) return baseDef;
            return new MonsterDef
            {
                Key = baseDef.Key,
                Name = !string.IsNullOrEmpty(ov.Name) ? ov.Name : baseDef.Name,
                Group = !string.IsNullOrEmpty(ov.Group) ? ov.Group : baseDef.Group,
                Desc = !string.IsNullOrEmpty(ov.Desc) ? ov.Desc : baseDef.Desc,
                SpawnHint = !string.IsNullOrEmpty(ov.SpawnHint) ? ov.SpawnHint : baseDef.SpawnHint,
            };
        }

        // 分组排序权重：普通 → 精英 → Boss → 召唤物 → 隐藏事件 → 其他（模组自定义分组按名字排在最后）
        static int GroupRank(string group)
        {
            switch (group)
            {
                case "普通敌人": return 0;
                case "精英敌人": return 1;
                case "Boss": return 2;
                case "召唤物": return 3;
                case "隐藏事件": return 4;
                default: return 5;
            }
        }

        // 地图排序：常规图按原版流程顺序，隐藏/模组图排后面
        static int MapRank(string raw)
        {
            switch (raw)
            {
                case "10M_Forest": return 0;
                case "20M_Forest": return 1;
                case "20M_PumpkinPatch": return 2;
                case "20M_Temple": return 3;
                case "Endless_Forest": return 4;
                default: return 10;
            }
        }

        // 地图资产名 → 玩家看得懂的中文短名（未收录的模组地图回退为资产原名）
        static string MapLabel(string raw)
        {
            switch (raw)
            {
                case "10M_Forest": return "森林10";
                case "20M_Forest": return "森林20";
                case "20M_PumpkinPatch": return "南瓜田20";
                case "20M_Temple": return "神殿20";
                case "Endless_Forest": return "森林·无尽";
                default: return raw;
            }
        }

        static string Fmt(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

        // 秒 → m:ss
        static string FmtTime(float seconds)
        {
            int s = Mathf.Max(0, Mathf.RoundToInt(seconds));
            int m = s / 60;
            int r = s % 60;
            return m.ToString(CultureInfo.InvariantCulture) + ":" + r.ToString("00", CultureInfo.InvariantCulture);
        }

        static string FmtHp(int min, int max)
        {
            if (max <= 0) return "—";
            return min == max ? min.ToString(CultureInfo.InvariantCulture)
                : min.ToString(CultureInfo.InvariantCulture) + "–" + max.ToString(CultureInfo.InvariantCulture);
        }

        // 从 SpawnSession 列表里收集匹配怪物，同时更新全局生命范围
        static void ScanSessions(List<SpawnSession> sessions, string key,
            ref int minHp, ref int maxHp, ref bool any, ref bool mapHit)
        {
            if (sessions == null) return;
            for (int i = 0; i < sessions.Count; i++)
            {
                var s = sessions[i];
                if (s == null || s.monsterPrefab == null) continue;
                if (CleanName(s.monsterPrefab.name) != key) continue;
                any = true;
                mapHit = true;
                if (s.HP < minHp) minHp = s.HP;
                if (s.HP > maxHp) maxHp = s.HP;
            }
        }

        // 从 BossSpawn 列表里收集匹配 Boss，生成「地图 时间 (HP x)」条目
        static void ScanBoss(List<BossSpawn> bosses, string key, string mapLabel, bool endlessLoop,
            List<string> parts, ref int minHp, ref int maxHp, ref bool any, ref bool arena, ref bool killAll)
        {
            if (bosses == null) return;
            for (int i = 0; i < bosses.Count; i++)
            {
                var b = bosses[i];
                if (b == null || b.bossPrefab == null) continue;
                if (CleanName(b.bossPrefab.name) != key) continue;
                any = true;
                if (b.maxHP < minHp) minHp = b.maxHP;
                if (b.maxHP > maxHp) maxHp = b.maxHP;
                if (!b.dontSpawnArena) arena = true;
                if (b.killAllOnSpawn) killAll = true;
                string tag = mapLabel + " " + (endlessLoop ? "无尽循环 " : "") + FmtTime(b.timeToSpawn)
                    + " (HP " + b.maxHP.ToString(CultureInfo.InvariantCulture) + ")";
                if (!parts.Contains(tag)) parts.Add(tag);
            }
        }

        // 生成「出没」摘要：Static SpawnHint 优先（召唤物/隐藏事件）；否则聚合 MapData；最后追加模组入口协议注册的来源
        static string BuildSpawnLine(MonsterDef def, List<MapData> maps)
        {
            List<string> extra;
            ExtraSpawnSources.TryGetValue(def.Key, out extra);
            bool hasExtra = extra != null && extra.Count > 0;
            string extraText = hasExtra ? string.Join("；", extra.ToArray()) : null;

            if (!string.IsNullOrEmpty(def.SpawnHint))
                return hasExtra ? def.SpawnHint + " ｜ 模组来源：" + extraText : def.SpawnHint;

            var mapLabels = new List<string>();
            var bossParts = new List<string>();
            int minHp = int.MaxValue, maxHp = 0;
            bool any = false, arena = false, killAll = false;

            for (int i = 0; i < maps.Count; i++)
            {
                var map = maps[i];
                if (map == null) continue;
                string ml = MapLabel(map.name);
                bool mapHit = false;
                // 普通波次（无尽地图这一组也是时间轴前 20 分钟的常规波次）
                ScanSessions(map.spawnSessions, def.Key, ref minHp, ref maxHp, ref any, ref mapHit);
                // 无尽循环波次（仅 endless 地图使用）
                if (map.endless)
                    ScanSessions(map.endlessSpawnSessions, def.Key, ref minHp, ref maxHp, ref any, ref mapHit);
                if (mapHit && !mapLabels.Contains(ml)) mapLabels.Add(ml);

                // Boss 刷新：常规 Boss 时间轴 + 无尽循环 Boss 时间轴
                ScanBoss(map.bossSpawns, def.Key, ml, false, bossParts, ref minHp, ref maxHp, ref any, ref arena, ref killAll);
                if (map.endless)
                    ScanBoss(map.endlessBossSpawn, def.Key, ml, true, bossParts, ref minHp, ref maxHp, ref any, ref arena, ref killAll);
            }

            if (!any)
                return hasExtra ? "出没：" + extraText : "出没：未在原版出怪表中找到该单位";

            var sb = new StringBuilder();
            sb.Append("出没：");
            if (mapLabels.Count > 0) sb.Append(string.Join(" / ", mapLabels));
            if (bossParts.Count > 0)
            {
                if (mapLabels.Count > 0) sb.Append(" ｜ ");
                else sb.Append("Boss 刷新：");
                sb.Append(string.Join("；", bossParts));
            }
            sb.Append(" ｜ 实战生命 ").Append(FmtHp(minHp, maxHp));
            if (killAll) sb.Append(" ｜ 登场时清空场上其他敌人");
            if (arena) sb.Append(" ｜ 部分登场会封锁场地");
            if (hasExtra) sb.Append(" ｜ 模组来源：").Append(extraText);
            return sb.ToString();
        }

        // 生成数值摘要：不在出怪表里的单位（召唤物/隐藏）补 prefab 基础生命；触发距离/冷却仅在确有特殊技能时显示
        static string BuildStatsLine(MonsterInfo info)
        {
            var sb = new StringBuilder();
            bool hasLiveHp = info.SpawnLine != null && info.SpawnLine.Contains("实战生命");
            if (!hasLiveHp && info.BaseHp > 0)
                sb.Append("基础生命 ").Append(info.BaseHp.ToString(CultureInfo.InvariantCulture));
            if (info.HasPrefab)
            {
                if (sb.Length > 0) sb.Append(" ｜ ");
                sb.Append("移速 ").Append(Fmt(info.Speed)).Append(" ｜ 加速 ").Append(Fmt(info.Acceleration));
                if (info.TriggerRadius > 0.01f)
                {
                    sb.Append(" ｜ 触发距离 ").Append(Fmt(info.TriggerRadius));
                    // 自爆虫的冷却填 99 只是为了不让它二次触发，不属于玩家能感知的技能冷却，不展示
                    if (info.Cooldown > 0f && info.Cooldown < 20f)
                        sb.Append(" ｜ 冷却 ").Append(Fmt(info.Cooldown)).Append(" 秒");
                }
            }
            if (sb.Length == 0) sb.Append("运行时数值未采集到");
            return sb.ToString();
        }
    }
}