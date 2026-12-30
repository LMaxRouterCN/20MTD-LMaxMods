using System;
using System.Collections.Generic;
using flanne;
using HarmonyLib;
using UnityEngine;

namespace LMaxOptimizationsAndFixes
{
    /// <summary>
    /// 原版静态爆炸 / 静态击退范围体 Trigger 化（1.2.0）：
    ///
    /// 背景：原版所有爆炸（PF_GrenadeExplosion、PF_BombExplosion、PF_FireExplosion、Shockwave 等）和
    /// Knockback / KnockBack / KnockbackObject 系列都是「运动学 Rigidbody2D + 实心 Collider2D」，靠物理 solver
    /// 的碰撞推挤和碰撞回调工作。它们数量一多就会把物理世界的接触对和回调推高，而它们的移动、伤害、击退其实
    /// 都是脚本逻辑，不需要 solver 解算。
    ///
    /// 做法：在 ObjectPooler 第一次把某个池条目的模板拿去实例化前，如果它符合「静态爆炸 / 静态范围体」特征，
    /// 就深拷贝一份模板、把所有 Collider2D 改成 isTrigger=true（保留 Kinematic Rigidbody2D 与
    /// useFullKinematicContacts，确保仍能和运动学敌人、动态玩家产生 Trigger 回调），并补上：
    ///   - HarmfulOnContact：原版本来就实现了 OnTriggerEnter2D，直接沿用，不改伤害逻辑；
    ///   - Knockback：补 KnockbackTriggerBridge，按原版公式给目标 MoveComponent2D.vector 赋击退速度；
    ///   - BurnOnCollision：补 BurnTriggerBridge，按原版 tag 过滤后调用 BurnSystem.Burn；
    ///   - FreezeOrHarm：补 FreezeTriggerBridge，按原版先冻结、已冻结则造成伤害的逻辑；
    ///   - TriggerOnHitEffects：补 HitEffectsTriggerBridge，转发 Projectile.ImpactEvent；
    ///   - 原本会与玩家碰撞的实心爆炸：补 OriginalExplosionPlayerKnockbackBridge，按玩家 Dynamic Rigidbody2D
    ///     给一次径向速度（默认 30，可配置），替代原版实心碰撞对玩家刚体的物理推力。
    ///
    /// 不会触碰：带 MoveComponent2D 的飞行物/子弹/火焰波、带 AIComponent 的敌人、召唤物、
    /// 持久地面伤害（PersistentHarmBasedOnGunDamage）、已经全部是 Trigger 的预制体（如原版 BoomerExplosion，避免重复加击退）。
    /// </summary>
    internal static class ExplosionTriggerConverter
    {
        public static GameObject CreateConvertedTemplateIfNeeded(GameObject template, Transform parentPool)
        {
            if (template == null)
            {
                return null;
            }
            if (template.GetComponent<ExplosionTriggerMarker>() != null)
            {
                return null;
            }
            if (!IsCandidateTemplate(template))
            {
                return null;
            }

            // 用独立克隆作为池模板，避免直接改到原预制体资产（原预制体可能还被其它非对象池路径使用）
            GameObject clone = UnityEngine.Object.Instantiate(template);
            clone.name = template.name;
            clone.SetActive(false);
            if (parentPool != null)
            {
                clone.transform.SetParent(parentPool, false);
            }
            clone.AddComponent<ExplosionTriggerMarker>();

            Collider2D[] colliders = clone.GetComponentsInChildren<Collider2D>(true);
            foreach (Collider2D collider in colliders)
            {
                collider.isTrigger = true;
            }

            Rigidbody2D[] bodies = clone.GetComponentsInChildren<Rigidbody2D>(true);
            foreach (Rigidbody2D body in bodies)
            {
                if (body.bodyType != RigidbodyType2D.Kinematic)
                {
                    body.bodyType = RigidbodyType2D.Kinematic;
                }
                // 运动学 Rigidbody 只有开启完整运动学接触才和同样运动学的敌人产生回调；
                // Trigger 不参与 solver 求解，但回调仍依赖这个开关。
                body.useFullKinematicContacts = true;
            }

            // 为原本只监听 OnCollisionEnter2D 的原版组件补 Trigger 转发桥
            foreach (Knockback knockback in clone.GetComponentsInChildren<Knockback>(true))
            {
                KnockbackTriggerBridge bridge = knockback.gameObject.GetComponent<KnockbackTriggerBridge>();
                if (bridge == null)
                {
                    bridge = knockback.gameObject.AddComponent<KnockbackTriggerBridge>();
                }
                bridge.source = knockback;
            }

            foreach (BurnOnCollision burn in clone.GetComponentsInChildren<BurnOnCollision>(true))
            {
                BurnTriggerBridge bridge = burn.gameObject.GetComponent<BurnTriggerBridge>();
                if (bridge == null)
                {
                    bridge = burn.gameObject.AddComponent<BurnTriggerBridge>();
                }
                bridge.source = burn;
            }

            foreach (FreezeOrHarm freezeOrHarm in clone.GetComponentsInChildren<FreezeOrHarm>(true))
            {
                FreezeTriggerBridge bridge = freezeOrHarm.gameObject.GetComponent<FreezeTriggerBridge>();
                if (bridge == null)
                {
                    bridge = freezeOrHarm.gameObject.AddComponent<FreezeTriggerBridge>();
                }
                bridge.source = freezeOrHarm;
            }

            foreach (TriggerOnHitEffects hitEffects in clone.GetComponentsInChildren<TriggerOnHitEffects>(true))
            {
                if (hitEffects.gameObject.GetComponent<HitEffectsTriggerBridge>() == null)
                {
                    hitEffects.gameObject.AddComponent<HitEffectsTriggerBridge>();
                }
            }

            // 原本与玩家层有物理碰撞的爆炸：改 Trigger 后 solver 不再推玩家，给碰撞体挂手写径向击退桥。
            // 用层矩阵判断原版是否会碰到玩家，避免给本来就不碰玩家的层（比如某些 layer12 爆炸）凭空加击退。
            int playerLayer = LayerMask.NameToLayer("Player");
            if (playerLayer < 0)
            {
                playerLayer = (int)TagLayerUtil.Player;
            }
            if (playerLayer >= 0)
            {
                foreach (Collider2D collider in colliders)
                {
                    int layer = collider.gameObject.layer;
                    if (Physics2D.GetIgnoreLayerCollision(layer, playerLayer))
                    {
                        continue;
                    }
                    if (collider.gameObject.GetComponent<OriginalExplosionPlayerKnockbackBridge>() == null)
                    {
                        collider.gameObject.AddComponent<OriginalExplosionPlayerKnockbackBridge>();
                    }
                }
            }

            PerfLog.Info("[LMaxOptimizationsAndFixes][Perf] 原版静态爆炸已 Trigger 化: " + template.name);
            return clone;
        }

