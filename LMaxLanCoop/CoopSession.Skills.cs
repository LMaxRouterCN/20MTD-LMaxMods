using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using flanne;
using flanne.Core;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.4.3 / 协议 v6：房客技能与受击扩展桥（partial）。
    /// 1) 房客本地由技能直接走对象池生成的弹体（ProjectileOnShoot、DasherSpecial 等）观察一帧后转发为主机权威弹体；
    /// 2) 房客本地的 HarmfulOnContact 伤害场按固定间隔上报主机，由主机权威对敌人做“进入一次伤害一次”的结算；
    /// 3) 主机代理体被怪物近身命中时向房客下发击退消息，房客本地用指数衰减速度位移自己的角色；
    /// 4) 暂停菜单“放弃”在联机中接管，避免原版 AutoKill 播死亡动画后人物透明；
    /// 5) 队友出屏标记数据收集与本地倒地视觉/禁枪状态的每帧同步。
    /// </summary>
    internal sealed partial class CoopSession
    {
        // ---------------- 技能伤害场（主机侧） ----------------

        private sealed class SkillFieldEntry
        {
            public LobbyMember Member;
            public Vector2 Center;
            public float Radius;
            public int Damage;
            public float LastSeenAt;
            public readonly HashSet<int> Inside = new HashSet<int>();
        }

        private readonly Dictionary<long, SkillFieldEntry> _hostSkillFields = new Dictionary<long, SkillFieldEntry>();
        private readonly List<long> _skillFieldKeyScratch = new List<long>();
        private readonly HashSet<long> _skillFieldSeenScratch = new HashSet<long>();
        private readonly HashSet<int> _skillFieldInsideScratch = new HashSet<int>();
        private readonly List<int> _skillFieldRemoveScratch = new List<int>();
        private int _skillFieldsLogged;

        // ---------------- Vacuum 吸引场（0.4.5 / 协议 v7：露娜黑洞等持续吸怪技能） ----------------
        // 原版 Vacuum 只在本地物理碰撞里把范围内带 MoveComponent2D 的敌人往中心拉（vector += dir*strength*dt），
        // 再在结束时生成 PF_BlackHoleStun 把范围敌人速度清零。房客本地没有真实敌人，必须把吸引场上报主机按同一公式模拟。
        private sealed class VacuumFieldEntry
        {
            public LobbyMember Member;
            public Vector2 Center;
            public float Radius;
            public float Strength;
            public float EndStunRadius;
            public float LastSeenAt;
        }

        private readonly Dictionary<long, VacuumFieldEntry> _hostVacuums = new Dictionary<long, VacuumFieldEntry>();
        private readonly List<long> _vacuumKeyScratch = new List<long>();
        private readonly HashSet<long> _vacuumSeenScratch = new HashSet<long>();
        private int _vacuumFieldsLogged;
        private int _vacuumPullLogs;
        private int _vacuumStunLogs;
        private int _lastSentVacuumCount;
        private static FieldInfo s_vacuumStrengthField;
        private static FieldInfo s_vacuumHitTagField;

        // ---------------- 技能弹体转发（客户端侧） ----------------

        private sealed class SkillProjectileWatch
        {
            public Projectile Projectile;
            public string Tag;
            public string PrefabName;
            public int RequestedFrame;
        }

        private readonly List<SkillProjectileWatch> _skillProjectileWatch = new List<SkillProjectileWatch>();
        // 0.4.3：WeaponSummon（卡坦娜魔剑、瑞文乌鸦等）在客户端本地靠碰撞伤害，木偶没有碰撞体，
        // 改为客户端做近距离命中检测并上报主机权威结算；这里记录每个(召唤物实例, 木偶netId)的命中冷却。
        private readonly Dictionary<long, float> _skillSummonHitCooldown = new Dictionary<long, float>();
        private float _nextSkillSummonScanAt;
        private int _skillProjectilesForwarded;
        private int _skillSummonHitsSent;
        private int _skillSummonHitsApplied;
        // 0.4.4：主机侧统计“房客技能伤害场实际打中敌人”的次数（前若干条写日志，便于回归验证技能真的生效）
        private int _skillFieldHitsApplied;
        private float _nextSkillFieldSendAt;
        private int _lastSentSkillFieldCount;
        private int _knockbacksSent;
        private int _knockbacksApplied;

        // 每局/场景重建与断开时清空技能桥的全部运行时状态
        private void ResetSkillBridgeRuntime()
        {
            _hostSkillFields.Clear();
            _skillFieldKeyScratch.Clear();
            _skillFieldSeenScratch.Clear();
            _skillFieldInsideScratch.Clear();
            _skillFieldRemoveScratch.Clear();
            _hostVacuums.Clear();
            _vacuumKeyScratch.Clear();
            _vacuumSeenScratch.Clear();
            _vacuumFieldsLogged = 0;
            _vacuumPullLogs = 0;
            _vacuumStunLogs = 0;
            _lastSentVacuumCount = 0;
            _skillProjectileWatch.Clear();
            _skillSummonHitCooldown.Clear();
            _nextSkillSummonScanAt = 0f;
            _nextSkillFieldSendAt = 0f;
            _lastSentSkillFieldCount = 0;
            _skillFieldsLogged = 0;
            _skillProjectilesForwarded = 0;
            _skillSummonHitsSent = 0;
            _skillSummonHitsApplied = 0;
            _skillFieldHitsApplied = 0;
            _knockbacksSent = 0;
            _knockbacksApplied = 0;
        }

        // 清理会话时把本地玩家从倒地视觉恢复（若组件存在）
        private void ResetLocalDownedVisual()
        {
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null) return;
            CoopDownedVisual v = p.GetComponent<CoopDownedVisual>();
            if (v != null) v.SetDowned(false);
        }

        public bool IsLocalDowned()
        {
            if (_role == CoopRole.Host) return _hostDowned;
            if (_role == CoopRole.Client) return _localDowned;
            return false;
        }

        // 本地玩家每帧同步倒地视觉（身体/枪染灰 + 隐藏被动/守护特效）
        private void UpdateLocalDownedState(float now)
        {
            if (_role != CoopRole.Host && _role != CoopRole.Client) return;
            if (_phase != CoopPhase.Active) return;
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null) return;
            CoopDownedVisual v = CoopDownedVisual.Ensure(p);
            if (v != null) v.SetDowned(IsLocalDowned());
        }

        // 供 Harmony 补丁（Gun.Update / Gun.StartShooting / Gun.StopShooting / Shooter.Shoot）调用：
        // 本地玩家倒地期间不能用枪，也不允许本地角色发动带 Shooter 的技能
        public static bool IsLocalPlayerDownedForGun()
        {
            CoopSession s = Instance;
            return s != null && s.IsLocalDowned();
        }

        // ---------------- 客户端每帧技能桥 ----------------

        private void UpdateClientSkillBridge(float now)
        {
            if (_role == CoopRole.Client && _phase == CoopPhase.Active && _clientInBattleScene && _clientWorldPrepared)
            {
                UpdateClientSkillFields(now);
                UpdateClientSkillProjectiles(now);
                UpdateClientSkillSummons(now);
            }
            else if (_skillProjectileWatch.Count > 0)
            {
                _skillProjectileWatch.Clear();
            }
        }

        // 扫描本地所有激活的 HarmfulOnContact（排除代理体模板），收集伤害场位置/半径/伤害
        private void UpdateClientSkillFields(float now)
        {
            if (now < _nextSkillFieldSendAt) return;
            _nextSkillFieldSendAt = now + Mathf.Max(0.03f, LanCoopPlugin.SkillFieldSendInterval);

            // 本地倒地/无玩家时上报空表，让主机立即停止用旧伤害场/吸引场继续结算
            bool canSend = !IsLocalClientDowned && (_localPlayer != null || PlayerController.Instance != null);
            if (!canSend)
            {
                if (_lastSentSkillFieldCount > 0 || _lastSentVacuumCount > 0)
                {
                    SendSkillFieldBatch(null, null);
                    _lastSentSkillFieldCount = 0;
                    _lastSentVacuumCount = 0;
                }
                return;
            }

            List<HarmfulOnContact> fields = new List<HarmfulOnContact>();
            try
            {
                HarmfulOnContact[] all = FindObjectsOfType<HarmfulOnContact>();
                for (int i = 0; i < all.Length; i++)
                {
                    HarmfulOnContact h = all[i];
                    if (h == null || !h.gameObject.activeInHierarchy || !h.enabled) continue;
                    if (h.damageAmount <= 0) continue;
                    // 代理体（其他玩家外观克隆）上不应有脚本，这里再保险排除一次
                    if (h.GetComponentInParent<CoopProxyAvatar>() != null) continue;
                    Collider2D col = h.GetComponent<Collider2D>();
                    if (col == null) col = h.GetComponentInChildren<Collider2D>();
                    if (col == null || !col.enabled || !col.gameObject.activeInHierarchy) continue;
                    Bounds b = col.bounds;
                    float radius = Mathf.Max(b.extents.x, b.extents.y);
                    if (radius <= 0.02f || radius > 30f) continue;
                    fields.Add(h);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 扫描技能伤害场失败: " + ex.Message);
            }

            // 0.4.5：同时扫描本地激活的 Vacuum（露娜黑洞等吸引场），与伤害场同包上报
            List<Vacuum> vacuums = new List<Vacuum>();
            try
            {
                Vacuum[] allVac = FindObjectsOfType<Vacuum>();
                for (int i = 0; i < allVac.Length; i++)
                {
                    Vacuum v = allVac[i];
                    if (v == null || !v.gameObject.activeInHierarchy || !v.enabled) continue;
                    if (v.GetComponentInParent<CoopProxyAvatar>() != null) continue;
                    // 主机的吸引模拟只作用于敌人；hitTag 不包含 Enemy 的吸引场不上报
                    string hitTag = ReadVacuumHitTag(v);
                    if (!string.IsNullOrEmpty(hitTag) && hitTag.IndexOf("Enemy", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    if (ReadVacuumStrength(v) <= 0f) continue;
                    Collider2D col = v.GetComponent<Collider2D>();
                    if (col == null) col = v.GetComponentInChildren<Collider2D>();
                    if (col == null || !col.enabled || !col.gameObject.activeInHierarchy) continue;
                    Bounds b = col.bounds;
                    float radius = Mathf.Max(b.extents.x, b.extents.y);
                    if (radius <= 0.05f || radius > 30f) continue;
                    vacuums.Add(v);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 扫描技能吸引场失败: " + ex.Message);
            }

            SendSkillFieldBatch(fields, vacuums);
            _lastSentSkillFieldCount = fields.Count;
            _lastSentVacuumCount = vacuums.Count;
            if (fields.Count > 0 && _skillFieldsLogged < 6)
            {
                _skillFieldsLogged++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] skill field report count=" + fields.Count + " first=" + fields[0].GetType().Name + " dmg=" + fields[0].damageAmount);
            }
            if (vacuums.Count > 0 && _vacuumFieldsLogged < 6)
            {
                _vacuumFieldsLogged++;
                Vacuum v0 = vacuums[0];
                Collider2D c0 = v0.GetComponent<Collider2D>() ?? v0.GetComponentInChildren<Collider2D>();
                float r0 = c0 != null ? Mathf.Max(c0.bounds.extents.x, c0.bounds.extents.y) : 0f;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] vacuum field report count=" + vacuums.Count + " first=" + v0.name
                    + " radius=" + r0.ToString("F2") + " strength=" + ReadVacuumStrength(v0).ToString("F1")
                    + " stunR=" + ReadVacuumEndStunRadius(v0).ToString("F2"));
            }
        }

        // 0.4.5：读取原版 Vacuum 的私有序列化字段（vacuumStrength / hitTag）
        private static float ReadVacuumStrength(Vacuum v)
        {
            if (v == null) return 0f;
            if (s_vacuumStrengthField == null)
                s_vacuumStrengthField = typeof(Vacuum).GetField("vacuumStrength", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (s_vacuumStrengthField == null) return 0f;
            object val = s_vacuumStrengthField.GetValue(v);
            return val is float ? (float)val : 0f;
        }

        private static string ReadVacuumHitTag(Vacuum v)
        {
            if (v == null) return "";
            if (s_vacuumHitTagField == null)
                s_vacuumHitTagField = typeof(Vacuum).GetField("hitTag", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (s_vacuumHitTagField == null) return "";
            return s_vacuumHitTagField.GetValue(v) as string ?? "";
        }

        // 0.4.5：读取 Vacuum 结束时由 SpawnPrefabFromObjectPool 生成的眩晕预制体碰撞半径（PF_BlackHoleStun 为 2）
        private static float ReadVacuumEndStunRadius(Vacuum v)
        {
            if (v == null) return 0f;
            MonoBehaviour[] mbs = v.GetComponents<MonoBehaviour>();
            for (int i = 0; i < mbs.Length; i++)
            {
                MonoBehaviour mb = mbs[i];
                if (mb == null) continue;
                Type t = mb.GetType();
                if (t.Name != "SpawnPrefabFromObjectPool") continue;
                FieldInfo pf = t.GetField("prefab", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                GameObject prefab = pf != null ? pf.GetValue(mb) as GameObject : null;
                if (prefab == null) continue;
                CircleCollider2D sc = prefab.GetComponent<CircleCollider2D>();
                if (sc == null) sc = prefab.GetComponentInChildren<CircleCollider2D>(true);
                if (sc != null) return Mathf.Clamp(sc.radius, 0.05f, 20f);
            }
            return 0f;
        }

        private void SendSkillFieldBatch(List<HarmfulOnContact> fields, List<Vacuum> vacuums)
        {
            try
            {
                using (MemoryStream ms = new MemoryStream(128))
                using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    // 先占位写入数量，遍历时跳过无效项并统计真实条数，最后回填，保证主机按 count 读取不会流错位
                    w.Write(0);
                    int written = 0;
                    int max = fields != null ? Mathf.Min(fields.Count, 64) : 0;
                    for (int i = 0; i < max; i++)
                    {
                        HarmfulOnContact h = fields[i];
                        if (h == null) continue;
                        Collider2D col = h.GetComponent<Collider2D>();
                        if (col == null) col = h.GetComponentInChildren<Collider2D>();
                        if (col == null) continue;
                        Bounds b = col.bounds;
                        w.Write(h.GetInstanceID());
                        w.Write(b.center.x); w.Write(b.center.y);
                        w.Write(Mathf.Max(b.extents.x, b.extents.y));
                        w.Write(Mathf.Clamp(h.damageAmount, 1, 999));
                        written++;
                    }
                    w.Flush();
                    ms.Position = 0;
                    w.Write(written);
                    w.Flush();
                    // 0.4.5 / 协议 v7：回到流末尾追加 Vacuum 吸引场段（count + 每条：id, x, y, radius, strength, endStunRadius）
                    ms.Position = ms.Length;
                    List<Vacuum> validVacs = new List<Vacuum>();
                    int vmax = vacuums != null ? Mathf.Min(vacuums.Count, 16) : 0;
                    for (int i = 0; i < vmax; i++)
                    {
                        Vacuum v = vacuums[i];
                        if (v == null || !v.gameObject.activeInHierarchy) continue;
                        if (ReadVacuumStrength(v) <= 0f) continue;
                        Collider2D col = v.GetComponent<Collider2D>();
                        if (col == null) col = v.GetComponentInChildren<Collider2D>();
                        if (col == null || !col.enabled) continue;
                        validVacs.Add(v);
                    }
                    w.Write(validVacs.Count);
                    for (int i = 0; i < validVacs.Count; i++)
                    {
                        Vacuum v = validVacs[i];
                        Collider2D col = v.GetComponent<Collider2D>();
                        if (col == null) col = v.GetComponentInChildren<Collider2D>();
                        Bounds b = col.bounds;
                        w.Write(v.GetInstanceID());
                        w.Write(b.center.x); w.Write(b.center.y);
                        w.Write(Mathf.Max(b.extents.x, b.extents.y));
                        w.Write(Mathf.Clamp(ReadVacuumStrength(v), 0f, 200f));
                        w.Write(Mathf.Clamp(ReadVacuumEndStunRadius(v), 0f, 20f));
                    }
                    w.Flush();
                    SendToHostFast(MsgType.SkillField, ms.ToArray());
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 发送技能伤害场失败: " + ex.Message);
            }
        }

        // Harmony ObjectPooler.GetPooledObject Postfix 调用：只观察客户端本地非木偶 Projectile，下一帧读取最终参数后转发为主机权威弹体
        internal void OnLocalPoolObjectAcquiredForSkill(string tag, GameObject go)
        {
            if (go == null || string.IsNullOrEmpty(tag)) return;
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            if (SceneManager.GetActiveScene().name != "Battle") return;
            if (IsLocalClientDowned) return;
            if (go.GetComponent<NetPuppet>() != null) return;
            Projectile proj = go.GetComponent<Projectile>();
            if (proj == null) return;
            // 同一个对象只登记一次（对象池复用后再次调用会保留最新一帧）
            for (int i = 0; i < _skillProjectileWatch.Count; i++)
            {
                if (_skillProjectileWatch[i].Projectile == proj)
                {
                    _skillProjectileWatch[i].RequestedFrame = Time.frameCount;
                    _skillProjectileWatch[i].Tag = tag;
                    return;
                }
            }
            _skillProjectileWatch.Add(new SkillProjectileWatch
            {
                Projectile = proj,
                Tag = tag,
                PrefabName = CoopVisuals.NormalizeAssetName(go.name),
                RequestedFrame = Time.frameCount
            });
        }

        private void UpdateClientSkillProjectiles(float now)
        {
            if (_skillProjectileWatch.Count == 0) return;
            for (int i = _skillProjectileWatch.Count - 1; i >= 0; i--)
            {
                SkillProjectileWatch e = _skillProjectileWatch[i];
                Projectile p = e.Projectile;
                if (p == null || !p.gameObject.activeInHierarchy)
                {
                    _skillProjectileWatch.RemoveAt(i);
                    continue;
                }
                // 等一帧，让调用方把 vector/damage/size/knockback/bounce/piercing 都写完
                if (Time.frameCount <= e.RequestedFrame) continue;

                Vector2 v = Vector2.zero;
                try { v = p.vector; } catch { }
                if (v.sqrMagnitude < 0.0004f)
                {
                    // 还在配置中时最多等 4 帧；仍然没有速度说明不是能飞行的技能弹体，直接放弃
                    if (Time.frameCount - e.RequestedFrame >= 4) _skillProjectileWatch.RemoveAt(i);
                    continue;
                }

                float dmg = 1f;
                try { dmg = Mathf.Max(1f, p.damage); } catch { }
                float kbf = 0f;
                Knockback kb = p.GetComponent<Knockback>();
                if (kb != null) kbf = kb.knockbackForce;
                float sx = Mathf.Abs(p.transform.localScale.x);
                if (sx < 0.05f) sx = 1f;
                Vector2 dir = v.normalized;
                Vector3 pos = p.transform.position + (Vector3)(dir * 0.15f);
                ProjectileRecipe recipe = new ProjectileRecipe
                {
                    objectPoolTag = e.Tag,
                    damage = dmg,
                    projectileSpeed = v.magnitude,
                    size = sx,
                    knockback = kbf,
                    bounce = p.bounce,
                    piercing = p.piercing,
                };
                PlayerController local = _localPlayer != null ? _localPlayer : PlayerController.Instance;
                recipe.owner = local != null ? local.gameObject : null;

                bool sent = TrySendClientSkillFire(recipe, dir, pos);
                // 无论是否成功发出，都关闭本地这个会被禁用的敌人/绕过权威的弹体；成功时已有预测弹道接管表现
                p.gameObject.SetActive(false);
                _skillProjectileWatch.RemoveAt(i);
                if (sent)
                {
                    _skillProjectilesForwarded++;
                    if (_skillProjectilesForwarded <= 8)
                    {
                        LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] skill projectile forwarded tag=" + e.Tag + " prefab=" + e.PrefabName
                            + " dmg=" + dmg.ToString("F1") + " speed=" + v.magnitude.ToString("F1") + " kb=" + kbf.ToString("F1")
                            + " bounce=" + p.bounce + " pierce=" + p.piercing);
                    }
                }
            }
        }

        // 不带“必须是本地枪械 owner”检查的开火请求：用于房客技能直接生成的池化弹体（owner 可能为空或召唤物自身）
        public bool TrySendClientSkillFire(ProjectileRecipe recipe, Vector2 direction, Vector3 position)
        {
            return TrySendClientFireInternal(recipe, direction, position, 1f, false, false);
        }

        // 客户端 WeaponSummon 近身命中桥：FindObjectsOfType 只取激活的本地召唤武器（代理体已剥离脚本，不会混入）
        private void UpdateClientSkillSummons(float now)
        {
            if (now < _nextSkillSummonScanAt) return;
            _nextSkillSummonScanAt = now + 0.05f;
            if (IsLocalClientDowned || _enemyPuppets.Count == 0) return;
            WeaponSummon[] summons = FindObjectsOfType<WeaponSummon>();
            if (summons == null || summons.Length == 0) return;
            if (_skillSummonHitCooldown.Count > 256) _skillSummonHitCooldown.Clear();
            for (int i = 0; i < summons.Length; i++)
            {
                WeaponSummon ws = summons[i];
                if (ws == null || !ws.isActiveAndEnabled || !ws.gameObject.activeInHierarchy) continue;
                if (ws.GetComponentInParent<CoopProxyAvatar>() != null) continue;
                int dmg = 1;
                try { dmg = Mathf.Max(1, Mathf.FloorToInt(ws.summonDamageMod.Modify(ws.baseDamage))); } catch { }
                float reach = 0.35f;
                Collider2D col = ws.GetComponent<Collider2D>();
                if (col != null) reach = Mathf.Max(0.2f, Mathf.Max(col.bounds.extents.x, col.bounds.extents.y));
                Vector2 sp = ws.transform.position;
                NetPuppet best = null;
                int bestId = 0;
                float bestSqr = float.MaxValue;
                foreach (KeyValuePair<int, NetPuppet> kv in _enemyPuppets)
                {
                    NetPuppet p = kv.Value;
                    if (p == null || !p.gameObject.activeInHierarchy) continue;
                    float r = reach + p.TargetRadius + 0.1f;
                    Vector2 pp = p.transform.position;
                    float d = (pp - sp).sqrMagnitude;
                    if (d > r * r || d >= bestSqr) continue;
                    bestSqr = d;
                    best = p;
                    bestId = kv.Key;
                }
                if (best == null) continue;
                long key = ((long)ws.GetInstanceID() << 32) ^ (uint)bestId;
                float last;
                if (_skillSummonHitCooldown.TryGetValue(key, out last) && now - last < 0.35f) continue;
                _skillSummonHitCooldown[key] = now;
                float kbf = 0f;
                Knockback kb = ws.GetComponent<Knockback>();
                if (kb != null) kbf = kb.knockbackForce;
                Vector2 kbDir = Vector2.zero;
                MoveComponent2D smc = ws.GetComponent<MoveComponent2D>();
                if (smc != null) kbDir = smc.vectorLastFrame;
                Vector2 targetPos = best.transform.position;
                if (kbDir.sqrMagnitude < 0.0001f) kbDir = targetPos - sp;
                try
                {
                    using (MemoryStream ms = new MemoryStream(28))
                    using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                    {
                        w.Write(bestId);
                        w.Write(targetPos.x); w.Write(targetPos.y);
                        w.Write(dmg);
                        w.Write(kbf);
                        w.Write(kbDir.x); w.Write(kbDir.y);
                        SendToHostReliable(MsgType.SkillHit, ms.ToArray());
                    }
                    _skillSummonHitsSent++;
                    if (_skillSummonHitsSent <= 8)
                        LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] skill summon hit -> netId=" + bestId + " dmg=" + dmg + " kb=" + kbf.ToString("F1") + " summon=" + ws.name);
                }
                catch { }
                break; // 每 0.05 秒最多上报一个召唤物命中，避免批量 FindObjects 后同帧刷屏
            }
        }

        // 主机处理 WeaponSummon 命中上报：优先按 netId 精确找敌人，找不到再按上报位置就近兜底
        private void HandleSkillHit(byte[] payload, IPEndPoint from)
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Active) return;
            LobbyMember m = FindMemberByEndPoint(from);
            if (m == null || m.IsHost || !m.InBattleConnected || m.EndPoint == null || m.LifeState != CoopLifeState.Alive) return;
            int netId; Vector2 pos; int dmg; float kbf; Vector2 dir;
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    netId = r.ReadInt32();
                    pos = new Vector2(r.ReadSingle(), r.ReadSingle());
                    dmg = Mathf.Clamp(r.ReadInt32(), 1, 9999);
                    kbf = Mathf.Max(0f, r.ReadSingle());
                    dir = new Vector2(r.ReadSingle(), r.ReadSingle());
                }
            }
            catch { return; }
            AIController ctrl = AIController.SharedInstance;
            List<AIComponent> enemies = ctrl != null ? ctrl.enemies : null;
            if (enemies == null) return;
            AIComponent target = null;
            for (int i = 0; i < enemies.Count; i++)
            {
                AIComponent ai = enemies[i];
                if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                int hostNetId;
                if (_enemyNetIds.TryGetValue(ai.gameObject.GetInstanceID(), out hostNetId) && hostNetId == netId)
                {
                    target = ai;
                    break;
                }
            }
            if (target == null)
            {
                float bestSqr = 1.5f * 1.5f;
                for (int i = 0; i < enemies.Count; i++)
                {
                    AIComponent ai = enemies[i];
                    if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                    float d = ((Vector2)ai.transform.position - pos).sqrMagnitude;
                    if (d > bestSqr) continue;
                    bestSqr = d;
                    target = ai;
                }
            }
            if (target == null) return;
            Health h = target.GetComponent<Health>();
            if (h == null || h.isDead) return;
            h.TakeDamage(DamageType.Summon, dmg);
            if (kbf > 0f && dir.sqrMagnitude > 0.0001f)
            {
                MoveComponent2D mc = target.GetComponentInParent<MoveComponent2D>();
                if (mc != null && !mc.knockbackImmune) mc.vector = dir.normalized * kbf;
            }
            _skillSummonHitsApplied++;
            if (_skillSummonHitsApplied <= 8)
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] skill summon hit applied from " + m.Name + " netId=" + netId + " dmg=" + dmg);
        }

        // ---------------- 主机处理客户端技能伤害场 ----------------

        private void HandleSkillField(byte[] payload, IPEndPoint from, float now)
        {
            if (payload == null || payload.Length == 0 || payload.Length > 4096) return;
            LobbyMember m = FindMemberByEndPoint(from);
            if (m == null || m.IsHost) return;
            if (!m.InBattleConnected || m.EndPoint == null) return;
            _skillFieldSeenScratch.Clear();
            _vacuumSeenScratch.Clear();
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    int count = Mathf.Clamp(r.ReadInt32(), 0, 64);
                    for (int i = 0; i < count; i++)
                    {
                        int fieldId = r.ReadInt32();
                        float cx = r.ReadSingle();
                        float cy = r.ReadSingle();
                        float radius = Mathf.Clamp(r.ReadSingle(), 0.02f, 30f);
                        int damage = Mathf.Clamp(r.ReadInt32(), 1, 999);
                        long key = ((long)m.PlayerId << 32) ^ (uint)fieldId;
                        SkillFieldEntry e;
                        if (!_hostSkillFields.TryGetValue(key, out e))
                        {
                            e = new SkillFieldEntry { Member = m };
                            _hostSkillFields[key] = e;
                        }
                        e.Member = m;
                        e.Center = new Vector2(cx, cy);
                        e.Radius = radius;
                        e.Damage = damage;
                        e.LastSeenAt = now;
                        _skillFieldSeenScratch.Add(key);
                    }
                    // 0.4.5 / 协议 v7：读取续在后面的 Vacuum 吸引场段
                    int vacCount = Mathf.Clamp(r.ReadInt32(), 0, 32);
                    for (int i = 0; i < vacCount; i++)
                    {
                        int vacId = r.ReadInt32();
                        float cx = r.ReadSingle();
                        float cy = r.ReadSingle();
                        float radius = Mathf.Clamp(r.ReadSingle(), 0.05f, 30f);
                        float strength = Mathf.Clamp(r.ReadSingle(), 0f, 200f);
                        float endStun = Mathf.Clamp(r.ReadSingle(), 0f, 20f);
                        long key = ((long)m.PlayerId << 32) ^ (uint)vacId;
                        VacuumFieldEntry ve;
                        if (!_hostVacuums.TryGetValue(key, out ve))
                        {
                            ve = new VacuumFieldEntry { Member = m };
                            _hostVacuums[key] = ve;
                        }
                        ve.Member = m;
                        ve.Center = new Vector2(cx, cy);
                        ve.Radius = radius;
                        ve.Strength = strength;
                        ve.EndStunRadius = endStun;
                        ve.LastSeenAt = now;
                        _vacuumSeenScratch.Add(key);
                    }
                }
                // 同一次上报里没出现的旧 fieldId 立即移除（技能结束/召唤物消失时不用等超时）
                if (_hostSkillFields.Count > 0)
                {
                    _skillFieldKeyScratch.Clear();
                    foreach (KeyValuePair<long, SkillFieldEntry> kv in _hostSkillFields)
                    {
                        if (kv.Value != null && kv.Value.Member == m && !_skillFieldSeenScratch.Contains(kv.Key))
                            _skillFieldKeyScratch.Add(kv.Key);
                    }
                    for (int i = 0; i < _skillFieldKeyScratch.Count; i++) _hostSkillFields.Remove(_skillFieldKeyScratch[i]);
                }
                // 0.4.5：消失的 Vacuum 吸引场按原版 SpawnPrefabFromObjectPool(PF_BlackHoleStun) 的碰撞半径触发一次收尾眩晕
                if (_hostVacuums.Count > 0)
                {
                    _vacuumKeyScratch.Clear();
                    foreach (KeyValuePair<long, VacuumFieldEntry> kv in _hostVacuums)
                    {
                        if (kv.Value != null && kv.Value.Member == m && !_vacuumSeenScratch.Contains(kv.Key))
                            _vacuumKeyScratch.Add(kv.Key);
                    }
                    for (int i = 0; i < _vacuumKeyScratch.Count; i++)
                    {
                        VacuumFieldEntry ve;
                        if (_hostVacuums.TryGetValue(_vacuumKeyScratch[i], out ve)) ApplyVacuumEndStun(ve);
                        _hostVacuums.Remove(_vacuumKeyScratch[i]);
                    }
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 解析技能伤害场失败: " + ex.Message);
            }
        }

        // 0.4.5：Vacuum 结束眩晕——按原版 PF_BlackHoleStun（Knockback 力度 0 + CircleCollider2D）把范围内敌人的移动向量清零
        private void ApplyVacuumEndStun(VacuumFieldEntry e)
        {
            if (e == null || e.EndStunRadius <= 0f) return;
            AIController aiController = AIController.SharedInstance;
            List<AIComponent> enemies = aiController != null ? aiController.enemies : null;
            if (enemies == null) return;
            float rSqr = e.EndStunRadius * e.EndStunRadius;
            int hit = 0;
            for (int i = 0; i < enemies.Count; i++)
            {
                AIComponent ai = enemies[i];
                if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                Vector2 ep = ai.transform.position;
                if ((ep - e.Center).sqrMagnitude > rSqr) continue;
                MoveComponent2D mc = ai.GetComponentInParent<MoveComponent2D>();
                if (mc == null || mc.knockbackImmune) continue;
                mc.vector = Vector2.zero;
                hit++;
            }
            if (hit > 0 && _vacuumStunLogs < 6)
            {
                _vacuumStunLogs++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] vacuum end stun applied from " + (e.Member != null ? e.Member.Name : "?")
                    + " radius=" + e.EndStunRadius.ToString("F1") + " enemies=" + hit);
            }
        }

        private void UpdateHostSkillFields(float now)
        {
            if (_hostSkillFields.Count == 0 && _hostVacuums.Count == 0) return;
            AIController aiController = AIController.SharedInstance;
            List<AIComponent> enemies = aiController != null ? aiController.enemies : null;
            float dt = Time.deltaTime;

            _skillFieldKeyScratch.Clear();
            foreach (KeyValuePair<long, SkillFieldEntry> kv in _hostSkillFields)
            {
                SkillFieldEntry e = kv.Value;
                bool stale = e == null || e.Member == null || now - e.LastSeenAt > 0.4f
                    || e.Member.EndPoint == null || !e.Member.InBattleConnected
                    || e.Member.LifeState != CoopLifeState.Alive;
                if (stale) { _skillFieldKeyScratch.Add(kv.Key); continue; }

                _skillFieldInsideScratch.Clear();
                if (enemies != null)
                {
                    float r = e.Radius + 0.35f;
                    float rSqr = r * r;
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        AIComponent ai = enemies[i];
                        if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                        Vector2 ep = ai.transform.position;
                        if ((ep - e.Center).sqrMagnitude > rSqr) continue;
                        int id = ai.GetInstanceID();
                        _skillFieldInsideScratch.Add(id);
                        if (!e.Inside.Add(id)) continue; // 已经处于场内，只模拟 OnTriggerEnter 的一次伤害
                        Health h = ai.GetComponent<Health>();
                        if (h == null || h.isDead) continue;
                        h.HPChange(-e.Damage);
                        _skillFieldHitsApplied++;
                        if (_skillFieldHitsApplied <= 8)
                            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] skill field hit applied from " + (e.Member != null ? e.Member.Name : "?") + " enemy=" + id + " dmg=" + e.Damage);
                    }
                }
                // 离开伤害场的敌人从“已在场内”表移除，下次再进来会重新触发一次
                if (e.Inside.Count > 0)
                {
                    _skillFieldRemoveScratch.Clear();
                    foreach (int id in e.Inside)
                    {
                        if (!_skillFieldInsideScratch.Contains(id)) _skillFieldRemoveScratch.Add(id);
                    }
                    for (int i = 0; i < _skillFieldRemoveScratch.Count; i++) e.Inside.Remove(_skillFieldRemoveScratch[i]);
                }
            }
            for (int i = 0; i < _skillFieldKeyScratch.Count; i++) _hostSkillFields.Remove(_skillFieldKeyScratch[i]);

            // 0.4.5：Vacuum 吸引场逐帧模拟——与 flanne.Vacuum.Update 同公式：vector += 指向中心单位向量 * strength * dt
            if (_hostVacuums.Count > 0)
            {
                _vacuumKeyScratch.Clear();
                foreach (KeyValuePair<long, VacuumFieldEntry> kv in _hostVacuums)
                {
                    VacuumFieldEntry ve = kv.Value;
                    bool stale = ve == null || ve.Member == null || now - ve.LastSeenAt > 0.4f
                        || ve.Member.EndPoint == null || !ve.Member.InBattleConnected
                        || ve.Member.LifeState != CoopLifeState.Alive;
                    if (stale)
                    {
                        ApplyVacuumEndStun(ve);
                        _vacuumKeyScratch.Add(kv.Key);
                        continue;
                    }
                    if (enemies == null || ve.Strength <= 0f) continue;
                    float vr = ve.Radius + 0.35f;
                    float vrSqr = vr * vr;
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        AIComponent ai = enemies[i];
                        if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                        Vector2 ep = ai.transform.position;
                        Vector2 toCenter = ve.Center - ep;
                        if (toCenter.sqrMagnitude > vrSqr || toCenter.sqrMagnitude < 0.0001f) continue;
                        MoveComponent2D mc = ai.GetComponentInParent<MoveComponent2D>();
                        if (mc == null || mc.knockbackImmune) continue;
                        mc.vector += toCenter.normalized * ve.Strength * dt;
                        if (_vacuumPullLogs < 6)
                        {
                            _vacuumPullLogs++;
                            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] vacuum pull applied from " + (ve.Member != null ? ve.Member.Name : "?")
                                + " enemy=" + ai.GetInstanceID() + " strength=" + ve.Strength.ToString("F1") + " radius=" + ve.Radius.ToString("F1"));
                        }
                    }
                }
                for (int i = 0; i < _vacuumKeyScratch.Count; i++) _hostVacuums.Remove(_vacuumKeyScratch[i]);
            }
        }

        // ---------------- 击退 ----------------

        // 主机代理体受击盒调用：把怪物击退方向/力度发给对应房客，由房客本地移动自己的角色
        internal void SendKnockbackToMember(CoopProxyAvatar avatar, Vector2 direction, float force)
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Active) return;
            if (avatar == null || direction.sqrMagnitude < 0.0001f) return;
            LobbyMember m = FindMemberByAvatar(avatar);
            if (m == null || m.IsHost || m.EndPoint == null || !m.InBattleConnected) return;
            if (m.LifeState != CoopLifeState.Alive) return;
            if (force <= 0f) force = LanCoopPlugin.EnemyKnockbackForce;
            if (force <= 0f) return;
            Vector2 n = direction.normalized;
            try
            {
                using (MemoryStream ms = new MemoryStream(16))
                using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(n.x); w.Write(n.y); w.Write(force);
                    _peer?.SendReliable(m.EndPoint, MsgType.Knockback, ms.ToArray());
                }
                _knockbacksSent++;
                if (_knockbacksSent <= 8)
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] knockback -> " + m.Name + " force=" + force.ToString("F1"));
            }
            catch { }
        }

        private void HandleKnockback(byte[] payload)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            if (payload == null || payload.Length < 12) return;
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null || IsLocalClientDowned) return;
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms))
                {
                    Vector2 dir = new Vector2(r.ReadSingle(), r.ReadSingle());
                    float force = r.ReadSingle();
                    CoopLocalKnockback kb = p.GetComponent<CoopLocalKnockback>();
                    if (kb == null) kb = p.gameObject.AddComponent<CoopLocalKnockback>();
                    kb.Push(dir, force);
                    _knockbacksApplied++;
                    if (_knockbacksApplied <= 8)
                        LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] knockback applied force=" + force.ToString("F1"));
                }
            }
            catch { }
        }

        // ---------------- 暂停菜单“放弃”接管 ----------------

        // Harmony Prefix PauseState.OnGiveUp 调用：返回 true 表示已接管，跳过原版 AutoKill/状态切换。
        // 房主放弃 = 结束整局（按失败结算，不播主机死亡动画）；
        // 房客放弃 = 主动退出对局（发送 Goodbye，主机转为离线尸体并保存退出前状态），客户端直接回选枪界面。
        public bool TryHandlePauseGiveUp()
        {
            if (_role == CoopRole.Host && _phase == CoopPhase.Active)
            {
                ForceLocalUnpauseForGiveUp();
                FailBattle("房主放弃");
                return true;
            }
            if (_role == CoopRole.Client && _phase == CoopPhase.Active)
            {
                // 放弃前先刷新本地构筑缓存（等级/经验/词条），保证主机转离线尸体后重新加入能原样恢复
                CacheClientBuildIfNeeded();
                ForceLocalUnpauseForGiveUp();
                StopSessionInternal("放弃对局", true);
                CoopLobbyUi.RequestGunSelectOnTitle();
                TransitionToTitleForGunSelect();
                return true;
            }
            return false;
        }

        private static void ForceLocalUnpauseForGiveUp()
        {
            PauseController pc = PauseController.SharedInstance;
            if (pc == null) return;
            CoopPause.LocalPaused = false;
            CoopPause.PeerPaused = false;
            CoopPause.ApplyingRemote = true;
            try
            {
                if (PauseController.isPaused) pc.UnPause();
            }
            catch { }
            finally
            {
                CoopPause.ApplyingRemote = false;
            }
        }

        // ---------------- 队友出屏标记数据 ----------------

        public bool IsBattleMarkersActive
        {
            get
            {
                if (!(IsHostActive || IsClientActive)) return false;
                return SceneManager.GetActiveScene().name == "Battle";
            }
        }

        public void CollectTeammateMarkers(List<TeammateMarkerInfo> list)
        {
            if (list == null) return;
            if (_role == CoopRole.Host && _phase == CoopPhase.Active)
            {
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m == null || m.IsHost) continue;
                    if (!m.InBattleConnected || m.EndPoint == null || m.LifeState == CoopLifeState.Offline) continue;
                    if (m.Avatar == null) continue;
                    list.Add(new TeammateMarkerInfo
                    {
                        PlayerId = m.PlayerId,
                        WorldPos = m.Avatar.transform.position,
                        Name = m.Name ?? "",
                        CharName = m.CharName ?? "",
                        LifeState = m.LifeState,
                    });
                }
            }
            else if (_role == CoopRole.Client && _phase == CoopPhase.Active)
            {
                for (int i = 0; i < _parsedSnapshotPlayers.Count; i++)
                {
                    SnapshotPlayer sp = _parsedSnapshotPlayers[i];
                    if (sp == null || sp.PlayerId == LocalPlayerId) continue;
                    if (sp.LifeState == CoopLifeState.Offline) continue;
                    Vector3 pos = sp.Pos;
                    CoopProxyAvatar av;
                    if (_clientAvatars.TryGetValue(sp.PlayerId, out av) && av != null)
                        pos = av.transform.position;
                    list.Add(new TeammateMarkerInfo
                    {
                        PlayerId = sp.PlayerId,
                        WorldPos = pos,
                        Name = sp.Name ?? "",
                        CharName = sp.CharName ?? "",
                        LifeState = sp.LifeState,
                    });
                }
            }
        }
    }
}
