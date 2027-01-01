using LMaxBotCore;
using UnityEngine;

namespace LMaxAutoGame
{
    // 自动游戏模组的走位适配层：把 AutoGameSettings 的静态配置打包成共享求解器参数。
    // 1.2.0 起真正的走位数学逻辑全部在 Shared/BotSteeringCore.cs，联机人机复用同一份实现。
    internal static class AutoGameSteering
    {
        internal static BotSteeringParams BuildParams()
        {
            BotSteeringParams p = new BotSteeringParams();
            p.BodyRadius = 0.32f; // 原版玩家受击体大致半径（用于弹幕/爆炸/障碍/贴身安全距离）
            p.EnemyAvoidPadding = AutoGameSettings.EnemyAvoidPadding;
            p.EnemyAvoidStrength = AutoGameSettings.EnemyAvoidStrength;
            p.EnemyPredictionTime = AutoGameSettings.EnemyPredictionTime;
            p.OrbitDistance = AutoGameSettings.OrbitDistance;
            p.OrbitStrength = AutoGameSettings.OrbitStrength;
            p.StandoffStrength = AutoGameSettings.StandoffStrength;
            p.ApproachStrength = AutoGameSettings.ApproachStrength;
            p.PreferredRange = AutoGameSettings.PreferredRange;
            p.RangeHysteresis = AutoGameSettings.RangeHysteresis;
            p.EnemyDensityRadius = AutoGameSettings.EnemyDensityRadius;
            p.EnemyDensityStrength = AutoGameSettings.EnemyDensityStrength;
            p.ProjectileAvoidRadius = AutoGameSettings.ProjectileAvoidRadius;
            p.ProjectileClearance = AutoGameSettings.ProjectileClearance;
            p.ProjectileAvoidStrength = AutoGameSettings.ProjectileAvoidStrength;
            p.ObstacleClearance = AutoGameSettings.ObstacleClearance;
            p.ObstacleAvoidPadding = AutoGameSettings.ObstacleAvoidPadding;
            p.ObstacleAvoidStrength = AutoGameSettings.ObstacleAvoidStrength;
            p.HazardClearance = AutoGameSettings.HazardClearance;
            p.HazardAvoidStrength = AutoGameSettings.HazardAvoidStrength;
            p.PickupSeekRadius = AutoGameSettings.PickupSeekRadius;
            p.PickupWeight = AutoGameSettings.PickupWeight;
            p.PickupMaxDanger = AutoGameSettings.PickupMaxDanger;
            p.LeashRadius = AutoGameSettings.LeashRadius;
            p.LeashReturnRange = AutoGameSettings.LeashReturnRange;
            p.LeashStrength = AutoGameSettings.LeashStrength;
            // AutoGame 不启用救援模式，这些字段保持中性值即可
            p.RescueAttractStrength = 0f;
            p.RescueHoldRadius = 0.35f;
            p.RescueEnemyAvoidScale = 1f;
            p.RescueEnemyHardPadding = 0.4f;
            return p;
        }
    }
}
