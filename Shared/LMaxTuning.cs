using UnityEngine;

namespace LMaxShared
{
    /// <summary>
    /// 共享数值常量源：同一个文件分别编译进 LMaxBalance 和 LMaxOptimizationsAndFixes，
    /// 两个 DLL 之间没有任何程序集引用。平衡调整模组只读其中会改变原版行为的数值（并通过 BalancePatches / 子弹大小曲线生效），
    /// 优化和修复模组只读其中的描述常量与子弹大小曲线公式来生成准确描述（不改任何玩法行为）。
    ///
    /// 本轮修正项的统一数值来源：描述拼装全部从这里取值，改数字后游戏内描述会同步变化。
    /// 其中成长、暖流、有希、女忍、超频效应 5 项由 BalancePatches 真正注入原版组件；
    /// 其余常量是原版资产/代码当前值的镜像，只用于生成描述，若改它们要同步改对应原版预制体/脚本行为。
    /// </summary>
    internal static class Tuning
    {
        // ---------------- 符文 ----------------
        internal const float GrowthXpPerLevel = 0.05f;              // 成长：每阶经验倍率 +5%（原来是 0.02）
        internal const int GrowthLevelsPerHpDrop = 5;               // 成长：每 5 级掉 1 颗心
        internal const int GrowthHpRestore = 1;                     // 成长：每次恢复 1 点生命

        internal const float TenacityFireRatePerLevel = 0.03f;      // 坚毅：半血以下射速 +3%/阶
        internal const float TenacityKnockbackPerLevel = 0.05f;     // 坚毅：半血以下击退 +5%/阶
        internal const float TenacityHpThreshold = 0.5f;            // 坚毅：触发血线（最大生命的一半）

        internal const float MysticismChancePerLevel = 0.02f;       // 秘术：每阶燃烧/冰冻各自独立 2% 几率
        internal const int MysticismBurnDamage = 3;                 // 秘术：点燃每秒伤害

        internal const int ElementalBarrageInflictsToActivate = 50; // 元素射击：需要 50 次燃烧/冰冻
        internal const float ElementalBarrageFireRateBonus = 1.0f;  // 元素射击：代码对 FireRate 加两次 0.5 → 总 +100%
        internal const float ElementalBarrageDurationPerLevel = 1f; // 元素射击：持续 = 1 秒 × 阶数
        internal const float ElementalBarrageCooldown = 10f;        // 元素射击：结束后冷却 10 秒

        // ---------------- 通用升级 ----------------
        internal const float WhirlwindFireRateBonus = 0.35f;        // 风之力：射速 +35%
        internal const float WhirlwindMoveSpeedBonus = 0.35f;       // 风之力：移速 +35%
        internal const float WhirlwindDuration = 2f;                // 风之力：持续 2 秒

        internal const float AngerPointFireRateBonus = 0.7f;        // 暴怒：射速 +70%
        internal const float AngerPointReloadRateBonus = 0.7f;      // 暴怒：换弹速度 +70%
        internal const float AngerPointDuration = 30f;              // 暴怒：持续 30 秒

        internal const float FrostbitePercentDamage = 0.15f;        // 冰冷支配：首次冻结失去 15% 最大生命
        internal const float FrostbiteStackedPercentDamage = 0.10f; // 冰冷支配：额外叠加每次 10%
        internal const float FrostbiteChampionPercentDamage = 0.01f;// 冰冷支配：BOSS 只失去 1%

        internal const int EnergizedThunderHitsToTrigger = 5;       // 电力充能：每第 5 次闪电命中触发
        internal const int EnergizedRefillAmmo = 3;                 // 电力充能：装填 3 发

        internal const float FreshClipReloadRateBonus = 0.05f;      // 焕然一新：换弹速度 +5%
        internal const float FreshClipBulletDamageBonus = 0.5f;     // 焕然一新：换弹后子弹伤害 +50%
        internal const float FreshClipDuration = 1f;                // 焕然一新：持续 1 秒

        internal const float ThunderspawnsAttackSpeedBonus = 0.2f;  // 雷电训练：召唤物攻速 +20%
        internal const float ThunderspawnsThunderChance = 0.3f;     // 雷电训练：召唤物命中 30% 几率闪电
        internal const int ThunderspawnsThunderDamage = 22;         // 雷电训练：闪电伤害

        internal const int SplinterBulletCount = 3;                 // 碎片迸发：死亡发射 3 枚子弹
        internal const float SplinterDamageMultiplier = 0.15f;      // 碎片迸发：每枚 15% 伤害

