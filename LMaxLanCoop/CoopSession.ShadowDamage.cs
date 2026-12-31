using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using flanne;
using UnityEngine;

namespace LMaxLanCoop
{
    /// <summary>
    /// 0.5.0（协议 v8）：房客影子受击体 + 统一伤害意图通道（partial）。
    /// 设计目标（非特判、根源收束）：
    /// - 房客端敌人木偶保留模板自己的 Health + 真实受击碰撞体（Trigger + 冻结的 Dynamic 刚体），成为“影子受击体”；
    /// - 任何房客本地模组逻辑（原版技能、LMaxWeapons 的 M.A.D.M.A.N. 等绕过 ProjectileFactory 的武器、HarmfulOnContact 等）
    ///   命中木偶时，都会自然走到原版 Health.TakeDamage / HPChange / AutoKill —— 这里用 Harmony 前缀统一拦截；
    /// - 拦截时在客户端按原版公式套用房客自己的词条/Buff 修正算出最终数值，按目标+类型合并后经 ShadowDamage 发回主机；
    /// - 主机在自己的真实敌人 Health 上按原版语义精确扣血并派发死亡/击杀/受击通知，木偶自身不扣血、不死亡；
    /// - 这样不需要知道任何具体枪/技能的名字，也不需要让主机替房客重跑本地模组逻辑。
    /// 0.6.0（协议 v9）：在此基础上由 CoopSession.ShadowState.cs 补充敌人 HP/冻结快照镜像、主机命中/死亡事件反馈与冻结/击退意图；
    /// 本文件自身仍只负责 Health 三条伤害入口的拦截与主机侧应用。
    /// </summary>
    internal sealed partial class CoopSession
    {
        // ShadowDamage 包里的伤害语义类型；与协议中的字节一一对应
        private const byte ShadowKindTakeDamage = 0;
        private const byte ShadowKindHPChange = 1;
        private const byte ShadowKindAutoKill = 2;
        // 每条 ShadowDamage 记录定长：int netId + byte kind + byte type + int amount = 10 字节
        private const int ShadowDamageEntrySize = 10;
        // 单个 ShadowDamage 包最多携带的条目数（避免 UDP 可靠分片过碎）
        private const int ShadowDamageMaxEntriesPerPacket = 80;

        // 客户端待发送的合并伤害表：key = netId/kind/damageType，value = 合并后的数值（TakeDamage 为正伤害，HPChange 为带符号变化量，AutoKill 忽略数值）
        private readonly Dictionary<long, int> _pendingShadowDamage = new Dictionary<long, int>();
        private float _nextShadowDamageFlushAt;

        // 反射缓存的 Health.HP 私有 setter：主机侧精确写血，绕过私有限定且避免每次查找
        private static PropertyInfo s_healthHpProperty;
        private static MethodInfo s_healthHpSetMethod;

        // 统计与限流日志计数（每局清零）
        private int _shadowDamageInterceptedEntries;
        private int _shadowDamageSentEntries;
        private int _shadowDamageAppliedEntries;
        private int _shadowDamageRejectedEntries;
        private int _shadowDamageInterceptLogs;
        private int _shadowDamageFlushLogs;
        private int _shadowDamageApplyLogs;
        private int _shadowDamageRejectLogs;

        private void ResetShadowDamageRuntime()
        {
            _pendingShadowDamage.Clear();
            _nextShadowDamageFlushAt = 0f;
            _shadowDamageInterceptedEntries = 0;
            _shadowDamageSentEntries = 0;
            _shadowDamageAppliedEntries = 0;
            _shadowDamageRejectedEntries = 0;
            _shadowDamageInterceptLogs = 0;
            _shadowDamageFlushLogs = 0;
            _shadowDamageApplyLogs = 0;
            _shadowDamageRejectLogs = 0;
            // 0.6.0：同时清空影子状态镜像/事件反馈/冻结击退意图的运行时缓存
            ResetShadowStateRuntime();
        }

        // 仅当 Health 属于当前客户端世界里仍存活、已绑定主机 netId 的敌方木偶时才拦截；
        // 本地玩家/代理体/真敌人/已回收木偶一律不碰，原版流程照常执行。
        private NetPuppet GetLiveClientEnemyPuppet(Health health, out int netId)
        {
            netId = 0;
            if (health == null) return null;
            NetPuppet p = health.GetComponentInParent<NetPuppet>();
            if (p == null || p.IsBullet || p.EnemyNetId <= 0) return null;
            NetPuppet live;
            if (!_enemyPuppets.TryGetValue(p.EnemyNetId, out live) || live != p) return null;
            if (!p.gameObject.activeInHierarchy) return null;
            netId = p.EnemyNetId;
            return p;
        }

