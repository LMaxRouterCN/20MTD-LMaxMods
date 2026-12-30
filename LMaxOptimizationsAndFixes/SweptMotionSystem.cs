using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using HarmonyLib;
using UnityEngine;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// 高速弹体扫掠防穿透（1.5.0）。
    ///
    /// 根因：
    ///   原版所有飞行物都由 MoveSystem2D 每物理帧对 Kinematic Rigidbody2D 调用一次 MovePosition 做离散位移。
    ///   Kinematic 刚体不参与 Unity 的连续碰撞检测（CCD），当一帧位移大于目标碰撞体沿运动方向的弦长时，
    ///   终点不会落在目标内部，Unity 就不会产生 OnCollisionEnter2D —— 子弹直接穿过去，不结算伤害也不触发爆炸。
    ///
    /// 方案：
    ///   不改物理类型、不限弹速、不手动重放命中逻辑。每次 MovePosition 前对“非 AI 的实心移动体”做一次
    ///   Rigidbody2D.Cast 形状扫掠（使用它自己的真实碰撞体，所以刀子的 BoxCollider2D 也准确），找到沿位移
    ///   方向最早接触的碰撞体后，把目标点夹到「接触点 + 极薄 skin」处，让 Unity 物理步照常产生原版的
    ///   OnCollisionEnter2D —— 伤害、穿透、弹射、ImpactEvent、爆炸狙后置补丁等全部保持原逻辑。
    ///
    /// 分层：
    ///   - SweptMotionSolver    纯计算：给定刚体、起点、位移、层过滤 → 夹点后的目标位置，不读写游戏状态。
    ///   - SweptMotionSystem    登记可扫掠移动体、维护每物理帧的碰撞层掩码缓存，并提供给调度层调用。
    ///   - SweptMotionPatches   Harmony 挂点：MoveComponent2D.Start/OnDestroy 登记清理，MoveSystem2D.FixedUpdate 替换调度。
    ///
    /// 1.5.0 接触帧处理（重要）：
    ///   两个 Kinematic 刚体之间启用 Full Kinematic Contacts 时，MovePosition 把子弹嵌到接触点+skin 后的接触事件
    ///   要到下一次物理步才派发；如果下一帧立刻继续按原速位移，事件派发时 transform.position 已经跑到很远处，
    ///   原版/模组里所有在 OnCollisionEnter2D 中读取 transform.position 的逻辑（爆炸狙 SpawnExplosion、SpawnOnCollision 等）
    ///   都会拿到错误坐标。因此本模块在扫掠真正夹到接触点时，给该移动体打一个「下一物理步原地停留」标记：
    ///   停留的那一步让 Unity 在正确接触坐标上派发 OnCollisionEnter2D；非穿透弹随即失活，穿透弹从下一帧继续穿行，
    ///   弹射弹也以真实接触点为起点改向。停留只持续一个物理步（50Hz 下 20ms），不影响观感与穿透/弹射语义。
    ///
    /// 兼容范围：
    ///   所有走 MoveSystem2D 且带实心碰撞体的非 AI 移动体：原版与模组的 Projectile 及其子类
    ///   （ExplosiveProjectile、SpawnOnDisableProjectile、LMaxWeapons 爆炸狙）、Seeker 武器/召唤飞弹/冰锥、
    ///   敌方弹体等都自动覆盖；敌人 AIComponent 的行走移动不扫掠，保持原版路径。
    ///   触发层过滤按当前 Physics2D 碰撞矩阵动态生成，排除 Trigger 与自身碰撞体。
    /// </summary>
    internal static class SweptMotionSystem
    {
        // Rigidbody2D.Cast 的结果缓冲区。单次扫掠只取最近目标；32 个槽位足够覆盖同一直线上的密集怪群，
        // 且被 32 个以上碰撞体同时挡住时最近的接触点仍会包含在结果中。
        private const int HitBufferSize = 32;

        // 已登记的可扫掠移动体。只在 MoveComponent2D.Start 时登记一次，Destroy 时移除；
        // 失活/回池不需要移除——MoveSystem2D 的活跃注册表已经保证不会遍历失活对象。
        private static readonly HashSet<MoveComponent2D> s_tracked = new HashSet<MoveComponent2D>();

        // 「下一物理步原地停留」标记：只在上一帧扫掠真正夹到接触点时加入，停留一步后移除。
        // 用 HashSet 而不是 Dictionary：只在接触发生时增删，不需要每帧分配；对象失活/销毁时同步清理，避免复用时误停留。
        private static readonly HashSet<MoveComponent2D> s_holdNextStep = new HashSet<MoveComponent2D>();
        private static readonly RaycastHit2D[] s_hits = new RaycastHit2D[HitBufferSize];

        // 每物理帧按“自身所在层”缓存一次 32 位碰撞掩码。缓存带帧戳，运行时若有人改 Physics2D.IgnoreLayerCollision
        // 也会在下一个物理帧自动反映，不需要重启或手工清缓存。
        private static readonly int[] s_layerMasks = new int[32];
        private static readonly int[] s_layerMaskTick = new int[32];
        private static int s_fixedTick = 1;

        // 查询异常只报一次，避免某一帧异常在 FixedUpdate 里刷屏；异常时该次移动退回原版直线目标。
        private static bool s_castErrorLogged;

        /// <summary>
        /// MoveComponent2D.Start 后置调用：判断是否纳入扫掠。
        /// 只登记“非 AI + 有实心碰撞体 + 非 Static 刚体”的移动体；一切判定只做一次，避免每物理帧 GetComponent。
        /// </summary>
        public static void TryRegister(MoveComponent2D mover)
        {
            if (mover == null || !OptimizationsAndFixesPlugin.PerfProjectileSweptCollision)
            {
                return;
            }

            // 敌人/Boss 的行走也走 MoveSystem2D，但它们是 AI 角色不是飞行弹体；排除后不影响原版寻路与碰撞。
            if (mover.GetComponent<AIComponent>() != null)
            {
                return;
            }

            Rigidbody2D rb = mover.Rb != null ? mover.Rb : mover.GetComponent<Rigidbody2D>();
            if (rb == null || rb.bodyType == RigidbodyType2D.Static)
            {
                return;
            }

            // 至少要有一个启用的实心碰撞体才需要扫掠；纯 Trigger / 无碰撞体的飞行物交给原版逻辑。
            // 用 GetComponentsInChildren 是为了兼容碰撞体挂在子节点、但刚体在根节点的预制体。
            Collider2D[] colliders = mover.GetComponentsInChildren<Collider2D>(true);
            bool hasSolidCollider = false;
            for (int i = 0; i < colliders.Length; i++)
            {
                Collider2D col = colliders[i];
                if (col != null && col.enabled && !col.isTrigger)
                {
                    hasSolidCollider = true;
                    break;
                }
            }
            if (!hasSolidCollider)
            {
                return;
            }

            s_tracked.Add(mover);
        }

        /// <summary>MoveComponent2D.OnDestroy 后置调用：DOM 销毁的池对象不能留下悬空 key。</summary>
        public static void Unregister(MoveComponent2D mover)
        {
            if (mover != null)
            {
                s_tracked.Remove(mover);
                s_holdNextStep.Remove(mover);
            }
        }

        /// <summary>
        /// 移动体失活（OnDisable）时清理停留标记：若它在接触回调里被 SetActive(false) 回池，残留标记会让复用时第一帧停在原地。
        /// 登记表 s_tracked 不清（池对象长期复用），只清这个一次性的帧状态。
        /// </summary>
        public static void ClearHold(MoveComponent2D mover)
        {
            if (mover != null)
            {
                s_holdNextStep.Remove(mover);
            }
        }

        /// <summary>
        /// MoveSystem2D.FixedUpdate 每个移动体进入时调用：若上一物理帧扫掠夹到了接触点，本物理帧原地停留一步并消费该标记。
        /// 停留的一步用于让 Unity 在真实接触坐标上派发 OnCollisionEnter2D（见类注释「接触帧处理」）。
        /// </summary>
        public static bool ConsumeHoldStep(MoveComponent2D mover)
        {
            return mover != null && s_holdNextStep.Remove(mover);
        }

        /// <summary>MoveSystem2D.FixedUpdate 进入时调用，推进层掩码缓存的帧戳。</summary>
        public static void BeginFixedUpdate()
        {
            s_fixedTick++;
            if (s_fixedTick <= 0)
            {
                // int 溢出回绕时重置缓存帧戳，保持 layerMask 结果在下一次访问时重算。
                s_fixedTick = 1;
                for (int i = 0; i < s_layerMaskTick.Length; i++)
                {
                    s_layerMaskTick[i] = 0;
                }
            }
        }

        /// <summary>当前移动体是否已登记扫掠。</summary>
        public static bool IsTracked(MoveComponent2D mover)
        {
            return s_tracked.Contains(mover);
        }

        /// <summary>
        /// 由 MoveSystem2D 的替换循环调用：给定本物理帧的起点与位移，返回扫掠夹点后的目标位置。
        /// 调用方仍原样把返回值交给 Rb.MovePosition，并由 Unity 物理步产生原版 OnCollisionEnter2D。
        /// </summary>
        public static Vector2 ClampTarget(MoveComponent2D mover, Vector2 start, Vector2 delta)
        {
            Vector2 straightTarget = start + delta;
            float distance = delta.magnitude;
            if (distance <= 0f)
            {
                return straightTarget;
            }

            Rigidbody2D rb = mover.Rb;
            if (rb == null)
            {
                return straightTarget;
            }

            int layer = mover.gameObject.layer;
            ContactFilter2D filter = new ContactFilter2D
            {
                useTriggers = false,          // 只扫实心碰撞体；拾取物、纯 Trigger 特效/爆炸区不挡子弹
                useLayerMask = true,
                layerMask = GetLayerMask(layer),
                useDepth = false,
                useNormalAngle = false,
                useOutsideDepth = false,
                useOutsideNormalAngle = false,
            };

            Vector2 direction = delta / distance;
            int hitCount;
            try
            {
                hitCount = rb.Cast(direction, filter, s_hits, distance);
            }
            catch (System.Exception e)
            {
                if (!s_castErrorLogged)
                {
                    s_castErrorLogged = true;
                    PerfLog.Warn("[LMaxOptimizationsAndFixes][Sweep] 弹体扫掠查询异常，本次及后续异常帧退回原版直线位移: " + e);
                }
                return straightTarget;
            }

            float nearest = float.PositiveInfinity;
            for (int i = 0; i < hitCount && i < HitBufferSize; i++)
            {
                RaycastHit2D hit = s_hits[i];
                if (hit.collider == null)
                {
                    continue;
                }
                // 自身刚体/已处在重叠状态的碰撞体不参与夹点：
                //   - 穿透弹命中后被夹到接触点，下一物理帧起点天然与上一个敌人重叠；
                //   - 这类碰撞体应该交给物理步维持接触/离开，而不是把子弹每帧压回距离 0 原地卡死。
                if (hit.rigidbody == rb || hit.distance <= 0f)
                {
                    continue;
                }
                if (hit.distance < nearest)
                {
                    nearest = hit.distance;
                }
            }

            if (float.IsInfinity(nearest))
            {
                return straightTarget;
            }

            // 夹到接触点后再向内嵌入一个极薄的 skin：停在刚好相切的位置时物理步可能不生成新接触，
            // 嵌入一点才能保证 OnCollisionEnter2D 真的触发；skin 由配置控制且有上下限保护。
            float skin = OptimizationsAndFixesPlugin.PerfProjectileSweepSkin;
            float travel = Mathf.Min(distance, nearest + skin);
            // 标记下一物理步原地停留：Unity 对 Kinematic 之间的接触要在下一次物理步才派发，
            // 停留一步能保证 OnCollisionEnter2D 执行时 transform.position 仍是接触点坐标，而不是又跑出一大段。
            s_holdNextStep.Add(mover);
            return start + direction * travel;
        }

        /// <summary>
        /// 构建“该层会与哪些层发生物理碰撞”的 32 位掩码；结果按物理帧缓存。
        /// 与 Physics2D 碰撞矩阵实时一致，避免把玩家弹体层与道具/界面层等不该碰撞的层扫进来。
        /// </summary>
        private static int GetLayerMask(int layer)
        {
            layer &= 31;
            if (s_layerMaskTick[layer] == s_fixedTick)
            {
                return s_layerMasks[layer];
            }

            int mask = 0;
            for (int other = 0; other < 32; other++)
            {
                if (!Physics2D.GetIgnoreLayerCollision(layer, other))
                {
                    mask |= 1 << other;
                }
            }
            s_layerMasks[layer] = mask;
            s_layerMaskTick[layer] = s_fixedTick;
            return mask;
        }
    }

    /// <summary>
    /// Harmony 挂点：
    ///   1. MoveSystem2D.FixedUpdate 前缀接管循环，在每步 MovePosition 前按需调用 SweptMotionSystem.ClampTarget；
    ///      循环其余部分（拖拽衰减、vector 属性写入以保留 vectorLastFrame、rotateTowardsMove 转向）逐行保持原版。
    ///   2. MoveComponent2D.OnDestroy 后置清理扫掠登记。
    /// 实际登记由 MoveSystemPatches.MoveStartPostfix 在 MoveComponent2D.Start 后调用 SweptMotionSystem.TryRegister。
    /// </summary>
    internal static class SweptMotionPatches
    {
        public static void Apply(Harmony harmony)
        {
            if (!OptimizationsAndFixesPlugin.PerfProjectileSweptCollision)
            {
                PerfLog.Info("[LMaxOptimizationsAndFixes][Sweep] ProjectileSweptCollision=false，高速弹体扫掠防穿透保持关闭");
                return;
            }

            MethodInfo fixedUpdate = AccessTools.Method(typeof(MoveSystem2D), "FixedUpdate", Type.EmptyTypes);
            if (fixedUpdate != null)
            {
                harmony.Patch(fixedUpdate,
                    prefix: new HarmonyMethod(typeof(SweptMotionPatches), nameof(MoveSystemFixedUpdatePrefix)));
            }
            else
            {
                PerfLog.Warn("[LMaxOptimizationsAndFixes][Sweep] 找不到 MoveSystem2D.FixedUpdate，弹体扫掠防穿透未启用");
            }

            MethodInfo onDestroy = AccessTools.Method(typeof(MoveComponent2D), "OnDestroy", Type.EmptyTypes);
            if (onDestroy != null)
            {
                harmony.Patch(onDestroy,
                    postfix: new HarmonyMethod(typeof(SweptMotionPatches), nameof(MoveOnDestroyPostfix)));
            }
            // OnDestroy 缺失不影响功能：池对象生命周期内不会被销毁；最坏是场景卸载后残留已销毁 key，
            // 但 MoveSystem2D.moveComponents 会随场景销毁重建，残留 key 不会被遍历到。
        }

        /// <summary>
        /// 原版 MoveSystem2D.FixedUpdate 的逐行等价替换，仅多出 MovePosition 前的扫掠夹点。
        /// 返回 false 跳过原方法，避免原版再按未夹点的目标移动一次。
        /// </summary>
        private static bool MoveSystemFixedUpdatePrefix()
        {
            List<MoveComponent2D> list = MoveSystem2D.moveComponents;
            if (list == null)
            {
                return false;
            }

            SweptMotionSystem.BeginFixedUpdate();
            float dt = Time.fixedDeltaTime;
            for (int i = 0; i < list.Count; i++)
            {
                MoveComponent2D mover = list[i];
                if (!mover.gameObject.activeSelf)
                {
                    continue;
                }

                // —— 以下拖拽衰减与原版 MoveSystem2D.FixedUpdate 完全一致 ——
                // 注意必须通过 vector 属性赋值，原版靠 setter 同步 vectorLastFrame（Knockback 会用）。
                float magnitude = mover.vector.magnitude;
                magnitude *= Mathf.Exp((0f - mover.drag) * dt);
                mover.vector = Mathf.Max(0f, magnitude) * mover.vector.normalized;

                // —— 唯一新增：对已登记的实心飞行体，把这一物理帧的终点夹到最早接触点 —— //
                // 若上一帧扫掠夹到了接触点，本物理步原地停留（不调用 MovePosition），让 Unity 在真实接触坐标上派发
                // OnCollisionEnter2D（Kinematic 之间的接触事件要等下一个物理步）；拖拽衰减与朝向更新仍照常执行。
                Vector2 position = mover.Rb.position;
                bool holdStep = SweptMotionSystem.ConsumeHoldStep(mover);
                if (!holdStep)
                {
                    Vector2 delta = mover.vector * dt;
                    Vector2 target = SweptMotionSystem.IsTracked(mover)
                        ? SweptMotionSystem.ClampTarget(mover, position, delta)
                        : position + delta;
                    mover.Rb.MovePosition(target);
                }

                // —— 以下朝向/翻转保持原版 —— //
                if (mover.rotateTowardsMove)
                {
                    Quaternion rotation = Quaternion.AngleAxis(Mathf.Atan2(mover.vector.y, mover.vector.x) * 57.29578f, Vector3.forward);
                    mover.transform.rotation = rotation;
                    if (mover.vector.x < 0f)
                    {
                        mover.transform.localScale = new Vector3(1f, -1f, 1f);
                    }
                    else
                    {
                        mover.transform.localScale = new Vector3(1f, 1f, 1f);
                    }
                }
            }
            return false;
        }

        private static void MoveOnDestroyPostfix(MoveComponent2D __instance)
        {
            SweptMotionSystem.Unregister(__instance);
        }
    }
}