        internal const float ElectroMasteryThunderDamageBonus = 0.5f;       // 雷电大师：闪电伤害 +50%
        internal const float ElectroMasteryThunderAreaBonus = 0.75f;        // 雷电大师：闪电范围 +75%
        internal const float ElectroMasteryStackedThunderDamageBonus = 0.15f;// 雷电大师：额外叠加伤害 +15%
        internal const float ElectroMasteryStackedThunderAreaBonus = 0.25f; // 雷电大师：额外叠加范围 +25%

        internal const float SoothingWarmthChance = 0.005f;         // 暖流：给予燃烧时 0.5% 几率回血（原来是 0.0005）
        internal const int SoothingWarmthHeal = 1;                  // 暖流：恢复 1 点生命

        internal const float ExcitementPickupRangeBonus = 0.3f;     // 容光焕发：拾取范围 +30%
        internal const float ExcitementFireRateBonus = 0.5f;        // 容光焕发：拾取经验后射速 +50%
        internal const float ExcitementDuration = 2f;               // 容光焕发：持续 2 秒

        internal const int SoulKnightSpearBonusDamage = 15;         // 魂之骑士：每颗灵魂之心长矛 +15 伤害
        internal const int SoulKnightBonusSoulHearts = 1;           // 魂之骑士：获得时立刻给 1 颗灵魂之心

        internal const float KunoichiFireRatePerTick = 0.1f;        // 女忍：每层射速 +10%
        internal const int KunoichiPiercePerTick = 1;               // 女忍：每层穿透 +1
        internal const float KunoichiSecsPerTick = 10f;             // 女忍：每 10 秒叠一层
        internal const int KunoichiMaxTicks = 20;                   // 女忍：上限 20 层（原来是 5）

        internal const float SoulPoweredBulletDamagePerSHP = 0.1f;  // 灵魂之力：每颗灵魂之心子弹伤害 +10%

        internal const float TomeOfElementsDamageBonus = 0.35f;     // 元素之书：燃烧/闪电伤害 +35%
        internal const float TomeOfElementsFreezeDurationBonus = 0.35f; // 元素之书：冰冻持续时间 +35%

        internal const float HiddenBladeDamageMultiplier = 3f;      // 阳菜：暗影冲击 300% 子弹伤害

        // ---------------- 角色 ----------------
        internal const float LunaBlackHoleSpawnDistance = 5f;       // 露娜：换弹时朝准星方向 5 距离生成黑洞
        internal const int YukiShotsPerMoth = 6;                    // 有希：每第 6 发子弹生成冰霜蝴蝶
        internal const float YukiMothActivationInterval = 1.2f;     // 有希：蝴蝶每 1.2 秒结算一次
        internal const float YukiFrozenDamageMultiplier = 2f;       // 有希：对已冻结敌人造成子弹伤害 ×2（原来是 0）

        // ---------------- 枪械进化 ----------------
        internal const float OverheatAutoReloadInterval = 0.2f;     // 超频效应：不在射击且有余弹时每 0.2 秒回 1 发
        internal const int OverheatAmmoPerRegen = 1;                // 超频效应：每次回 1 发
        internal const float OverheatLowAmmoThreshold = 0.75f;      // 超频效应：弹药 ≤ 75% 触发低弹药状态
        internal const float OverheatLowAmmoIntervalMultiplier = 4f;// 超频效应：低弹药时自动装填间隔 ×4（0.2→0.8 秒）
        internal const int OverheatBurnDamage = 2;                  // 超频效应：正常燃烧伤害/秒
        internal const int OverheatLowAmmoBurnDamage = 9;           // 超频效应：低弹药时燃烧伤害/秒

        internal const int FlashMagShotsToTrigger = 5;              // 闪电弹匣：每 5 次射击触发
        internal const int FlashMagStrikeGroups = 10;               // 闪电弹匣：沿路径 10 组
        internal const int FlashMagLinesPerGroup = 3;               // 闪电弹匣：每组 3 道
        internal const int FlashMagDamage = 22;                     // 闪电弹匣：每道 22 伤害

        internal const float HailShotFreezeChance = 0.1f;           // 冰雹暴击：10% 冰冻
        internal const float HailShotFrozenDamageMultiplier = 4f;   // 冰雹暴击：对冰冻敌人总伤害 ×4

        internal const float HeadshotChance = 0.3f;                 // 暴击之威：30% 几率
        internal const float HeadshotDamageMultiplier = 3f;         // 暴击之威：伤害 ×3
        internal const float HeadshotSizeMultiplier = 2f;           // 暴击之威：子弹大小 ×2
        internal const float HeadshotSpeedMultiplier = 1.5f;        // 暴击之威：弹道速度 ×1.5

