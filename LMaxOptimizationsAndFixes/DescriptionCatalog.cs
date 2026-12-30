using System;
using System.Globalization;
using flanne;
using LMaxShared;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// 运行时描述目录（不改变原版玩法行为）：所有数字都从共享常量源 LMaxShared.Tuning 拼出来，改常量后描述自动同步。
    /// 从 LMaxBalance 挪到本模组，和 DescriptionPatches / 子弹大小曲线描述修正放在一起；
    /// 共享常量源通过 Shared/LMaxTuning.cs 分别编译进两个 DLL，模组之间没有程序集依赖。
    /// 返回 null 表示不改写该资产，继续使用原版描述。
    /// 简体/繁体用中文，其余语言回退英文（与 LMaxWeapons 的处理一致）。
    /// </summary>
    internal static class DescriptionCatalog
    {
        // ---------------- 公共格式化 ----------------
        private static string Num(float value)
        {
            return value.ToString("0.##", CultureInfo.InvariantCulture);
        }

        private static string Pct(float value)
        {
            return (value * 100f).ToString("0.##", CultureInfo.InvariantCulture) + "%";
        }

        private static string T(bool zh, string zhText, string enText)
        {
            return zh ? zhText : enText;
        }

        // 生成原版 StatChange 那一行前缀（标签走游戏本地化，数值走四舍五入，修掉原版 -0.3 显示成 -31% 的 bug）
        private static string StatLine(StatType type, bool isFlat, int flatValue, float value)
        {
            string label = LocalizationSystem.GetLocalizedValue(StatLabels.Labels[type]);
            if (isFlat)
            {
                string sign = flatValue > 0 ? "+" : "";
                string color = flatValue >= 0 ? "#f5d6c1" : "#fd5161";
                return label + " <color=" + color + ">" + sign + flatValue.ToString(CultureInfo.InvariantCulture) + "</color><br>";
            }
            else
            {
                int pct = (int)Math.Round(value * 100.0, MidpointRounding.AwayFromZero);
                string sign = pct > 0 ? "+" : "";
                string color = pct >= 0 ? "#f5d6c1" : "#fd5161";
                return label + " <color=" + color + ">" + sign + pct.ToString(CultureInfo.InvariantCulture) + "%</color><br>";
            }
        }

        private static string StatLine(StatType type, float value)
        {
            return StatLine(type, false, 0, value);
        }

        // ---------------- Powerup ----------------
        internal static string Powerup(string assetName)
        {
            bool zh = IsChinese();
            switch (assetName)
            {
                case "Whirlwind":
                    return T(zh,
                        "换弹后，射速 +" + Pct(Tuning.WhirlwindFireRateBonus) + "、移动速度 +" + Pct(Tuning.WhirlwindMoveSpeedBonus) + "，持续 " + Num(Tuning.WhirlwindDuration) + " 秒。",
                        "After reloading, Fire Rate +" + Pct(Tuning.WhirlwindFireRateBonus) + " and Move Speed +" + Pct(Tuning.WhirlwindMoveSpeedBonus) + " for " + Num(Tuning.WhirlwindDuration) + " s.");

                case "AngerPoint":
                    return T(zh,
                        "受伤时，射速 +" + Pct(Tuning.AngerPointFireRateBonus) + "、换弹速度 +" + Pct(Tuning.AngerPointReloadRateBonus) + "，持续 " + Num(Tuning.AngerPointDuration) + " 秒。",
                        "When hurt, Fire Rate +" + Pct(Tuning.AngerPointFireRateBonus) + " and Reload Rate +" + Pct(Tuning.AngerPointReloadRateBonus) + " for " + Num(Tuning.AngerPointDuration) + " s.");

                case "Frostbite":
                    return T(zh,
                        "当敌人被冰冻时，失去 " + Pct(Tuning.FrostbitePercentDamage) + " 最大生命值；重复获得此升级时额外失去 " + Pct(Tuning.FrostbiteStackedPercentDamage) + "。BOSS 只失去 " + Pct(Tuning.FrostbiteChampionPercentDamage) + " 最大生命值。",
                        "When an enemy is frozen, it loses " + Pct(Tuning.FrostbitePercentDamage) + " max HP (each extra stack adds " + Pct(Tuning.FrostbiteStackedPercentDamage) + "). Bosses lose only " + Pct(Tuning.FrostbiteChampionPercentDamage) + " max HP.");

                case "Energized":
                    return T(zh,
                        "每第 " + Tuning.EnergizedThunderHitsToTrigger + " 次闪电击中敌人，装填 " + Tuning.EnergizedRefillAmmo + " 发子弹。",
                        "Every " + Tuning.EnergizedThunderHitsToTrigger + "th Thunder hit on an enemy refills " + Tuning.EnergizedRefillAmmo + " ammo.");

                case "FreshClip":
                    return StatLine(StatType.ReloadRate, Tuning.FreshClipReloadRateBonus)
                        + T(zh,
                            "更换弹匣后的 " + Num(Tuning.FreshClipDuration) + " 秒内，子弹伤害 +" + Pct(Tuning.FreshClipBulletDamageBonus) + "。",
                            "For " + Num(Tuning.FreshClipDuration) + " s after reloading, Bullet Damage +" + Pct(Tuning.FreshClipBulletDamageBonus) + ".");

                case "Thunderspawns":
                    return StatLine(StatType.SummonAttackSpeed, Tuning.ThunderspawnsAttackSpeedBonus)
                        + T(zh,
                            "召唤物的攻击有 " + Pct(Tuning.ThunderspawnsThunderChance) + " 几率降下闪电，造成 " + Tuning.ThunderspawnsThunderDamage + " 点伤害。",
                            "Summon attacks have a " + Pct(Tuning.ThunderspawnsThunderChance) + " chance to call down lightning for " + Tuning.ThunderspawnsThunderDamage + " damage.");

                case "Splinter":
                    return T(zh,
                        "敌人在死亡时会向周围发射 " + Tuning.SplinterBulletCount + " 枚子弹，每枚子弹造成 " + Pct(Tuning.SplinterDamageMultiplier) + " 伤害。",
                        "On death, an enemy fires " + Tuning.SplinterBulletCount + " bullets outward; each deals " + Pct(Tuning.SplinterDamageMultiplier) + " damage.");

                case "ElectroMastery":
                    return T(zh,
                        "所有闪电伤害 +" + Pct(Tuning.ElectroMasteryThunderDamageBonus) + "、伤害范围 +" + Pct(Tuning.ElectroMasteryThunderAreaBonus) + "；重复获得此升级时额外 +" + Pct(Tuning.ElectroMasteryStackedThunderDamageBonus) + " 伤害、+" + Pct(Tuning.ElectroMasteryStackedThunderAreaBonus) + " 范围。",
                        "All Thunder damage +" + Pct(Tuning.ElectroMasteryThunderDamageBonus) + " and Thunder area +" + Pct(Tuning.ElectroMasteryThunderAreaBonus) + ". Each extra stack adds +" + Pct(Tuning.ElectroMasteryStackedThunderDamageBonus) + " damage and +" + Pct(Tuning.ElectroMasteryStackedThunderAreaBonus) + " area.");

                case "SoothingWarmth":
                    return T(zh,
                        "当你给予敌人燃烧效果时，有 " + Pct(Tuning.SoothingWarmthChance) + " 几率恢复 " + Tuning.SoothingWarmthHeal + " 点生命值。",
                        "When you inflict Burn on an enemy, " + Pct(Tuning.SoothingWarmthChance) + " chance to restore " + Tuning.SoothingWarmthHeal + " HP.");

                case "Excitement":
                    return StatLine(StatType.PickupRange, Tuning.ExcitementPickupRangeBonus)
                        + T(zh,
                            "拾取经验值后，射速 +" + Pct(Tuning.ExcitementFireRateBonus) + "，持续 " + Num(Tuning.ExcitementDuration) + " 秒。",
                            "After picking up XP, Fire Rate +" + Pct(Tuning.ExcitementFireRateBonus) + " for " + Num(Tuning.ExcitementDuration) + " s.");

                case "SoulKnight":
                    return T(zh,
                        "获得时立刻获得 " + Tuning.SoulKnightBonusSoulHearts + " 颗灵魂之心；每当获得 1 颗灵魂之心，魔法长矛造成额外 " + Tuning.SoulKnightSpearBonusDamage + " 点伤害。",
                        "Gain " + Tuning.SoulKnightBonusSoulHearts + " Soul Heart immediately. Whenever you gain a Soul Heart, your Holy Spear deals " + Tuning.SoulKnightSpearBonusDamage + " extra damage.");

                case "Kunoichi":
                    return T(zh,
                        "每 " + Num(Tuning.KunoichiSecsPerTick) + " 秒，射速 +" + Pct(Tuning.KunoichiFireRatePerTick) + "、穿透 +" + Tuning.KunoichiPiercePerTick
                            + "，最多叠加 " + Tuning.KunoichiMaxTicks + " 层（射速 +" + Pct(Tuning.KunoichiFireRatePerTick * Tuning.KunoichiMaxTicks)
                            + "、穿透 +" + (Tuning.KunoichiPiercePerTick * Tuning.KunoichiMaxTicks) + "）。受伤后重置。",
                        "Every " + Num(Tuning.KunoichiSecsPerTick) + " s, Fire Rate +" + Pct(Tuning.KunoichiFireRatePerTick) + " and Piercing +" + Tuning.KunoichiPiercePerTick
                            + ", stacking up to " + Tuning.KunoichiMaxTicks + " times (+" + Pct(Tuning.KunoichiFireRatePerTick * Tuning.KunoichiMaxTicks)
                            + " Fire Rate, +" + (Tuning.KunoichiPiercePerTick * Tuning.KunoichiMaxTicks) + " Piercing). Resets when hurt.");

                case "SoulPowered":
                    return T(zh,
                        "每持有 1 颗灵魂之心，子弹伤害 +" + Pct(Tuning.SoulPoweredBulletDamagePerSHP) + "；失去灵魂之心后加成随之降低。",
                        "For each Soul Heart you hold, Bullet Damage +" + Pct(Tuning.SoulPoweredBulletDamagePerSHP) + ". The bonus decreases if you lose a Soul Heart.");

                case "TomeOfElements":
                    return T(zh,
                        "燃烧和闪电伤害 +" + Pct(Tuning.TomeOfElementsDamageBonus) + "；冰冻持续时间 +" + Pct(Tuning.TomeOfElementsFreezeDurationBonus) + "。",
                        "Burn and Thunder damage +" + Pct(Tuning.TomeOfElementsDamageBonus) + "; Freeze duration +" + Pct(Tuning.TomeOfElementsFreezeDurationBonus) + ".");

                case "HiddenBlade":
                    return T(zh,
                        "阳菜在冲刺中获得无敌效果，并对冲刺路径上的敌人造成 " + Pct(Tuning.HiddenBladeDamageMultiplier) + " 子弹伤害。",
                        "Hina is invulnerable while dashing and deals " + Pct(Tuning.HiddenBladeDamageMultiplier) + " bullet damage to enemies along her dash path.");

                case "BulletStorm":
                    return StatLine(StatType.Projectiles, true, Tuning.BulletStormProjectilesBonus, 0f)
                        + StatLine(StatType.FireRate, Tuning.BulletStormFireRatePenalty)
                        + StatLine(StatType.Spread, true, Tuning.BulletStormSpreadBonus, 0f);

                case "TomeOfElectro":
                    return StatLine(StatType.ReloadRate, Tuning.TomeOfElectroReloadBonus)
                        + StatLine(StatType.BulletDamage, Tuning.TomeOfElectroBulletDamagePenalty)
                        + T(zh,
                            "发射最后一颗弹药时，对附近的敌人召唤闪电，造成 " + Tuning.TomeOfElectroThunderDamage + " 点伤害。",
                            "Firing the last round of ammo calls down lightning on nearby enemies for " + Tuning.TomeOfElectroThunderDamage + " damage.");

                case "AgedDragon":
                    return T(zh,
                        "你的龙每 " + Tuning.DragonGrowthIntervalSeconds + " 秒增加 " + Tuning.AgedDragonDamagePerTick + " 点攻击伤害（最多触发 " + Tuning.DragonGrowthMaxActivations + " 次）。该技能在龙尚未孵化时亦生效。",
                        "Your Dragon gains +" + Tuning.AgedDragonDamagePerTick + " attack damage every " + Tuning.DragonGrowthIntervalSeconds + " s (up to " + Tuning.DragonGrowthMaxActivations + " times). Works even before the Dragon hatches.");

                case "TrainedDragon":
                    return T(zh,
                        "你的龙每 " + Tuning.DragonGrowthIntervalSeconds + " 秒增加 " + Pct(Tuning.TrainedDragonAttackSpeedPerTick) + " 攻击速度（最多触发 " + Tuning.DragonGrowthMaxActivations + " 次）。该技能在龙尚未孵化时亦生效。",
                        "Your Dragon gains +" + Pct(Tuning.TrainedDragonAttackSpeedPerTick) + " attack speed every " + Tuning.DragonGrowthIntervalSeconds + " s (up to " + Tuning.DragonGrowthMaxActivations + " times). Works even before the Dragon hatches.");

                default:
                    return null;
            }
        }

        // ---------------- GunEvolution ----------------
        internal static string GunEvolution(string assetName)
        {
            bool zh = IsChinese();
            switch (assetName)
            {
                case "Overheat":
                {
                    float lowInterval = Tuning.OverheatAutoReloadInterval * Tuning.OverheatLowAmmoIntervalMultiplier;
                    int speedLoss = (int)Math.Round((1f - 1f / Tuning.OverheatLowAmmoIntervalMultiplier) * 100f, MidpointRounding.AwayFromZero);
                    return T(zh,
                        "当不在射击状态且尚有余弹时，火焰炮每 " + Num(Tuning.OverheatAutoReloadInterval) + " 秒自动装填 " + Tuning.OverheatAmmoPerRegen + " 发。"
                            + "当弹药处于最大弹药的 " + Pct(Tuning.OverheatLowAmmoThreshold) + " 及以下时，自动装填间隔变为 " + Num(lowInterval)
                            + " 秒（速度降低 " + speedLoss + "%）；燃烧伤害由每秒 " + Tuning.OverheatBurnDamage + " 点提升至每秒 " + Tuning.OverheatLowAmmoBurnDamage + " 点。",
                        "While not shooting with ammo remaining, the Flame Cannon auto-reloads " + Tuning.OverheatAmmoPerRegen + " round every " + Num(Tuning.OverheatAutoReloadInterval) + " s. "
                            + "When ammo is at or below " + Pct(Tuning.OverheatLowAmmoThreshold) + " of max, the auto-reload interval becomes " + Num(lowInterval)
                            + " s (" + speedLoss + "% slower) and Burn damage rises from " + Tuning.OverheatBurnDamage + " to " + Tuning.OverheatLowAmmoBurnDamage + " per second.");
                }

                case "FlashMag":
                    return T(zh,
                        "每 " + Tuning.FlashMagShotsToTrigger + " 次射击，朝准星方向发射一波雷电：沿路径 " + Tuning.FlashMagStrikeGroups + " 组、每组 " + Tuning.FlashMagLinesPerGroup
                            + " 道，每道造成 " + Tuning.FlashMagDamage + " 点伤害。",
                        "Every " + Tuning.FlashMagShotsToTrigger + " shots, fire a thunder wave toward the cursor: " + Tuning.FlashMagStrikeGroups + " groups along the path, "
                            + Tuning.FlashMagLinesPerGroup + " bolts per group, each dealing " + Tuning.FlashMagDamage + " damage.");

                case "HailShot":
                    return T(zh,
                        "你的子弹有 " + Pct(Tuning.HailShotFreezeChance) + " 几率造成冰冻；对已被冰冻的敌人造成 " + Num(Tuning.HailShotFrozenDamageMultiplier) + " 倍伤害。",
                        "Your bullets have a " + Pct(Tuning.HailShotFreezeChance) + " chance to Freeze. Deals " + Num(Tuning.HailShotFrozenDamageMultiplier) + "x damage to already-frozen enemies.");

                case "Headshot":
                    return T(zh,
                        "子弹有 " + Pct(Tuning.HeadshotChance) + " 几率造成 " + Num(Tuning.HeadshotDamageMultiplier) + " 倍伤害，并使该发子弹的大小 ×" + Num(Tuning.HeadshotSizeMultiplier)
                            + "、弹道速度 ×" + Num(Tuning.HeadshotSpeedMultiplier) + "。",
                        "Bullets have a " + Pct(Tuning.HeadshotChance) + " chance to deal " + Num(Tuning.HeadshotDamageMultiplier) + "x damage, and that bullet's size becomes x" + Num(Tuning.HeadshotSizeMultiplier)
                            + " and projectile speed x" + Num(Tuning.HeadshotSpeedMultiplier) + ".");

                case "FocusedBlast":
                    return StatLine(StatType.Projectiles, Tuning.FocusedBlastProjectilePenalty)
                        + StatLine(StatType.ProjectileSize, Tuning.FocusedBlastSizeBonus)
                        + T(zh,
                            "霰弹枪只能发射 1 发子弹；每增加 1 颗弹丸，子弹伤害 +" + Pct(Tuning.FocusedBlastBulletDamageMultiplier - 1f)
                            + "、诅咒伤害 +" + Pct(Tuning.FocusedBlastCurseDamageMultiplier - 1f) + "。",
                            "The Shotgun can only fire 1 projectile; each extra pellet increases Bullet damage by +" + Pct(Tuning.FocusedBlastBulletDamageMultiplier - 1f)
                            + " and Curse damage by +" + Pct(Tuning.FocusedBlastCurseDamageMultiplier - 1f) + ".");

                case "QuickLoad":
                    return T(zh,
                        "十字弩的伤害减半（" + Num(Tuning.CrossbowDamage) + "→" + Num(Tuning.QuickLoadDamage) + "），射击间隔缩短至 " + Num(Tuning.QuickLoadShotCooldown)
                            + " 秒（原 " + Num(Tuning.CrossbowShotCooldown) + " 秒），充能速度大大提高。",
                        "Crossbow damage is halved (" + Num(Tuning.CrossbowDamage) + " -> " + Num(Tuning.QuickLoadDamage) + "), shot cooldown becomes " + Num(Tuning.QuickLoadShotCooldown)
                            + " s (was " + Num(Tuning.CrossbowShotCooldown) + " s), greatly speeding up charging.");

                case "Meteor":
                    return T(zh,
                        "火焰炮射速降低（射击间隔 " + Num(Tuning.FlameCannonShotCooldown) + "→" + Num(Tuning.MeteorShotCooldown) + " 秒），基础伤害增加至 " + Num(Tuning.MeteorDamage)
                            + "，穿透降为 " + Tuning.MeteorPiercing + "；燃烧伤害提升至每秒 " + Tuning.MeteorBurnDamage + " 点，并随子弹伤害增加而增加。",
                        "Flame Cannon fire rate is lowered (shot cooldown " + Num(Tuning.FlameCannonShotCooldown) + " -> " + Num(Tuning.MeteorShotCooldown) + " s), base damage rises to " + Num(Tuning.MeteorDamage)
                            + ", Piercing becomes " + Tuning.MeteorPiercing + "; Burn damage rises to " + Tuning.MeteorBurnDamage + " per second and scales with Bullet damage.");

                case "WindKnife":
                case "SwordOfWind":
                    return StatLine(StatType.MoveSpeed, Tuning.WindWeaponMoveSpeedBonus)
                        + T(zh,
                            "所有子弹伤害随移动速度提高而增加。",
                            "All Bullet damage increases with Move Speed.");

                case "Napalm":
                    return StatLine(StatType.ProjectileSize, Tuning.NapalmSizeBonus)
                        + StatLine(StatType.ProjectileSpeed, Tuning.NapalmSpeedPenalty)
                        + T(zh,
                            "子弹触发燃烧效果，每秒伤害为子弹伤害的 " + Pct(Tuning.NapalmBurnMultiplier) + "。",
                            "Bullets inflict Burn, dealing " + Pct(Tuning.NapalmBurnMultiplier) + " of bullet damage per second.");

                case "ArrowCaller":
                    return T(zh,
                        "魔羽射出的箭在去程不造成伤害，返回时造成 " + Num(Tuning.ArrowCallerReturnDamageMultiplier) + " 倍子弹伤害。",
                        "Arrows fired by the Magic Bow deal no damage on the way out, but deal " + Num(Tuning.ArrowCallerReturnDamageMultiplier) + "x bullet damage when returning.");

                default:
                    return null;
            }
        }

        // ---------------- CharacterData ----------------
        internal static string Character(string assetName)
        {
            bool zh = IsChinese();
            switch (assetName)
            {
                case "Luna":
                    return T(zh,
                        "换弹时，朝准星方向距离 " + Num(Tuning.LunaBlackHoleSpawnDistance) + " 处生成一个黑洞，吸引附近的敌人。",
                        "On reload, create a black hole " + Num(Tuning.LunaBlackHoleSpawnDistance) + " units toward the cursor that pulls in nearby enemies.");

                case "Yuki":
                    return T(zh,
                        "每第 " + Tuning.YukiShotsPerMoth + " 发子弹，射出一只冰霜蝴蝶；蝴蝶每 " + Num(Tuning.YukiMothActivationInterval)
                            + " 秒冰冻附近敌人，若敌人已被冻结则造成 " + Pct(Tuning.YukiFrozenDamageMultiplier) + " 子弹伤害。",
                        "Every " + Tuning.YukiShotsPerMoth + "th shot fires a Frost Moth; every " + Num(Tuning.YukiMothActivationInterval)
                            + " s it freezes nearby enemies, or deals " + Pct(Tuning.YukiFrozenDamageMultiplier) + " bullet damage to already-frozen enemies.");

                default:
                    return null;
            }
        }

        // ---------------- RuneData ----------------
        internal static string Rune(string assetName)
        {
            bool zh = IsChinese();
            switch (assetName)
            {
                case "GrowthRuneData":
                    return T(zh,
                        "对局中，每升 " + Tuning.GrowthLevelsPerHpDrop + " 级恢复 " + Tuning.GrowthHpRestore + " 点生命值；经验获取提升（每阶 +" + Pct(Tuning.GrowthXpPerLevel) + "）。",
                        "Every " + Tuning.GrowthLevelsPerHpDrop + " levels, restore " + Tuning.GrowthHpRestore + " HP. Gain +" + Pct(Tuning.GrowthXpPerLevel) + " XP per rune level.");

                case "TenacityRuneData":
                    return T(zh,
                        "当你的生命值不高于 " + Pct(Tuning.TenacityHpThreshold) + " 时，射速 +" + Pct(Tuning.TenacityFireRatePerLevel) + "/阶、击退 +" + Pct(Tuning.TenacityKnockbackPerLevel) + "/阶。",
                        "While at or below " + Pct(Tuning.TenacityHpThreshold) + " HP, Fire Rate +" + Pct(Tuning.TenacityFireRatePerLevel) + " per level and Knockback +" + Pct(Tuning.TenacityKnockbackPerLevel) + " per level.");

                case "MysticismRuneData":
                    return T(zh,
                        "你的子弹命中敌人时，分别有 " + Pct(Tuning.MysticismChancePerLevel) + "/阶 几率使其燃烧或冰冻（可同时触发）；燃烧每秒造成 " + Tuning.MysticismBurnDamage + " 点伤害。",
                        "Your bullets have independent " + Pct(Tuning.MysticismChancePerLevel) + " per level chances to Burn or Freeze enemies on hit (both can trigger); Burn deals " + Tuning.MysticismBurnDamage + " damage per second.");

                case "ElementalBarrageRuneData":
                    return T(zh,
                        "造成 " + Tuning.ElementalBarrageInflictsToActivate + " 次燃烧或冰冻后，射速 +" + Pct(Tuning.ElementalBarrageFireRateBonus)
                            + "，持续 " + Num(Tuning.ElementalBarrageDurationPerLevel) + " 秒/阶；效果结束后进入 " + Num(Tuning.ElementalBarrageCooldown) + " 秒冷却，冷却期间不累计次数。",
                        "After inflicting " + Tuning.ElementalBarrageInflictsToActivate + " Burns or Freezes, Fire Rate +" + Pct(Tuning.ElementalBarrageFireRateBonus)
                            + " for " + Num(Tuning.ElementalBarrageDurationPerLevel) + " s per level; then enters a " + Num(Tuning.ElementalBarrageCooldown) + " s cooldown during which inflicts do not count.");

                default:
                    return null;
            }
        }

        // ---------------- GunData（被本次修正波及的枪数据描述） ----------------
        internal static string GunData(string assetName)
        {
            bool zh = IsChinese();
            switch (assetName)
            {
                case "MeteorGun":
                    return T(zh,
                        "命中敌人时，使其叠加每秒 " + Tuning.MeteorBurnDamage + " 点伤害的燃烧效果。",
                        "On hitting an enemy, applies a Burn effect of " + Tuning.MeteorBurnDamage + " damage per second (stacks on repeat hits).");

                case "OverheatGun":
                    return T(zh,
                        "命中敌人时，使其叠加燃烧效果：弹药充足时每秒 " + Tuning.OverheatBurnDamage + " 点，弹药不高于 "
                            + Pct(Tuning.OverheatLowAmmoThreshold) + " 时每秒 " + Tuning.OverheatLowAmmoBurnDamage + " 点。",
                        "On hitting an enemy, applies a stacking Burn effect: " + Tuning.OverheatBurnDamage + " damage per second at normal ammo, or " + Tuning.OverheatLowAmmoBurnDamage
                            + " damage per second at or below " + Pct(Tuning.OverheatLowAmmoThreshold) + " ammo.");

                case "QuickLoadGun":
                    return T(zh,
                        "长按蓄力，子弹将增加伤害并穿透敌人；伤害减半，射击间隔极短。",
                        "Hold to charge for more damage and piercing. Halved damage, very short shot cooldown.");

                default:
                    return null;
            }
        }

        private static bool IsChinese()
        {
            return LocalizationSystem.language == LocalizationSystem.Language.Chinese
                || LocalizationSystem.language == LocalizationSystem.Language.TChinese;
        }
    }
}