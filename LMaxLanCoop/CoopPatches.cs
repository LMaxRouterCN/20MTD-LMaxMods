using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.Core;
using flanne.Pickups;
using HarmonyLib;
using UnityEngine;

namespace LMaxLanCoop
{
    // 联机暂停闸门：把原版 PauseController 的 0/1 开关语义包一层“本地暂停/对端暂停”的合并逻辑。
    // 之所以需要它：客户端升级弹窗会调用 Pause() 冻结本地，而主机世界必须一起暂停；反之亦然。
    internal static class CoopPause
    {
        public static bool ApplyingRemote;
        public static bool LocalPaused;
        public static bool PeerPaused;
        // 原版 Pause(float) 是本地顿帧（Minipause：受击闪白、角色变形等 0.1~0.2 秒定格），只影响本地手感。
        // 它内部会同步调用 Pause()/延迟调用 UnPause()，必须用标记把它和真正的菜单暂停区分开，不能联网同步。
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

        // 对端掉线/离开时清掉它带来的暂停：如果当前暂停只是对端造成的，就立即恢复主机自己的游戏。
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
                // 本地顿帧：不改 LocalPaused、不发网络消息；已被菜单暂停时不要翻转开关导致提前恢复。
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
                // 本地顿帧结束：同样不联网；若菜单暂停（本地或对端）仍生效则保持冻结。
                MiniPauseActive = false;
                if (LocalPaused || PeerPaused) return false;
                return PauseController.isPaused;
            }
            if (LocalPaused)
            {
                LocalPaused = false;
                s.OnLocalPauseChanged(false);
            }
            if (PeerPaused) return false;      // 对端还在暂停中，保持冻结
            if (!PauseController.isPaused) return false; // 未暂停时不要 UnFlip 造成状态错位
            return true;
        }

        public static void HandleRemotePause(bool paused)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsActive) return;
            PauseController pc = PauseController.SharedInstance;
            if (pc == null) return;
            PeerPaused = paused;
            bool wantPaused = LocalPaused || PeerPaused;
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
    [HarmonyPatch(typeof(PauseController), "Pause", new Type[] { typeof(float) })]
    internal static class PauseController_PauseFloat_Patch
    {
        private static void Prefix() { CoopPause.MiniPauseArmed = true; }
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

    // 主机权威：客户端的开火在 ProjectileFactory 处被截获，转成可靠的 Fire 请求发给主机。
    [HarmonyPatch(typeof(ProjectileFactory), "SpawnProjectile")]
    internal static class ProjectileFactory_Spawn_Patch
    {
        private static bool Prefix(ProjectileRecipe recipe, Vector2 direction, Vector3 position, float damageMultiplier, bool isSecondary, ref Projectile __result)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsClientActive || recipe == null) return true;
            if (s.TrySendClientFire(recipe, direction, position, damageMultiplier, isSecondary))
            {
                __result = null;
                return false;
            }
            return true;
        }
    }

    // 客户端不跑本地刷怪：HordeSpawner.Update 直接跳过（刷怪协程已在会话开始时停掉）。
    [HarmonyPatch(typeof(HordeSpawner), "Update")]
    internal static class HordeSpawner_Update_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            return s == null || !s.IsClientActive;
        }
    }

    // 客户端计时器由主机快照直接写入，本地不再推进。
    [HarmonyPatch(typeof(GameTimer), "Update")]
    internal static class GameTimer_Update_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            return s == null || !s.IsClientActive;
        }
    }

    // 客户端本地玩家不参与本地敌人碰撞结算：血量由主机权威并随快照同步。
    [HarmonyPatch(typeof(PlayerHealth), "CheckCollision")]
    internal static class PlayerHealth_CheckCollision_Patch
    {
        private static bool Prefix()
        {
            CoopSession s = CoopSession.Instance;
            return s == null || !s.IsClientActive;
        }
    }

    // 结算状态广播：主机进入死亡/通关状态时通知客户端执行同样的结算。
    [HarmonyPatch(typeof(StateMachine), "Transition")]
    internal static class StateMachine_Transition_Patch
    {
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

    // 共享经验：主机拾取 XP 时把数量发给客户端，由客户端自己的 PlayerXP 走原版升级流程。
    [HarmonyPatch(typeof(XPPickup), "UsePickup")]
    internal static class XPPickup_UsePickup_Patch
    {
        private static void Postfix(XPPickup __instance, GameObject pickupper)
        {
            CoopSession s = CoopSession.Instance;
            if (s == null || !s.IsHostActive || __instance == null || pickupper == null) return;
            if (PlayerController.Instance != null && pickupper == PlayerController.Instance.gameObject)
            {
                s.OnHostXpPickup(__instance.amount);
            }
        }
    }

    // 敌人索敌改为“最近存活玩家”：主机本地玩家或客户端代理体。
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

        private static bool Prefix(AIController __instance)
        {
            CoopSession session = CoopSession.Instance;
            if (session == null || !session.IsHostActive) return true;

            List<AIComponent> list = GetAiList();
            if (list == null) return true;
            Transform hostTarget = FollowRef(__instance);
            CoopProxyAvatar proxy = session.RemoteAvatar;
            bool proxyUsable = proxy != null && proxy.IsAlive;
            Transform proxyTransform = proxyUsable ? proxy.transform : null;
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

                Transform target = ChooseTarget(ai.transform.position, hostTarget, proxyTransform);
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

        private static Transform ChooseTarget(Vector3 from, Transform hostTarget, Transform proxyTransform)
        {
            if (proxyTransform == null) return hostTarget;
            if (hostTarget == null) return proxyTransform;
            float hostSqr = (hostTarget.position - from).sqrMagnitude;
            float proxySqr = (proxyTransform.position - from).sqrMagnitude;
            return proxySqr < hostSqr ? proxyTransform : hostTarget;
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