        // 被 Harmony Health.TakeDamage Prefix 调用；返回 true 表示本次调用已被影子通道接管（原版方法不再执行）。
        internal bool TryInterceptClientShadowTakeDamage(Health health, DamageType damageType, int damage, float finalMultiplier)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return false;
            int netId;
            NetPuppet puppet = GetLiveClientEnemyPuppet(health, out netId);
            if (puppet == null) return false;

            // 精确复刻原版 Health.TakeDamage 的前置分支顺序（HP<=0 / damage<0 / 无敌），但全部落在影子木偶上、不修改木偶 HP。
            if (health.HP <= 0) return true;
            if (damage < 0) return true;
            if (health.isInvincible != null && health.isInvincible.value)
            {
                if (health.onDamagePrevented != null) health.onDamagePrevented.Invoke();
                return true;
            }
            try
            {
                int value = damage.NotifyModifiers("Health.Tweak" + damageType + "Damage", health);
                value = value.NotifyModifiers(Health.TweakDamageEvent, health);
                value = Mathf.FloorToInt((float)value * finalMultiplier);
                if (value <= 0) return true;
                QueueShadowDamage(netId, ShadowKindTakeDamage, (byte)damageType, value);
                _shadowDamageInterceptedEntries++;
                if (_shadowDamageInterceptLogs < 8)
                {
                    _shadowDamageInterceptLogs++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowDamage] intercept TakeDamage netId=" + netId + " type=" + damageType
                        + " raw=" + damage + " final=" + value + " mul=" + finalMultiplier.ToString("F2"));
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][ShadowDamage] intercept TakeDamage 失败: " + ex.Message);
            }
            return true;
        }

        // 被 Harmony Health.HPChange Prefix 调用；返回 true 表示本次调用已被影子通道接管。
        internal bool TryInterceptClientShadowHPChange(Health health, int change)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return false;
            int netId;
            NetPuppet puppet = GetLiveClientEnemyPuppet(health, out netId);
            if (puppet == null) return false;

            if (health.HP <= 0) return true;
            if (health.isInvincible != null && health.isInvincible.value && change < 0)
            {
                if (health.onDamagePrevented != null) health.onDamagePrevented.Invoke();
                return true;
            }
            try
            {
                int num = change.NotifyModifiers(Health.TweakDamageEvent, health);
                if (num == 0) return true;
                QueueShadowDamage(netId, ShadowKindHPChange, (byte)DamageType.None, num);
                _shadowDamageInterceptedEntries++;
                if (_shadowDamageInterceptLogs < 8)
                {
                    _shadowDamageInterceptLogs++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowDamage] intercept HPChange netId=" + netId + " raw=" + change + " final=" + num);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][ShadowDamage] intercept HPChange 失败: " + ex.Message);
            }
            return true;
        }

        // 被 Harmony Health.AutoKill Prefix 调用；返回 true 表示本次调用已被影子通道接管。
        internal bool TryInterceptClientShadowAutoKill(Health health, bool notify)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return false;
            int netId;
            NetPuppet puppet = GetLiveClientEnemyPuppet(health, out netId);
            if (puppet == null) return false;

            if (health.HP <= 0) return true;
            QueueShadowDamage(netId, ShadowKindAutoKill, (byte)DamageType.None, 1);
            _shadowDamageInterceptedEntries++;
            if (_shadowDamageInterceptLogs < 8)
            {
                _shadowDamageInterceptLogs++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowDamage] intercept AutoKill netId=" + netId + " notify=" + notify);
            }
            return true;
        }

        // 将一次本地拦截的伤害合并进待发送表；同目标、同语义、同伤害类型的多次命中在节流窗口内叠加
        private void QueueShadowDamage(int netId, byte kind, byte damageType, int amount)
        {
            if (netId <= 0) return;
            long key = ((long)(uint)netId << 16) | ((long)kind << 8) | damageType;
            int existing;
            if (_pendingShadowDamage.TryGetValue(key, out existing))
            {
                long sum = (long)existing + amount;
                _pendingShadowDamage[key] = (int)Math.Max(-999999L, Math.Min(999999L, sum));
            }
            else
            {
                _pendingShadowDamage[key] = Math.Max(-999999, Math.Min(999999, amount));
            }
        }

        // 每帧由 UpdateActive 调用：按配置的节流间隔把合并后的伤害意图发给主机（可靠通道，避免关键击杀丢包）
        private void UpdateClientShadowDamage(float now)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            if (_pendingShadowDamage.Count == 0) return;
            if (now < _nextShadowDamageFlushAt) return;
            _nextShadowDamageFlushAt = now + Mathf.Max(0.01f, LanCoopPlugin.ShadowDamageSendInterval);

            // 先整体快照再清空，发送过程中新拦截到的伤害进入下一批，不阻塞也不丢失
            List<KeyValuePair<long, int>> batch = new List<KeyValuePair<long, int>>(_pendingShadowDamage);
            _pendingShadowDamage.Clear();
            int offset = 0;
            while (offset < batch.Count)
            {
                int count = Mathf.Min(ShadowDamageMaxEntriesPerPacket, batch.Count - offset);
                try
                {
                    using (MemoryStream ms = new MemoryStream(1 + count * ShadowDamageEntrySize))
                    using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                    {
                        w.Write((byte)count);
                        for (int i = 0; i < count; i++)
                        {
                            KeyValuePair<long, int> kv = batch[offset + i];
                            long key = kv.Key;
                            int netId = (int)(uint)(key >> 16);
                            byte kind = (byte)((key >> 8) & 0xFF);
                            byte damageType = (byte)(key & 0xFF);
                            int amount = Mathf.Clamp(kv.Value, -999999, 999999);
                            w.Write(netId);
                            w.Write(kind);
                            w.Write(damageType);
                            w.Write(amount);
                            _shadowDamageSentEntries++;
                        }
                        SendToHostReliable(MsgType.ShadowDamage, ms.ToArray());
                    }
                    offset += count;
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][ShadowDamage] 发送失败: " + ex.Message);
                    break;
                }
            }
            if (_shadowDamageFlushLogs < 10)
            {
                _shadowDamageFlushLogs++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowDamage] sent entries=" + batch.Count + " pendingLeft=" + _pendingShadowDamage.Count
                    + " totalSent=" + _shadowDamageSentEntries);
            }
        }

        // ---------------- 主机侧：权威应用影子伤害 ----------------

        // 主机处理客户端的 ShadowDamage 意图包
        private void HandleShadowDamage(byte[] payload, IPEndPoint from)
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Active) return;
            if (payload == null || payload.Length < 1) return;
            LobbyMember m = FindMemberByEndPoint(from);
            if (m == null || m.IsHost || !m.InBattleConnected || m.EndPoint == null) return;
            if (m.LifeState == CoopLifeState.Offline) return;
            int count = payload[0];
            if (count <= 0 || count > ShadowDamageMaxEntriesPerPacket) return;
            if (payload.Length < 1 + count * ShadowDamageEntrySize) return;
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    r.ReadByte(); // count 已在上面校验
                    for (int i = 0; i < count; i++)
                    {
                        int netId = r.ReadInt32();
                        byte kind = r.ReadByte();
                        byte type = r.ReadByte();
                        int amount = r.ReadInt32();
                        ApplyShadowDamageToHostHealth(netId, kind, type, amount, m);
                    }
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][ShadowDamage] 解析失败: " + ex.Message);
            }
        }

        // 在主机真实敌人的 Health 上复刻原版语义扣血：
        // 客户端已按自己的词条/Buff 算好最终数值，这里不再跑主机端的 NotifyModifiers（主机没有房客的构筑，重跑只会用错修正）。
        private bool ApplyShadowDamageToHostHealth(int netId, byte kind, byte damageTypeByte, int amount, LobbyMember from)
        {
            AIComponent ai;
            if (!_hostEnemyByNetId.TryGetValue(netId, out ai) || ai == null || !ai.gameObject.activeInHierarchy)
            {
                RejectShadowDamage("enemy_missing", netId, kind, amount, from);
                return false;
            }
            Health h = ai.GetComponent<Health>();
            if (h == null) h = ai.GetComponentInChildren<Health>();
            if (h == null || h.HP <= 0)
            {
                RejectShadowDamage("health_dead", netId, kind, amount, from);
                return false;
            }
            try
            {
                if (kind == ShadowKindAutoKill)
                {
                    if (h.HP > 0)
                    {
                        int oldHP = h.HP;
                        h.AutoKill(true);
                        // 0.6.0：通知房客侧该敌人死亡（若原版 AutoKill 的 Harmony Postfix 已广播，这里会被防重跳过）
                        OnHostShadowDamageApplied(netId, ai, h, oldHP, ShadowDeathKindAutoKillNotify, DamageType.None, 1);
                        _shadowDamageAppliedEntries++;
                        LogShadowDamageApplied(netId, kind, DamageType.None, amount, from, oldHP, h.HP);
                    }
                    return true;
                }
                if (kind == ShadowKindTakeDamage)
                {
                    if (amount <= 0) return true;
                    if (h.isInvincible != null && h.isInvincible.value)
                    {
                        if (h.onDamagePrevented != null) h.onDamagePrevented.Invoke();
                        RejectShadowDamage("invincible", netId, kind, amount, from);
                        return false;
                    }
                    DamageType dmgType = (DamageType)damageTypeByte;
                    int oldHP = h.HP;
                    int newHP = Mathf.Clamp(oldHP - amount, 0, h.maxHP);
                    if (!SetHealthHp(h, newHP))
                    {
                        RejectShadowDamage("hp_setter_missing", netId, kind, amount, from);
                        return false;
                    }
                    if (oldHP != 0 && newHP == 0)
                    {
                        if (h.onDeath != null) h.onDeath.Invoke();
                        h.PostNotification("Health." + dmgType + "DamageKill", null);
                        h.PostNotification(Health.DeathEvent, null);
                    }
                    h.PostNotification(Health.TookDamageEvent, amount);
                    if (h.onHealthChange != null) h.onHealthChange.Invoke(newHP);
                    if (h.onHurt != null) h.onHurt.Invoke(amount);
                    // 0.6.0：记录最近伤害类型并广播击杀（同时供快照 HP 变化与房客本地击杀事件被动使用）
                    OnHostShadowDamageApplied(netId, ai, h, oldHP, ShadowDeathKindTakeDamage, dmgType, amount);
                    _shadowDamageAppliedEntries++;
                    LogShadowDamageApplied(netId, kind, dmgType, amount, from, oldHP, newHP);
                    return true;
                }
                if (kind == ShadowKindHPChange)
                {
                    if (amount == 0) return true;
                    if (h.isInvincible != null && h.isInvincible.value && amount < 0)
                    {
                        if (h.onDamagePrevented != null) h.onDamagePrevented.Invoke();
                        RejectShadowDamage("invincible", netId, kind, amount, from);
                        return false;
                    }
                    int oldHP = h.HP;
                    int newHP = Mathf.Clamp(oldHP + amount, 0, h.maxHP);
                    if (!SetHealthHp(h, newHP))
                    {
                        RejectShadowDamage("hp_setter_missing", netId, kind, amount, from);
                        return false;
                    }
                    if (h.onHealthChange != null) h.onHealthChange.Invoke(newHP);
                    if (amount < 0)
                    {
                        if (h.onHurt != null) h.onHurt.Invoke(amount);
                    }
                    else if (amount > 0)
                    {
                        if (h.onHeal != null) h.onHeal.Invoke(amount);
                    }
                    if (oldHP != 0 && newHP == 0)
                    {
                        if (h.onDeath != null) h.onDeath.Invoke();
                        h.PostNotification(Health.DeathEvent, null);
                    }
                    // 0.6.0：HPChange 作为无伤害类型来源，记录 None 并按普通死亡广播
                    OnHostShadowDamageApplied(netId, ai, h, oldHP, ShadowDeathKindHPChange, DamageType.None, Mathf.Abs(amount));
                    _shadowDamageAppliedEntries++;
                    LogShadowDamageApplied(netId, kind, DamageType.None, amount, from, oldHP, newHP);
                    return true;
                }
                RejectShadowDamage("unknown_kind", netId, kind, amount, from);
                return false;
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][ShadowDamage] 应用失败 netId=" + netId + " kind=" + kind + ": " + ex.Message);
                return false;
            }
        }

        // 反射写入 Health.HP 的私有 setter（原版属性只有 private set）
        private static bool SetHealthHp(Health h, int newHp)
        {
            if (h == null) return false;
            if (s_healthHpProperty == null)
            {
                s_healthHpProperty = typeof(Health).GetProperty("HP", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (s_healthHpProperty != null) s_healthHpSetMethod = s_healthHpProperty.GetSetMethod(true);
            }
            if (s_healthHpSetMethod == null) return false;
            s_healthHpSetMethod.Invoke(h, new object[] { newHp });
            return true;
        }

        private void LogShadowDamageApplied(int netId, byte kind, DamageType dmgType, int amount, LobbyMember from, int oldHP, int newHP)
        {
            if (_shadowDamageApplyLogs >= 16) return;
            _shadowDamageApplyLogs++;
            string hpText = oldHP >= 0 ? (oldHP + "->" + newHP) : ("->" + newHP);
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowDamage] applied from=" + (from != null ? from.Name : "?") + " netId=" + netId
                + " kind=" + kind + " type=" + dmgType + " amount=" + amount + " hp=" + hpText
                + " totalApplied=" + _shadowDamageAppliedEntries);
        }

        private void RejectShadowDamage(string reason, int netId, byte kind, int amount, LobbyMember from)
        {
            _shadowDamageRejectedEntries++;
            if (_shadowDamageRejectLogs >= 10) return;
            _shadowDamageRejectLogs++;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowDamage] rejected reason=" + reason + " from=" + (from != null ? from.Name : "?")
                + " netId=" + netId + " kind=" + kind + " amount=" + amount + " totalRejected=" + _shadowDamageRejectedEntries);
        }
    }
}