        internal const float FocusedBlastProjectilePenalty = -1f;      // 蓄力爆射：每发弹丸数量 -100%
        internal const float FocusedBlastSizeBonus = 5f;               // 蓄力爆射：子弹大小 +500%
        internal const float FocusedBlastBulletDamageMultiplier = 1.5f; // 蓄力爆射：每颗弹丸子弹伤害 ×1.5
        internal const float FocusedBlastCurseDamageMultiplier = 1.25f; // 蓄力爆射：每颗弹丸诅咒伤害 ×1.25

        internal const float CrossbowDamage = 20f;                  // 十字弩基础伤害
        internal const float CrossbowShotCooldown = 0.15f;          // 十字弩基础射击间隔
        internal const float QuickLoadDamage = 10f;                 // 快速换弹：伤害（减半）
        internal const float QuickLoadShotCooldown = 0.02f;         // 快速换弹：射击间隔

        internal const float FlameCannonShotCooldown = 0.15f;       // 火焰炮基础射击间隔
        internal const float MeteorShotCooldown = 0.4f;             // 火焰流星：射击间隔
        internal const float MeteorDamage = 30f;                    // 火焰流星：基础伤害
        internal const int MeteorPiercing = 1;                      // 火焰流星：穿透变为 1
        internal const int MeteorBurnDamage = 9;                    // 火焰流星：燃烧伤害/秒（PF_MeteorGun 的 BurnOnHit）

        internal const float WindWeaponMoveSpeedBonus = 0.3f;       // 疾风之刃/风武之刃：移速 +30%

        internal const float NapalmSizeBonus = 0.3f;                // 汽油炸弹：子弹大小 +30%
        internal const float NapalmSpeedPenalty = -0.3f;            // 汽油炸弹：弹道速度 -30%
        internal const float NapalmBurnMultiplier = 0.5f;           // 汽油炸弹：每秒燃烧 = 子弹伤害 50%

        internal const int BulletStormProjectilesBonus = 2;         // 艾比：子弹风暴 弹丸 +2
        internal const float BulletStormFireRatePenalty = -0.3f;    // 艾比：子弹风暴 射速 -30%
        internal const int BulletStormSpreadBonus = 40;             // 艾比：子弹风暴 扩散 +40

        internal const float TomeOfElectroReloadBonus = 0.25f;      // 闪电之书：换弹速度 +25%
        internal const float TomeOfElectroBulletDamagePenalty = -0.15f; // 闪电之书：子弹伤害 -15%
        internal const int TomeOfElectroThunderDamage = 22;         // 闪电之书：最后一发闪电伤害

        internal const int DragonGrowthIntervalSeconds = 60;        // 野蛮成长/驯龙高手：每 60 秒触发
        internal const int AgedDragonDamagePerTick = 15;            // 野蛮成长：每次 +15 攻击伤害
        internal const float TrainedDragonAttackSpeedPerTick = 0.1f;// 驯龙高手：每次 +10% 攻击速度
        internal const int DragonGrowthMaxActivations = 20;         // 野蛮成长/驯龙高手：最多触发 20 次

        internal const float ArrowCallerReturnDamageMultiplier = 3f;    // 神箭召唤：回程 3 倍子弹伤害
        internal const float ArrowCallerOutboundDamageMultiplier = 0f;  // 神箭召唤：去程 0 倍（不造成伤害）

        // ---------------- 子弹大小对数递减曲线（平衡调整 1.1.0） ----------------
        // f(x) = ln(1 + b*x) / ln(1 + b)，x 是原版 ProjectileSize 属性倍率（无加成 x = 1）。
        // b = 0 时退化为线性 f(x) = x；0.6 下 f(3)≈2.19、f(5)≈2.95、f(10)≈4.14。
        internal const float ProjectileSizeCurveB = 0.6f;
    }

    /// <summary>
    /// 子弹大小对数递减曲线的纯计算：平衡调整的玩法补丁和优化修复的描述修正共用同一份公式，
    /// 通过共享源文件分别编译进两个 DLL，不产生跨模组程序集依赖。
    /// </summary>
    internal static class ProjectileSizeCurveMath
    {
        /// <summary>把原版子弹大小倍率 x 映射为最终倍率 f(x)；非正值归零，b=0 时保持线性。</summary>
        internal static float Apply(float rawMultiplier)
        {
            if (rawMultiplier <= 0f) return 0f;

            float b = Tuning.ProjectileSizeCurveB;
            if (b <= 0.000001f) return rawMultiplier;

            return Mathf.Log(1f + b * rawMultiplier) / Mathf.Log(1f + b);
        }
    }
}