        private static bool IsCandidateTemplate(GameObject go)
        {
            // 飞行/移动类（子弹、火焰波、投射物）一律不动
            if (go.GetComponentInChildren<MoveComponent2D>(true) != null)
            {
                return false;
            }
            // 敌人、玩家、召唤物、敌方区域弹、持久地面伤害都不是爆炸预制体
            if (go.GetComponentInChildren<AIComponent>(true) != null ||
                go.GetComponentInChildren<PlayerController>(true) != null ||
                go.GetComponentInChildren<Summon>(true) != null ||
                go.GetComponentInChildren<EnemyAreaProjectile>(true) != null ||
                go.GetComponentInChildren<PersistentHarmBasedOnGunDamage>(true) != null ||
                go.GetComponentInChildren<NotificationOnCollision>(true) != null)
            {
                return false;
            }
            if (go.GetComponentInChildren<Projectile>(true) != null)
            {
                return false;
            }
            if (go.layer == (int)TagLayerUtil.Enemy || go.tag.Contains("Enemy"))
            {
                return false;
            }

            // 至少有一个原版实心碰撞体才值得改（已经全是 Trigger 的原版 BoomerExplosion 跳过，避免额外加击退）
            Collider2D[] colliders = go.GetComponentsInChildren<Collider2D>(true);
            if (colliders.Length == 0)
            {
                return false;
            }
            bool hasSolid = false;
            for (int i = 0; i < colliders.Length; i++)
            {
                if (colliders[i] != null && colliders[i].enabled && !colliders[i].isTrigger)
                {
                    hasSolid = true;
                    break;
                }
            }
            if (!hasSolid)
            {
                return false;
            }

            bool hasHarmful = go.GetComponentInChildren<HarmfulOnContact>(true) != null;
            bool hasFreeze = go.GetComponentInChildren<FreezeOrHarm>(true) != null;
            bool hasKnockback = go.GetComponentInChildren<Knockback>(true) != null;
            bool hasBurn = go.GetComponentInChildren<BurnOnCollision>(true) != null;
            bool hasHitEffects = go.GetComponentInChildren<TriggerOnHitEffects>(true) != null;
            if (!(hasHarmful || hasFreeze || hasKnockback || hasBurn || hasHitEffects))
            {
                return false;
            }

            // 静态爆炸/击退范围体都有生命周期；没有 TimeToLive 的 Knockback 预制体也属于这一类
            bool hasTTL = go.GetComponentInChildren<TimeToLive>(true) != null;
            if (!hasTTL && !hasKnockback)
            {
                return false;
            }

            // 只接受运动学或静态刚体；动态刚体可能是某种会飞的投射物
            Rigidbody2D[] bodies = go.GetComponentsInChildren<Rigidbody2D>(true);
            for (int i = 0; i < bodies.Length; i++)
            {
                if (bodies[i] != null && bodies[i].bodyType == RigidbodyType2D.Dynamic)
                {
                    return false;
                }
            }
            return true;
        }
    }

