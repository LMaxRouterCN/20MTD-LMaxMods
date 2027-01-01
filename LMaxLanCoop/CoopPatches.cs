using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.Core;
using flanne.Pickups;
using flanne.TitleScreen;
using HarmonyLib;
using UnityEngine;

namespace LMaxLanCoop
{
    // 联机暂停闸门（0.4.0 多人版）：
    // 主机维护“聚合暂停” = 主机本地菜单暂停 || 任意在线客户端上报的菜单暂停；客户端只维护自己的 LocalPaused 与主机下发的 PeerPaused。
    // 原版 PauseController 的 0/1 开关语义被包一层合并逻辑；Pause(float) 的本地顿帧（受击闪白等）不参与联网同步。
    internal static class CoopPause
    {
        public static bool ApplyingRemote;
        public static bool LocalPaused;
        public static bool PeerPaused;      // 客户端：主机聚合暂停；主机：当前成员侧是否存在暂停
        public static bool MiniPauseArmed;
        public static bool MiniPauseActive;

        public static void ResetForSession()
        {
            LocalPaused = PauseController.isPaused;
            PeerPaused = false;
            ApplyingRemote = false;
            MiniPauseArmed = false;
            MiniPauseActive = false;
        }

        // 会话结束/掉线清理：撤销对端造成的暂停，不影响本地自己的暂停状态
        public static void OnPeerLost()
        {
            PeerPaused = false;
            PauseController pc = PauseController.SharedInstance;
            if (pc != null && PauseController.isPaused && !LocalPaused)
            {
                ApplyingRemote = true;
                try { pc.UnPause(); } finally { ApplyingRemote = false; }
            }
            LocalPaused = PauseController.isPaused;
            ApplyingRemote = false;
            MiniPauseArmed = false;
            MiniPauseActive = false;
        }

