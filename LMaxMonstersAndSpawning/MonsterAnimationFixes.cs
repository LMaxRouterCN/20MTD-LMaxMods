using System;
using flanne;
using flanne.AISpecials;
using HarmonyLib;
using UnityEngine;

namespace LMaxMonstersAndSpawning
{
    // 所有带 AIComponent 的敌人生成时都会在 AIComponent.Start 里调用 AIController.Register。
    // 这里用 Harmony Postfix 按 specialSO 类型全局挂载对应的动画修复：
    //   - AIRunAtSpecial（目前只有莎布）        -> ShubDanglingTriggerFix
    //   - AIRandomAreaProjectileSpecial（罗戈格）-> SpecialWindupSlideFix
    // 这样普通森林 / 无尽森林 / 测试地图都会生效，不再依赖只在无尽模式运行的扫描器。
    [HarmonyPatch(typeof(AIController), nameof(AIController.Register))]
    internal static class AIRegisterAnimationFixPatch
    {
        [HarmonyPostfix]
        private static void Postfix(AIComponent ai)
        {
            if (ai == null)
            {
                return;
            }
            try
            {
                if (ai.specialSO is AIRunAtSpecial)
                {
                    if (ai.GetComponent<ShubDanglingTriggerFix>() == null)
                    {
                        ai.gameObject.AddComponent<ShubDanglingTriggerFix>();
                    }
                }
                else if (ai.specialSO is AIRandomAreaProjectileSpecial)
                {
                    if (ai.GetComponent<SpecialWindupSlideFix>() == null)
                    {
                        ai.gameObject.AddComponent<SpecialWindupSlideFix>();
                    }
                }
            }
            catch (Exception e)
            {
                Debug.LogWarning("[LMax的怪物和出怪] 挂载 AI 动画修复失败: " + e.Message);
            }
        }
    }

    // 莎布正常 AI 的动画触发器修复（不改变 AI 行为）：
    // 原版 AIRunAtSpecial.Use 会在蓄力开始时 SetTrigger("Windup")，windupTime 到点再 SetTrigger("Special")。
    // 当特殊冷却到点再次调用 Use 时，莎布往往已经处于 Windup 状态（上一次蓄力还没离开），这次 SetTrigger("Windup")
    // 不会被当前状态消费而残留下来；等 Special 播完按退出时间回到 Walk 时，残留的 Windup 触发器立刻把它又送进
    // Windup。Windup 片段是非循环的 0.4 秒，之后一直停在末帧（T_ShubNiggurath_7），而 AI 的冲刺向量/冷却还在
    // 继续推动它，于是表现为“保持着蓄力结束姿势在地上滑动”，直到下一次 Special 才动一下。
    // 这里只在 Special 状态（含过渡到 Special）期间清掉 Windup 触发器：此时蓄力已经结束，Windup 触发器不再需要，
    // 清掉后 Special 结束即可干净回到 Walk；正常 Walk -> Windup 的蓄力阶段不会被干扰。
    internal sealed class ShubDanglingTriggerFix : MonoBehaviour
    {
        private AIComponent _ai;
        private Animator _animator;
        // AC_Monster 的 Special 状态哈希（AC_Shub 只覆盖动画片段，状态名不变）
        private static readonly int SpecialStateHash = Animator.StringToHash("A_MonsterSpecial");

        private void LateUpdate()
        {
            if (_ai == null)
            {
                _ai = GetComponent<AIComponent>();
                _animator = _ai != null ? _ai.animator : null;
            }
            if (_animator == null || !_animator.enabled)
            {
                return;
            }
            AnimatorStateInfo current = _animator.GetCurrentAnimatorStateInfo(0);
            if (current.shortNameHash == SpecialStateHash
                || (_animator.IsInTransition(0) && _animator.GetNextAnimatorStateInfo(0).shortNameHash == SpecialStateHash))
            {
                _animator.ResetTrigger("Windup");
            }
        }
    }

    // 罗戈格（AIRandomAreaProjectileSpecial）的“蓄力/特殊姿势在地上滑动”修复：
    // 根因有两个：
    // 1. AIController.FixedUpdate 在玩家进入 specialRangeSqr 范围或 specialTimer > 0 时只是不再给
    //    MoveComponent2D.vector 加速，不会把已有速度清零；Rhogog 的 specialCooldown=1、Windup 0.2 + Special 0.5 后
    //    只剩约 0.3 秒 Walk，残余速度仍会按 MoveSystem2D 的 drag 慢慢衰减，蹲着蓄力时一路滑向玩家。
    // 2. 玩家移动导致特殊技能的相位漂移，ShootCR 的 SetTrigger("Windup") 会落在上一轮 Windup/Special 播放期间而残留；
    //    Special 播完回到 Walk 的瞬间又被拖回 Windup，而这时 specialTimer 已经归零、AIController 会在 Windup 状态下
    //    继续加速，表现为一直保持蓄力姿势在地上滑（和莎布同源的问题）。
    // 修复（不改变 AI 行为）：
    //   - 进入 Windup 那一帧把 AI 移动向量清零一次，刹掉 Walk 带过来的残余速度，但之后被碰撞/击退写入的速度仍按原版 drag 生效；
    //   - Special 期间清掉已经用不到的 Windup 触发器，保证 Special 结束能干净回到 Walk。
    internal sealed class SpecialWindupSlideFix : MonoBehaviour
    {
        private AIComponent _ai;
        private MoveComponent2D _move;
        private Animator _animator;
        private bool _wasInWindup;
        private static readonly int SpecialStateHash = Animator.StringToHash("A_MonsterSpecial");
        // AC_Monster 的 Windup 状态哈希（AC_Rhogog 只覆盖动画片段，状态名不变）
        private static readonly int WindupStateHash = Animator.StringToHash("A_MonsterWindup");

        private void Awake()
        {
            _ai = GetComponent<AIComponent>();
            _move = _ai != null ? _ai.moveComponent : null;
            _animator = _ai != null ? _ai.animator : null;
        }

        private void LateUpdate()
        {
            if (_move == null || _animator == null || !_animator.enabled)
            {
                return;
            }
            AnimatorStateInfo current = _animator.GetCurrentAnimatorStateInfo(0);
            bool inTransition = _animator.IsInTransition(0);
            int nextHash = inTransition ? _animator.GetNextAnimatorStateInfo(0).shortNameHash : 0;
            bool inWindup = current.shortNameHash == WindupStateHash
                || (inTransition && nextHash == WindupStateHash);
            bool inSpecial = current.shortNameHash == SpecialStateHash
                || (inTransition && nextHash == SpecialStateHash);
            // 蓄力开始的那一帧清一次 AI 移动向量，刹掉 Walk 阶段带过来的残余速度
            if (inWindup && !_wasInWindup)
            {
                _move.vector = Vector2.zero;
            }
            _wasInWindup = inWindup;
            // 和莎布同源的问题：ShootCR 的 Windup 触发器如果落在 Windup/Special 播放期间会残留下来，
            // Special 结束回到 Walk 的瞬间又把它拉回 Windup（同时 specialTimer 已归零、AI 会继续加速），
            // 表现为一直保持蓄力/特殊姿势在地上滑。Special 期间清掉不再需要的 Windup 触发器即可。
            if (inSpecial)
            {
                _animator.ResetTrigger("Windup");
            }
        }
    }
}
