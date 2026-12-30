using System;
using System.Globalization;
using System.Reflection;
using System.Text;
using flanne;
using LMaxShared;
using UnityEngine;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// 升级选择界面里「子弹大小 +X%」描述的修正（不改变原版玩法行为）：
    ///
    /// 玩法上的子弹大小曲线由 LMaxBalance 应用；这里只把描述里的原始百分比改写成
    /// 「按当前玩家原始 ProjectileSize 倍率计算的最终子弹大小边际增益」，例如：
    ///   - 满血初始状态选大口径子弹（原始 +40%）：f(1.4) / f(1) - 1 ≈ +29.7% → 显示 +30%；
    ///   - 已经有一层（x=1.4）再选一层：f(1.8) / f(1.4) - 1 ≈ +20.1% → 显示 +20%；
    ///   - 主菜单/图鉴没有玩家时按基础 x=1 计算静态等效增益。
    ///
    /// 曲线公式通过 Shared/LMaxTuning.cs 的共享源码编译进本 DLL，和平衡调整模组使用同一份源码，
    /// 但两个 DLL 之间没有程序集引用。
    /// </summary>
    internal static class ProjectileSizeDescriptionCorrection
    {
        // 反射读取原版私有字段：只在静态初始化查一次
        private static readonly FieldInfo PowerupStatChangesField =
            typeof(Powerup).GetField("statChanges", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo GunEvolutionStatChangesField =
            typeof(GunEvolution).GetField("statChanges", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo StatModFlatField =
            typeof(StatMod).GetField("_flatBonus", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo StatModMultiplierField =
            typeof(StatMod).GetField("_multiplierBonus", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
        private static readonly FieldInfo StatModReductionField =
            typeof(StatMod).GetField("_multiplierReduction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        internal static StatChange[] GetPowerupStatChanges(Powerup powerup)
        {
            if (powerup == null || PowerupStatChangesField == null) return null;
            return PowerupStatChangesField.GetValue(powerup) as StatChange[];
        }

        internal static StatChange[] GetGunEvolutionStatChanges(GunEvolution evolution)
        {
            if (evolution == null || GunEvolutionStatChangesField == null) return null;
            return GunEvolutionStatChangesField.GetValue(evolution) as StatChange[];
        }

        /// <summary>
        /// 在描述文本里找到每一处「子弹大小」属性行（标签 + 空格 + &lt;color=...&gt;数字%&lt;/color&gt;），
        /// 按对应的 StatChange 计算它现在选择后给最终子弹大小带来的边际百分比，并替换数值。
        /// 描述的其他文本和格式原样保留。
        /// </summary>
        internal static string Rewrite(string description, StatChange[] changes)
        {
            if (string.IsNullOrEmpty(description) || changes == null || changes.Length == 0) return description;

            string label = LocalizationSystem.GetLocalizedValue(StatLabels.Labels[StatType.ProjectileSize]);
            if (string.IsNullOrEmpty(label)) return description;

            StringBuilder builder = null;
            int copyFrom = 0;
            int searchFrom = 0;

            for (int i = 0; i < changes.Length; i++)
            {
                StatChange change = changes[i];
                if (change.type != StatType.ProjectileSize) continue;

                // 找到这一条属性对应的描述行；标签也可能出现在普通句子里，所以逐个位置试探
                int labelPos;
                int colorStart;
                int colorEnd;
                while (true)
                {
                    labelPos = description.IndexOf(label, searchFrom, StringComparison.Ordinal);
                    if (labelPos < 0) return builder != null ? FinishRewrite(builder, description, copyFrom) : description;

                    int afterLabel = labelPos + label.Length;
                    if (TryFindStatPercentSpan(description, afterLabel, out colorStart, out colorEnd))
                    {
                        searchFrom = afterLabel;
                        break;
                    }

                    // 这一处只是正文里提到了属性名（不是属性行），继续往后找
                    searchFrom = afterLabel;
                }

                // 找到对应的数值区间后，计算按当前玩家原始倍率的边际增益并替换
                if (builder == null) builder = new StringBuilder(description.Length + 16);
                builder.Append(description, copyFrom, colorStart - copyFrom);
                builder.Append(BuildCorrectedPercentMarkup(change));
                copyFrom = colorEnd;
            }

            return builder != null ? FinishRewrite(builder, description, copyFrom) : description;
        }

        private static string FinishRewrite(StringBuilder builder, string description, int copyFrom)
        {
            if (copyFrom < description.Length)
            {
                builder.Append(description, copyFrom, description.Length - copyFrom);
            }
            return builder.ToString();
        }

        /// <summary>
        /// 从标签后开始检查是否形如：若干空白 + &lt;color=...&gt;数字%&lt;/color&gt;。
        /// 命中时返回 color 标记起点与 &lt;/color&gt; 之后的位置（供整段替换）。
        /// </summary>
        private static bool TryFindStatPercentSpan(string description, int afterLabel, out int colorStart, out int colorEnd)
        {
            colorStart = -1;
            colorEnd = -1;

            int p = afterLabel;
            // 标签和颜色标记之间必须有空白（原版和 DescriptionCatalog 都是标签 + 一个空格）
            int whitespace = 0;
            while (p < description.Length && (description[p] == ' ' || description[p] == '\t'))
            {
                p++;
                whitespace++;
            }
            if (whitespace == 0) return false;
            if (p + 7 > description.Length) return false;
            if (string.CompareOrdinal(description, p, "<color=", 0, 7) != 0) return false;

            int colorTagEnd = description.IndexOf('>', p);
            if (colorTagEnd < 0) return false;

            int closeTag = description.IndexOf("</color>", colorTagEnd + 1, StringComparison.Ordinal);
            if (closeTag < 0) return false;

            string inner = description.Substring(colorTagEnd + 1, closeTag - (colorTagEnd + 1)).Trim();
            if (inner.Length < 2 || inner[inner.Length - 1] != '%') return false;

            int parsed;
            if (!int.TryParse(inner.Substring(0, inner.Length - 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out parsed))
            {
                return false;
            }

            colorStart = p;
            colorEnd = closeTag + "</color>".Length;
            return true;
        }

        /// <summary>
        /// 构造替换后的颜色标记：按这一条 StatChange 在「当前玩家原始 ProjectileSize 倍率」上的边际增益显示。
        /// 颜色沿用原版：正向 #f5d6c1，负向 #fd5161；数值四舍五入到整数百分比。
        /// </summary>
        private static string BuildCorrectedPercentMarkup(StatChange change)
        {
            float beforeRaw = GetCurrentPlayerRawSizeMultiplier();
            float afterRaw = GetRawSizeMultiplierAfterChange(beforeRaw, change);

            float beforeEffective = ProjectileSizeCurveMath.Apply(beforeRaw);
            float afterEffective = ProjectileSizeCurveMath.Apply(afterRaw);

            float marginalFraction = 0f;
            if (beforeEffective > 0.0001f)
            {
                marginalFraction = afterEffective / beforeEffective - 1f;
            }
            else if (afterEffective > beforeEffective)
            {
                // 极端情况：当前原始倍率为 0（被压到 0），拿这个升级后才变正；无法算相对倍率，直接显示正向绝对值
                marginalFraction = afterEffective - 1f;
            }

            int percent = (int)Math.Round(marginalFraction * 100f, MidpointRounding.AwayFromZero);
            string color = percent >= 0 ? "#f5d6c1" : "#fd5161";
            string sign = percent > 0 ? "+" : string.Empty;
            return "<color=" + color + ">" + sign + percent.ToString(CultureInfo.InvariantCulture) + "%</color>";
        }

        /// <summary>读取当前玩家的原始子弹大小倍率 x；不在局内时按基础 x=1 计算（主菜单/图鉴的静态等效值）。</summary>
        private static float GetCurrentPlayerRawSizeMultiplier()
        {
            StatMod mod = GetCurrentPlayerProjectileSizeMod();
            return mod != null ? mod.Modify(1f) : 1f;
        }

        private static StatMod GetCurrentPlayerProjectileSizeMod()
        {
            PlayerController player = PlayerController.Instance;
            if (player == null || player.stats == null) return null;
            return player.stats[StatType.ProjectileSize];
        }

        /// <summary>
        /// 模拟把这条 StatChange 应用到当前玩家的 StatMod 上之后的原始倍率。
        /// 公式与 Powerup.ApplyStats / GunEvolution.ApplyStats 完全一致：
        ///   flatValue -> _flatBonus += flatValue
        ///   value > 0 -> _multiplierBonus += value
        ///   value < 0 -> _multiplierReduction *= (1 + value)
        /// 反射字段不可用时退回按当前倍率直接估算（ProjectileSize 的原版词条目前都是正向 multiplier bonus）。
        /// </summary>
        private static float GetRawSizeMultiplierAfterChange(float currentRaw, StatChange change)
        {
            StatMod mod = GetCurrentPlayerProjectileSizeMod();
            if (mod != null
                && StatModFlatField != null
                && StatModMultiplierField != null
                && StatModReductionField != null)
            {
                try
                {
                    int flat = (int)StatModFlatField.GetValue(mod);
                    float multiplier = (float)StatModMultiplierField.GetValue(mod);
                    float reduction = (float)StatModReductionField.GetValue(mod);

                    if (change.isFlatMod)
                    {
                        flat += change.flatValue;
                    }
                    else if (change.value > 0f)
                    {
                        multiplier += change.value;
                    }
                    else if (change.value < 0f)
                    {
                        reduction *= 1f + change.value;
                    }

                    float result = (1f + flat) * (1f + multiplier) * reduction;
                    return Mathf.Max(0f, result);
                }
                catch (Exception)
                {
                    // 反射失败时走下方兜底
                }
            }

            if (change.isFlatMod) return Mathf.Max(0f, currentRaw + change.flatValue);
            if (change.value > 0f) return Mathf.Max(0f, currentRaw + change.value);
            if (change.value < 0f) return Mathf.Max(0f, currentRaw * (1f + change.value));
            return currentRaw;
        }
    }
}