    /// <summary>转换标记：克隆模板与池对象都带它，保证同一模板只转换一次。</summary>
    public sealed class ExplosionTriggerMarker : MonoBehaviour
    {
    }

    /// <summary>Knockback 的 Trigger 版：逐行对应原版 Knockback.OnCollisionEnter2D 的效果。</summary>
    public sealed class KnockbackTriggerBridge : MonoBehaviour
    {
        public Knockback source;

        private static readonly AccessTools.FieldRef<Knockback, bool> s_getIgnoreKBImmune =
            AccessTools.FieldRefAccess<Knockback, bool>("ignoreKBImmune");

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (source == null || other == null)
            {
                return;
            }
            MoveComponent2D component = other.gameObject.GetComponent<MoveComponent2D>();
            if (component == null)
            {
                return;
            }
            if (component.knockbackImmune && !s_getIgnoreKBImmune(source))
            {
                return;
            }
            if (other.gameObject.tag.Contains("Passive"))
            {
                return;
            }

            MoveComponent2D myMove = source.GetComponent<MoveComponent2D>();
            if (myMove != null)
            {
                component.vector = source.knockbackForce * myMove.vectorLastFrame.normalized;
                return;
            }
            Vector2 dir = (Vector2)other.transform.position - (Vector2)source.transform.position;
            component.vector = source.knockbackForce * dir.normalized;
        }
    }

    /// <summary>BurnOnCollision 的 Trigger 版。</summary>
    public sealed class BurnTriggerBridge : MonoBehaviour
    {
        public BurnOnCollision source;

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (source == null || other == null)
            {
                return;
            }
            if (other.gameObject.tag.Contains(source.hitTag))
            {
                BurnSystem.SharedInstance.Burn(other.gameObject, source.burnDamage);
            }
        }
    }

    /// <summary>FreezeOrHarm 的 Trigger 版。</summary>
    public sealed class FreezeTriggerBridge : MonoBehaviour
    {
        public FreezeOrHarm source;

        private static readonly AccessTools.FieldRef<FreezeOrHarm, string> s_getHitTag =
            AccessTools.FieldRefAccess<FreezeOrHarm, string>("hitTag");

        private void OnTriggerEnter2D(Collider2D other)
        {
            if (source == null || other == null)
            {
                return;
            }
            if (!other.gameObject.tag.Contains(s_getHitTag(source)))
            {
                return;
            }
            FreezeSystem freezeSys = FreezeSystem.SharedInstance;
            if (!freezeSys.IsFrozen(other.gameObject))
            {
                freezeSys.Freeze(other.gameObject);
                return;
            }
            Health component = other.gameObject.GetComponent<Health>();
            if (component != null)
            {
                component.TakeDamage(DamageType.None, source.damageAmount);
            }
        }
    }

    /// <summary>TriggerOnHitEffects 的 Trigger 版。</summary>
    public sealed class HitEffectsTriggerBridge : MonoBehaviour
    {
        private void OnTriggerEnter2D(Collider2D other)
        {
            if (other == null || PlayerController.Instance == null)
            {
                return;
            }
            NotificationCenter.instance.PostNotification(Projectile.ImpactEvent, PlayerController.Instance.gameObject, other.gameObject);
        }
    }

    /// <summary>
    /// 原版实心爆炸对玩家的物理推挤替代：玩家 Dynamic Rigidbody2D 获得一次径向初速度。
    /// 力度读配置 OriginalExplosionPlayerKnockbackSpeed（默认 30，与 LMaxWeapons 的一致；0 = 不击退）。
    /// </summary>
    public sealed class OriginalExplosionPlayerKnockbackBridge : MonoBehaviour
    {
        private void OnTriggerEnter2D(Collider2D other)
        {
            if (other == null)
            {
                return;
            }
            PlayerHealth playerHealth = other.GetComponentInParent<PlayerHealth>();
            if (playerHealth == null)
            {
                return;
            }
            float speed = OptimizationsAndFixesPlugin.PerfExplosionPlayerKnockbackSpeed;
            if (speed <= 0f)
            {
                return;
            }
            Rigidbody2D rb = playerHealth.GetComponent<Rigidbody2D>();
            if (rb == null || rb.bodyType != RigidbodyType2D.Dynamic)
            {
                return;
            }
            Vector2 dir = (Vector2)playerHealth.transform.position - (Vector2)transform.position;
            if (dir.sqrMagnitude < 0.000001f)
            {
                dir = Vector2.up;
            }
            rb.velocity = dir.normalized * speed;
        }
    }
}