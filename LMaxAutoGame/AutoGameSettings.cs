using BepInEx.Configuration;
using UnityEngine;

namespace LMaxAutoGame
{
    // 自动游戏模组的全部可调参数：统一由 BepInEx 配置文件自播种、加载时做范围钳制。
    // 这里只放数据，不掺业务逻辑；AutoGameBot / AutoGameSteering / AutoGameHud 只读这里的静态快照。
    internal static class AutoGameSettings
    {
        // ---------- 开关与提示 ----------
        public static bool DefaultEnabled = true;               // 进入新一局战斗时默认是否开启托管
        public static bool AutoSelectUpgrade = true;            // 托管开启时是否自动确认升级菜单的默认选项
        public static bool ShowOverlay = true;                  // 是否显示「正在托管中」提示
        public static string OverlayText = "正在托管中";        // 提示文字
        public static float OverlayVerticalPosition = 0.58f;    // 提示中心在屏幕纵向的位置（0=顶部，1=底部，0.5=正中）
        public static float OverlayFontScale = 0.030f;          // 字号相对屏幕高度的比例（1080p 下约 32px）
        public static string OverlayTextColor = "#E8F5E9";      // 文字颜色（#RRGGBB）
        public static string OverlayBackColor = "#0C1711";      // 背景色（#RRGGBB）
        public static float OverlayBackAlpha = 0.55f;           // 背景不透明度
        public static string OverlayBorderColor = "#7FB88A";    // 边框颜色（#RRGGBB）

        // ---------- 走位 ----------
        public static float RetreatStartDistance = 2.2f;        // 最近敌人的“体表距离”小于该值时停止射击、全速拉开
        public static float ResumeFireDistance = 3.2f;          // 拉开到该体表距离以上后恢复边走边打
        public static float MaxRetreatTime = 1.2f;              // 连续撤退超过该秒数仍拉不开时也开火还击（防被高速 Boss 贴死）
        public static float EnemyAvoidPadding = 3.2f;           // 敌人排斥/绕行开始起作用的体表距离
        public static float EnemyAvoidStrength = 2.4f;          // 敌人排斥力的基础权重
        public static float EnemyPredictionTime = 0.2f;         // 按敌人速度预测位置的提前秒数
        public static float OrbitDistance = 4.2f;               // 最近敌人进入该体表距离内时叠加切向绕行
        public static float OrbitStrength = 0.65f;              // 切向绕行权重
        public static int OrbitDirection = 1;                   // 绕行方向：1=逆时针，-1=顺时针
        // 1.2.0：理想射程带与敌人稀疏方向（在“打得到”的前提下主动维持距离）
        public static float PreferredRange = 4.2f;              // 理想体表距离：比这更近就往后退，比这更远就往敌人方向靠
        public static float RangeHysteresis = 0.9f;             // 射程带惰性区间，避免在边界来回抖动
        public static float StandoffStrength = 1.4f;            // 最近敌人体表距离小于理想射程时的后撤权重
        public static float ApproachStrength = 0.9f;            // 最近敌人体表距离大于理想射程+惰性区间时的接近权重
        public static float EnemyDensityRadius = 7f;            // 敌人稀疏方向统计半径
        public static float EnemyDensityStrength = 1.1f;        // 朝敌人稀少方向移动的权重
        public static float FireRange = 8.5f;                   // 开火距离：最近敌人体表距离在此范围内才射击（更远时只接近不空放）
        // 1.2.0：树木/静态障碍与爆炸预警规避
        public static float ObstacleClearance = 0.25f;          // 障碍物实体外额外保留的最小间距
        public static float ObstacleAvoidPadding = 1.4f;        // 进入障碍物外该距离带内开始径向推开并切向绕行
        public static float ObstacleAvoidStrength = 3.5f;       // 障碍物规避权重
        public static float HazardClearance = 0.35f;            // 爆炸/范围伤害危险区外额外保留的安全边距
        public static float HazardAvoidStrength = 4.0f;         // 爆炸/范围伤害预警规避权重
        public static float HazardScanInterval = 0.06f;         // 扫描静态危险区（Harmful/落点预警）的最短间隔秒数
        public static float ProjectileAvoidRadius = 4.5f;       // 敌方弹幕检测半径
        public static float ProjectileClearance = 1.0f;         // 弹道到玩家的安全横向距离
        public static float ProjectileAvoidStrength = 3.0f;     // 闪避敌方弹幕的权重
        public static float TurnSharpness = 12f;                // 走位方向平滑转向的锐度（越大越跟手）
        public static float StopDeceleration = 10f;             // 无走位意图时方向衰减回零的速度
        public static float LeashRadius = 12f;                  // 允许离开开局点的最大距离（缰绳）
        public static float LeashReturnRange = 3f;              // 超出缰绳多远后拉回力度达到满值
        public static float LeashStrength = 2.0f;               // 拉回开场点的权重
        public static float PickupSeekRadius = 8f;              // 安全时主动捡经验球的搜索半径
        public static float PickupWeight = 0.8f;                // 吸经验球的权重
        public static float PickupMaxDanger = 0.25f;            // 敌情压力低于该值时才分心捡经验球
        public static float PickupScanInterval = 0.35f;         // 扫描经验球的最短间隔秒数（避免每帧 FindObjectsOfType）