        public static bool PrefixPause()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsActive || ApplyingRemote) return true;
            if (MiniPauseArmed)
            {
                MiniPauseActive = true;
                return !PauseController.isPaused;
            }
            if (!LocalPaused)
            {
                LocalPaused = true;
                s.OnLocalPauseChanged(true);
            }
            // 已经被对端暂停时，原版 Flip 会变成“取消暂停”，必须拦掉。
            if (PauseController.isPaused) return false;
            return true;
        }

        public static bool PrefixUnPause()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsActive || ApplyingRemote) return true;
            if (MiniPauseActive)
            {
                MiniPauseActive = false;
                if (LocalPaused || PeerPaused) return false;
                return PauseController.isPaused;
            }
            if (LocalPaused)
            {
                LocalPaused = false;
                s.OnLocalPauseChanged(false);
            }
            if (PeerPaused) return false;                 // 对端/其他成员还在暂停中，保持冻结
            if (!PauseController.isPaused) return false;  // 未暂停时不要 UnFlip 造成状态错位
            return true;
        }

        // 客户端收到主机下发的聚合暂停
        public static void HandleRemotePause(bool aggregatePaused)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsActive) return;
            PeerPaused = aggregatePaused;
            ApplyWantedPause(LocalPaused || PeerPaused);
        }

        // 主机：任何成员暂停状态变化（或成员加入/离线/重连）后重新聚合、落到本地并广播
        public static void OnHostMemberPauseChanged(float now, string reason = null)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsHostActive) return;
            bool aggregate = s.ComputeAggregatePause();
            PeerPaused = s.HostHasMemberPause();
            bool wantPaused = aggregate;
            ApplyWantedPause(wantPaused);
            s.BroadcastPauseAggregate(wantPaused);
        }

        private static void ApplyWantedPause(bool wantPaused)
        {
            PauseController pc = PauseController.SharedInstance;
            if (pc == null) return;
            bool actualPaused = PauseController.isPaused;
            if (wantPaused && !actualPaused)
            {
                ApplyingRemote = true;
                try { pc.Pause(); } finally { ApplyingRemote = false; }
            }
            else if (!wantPaused && actualPaused)
            {
                ApplyingRemote = true;
                try { pc.UnPause(); } finally { ApplyingRemote = false; }
            }
        }
    }

    // 标记“当前正在执行原版 Pause(float) 顿帧重载的同步段”，供 Pause() 补丁识别顿帧来源。
    // 0.8.4：仅联机会话激活时写标记；单人顿帧不触碰联机静态状态（Postfix 仍恒清零，防止任何中断残留）。
    [HarmonyPatch(typeof(PauseController), "Pause", new Type[] { typeof(float) })]
    internal static class PauseController_PauseFloat_Patch
    {
        private static void Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s != null && s.IsActive) CoopPause.MiniPauseArmed = true;
        }
        private static void Postfix() { CoopPause.MiniPauseArmed = false; }
    }

    [HarmonyPatch(typeof(PauseController), "Pause", new Type[0])]
    internal static class PauseController_Pause_Patch
    {
        private static bool Prefix() => CoopPause.PrefixPause();
    }

    [HarmonyPatch(typeof(PauseController), "UnPause", new Type[0])]
    internal static class PauseController_UnPause_Patch
    {
        private static bool Prefix() => CoopPause.PrefixUnPause();
    }

    // 主机权威：客户端的开火在 ProjectileFactory 处被截获，转成可靠的 Fire 请求发给主机；
    // 主机倒地期间本地玩家不允许开火；客户端倒地和等待/断线阶段本地也不允许开火。
    [HarmonyPatch(typeof(ProjectileFactory), "SpawnProjectile")]
    internal static class ProjectileFactory_Spawn_Patch
    {
        private static bool Prefix(ProjectileRecipe recipe, Vector2 direction, Vector3 position, float damageMultiplier, bool isSecondary, ref Projectile __result)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：非联机战斗阶段直接交还原版（单人/大厅/结算/连接中），避免继续走联机分支判断
            if (s == null || recipe == null || !s.IsActive) return true;
            if (s.IsClientActive)
            {
                if (s.IsLocalClientDowned)
                {
                    __result = null;
                    return false;
                }
                // 0.4.3：召唤物/技能（如 Hina 影分身、Dasher 鹿形态）也会走 Shooter→ProjectileFactory，
                // 其 recipe.owner 是召唤物自身而非本地玩家；允许这类非玩家 owner 的弹体同样转发给主机权威生成。
                PlayerController local = PlayerController.Instance;
                bool playerOwned = local != null && recipe.owner == local.gameObject;
                if (s.TrySendClientFireInternal(recipe, direction, position, damageMultiplier, isSecondary, playerOwned))
                {
                    __result = null;
                    return false;
                }
                return true;
            }
            if (s.IsHostActive && s.IsHostDowned && recipe.owner != null && PlayerController.Instance != null
                && recipe.owner == PlayerController.Instance.gameObject)
            {
                __result = null;
                return false;
            }
            return true;
        }

        // 0.4.2：主机每一次真实的 SpawnProjectile 返回后清掉该池对象 old netId 上的 shotId 绑定；
        // 若是处理客户端开火（HandleFire），返回到 HandleFire 后会重新绑定新的 shotId，避免对象池复用造成错配。
        private static void Postfix(Projectile __result)
        {
            if (__result == null) return;
            CoopSession s = CoopSession.Instance;
            // 0.8.4：只有房主战斗才需要维护弹体净ID绑定；单人/房客跳过方法调用
            if (s != null && s.IsHostActive) s.OnHostProjectileSpawned(__result.gameObject);
        }
    }

    // 客户端不跑本地刷怪：HordeSpawner.Update 直接跳过。
    [HarmonyPatch(typeof(HordeSpawner), "Update")]
    internal static class HordeSpawner_Update_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            return s == null || !s.IsClientBattle;
        }
    }

    // 客户端计时器由主机快照直接写入，本地不再推进（加载等待阶段与正式战斗阶段都跳过）。
    [HarmonyPatch(typeof(GameTimer), "Update")]
    internal static class GameTimer_Update_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            return s == null || !s.IsClientBattle;
        }
    }

    // 客户端本地玩家不参与本地敌人碰撞结算：血量由主机权威并随快照同步；主机倒地期间也不受击。
    [HarmonyPatch(typeof (PlayerHealth), "CheckCollision")]
    internal static class PlayerHealth_CheckCollision_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            if (s.IsClientBattle) return false;
            if (s.IsHostActive && s.IsHostDowned) return false;
            return true;
        }
    }

    // 原版拾取物自动吸附关闭：联机战斗中全部由主机在 CoopSession 内统一判定归属（全局一份，谁先碰到归谁）。
    [HarmonyPatch(typeof(Pickup), "OnTriggerEnter2D")]
    internal static class Pickup_OnTriggerEnter2D_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            return s == null || !s.ShouldBlockVanillaPickup;
        }
    }

    // 主机进入死亡状态：若本局联机进行中，则转为倒地等待队友救援，不切 PlayerDeadState；
    // 客户端在战斗中没有本地死亡权（血量由快照镜像），同样拦掉本地死亡状态切换。
    [HarmonyPatch(typeof(CombatState), "OnDeath")]
    internal static class CombatState_OnDeath_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            if (s.IsHostActive) return !s.InterceptHostDeath();
            if (s.IsClientActive) return false;
            return true;
        }
    }

    // 0.4.7：联机战斗内升级不再切 PowerupMenuState / 暂停全队，改为入队暂存，等玩家按 F/ESC 再打开不暂停的原版升级界面。
    [HarmonyPatch(typeof(CombatState), "OnLevelUP")]
    internal static class CombatState_OnLevelUP_Patch
    {
        private static bool Prefix(CombatState __instance, int level)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !(s.IsHostActive || s.IsClientActive)) return true;
            GameController gc = __instance != null ? __instance.GetComponentInParent<GameController>() : null;
            CoopBattleMenu menu = CoopBattleMenu.Ensure(gc);
            if (menu == null) return true;
            menu.HandleLevelUp(level);
            return false;
        }
    }

    // 0.4.7：ESC 在联机战斗里不再走原版 PauseState + PauseController.Pause（会冻结全队）。
    // 交由 CoopBattleMenu：有待选升级先开升级界面；否则开关“只锁自己、不暂停世界”的暂停菜单；同时负责子菜单逐层返回。
    [HarmonyPatch(typeof(CombatState), "OnPauseAction")]
    internal static class CombatState_OnPauseAction_Patch
    {
        private static bool Prefix(CombatState __instance)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !(s.IsHostActive || s.IsClientActive)) return true;
            GameController gc = __instance != null ? __instance.GetComponentInParent<GameController>() : null;
            CoopBattleMenu menu = CoopBattleMenu.Ensure(gc);
            if (menu == null) return true;
            return !menu.HandlePauseAction();
        }
    }

    // 结算状态广播：主机进入死亡/通关状态时通知所有客户端执行同样的结算；
    // 客户端在战斗中禁止本地切到 PlayerDeadState（死亡由主机 RunEnded 统一触发）。
    // 0.4.7：另外在离开 CombatState 前先收尾非暂停个人菜单（开箱/恶魔交易/结算等原版状态自己接管暂停与 HUD）。
    [HarmonyPatch(typeof(StateMachine), "Transition")]
    internal static class StateMachine_Transition_Patch
    {
        private static bool Prefix(StateMachine __instance, State value)
        {
            if (!(__instance is GameController)) return true;
            CoopSession s = CoopSession.Instance;
            if (s != null && s.IsClientActive && value is PlayerDeadState) return false;
            GameController gc = __instance as GameController;
            if (gc != null && value != null && !(value is CombatState) && gc.CurrentState is CombatState)
            {
                if (CoopBattleMenu.Instance != null) CoopBattleMenu.Instance.OnBeforeLeavingCombatState();
            }
            return true;
        }

        private static void Postfix(StateMachine __instance, State value)
        {
            if (!(__instance is GameController)) return;
            if (value == null) return;
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsHostActive) return;
            if (value is PlayerDeadState) s.OnLocalRunEnded(false);
            else if (value is PlayerSurvivedState) s.OnLocalRunEnded(true);
        }
    }

    // 结算界面“重玩”按钮：联机结算中（Ended）拦截原版单人重开，改走房主统一发起的返回多人游戏大厅。
    // 原版 private void OnClickRetry() 直接切 TransitionToRetryState 重载 Battle；联机下必须保留房间会话。
    [HarmonyPatch(typeof(PlayerDeadState), "OnClickRetry")]
    internal static class PlayerDeadState_OnClickRetry_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            return !s.HandleRetryClick();
        }
    }

    [HarmonyPatch(typeof(PlayerSurvivedState), "OnClickRetry")]
    internal static class PlayerSurvivedState_OnClickRetry_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            return !s.HandleRetryClick();
        }
    }

    // 结算界面“退出”按钮：联机结算中退出房间要关闭/离开房间并干净回到选枪界面，
    // 不能走原版直接切标题主菜单（会落回主菜单且残留模式页注入元素）。
    [HarmonyPatch(typeof(PlayerDeadState), "OnClickQuit")]
    internal static class PlayerDeadState_OnClickQuit_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            return !s.HandleQuitToTitleClick();
        }
    }

    [HarmonyPatch(typeof(PlayerSurvivedState), "OnClickQuit")]
    internal static class PlayerSurvivedState_OnClickQuit_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            return !s.HandleQuitToTitleClick();
        }
    }

    // 敌人索敌改为“最近的存活玩家”：主机本地玩家或任意存活客户端代理体（N 人多目标）。
    // 其余行为逐行对齐原版 AIController.FixedUpdate，只在选 followTransform 时做替换。
    [HarmonyPatch(typeof(AIController), "FixedUpdate")]
    internal static class AIController_FixedUpdate_Patch
    {
        private static readonly AccessTools.FieldRef<AIController, Collider2D[]> CollidersRef =
            AccessTools.FieldRefAccess<AIController, Collider2D[]>("_colliders");
        private static readonly AccessTools.FieldRef<AIController, int> LayerRef =
            AccessTools.FieldRefAccess<AIController, int>("_layer");
        private static readonly AccessTools.FieldRef<AIController, float> FlockRef =
            AccessTools.FieldRefAccess<AIController, float>("flockDistance");
        private static readonly AccessTools.FieldRef<AIController, Transform> FollowRef =
            AccessTools.FieldRefAccess<AIController, Transform>("followTransform");
        private static readonly FieldInfo AiListField =
            typeof(AIController).GetField("aiComponents", BindingFlags.Static | BindingFlags.NonPublic);
        private static List<AIComponent> GetAiList() => AiListField != null ? AiListField.GetValue(null) as List<AIComponent> : null;
        // 复用目标列表，避免每个 FixedUpdate 分配
        private static readonly List<Transform> s_targets = new List<Transform>();

        private static bool Prefix(AIController __instance)
        {
            CoopSession session = CoopSession.Instance;
            if (session == null || !session.IsHostActive) return true;

            List<AIComponent> list = GetAiList();
            if (list == null) return true;
            Transform fallback = FollowRef(__instance);
            s_targets.Clear();
            session.CollectAliveTargets(s_targets);
            if (s_targets.Count == 0 && fallback == null) return true;
            Collider2D[] colliders = CollidersRef(__instance);
            int layer = LayerRef(__instance);
            float flockDistance = FlockRef(__instance);
            bool repel = __instance.playerRepel;

            for (int i = 0; i < list.Count; i++)
            {
                AIComponent ai = list[i];
                if (ai == null) continue;
                if (ai.frozen)
                {
                    ai.moveComponent.vector = Vector2.zero;
                    continue;
                }
                if (!ai.gameObject.activeInHierarchy) continue;

                Transform target = ChooseTarget(ai.transform.position, s_targets, fallback);
                if (target == null)
                {
                    // 没有可追击目标（全员倒地瞬间）：此帧只停下，不再套用空引用位置
                    ai.moveComponent.vector = Vector2.zero;
                    continue;
                }
                Vector2 vector = (Vector2)target.position - (Vector2)ai.transform.position;
                if (repel)
                {
                    Vector2 away = -1f * vector;
                    if (Vector3.Dot(ai.moveComponent.vector, away.normalized) < ai.maxMoveSpeed)
                    {
                        ai.moveComponent.vector += away.normalized * ai.acceleration * Time.fixedDeltaTime;
                    }
                }
                else if (vector.sqrMagnitude < ai.specialRangeSqr || ai.specialTimer > 0f)
                {
                    if (!ai.dontFaceDuringSpecial) LookTowards(ai, vector);
                    if (ai.specialTimer <= 0f)
                    {
                        ai.specialTimer += ai.specialCooldown;
                        ai.specialSO.Use(ai, target);
                        if (!ai.dontLookAtPlayer) LookTowards(ai, vector);
                    }
                    ai.specialTimer -= Time.fixedDeltaTime;
                }
                else
                {
                    if (!ai.dontLookAtPlayer) LookTowards(ai, vector);
                    Vector2 moveDir;
                    Transform closestAI = GetClosestAI(ai, colliders, layer, flockDistance);
                    moveDir = (closestAI == null || ai.ignoreFlock) ? vector : (Vector2)(ai.transform.position - closestAI.position);
                    if (Vector3.Dot(ai.moveComponent.vector, moveDir.normalized) < ai.maxMoveSpeed)
                    {
                        ai.moveComponent.vector += moveDir.normalized * ai.acceleration * Time.fixedDeltaTime;
                    }
                }
            }
            return false;
        }

        private static Transform ChooseTarget(Vector3 from, List<Transform> targets, Transform fallback)
        {
            Transform best = null;
            float bestSqr = float.MaxValue;
            for (int i = 0; i < targets.Count; i++)
            {
                Transform t = targets[i];
                if (t == null) continue;
                float d = (t.position - from).sqrMagnitude;
                if (d < bestSqr) { bestSqr = d; best = t; }
            }
            if (best != null) return best;
            return fallback;
        }

        private static void LookTowards(AIComponent ai, Vector2 direction)
        {
            if (ai.rotateTowardsPlayer)
            {
                float angle = Mathf.Atan2(direction.y, direction.x) * 57.29578f;
                ai.transform.rotation = Quaternion.AngleAxis(angle, Vector3.forward);
            }
            else if (direction.x < 0f)
            {
                ai.transform.localScale = new Vector2(-1f, 1f);
            }
            else if (direction.x > 0f)
            {
                ai.transform.localScale = new Vector2(1f, 1f);
            }
        }

        private static Transform GetClosestAI(AIComponent ai, Collider2D[] colliders, int layer, float flockDistance)
        {
            if (ai.maxMoveSpeed <= 0f) return null;
            if (ai.gameObject.layer != (int)TagLayerUtil.Enemy) return null;
            int num = Physics2D.OverlapCircleNonAlloc(ai.transform.position, flockDistance, colliders, layer);
            if (num < 2) return null;
            for (int i = 0; i < num; i++)
            {
                if (colliders[i] != null && colliders[i].gameObject != ai.gameObject)
                {
                    return colliders[i].gameObject.transform;
                }
            }
            return null;
        }
    }

    // 入口页多人按钮拦截：原版 ConfirmModePanel 的“开始”按钮走 ModeSelectState.OnClickPlay；
    // 当第 1 页的“多人游戏”按钮被选中时，拦截原版流程，打开我们克隆的多人模式选择页（第 2 页）。
    [HarmonyPatch(typeof(ModeSelectState), "OnClickPlay")]
    internal static class ModeSelectState_OnClickPlay_Patch
    {
        private static bool Prefix()
        {
            return !CoopLobbyUi.TryInterceptModePlay();
        }
    }

    // 0.4.1 特效同步入口：任何对象池特效激活（调用方随后 SetActive(true)）都会被会话观察，
    // 下一帧捕获最终位置/文本/翻转后广播给其他玩家回放。只读不拦截，不影响原版对象池逻辑。
    [HarmonyPatch(typeof(ObjectPooler), "GetPooledObject")]
    internal static class ObjectPooler_GetPooledObject_Patch
    {
        private static void Postfix(string tag, GameObject __result)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：单人与非战斗阶段完全不观察对象池（两个 helper 都只在 Active 阶段工作）
            if (s == null || !s.IsActive || __result == null) return;
            s.OnLocalPoolObjectAcquired(tag, __result);
            // 0.4.3：同时观察房客本地技能直接生成的池化弹体（下一帧读取最终参数后转发给主机）；仅房客战斗分支需要
            if (s.IsClientActive) s.OnLocalPoolObjectAcquiredForSkill(tag, __result);
        }
    }

    // 0.4.3：房客附近的怪物莫名消失根因——每个玩家角色下都有原版 DespawnRange 触发器，
    // 怪物离开主机玩家的 DespawnRange 就会被 SetActive(false) 并随即从快照消失。
    // 联机对局期间禁用原版脱屏销毁盒，怪物只由主机血量/淘汰逻辑处理。
    [HarmonyPatch(typeof(flanne.UI.DespawnRange), "OnCollisionExit2D")]
    internal static class DespawnRange_OnCollisionExit2D_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            return !(s.IsHostActive || s.IsClientBattle);
        }
    }

    // 0.4.3：联机期间禁用原版“离开镜头就关闭”逻辑（主要保护远处的敌方弹体/房客本地特效对象，避免脱屏消失）。
    [HarmonyPatch(typeof(DisableOnInvisible), "OnBecameInvisible")]
    internal static class DisableOnInvisible_OnBecameInvisible_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            return !(s.IsHostActive || s.IsClientBattle);
        }
    }

    // 0.4.3：倒地禁枪：本地玩家倒地期间 Gun.Update 整体跳过（不再读输入/开火/播枪口动画），
    // StartShooting/StopShooting 也拦掉，避免输入状态机在倒地时仍触发开火协程。
    [HarmonyPatch(typeof(Gun), "Update")]
    internal static class Gun_Update_Patch
    {
        private static bool Prefix()
        {
            if (CoopSession.IsLocalPlayerDownedForGun()) return false;
            // 0.4.7：本地玩家正在看联机暂停/升级菜单时，Gun.Update 整体跳过，确保点击 UI 不会触发射击/枪口特效。
            return !CoopBattleMenu.IsLocalCombatBlocked;
        }
    }

    [HarmonyPatch(typeof(Gun), "StartShooting")]
    internal static class Gun_StartShooting_Patch
    {
        private static bool Prefix()
        {
            if (CoopSession.IsLocalPlayerDownedForGun()) return false;
            return !CoopBattleMenu.IsLocalCombatBlocked;
        }
    }

    [HarmonyPatch(typeof(Gun), "StopShooting")]
    internal static class Gun_StopShooting_Patch
    {
        private static bool Prefix()
        {
            return !CoopSession.IsLocalPlayerDownedForGun();
        }
    }

    // 0.4.3：任何以本地玩家为 owner 的枪械/技能 Shooter.Shoot 在倒地期间直接跳过（不生成弹体也不播枪口特效）。
    [HarmonyPatch(typeof(Shooter), "Shoot")]
    internal static class Shooter_Shoot_Patch
    {
        private static bool Prefix(ProjectileRecipe recipe)
        {
            if (recipe == null) return true;
            // 0.4.7：本地玩家在非暂停菜单里时，自己的枪械/技能 Shooter 不允许在点击 UI 时喷出弹体/特效。
            if (CoopBattleMenu.IsLocalCombatBlocked)
            {
                PlayerController localBlocked = PlayerController.Instance;
                if (localBlocked != null && recipe.owner == localBlocked.gameObject) return false;
            }
            if (!CoopSession.IsLocalPlayerDownedForGun()) return true;
            PlayerController local = PlayerController.Instance;
            if (local == null || recipe.owner != local.gameObject) return true;
            return false;
        }
    }

    // 0.4.3：暂停菜单“放弃”在联机对局中接管：
    // 原版会先切 CombatState 再 AutoKill，客户端因此播放死亡动画后透明；
    // 联动会话改为房主结束整局 / 房客离开对局回选枪界面，完全不触碰原版 AutoKill。
    [HarmonyPatch(typeof(PauseState), "OnGiveUp")]
    internal static class PauseState_OnGiveUp_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            if (s == null) return true;
            return !s.TryHandlePauseGiveUp();
        }
    }

    // 0.5.0（协议 v8）：房客本地影子受击体的统一伤害拦截漏斗。
    // 敌方木偶克隆保留了模板自己的 Health + 受击碰撞体；任何绕过 ProjectileFactory 的本地模组武器/爆炸/技能（如 LMaxWeapons 的 M.A.D.M.A.N.）
    // 以及原版枪械/技能打到木偶时，都会走到这里：按原版公式在客户端算好最终伤害（保留房客自己的词条/Buff 修正），
    // 合并后通过 ShadowDamage 意图发回主机，由主机对真实敌人按原版 Health 语义精确扣血；木偶自身不扣血、不死亡。
    [HarmonyPatch(typeof(Health), nameof(Health.TakeDamage))]
    internal static class Health_TakeDamage_Shadow_Patch
    {
        private static bool Prefix(Health __instance, DamageType damageType, int damage, float finalMultiplier)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：影子伤害拦截只在房客战斗阶段接管，单人与其他阶段直接走原版
            if (s == null || !s.IsClientActive) return true;
            return !s.TryInterceptClientShadowTakeDamage(__instance, damageType, damage, finalMultiplier);
        }
    }

    // 0.5.0：HPChange 路径（原版 HarmfulOnContact 火焰场等持续伤害走的入口）同样走影子伤害拦截。
    [HarmonyPatch(typeof(Health), nameof(Health.HPChange))]
    internal static class Health_HPChange_Shadow_Patch
    {
        private static bool Prefix(Health __instance, int change)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsClientActive) return true;
            return !s.TryInterceptClientShadowHPChange(__instance, change);
        }
    }

    // 0.5.0：AutoKill（处决类效果）同样转发为主机权威击杀，避免房客本地只杀了木偶自己（主机怪还活着或下一帧木偶又出现）。
    [HarmonyPatch(typeof(Health), nameof(Health.AutoKill))]
    internal static class Health_AutoKill_Shadow_Patch
    {
        private static bool Prefix(Health __instance, bool notify)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsClientActive) return true;
            return !s.TryInterceptClientShadowAutoKill(__instance, notify);
        }
    }

    // 0.6.0（协议 v9）：主机侧真实敌人的受击/死亡跟踪。
    // 影子拦截补丁只在房客端接管（返回 false 跳过原版）；主机端原版方法照常执行，由这些 Postfix 记录最近伤害类型并广播 EnemyDeath。
    [HarmonyPatch(typeof(Health), nameof(Health.TakeDamage))]
    internal static class Health_TakeDamage_HostTrack_Patch
    {
        private static void Prefix(Health __instance, out int __state)
        {
            // 0.8.4：只有房主战斗才需要记录旧 HP；单人/房客/非战斗阶段不读 Health
            CoopSession s = CoopSession.Instance;
            __state = (s != null && s.IsHostActive && __instance != null) ? __instance.HP : 0;
        }

        private static void Postfix(Health __instance, int __state, DamageType damageType)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：单人热路径在算差值前就早退，不再每次伤害都调用联机跟踪方法
            if (s == null || !s.IsHostActive || __instance == null) return;
            int amount = Mathf.Max(1, __state - Mathf.Max(0, __instance.HP));
            // deathKind=0 与 ShadowDeathKindTakeDamage 对应
            s.OnHostHealthChangedByGame(__instance, 0, damageType, __state, amount);
        }
    }

    // 0.6.0：HPChange（原版 HarmfulOnContact 等无类型伤害入口）击杀同样需要广播，房客侧按普通死亡流程补发 DeathEvent。
    [HarmonyPatch(typeof(Health), nameof(Health.HPChange))]
    internal static class Health_HPChange_HostTrack_Patch
    {
        private static void Prefix(Health __instance, out int __state)
        {
            CoopSession s = CoopSession.Instance;
            __state = (s != null && s.IsHostActive && __instance != null) ? __instance.HP : 0;
        }

        private static void Postfix(Health __instance, int __state, int change)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsHostActive || __instance == null) return;
            int delta = __state - __instance.HP;
            int amount = Mathf.Max(1, Mathf.Abs(delta));
            // deathKind=1 与 ShadowDeathKindHPChange 对应
            s.OnHostHealthChangedByGame(__instance, 1, DamageType.None, __state, amount);
        }
    }

    // 0.6.0：AutoKill 击杀广播；notify 决定房客侧是否补发 DeathEvent，与主机原版语义一致。
    [HarmonyPatch(typeof(Health), nameof(Health.AutoKill))]
    internal static class Health_AutoKill_HostTrack_Patch
    {
        private static void Prefix(Health __instance, out int __state)
        {
            CoopSession s = CoopSession.Instance;
            __state = (s != null && s.IsHostActive && __instance != null) ? __instance.HP : 0;
        }

        private static void Postfix(Health __instance, int __state, bool notify)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsHostActive || __instance == null) return;
            // deathKind=2/3 与 ShadowDeathKindAutoKillNotify/Silent 对应
            s.OnHostHealthChangedByGame(__instance, notify ? (byte)2 : (byte)3, DamageType.None, __state, 1);
        }
    }

    // 0.6.0：房客端 FreezeSystem.Freeze 对影子木偶的调用改为上报 ShadowStatus 意图，由主机真实敌人权威冻结。
    [HarmonyPatch(typeof(FreezeSystem), nameof(FreezeSystem.Freeze))]
    internal static class FreezeSystem_Freeze_Shadow_Patch
    {
        private static bool Prefix(FreezeSystem __instance, GameObject target)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：冻结意图只由房客战斗阶段上报，单人直接走原版冻结
            if (s == null || !s.IsClientActive) return true;
            return !s.TryInterceptClientShadowFreeze(target);
        }
    }

    // 0.6.0：房客端 FreezeSystem.IsFrozen 对影子木偶直接返回主机快照镜像的冻结状态。
    [HarmonyPatch(typeof(FreezeSystem), nameof(FreezeSystem.IsFrozen))]
    internal static class FreezeSystem_IsFrozen_Shadow_Patch
    {
        private static bool Prefix(GameObject target, ref bool __result)
        {
            CoopSession s = CoopSession.Instance;
            bool frozen;
            // 0.8.4：只有房客战斗阶段查询影子木偶镜像冻结状态；单人保持原版判定
            if (s != null && s.IsClientActive && s.TryGetClientShadowFrozen(target, out frozen))
            {
                __result = frozen;
                return false;
            }
            return true;
        }
    }

    // 0.6.0：房客端 Knockback 等本地脚本对影子木偶 MoveComponent2D.vector 的写入用属性 setter 前缀捕获，
    // 转为 ShadowKnockback 意图发给主机；木偶上的 MoveComponent2D 本身已停用，不会推动木偶。
    [HarmonyPatch(typeof(MoveComponent2D), "set_vector")]
    internal static class MoveComponent2D_set_vector_Shadow_Patch
    {
        private static void Prefix(MoveComponent2D __instance, Vector2 value)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：击退拦截只处理房客战斗阶段的影子木偶；单人/房主不进入
            if (s != null && s.IsClientActive) s.TryInterceptClientShadowKnockback(__instance, value);
        }
    }

    // 0.7.1：AIComponent.OnDestroy 原版直接调用 AIController.SharedInstance.UnRegister(this)；
    // 场景切换/退出时 SharedInstance 可能已先销毁，原版敌人和影子敌人都在此有 NRE 风险。这里仅在实例为空时跳过原方法。
    // 影子敌人 0.7.1 起保留惰性 AIComponent 身份壳并在 Start 中正常注册，销毁时由本补丁保证安全注销（实例存在时仍走原版）。
    // 注意：原版 AIComponent.OnDestroy 是 private 方法，Harmony 用字符串名定位，不能写 nameof
    [HarmonyPatch(typeof(AIComponent), "OnDestroy")]
    internal static class AIComponent_OnDestroy_Guard_Patch
    {
        private static bool Prefix()
        {
            return AIController.SharedInstance != null;
        }
    }

    // 0.7.0：房客端 BurnSystem.Burn 对影子木偶施加燃烧后，同步燃烧持续时间意图给主机；
    // 本地原版燃烧协程/特效/伤害不变（伤害仍走影子伤害通道）。
    [HarmonyPatch(typeof(BurnSystem), nameof(BurnSystem.Burn))]
    internal static class BurnSystem_Burn_Shadow_Patch
    {
        private static void Postfix(BurnSystem __instance, GameObject target)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：燃烧意图只在房客战斗阶段上报；单人直接跳过 helper
            if (s != null && s.IsClientActive) s.OnClientShadowBurnInflicted(__instance, target);
        }
    }

    // 0.7.0：房客端 CurseSystem.Curse 仅在本地真正新增诅咒时同步状态意图给主机；
    // Prefix 记录调用前本地 _cursedTargets 是否已包含该目标，Postfix 交给会话判断调用后是否新增成功。
    [HarmonyPatch(typeof(CurseSystem), nameof(CurseSystem.Curse))]
    internal static class CurseSystem_Curse_Shadow_Patch
    {
        private static void Prefix(CurseSystem __instance, GameObject target, out bool __state)
        {
            __state = false;
            CoopSession s = CoopSession.Instance;
            // 0.8.4：只有房客战斗阶段需要记录本地诅咒列表；单人不再做 Reflection 读取私有 _cursedTargets
            if (s != null && s.IsClientActive) __state = s.IsClientCurseTargetLocal(__instance, target);
        }

        private static void Postfix(CurseSystem __instance, GameObject target, bool __state)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：同上，单人/房主/非战斗阶段直接跳过诅咒意图上报
            if (s != null && s.IsClientActive) s.OnClientShadowCurseInflicted(__instance, target, __state);
        }
    }

    // 0.7.0：房客端 BurnSystem.IsBurning 合并“主机快照镜像的燃烧位 + 本地燃烧列表”；
    // 主机端同时用同一前缀合并“客户端镜像的燃烧状态 + 主机真实 BurnSystem 状态”。
    // 前缀只在镜像为真时直接返回 true（跳过原方法）；为假时交回原方法继续查本地真实状态。
    [HarmonyPatch(typeof(BurnSystem), nameof(BurnSystem.IsBurning))]
    internal static class BurnSystem_IsBurning_Mirror_Patch
    {
        private static bool Prefix(GameObject target, ref bool __result)
        {
            CoopSession s = CoopSession.Instance;
            // 0.8.4：状态镜像只在联机战斗激活时有意义；单人直接返回 false 交还原方法
            if (s != null && s.IsActive && s.TryGetMirroredBurning(target))
            {
                __result = true;
                return false;
            }
            return true;
        }
    }

    // 0.7.0：房客端 CurseSystem.IsCursed 合并“主机快照镜像的诅咒位 + 本地诅咒列表”；
    // 主机端合并“客户端镜像的诅咒状态 + 主机真实 CurseSystem 状态”。
    [HarmonyPatch(typeof(CurseSystem), nameof(CurseSystem.IsCursed))]
    internal static class CurseSystem_IsCursed_Mirror_Patch
    {
        private static bool Prefix(GameObject target, ref bool __result)
        {
            CoopSession s = CoopSession.Instance;
            if (s != null && s.IsActive && s.TryGetMirroredCursed(target))
            {
                __result = true;
                return false;
            }
            return true;
        }
    }

    internal static class CoopPatches
    {
        private static Harmony s_harmony;

        // 设置 GameTimer.timer（私有 setter 的自动属性 backing field）。
        private static readonly AccessTools.FieldRef<GameTimer, float> TimerBacking =
            AccessTools.FieldRefAccess<GameTimer, float>("<timer>k__BackingField");

        public static void SetGameTimer(GameTimer gt, float value)
        {
            if (gt == null) return;
            try { TimerBacking(gt) = value; }
            catch { }
        }

        public static void Apply()
        {
            if (s_harmony != null) return;
            s_harmony = new Harmony(LanCoopPlugin.PluginGuid);
            try
            {
                s_harmony.PatchAll(Assembly.GetExecutingAssembly());
                LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] harmony patches applied");
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log.LogError("[LMaxLanCoop] harmony patch failed: " + ex);
            }
        }
    }
}