        // ---------- 瞄准与开火 ----------
        public static bool StopFireWhenRetreating = true;       // 撤退时停止射击，换取原版 IdleState 的满移速
        public static bool EnableTargetLead = true;             // 根据子弹速度与目标速度打提前量
        public static float LeadFactor = 0.9f;                  // 提前量比例（1=按完整飞行时间预测）
        public static float MaxLeadTime = 0.35f;                // 提前量最多按多少秒的飞行时间计算
        public static float ProjectileSpeedFallback = 25f;      // 取不到武器弹速时的兜底值

        // ---------- 调试 ----------
        public static bool VerboseLog = false;                  // 是否输出控场细节日志

        // 从 BepInEx 配置读取/播种全部条目；每次调用都会按当前配置刷新静态快照。
        internal static void Load(ConfigFile config)
        {
            // 开关与提示
            DefaultEnabled = config.Bind("General", "DefaultEnabled", true,
                "进入新的一局战斗时默认开启托管；局内可用 Ctrl+Alt+Space 开关。").Value;
            AutoSelectUpgrade = config.Bind("General", "AutoSelectUpgrade", true,
                "托管开启时自动确认升级菜单当前选中的默认选项；直接调用原版确认逻辑，不移动系统鼠标。").Value;
            ShowOverlay = config.Bind("Overlay", "ShowOverlay", true,
                "是否在战斗画面中间偏下显示托管提示。").Value;
            OverlayText = config.Bind("Overlay", "Text", "正在托管中",
                "托管提示文字。").Value;
            OverlayVerticalPosition = Clamp01(config.Bind("Overlay", "VerticalPosition", 0.58f,
                "提示中心在屏幕上的纵向位置（0=顶部，0.5=正中，1=底部）。").Value, 0.5f, 0.95f);
            OverlayFontScale = Clamp(config.Bind("Overlay", "FontScale", 0.030f,
                "字号相对屏幕高度的比例（1080p 下 0.030 约等于 32px）。").Value, 0.015f, 0.08f);
            OverlayTextColor = config.Bind("Overlay", "TextColor", "#E8F5E9",
                "提示文字颜色（#RRGGBB 或 #RRGGBBAA）。").Value;
            OverlayBackColor = config.Bind("Overlay", "BackgroundColor", "#0C1711",
                "提示背景色（#RRGGBB）。").Value;
            OverlayBackAlpha = Clamp01(config.Bind("Overlay", "BackgroundAlpha", 0.55f,
                "提示背景不透明度（0~1）。").Value, 0f, 1f);
            OverlayBorderColor = config.Bind("Overlay", "BorderColor", "#7FB88A",
                "提示边框颜色（#RRGGBB）。").Value;

            // 走位
            RetreatStartDistance = Clamp(config.Bind("Movement", "RetreatStartDistance", 2.2f,
                "最近敌人的体表距离小于该值时停止射击、全速后撤（世界单位）。").Value, 0.2f, 20f);
            ResumeFireDistance = Clamp(config.Bind("Movement", "ResumeFireDistance", 3.2f,
                "后撤到该体表距离以上后恢复射击（世界单位）。").Value, RetreatStartDistance + 0.1f, 30f);
            MaxRetreatTime = Clamp(config.Bind("Movement", "MaxRetreatTime", 1.2f,
                "连续后撤超过该秒数仍拉不开距离时也照常开火还击，避免被高速敌人贴死。").Value, 0f, 10f);
            EnemyAvoidPadding = Clamp(config.Bind("Movement", "EnemyAvoidPadding", 3.2f,
                "敌人排斥与绕行开始起作用的体表距离（世界单位）。").Value, 0.5f, 20f);
            EnemyAvoidStrength = Clamp(config.Bind("Movement", "EnemyAvoidStrength", 2.4f,
                "远离敌人的基础权重。").Value, 0f, 20f);
            EnemyPredictionTime = Clamp(config.Bind("Movement", "EnemyPredictionTime", 0.2f,
                "按敌人当前速度预测其位置的提前秒数。").Value, 0f, 2f);
            OrbitDistance = Clamp(config.Bind("Movement", "OrbitDistance", 4.2f,
                "最近敌人进入该体表距离内时叠加切向绕行（世界单位）。").Value, 0.1f, 30f);
            OrbitStrength = Clamp(config.Bind("Movement", "OrbitStrength", 0.65f,
                "绕最近敌人移动的切向权重。").Value, 0f, 10f);
            OrbitDirection = config.Bind("Movement", "OrbitDirection", 1,
                "绕行方向：1=逆时针，-1=顺时针。").Value >= 0 ? 1 : -1;
            // 1.2.0：理想射程带 / 稀疏区 / 障碍与爆炸规避
            PreferredRange = Clamp(config.Bind("Movement", "PreferredRange", 4.2f,
                "理想交战距离（敌人体表到玩家的距离）：更近后撤、更远接近；同时受 FireRange 约束。").Value, 0.5f, 30f);
            RangeHysteresis = Clamp(config.Bind("Movement", "RangeHysteresis", 0.9f,
                "理想射程带上下惰性区间，避免在边界来回抖动。").Value, 0f, 10f);
            StandoffStrength = Clamp(config.Bind("Movement", "StandoffStrength", 1.4f,
                "敌人比理想射程更近时的后撤权重。").Value, 0f, 20f);
            ApproachStrength = Clamp(config.Bind("Movement", "ApproachStrength", 0.9f,
                "敌人比理想射程+惰性区间更远时的接近权重。").Value, 0f, 20f);
            EnemyDensityRadius = Clamp(config.Bind("Movement", "EnemyDensityRadius", 7f,
                "统计周围敌人密度的半径（世界单位），移动时避开敌人稠密的一侧。").Value, 0.5f, 30f);
            EnemyDensityStrength = Clamp(config.Bind("Movement", "EnemyDensityStrength", 1.1f,
                "朝敌人稀少方向移动的权重。").Value, 0f, 20f);
            FireRange = Clamp(config.Bind("Combat", "FireRange", 8.5f,
                "最近敌人体表距离不超过该值时才射击；超过时只接近不空放。").Value, 0.5f, 50f);
            ObstacleClearance = Clamp(config.Bind("Movement", "ObstacleClearance", 0.25f,
                "树木/静态障碍物实体外额外保留的最小间距（世界单位）。").Value, 0f, 10f);
            ObstacleAvoidPadding = Clamp(config.Bind("Movement", "ObstacleAvoidPadding", 1.4f,
                "进入障碍物外该距离带内开始径向推开并切向绕行（世界单位）。").Value, 0f, 10f);
            ObstacleAvoidStrength = Clamp(config.Bind("Movement", "ObstacleAvoidStrength", 3.5f,
                "树木/障碍物规避权重。").Value, 0f, 20f);
            HazardClearance = Clamp(config.Bind("Movement", "HazardClearance", 0.35f,
                "爆炸/范围伤害危险区外额外保留的安全边距（世界单位）。").Value, 0f, 10f);
            HazardAvoidStrength = Clamp(config.Bind("Movement", "HazardAvoidStrength", 4.0f,
                "爆炸/范围伤害危险区规避权重。").Value, 0f, 20f);
            HazardScanInterval = Clamp(config.Bind("Movement", "HazardScanInterval", 0.06f,
                "扫描场上静态危险区（Harmful、HarmfulToPlayer 标签、敌人范围落点预警）的最短间隔秒数。").Value, 0.02f, 1f);
            ProjectileAvoidRadius = Clamp(config.Bind("Movement", "ProjectileAvoidRadius", 4.5f,
                "检测敌方弹幕的半径（世界单位）。").Value, 0.5f, 20f);
            ProjectileClearance = Clamp(config.Bind("Movement", "ProjectileClearance", 1.0f,
                "预测弹道离玩家多近时开始横向闪避（世界单位）。").Value, 0.1f, 10f);
            ProjectileAvoidStrength = Clamp(config.Bind("Movement", "ProjectileAvoidStrength", 3.0f,
                "闪避敌方弹幕的权重。").Value, 0f, 20f);
            TurnSharpness = Clamp(config.Bind("Movement", "TurnSharpness", 12f,
                "走位方向平滑转向的锐度，越大转向越迅速。").Value, 0.1f, 100f);
            StopDeceleration = Clamp(config.Bind("Movement", "StopDeceleration", 10f,
                "没有走位意图时方向回零的速度。").Value, 0.1f, 100f);
            LeashRadius = Clamp(config.Bind("Movement", "LeashRadius", 12f,
                "允许离开开局点的最大距离（世界单位），超过后拉回。").Value, 1f, 100f);
            LeashReturnRange = Clamp(config.Bind("Movement", "LeashReturnRange", 3f,
                "超过缰绳半径多远后拉回力度达到满值（世界单位）。").Value, 0.2f, 50f);
            LeashStrength = Clamp(config.Bind("Movement", "LeashStrength", 2.0f,
                "拉回开局点的权重。").Value, 0f, 20f);
            PickupSeekRadius = Clamp(config.Bind("Movement", "PickupSeekRadius", 8f,
                "安全时主动去捡经验球的搜索半径（世界单位）。").Value, 0f, 50f);
            PickupWeight = Clamp(config.Bind("Movement", "PickupWeight", 0.8f,
                "吸经验球的权重；0 表示不主动捡经验球。").Value, 0f, 10f);
            PickupMaxDanger = Clamp(config.Bind("Movement", "PickupMaxDanger", 0.25f,
                "敌情压力低于该值时才分心去捡经验球（0~1）。").Value, 0f, 1f);
            PickupScanInterval = Clamp(config.Bind("Movement", "PickupScanInterval", 0.35f,
                "扫描经验球的最短间隔秒数。").Value, 0.1f, 5f);

            // 瞄准与开火
            StopFireWhenRetreating = config.Bind("Combat", "StopFireWhenRetreating", true,
                "后撤时停止射击，以换取原版 IdleState 的满移动速度。").Value;
            EnableTargetLead = config.Bind("Combat", "EnableTargetLead", true,
                "是否根据子弹速度与敌人速度计算瞄准提前量。").Value;
            LeadFactor = Clamp(config.Bind("Combat", "LeadFactor", 0.9f,
                "提前量比例：1 表示按完整飞行时间预测，0 表示直接瞄准当前位置。").Value, 0f, 2f);
            MaxLeadTime = Clamp(config.Bind("Combat", "MaxLeadTime", 0.35f,
                "提前量最多按多少秒的子弹飞行时间计算。").Value, 0f, 2f);
            ProjectileSpeedFallback = Clamp(config.Bind("Combat", "ProjectileSpeedFallback", 25f,
                "读取武器弹速失败时用于提前量计算的兜底弹速。").Value, 1f, 200f);

            // 调试
            VerboseLog = config.Bind("Debug", "VerboseLog", false,
                "输出走位/瞄准细节日志（排查问题时使用）。").Value;
        }

        private static float Clamp(float value, float min, float max)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return min;
            return Mathf.Clamp(value, min, max);
        }

        private static float Clamp01(float value, float min, float max)
        {
            return Clamp(value, min, max);
        }
    }
}
