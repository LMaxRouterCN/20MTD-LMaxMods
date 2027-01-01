using System;
using System.Collections;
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
    /// 0.6.0（协议 v9）建立、0.7.0（协议 v10）扩展的影子敌人“主机权威状态镜像 + 主机→房客事件反馈 + 房客→主机状态意图”（partial）。
    /// 设计目标（继续沿用非特判、统一通道的思路）：
    /// - 主机快照的敌人段用 motionFlags 第 1/2/3 位标记冻结/燃烧/诅咒，房客把影子状态镜像成主机权威值；
    ///   房客本地依赖“敌人当前血量/受伤/死亡”的被动（如 OnHPBelowPercentTrigger、OnKillTrigger、SummonOnEnemyDeath、
    ///   ReloadRateUpOnKill 等）因此能看到真实的血量变化与命中反馈；依赖目标冻结/燃烧/诅咒词条的判断也能一致；
    /// - 主机在真实敌人被击杀时（无论是主机自己的武器、状态伤害，还是房客影子伤害通道）通过 EnemyDeath 可靠包广播，
    ///   房客在对应木偶的 Health 上按原版事件顺序补发 onDeath / DamageKill / DeathEvent / TookDamageEvent；
    /// - 房客本地对影子木偶调用 FreezeSystem.Freeze / BurnSystem.Burn / CurseSystem.Curse 时，转为 ShadowStatus 意图
    ///   由主机记录或施加到真实敌人；写入 MoveComponent2D.vector 的击退转为 ShadowKnockback 意图，由主机权威推动。
    /// 已知边界：燃烧/诅咒的伤害计时仍由施加方的原版 BurnSystem/CurseSystem 本地协程驱动并经影子伤害通道送到主机，
    /// 主机只镜像状态标记供 IsBurning/IsCursed 判断，不重复跑一份伤害；击退依赖本地原版脚本能拿到影子木偶的
    /// MoveComponent2D 并写 vector，若某个模组直接改 Rigidbody 或依赖 OnCollisionEnter2D 的实体碰撞回调，则不在本桥覆盖范围内。
    /// </summary>
    internal sealed partial class CoopSession
    {
        // 主机 -> 房客 EnemyDeath 包里的“死法”字节，与原版 Health 三条入口一一对应
        private const byte ShadowDeathKindTakeDamage = 0;       // TakeDamage 击杀：发 onDeath + Health.<Type>DamageKill + DeathEvent + TookDamage
        private const byte ShadowDeathKindHPChange = 1;         // HPChange 击杀：发 onHealthChange + onDeath + DeathEvent
        private const byte ShadowDeathKindAutoKillNotify = 2;   // AutoKill(true)：发 onDeath + DeathEvent
        private const byte ShadowDeathKindAutoKillSilent = 3;   // AutoKill(false)：只发 onDeath
        // 客户端 -> 主机 ShadowStatus 包里的状态类型
        private const byte ShadowStatusKindFreeze = 1;
        private const byte ShadowStatusKindBurn = 2;            // 0.7.0：燃烧状态意图（主机只记录镜像标记，伤害仍走影子伤害通道）
        private const byte ShadowStatusKindCurse = 3;           // 0.7.0：诅咒状态意图（主机只记录镜像标记，伤害仍走影子伤害通道）

        // 主机侧：netId -> 最近伤害类型（供快照 HP 变化时房客侧知道受伤来源）、Health 实例 ID -> netId、已广播死亡防重
        private readonly Dictionary<int, byte> _hostEnemyLastDamageType = new Dictionary<int, byte>();
        private readonly Dictionary<int, int> _hostHealthToEnemyNetId = new Dictionary<int, int>();
        private readonly HashSet<int> _hostBroadcastDeathNetIds = new HashSet<int>();
        // 0.7.0：主机侧客户端施加的燃烧/诅咒镜像到期时间（Time.time + 剩余持续时间）；不重复跑伤害
        private readonly Dictionary<int, float> _hostClientBurnUntil = new Dictionary<int, float>();
        private readonly Dictionary<int, float> _hostClientCurseUntil = new Dictionary<int, float>();

        // 客户端侧：待发送的冻结/燃烧/诅咒/击退意图（按 netId 合并后按 ShadowDamageSendInterval 节流发送）
        private readonly Dictionary<int, float> _pendingShadowFreeze = new Dictionary<int, float>();
        private readonly Dictionary<int, float> _pendingShadowBurn = new Dictionary<int, float>();
        private readonly Dictionary<int, float> _pendingShadowCurse = new Dictionary<int, float>();
        private readonly Dictionary<int, Vector2> _pendingShadowKnockback = new Dictionary<int, Vector2>();
        // 客户端本地已发起冻结的到期时间：用于模仿原版 FreezeSystem 只在“新冻结”时发 InflictFreezeEvent
        private readonly Dictionary<int, float> _clientShadowFreezeLocalUntil = new Dictionary<int, float>();
        private float _nextShadowControlFlushAt;

        // 限流日志与统计
        private int _shadowStateInitLogs;
        private int _shadowDeathReplayLogs;
        private int _shadowDeathBroadcastLogs;
        private int _shadowStatusSentLogs;
        private int _shadowStatusAppliedLogs;
        private int _shadowKnockbackSentLogs;
        private int _shadowKnockbackAppliedLogs;
        private int _shadowStateErrorLogs;
        private int _shadowSnapshotLogs;
        private int _shadowDeathMessagesReplayed;
        private int _shadowFreezeMessagesSent;
        private int _shadowBurnMessagesSent;
        private int _shadowCurseMessagesSent;
        private int _shadowKnockbackMessagesSent;

        // 反射缓存
        private static FieldInfo s_freezeSystemDurationField;
        private static FieldInfo s_freezesTargetsField;
        private static FieldInfo s_freezeTargetTargetField;
        private static FieldInfo s_freezeTargetDurationField;
        private static bool s_freezeReflectionSearched;
        // 0.7.0：燃烧时长（baseBurnDuration 私有字段）与诅咒目标列表（_cursedTargets 私有字段）反射缓存
        private static FieldInfo s_burnSystemBaseDurationField;
        private static FieldInfo s_curseSystemCursedTargetsField;
        private static bool s_statusReflectionSearched;

        private void ResetShadowStateRuntime()
        {
            _hostEnemyLastDamageType.Clear();
            _hostHealthToEnemyNetId.Clear();
            _hostBroadcastDeathNetIds.Clear();
            _hostClientBurnUntil.Clear();
            _hostClientCurseUntil.Clear();
            _pendingShadowFreeze.Clear();
            _pendingShadowBurn.Clear();
            _pendingShadowCurse.Clear();
            _pendingShadowKnockback.Clear();
            _clientShadowFreezeLocalUntil.Clear();
            _nextShadowControlFlushAt = 0f;
            _shadowStateInitLogs = 0;
            _shadowDeathReplayLogs = 0;
            _shadowDeathBroadcastLogs = 0;
            _shadowStatusSentLogs = 0;
            _shadowStatusAppliedLogs = 0;
            _shadowKnockbackSentLogs = 0;
            _shadowKnockbackAppliedLogs = 0;
            _shadowStateErrorLogs = 0;
            _shadowSnapshotLogs = 0;
            _shadowDeathMessagesReplayed = 0;
            _shadowFreezeMessagesSent = 0;
            _shadowBurnMessagesSent = 0;
            _shadowCurseMessagesSent = 0;
            _shadowKnockbackMessagesSent = 0;
        }

        // ---------------- 主机侧：快照生命/冻结状态写入 ----------------

        private static Health GetHostEnemyHealth(AIComponent ai)
        {
            if (ai == null) return null;
            Health h = ai.GetComponent<Health>();
            if (h == null) h = ai.GetComponentInChildren<Health>();
            return h;
        }

        // 快照敌人循环在写完 motionFlags 后调用：追加 HP / maxHP / 最近伤害类型；
        // 同时维护 Health 实例 ID -> netId 映射，供命中/死亡 Postfix 快速定位敌人（敌人刚死亡被销毁也能靠缓存 netId 广播）。
        private void WriteSnapshotEnemyShadowState(BinaryWriter w, AIComponent ai, int netId)
        {
            Health h = GetHostEnemyHealth(ai);
            if (h != null)
            {
                _hostHealthToEnemyNetId[h.GetInstanceID()] = netId;
                // 池化敌人复用同一个 GameObject/netId：只要快照还看到它活着，就清掉上一轮死亡防重标记
                if (h.HP > 0) _hostBroadcastDeathNetIds.Remove(netId);
            }
            byte lastType = 0;
            if (netId > 0 && _hostEnemyLastDamageType.TryGetValue(netId, out byte savedType)) lastType = savedType;
            w.Write(h != null ? h.HP : 0);
            w.Write(h != null ? h.maxHP : 0);
            w.Write(lastType);
        }

        // ---------------- 主机侧：真实敌人受击/死亡跟踪 ----------------

        // 被 Harmony 主机跟踪 Postfix 与影子伤害应用逻辑调用：
        // 记录最近伤害类型；若真实敌人 HP 从正数跌到 0，则通过可靠包 EnemyDeath 广播给所有房客。
        internal void OnHostHealthChangedByGame(Health h, byte deathKind, DamageType damageType, int oldHp, int amount)
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Active || h == null) return;
            int netId;
            AIComponent ai;
            if (!TryGetHostEnemyContext(h, out netId, out ai)) return;
            _hostHealthToEnemyNetId[h.GetInstanceID()] = netId;
            if (deathKind == ShadowDeathKindTakeDamage)
            {
                _hostEnemyLastDamageType[netId] = (byte)damageType;
            }
            else if (deathKind == ShadowDeathKindHPChange)
            {
                _hostEnemyLastDamageType[netId] = (byte)DamageType.None;
            }
            if (oldHp > 0 && h.HP <= 0)
            {
                BroadcastHostEnemyDeath(netId, deathKind, (byte)damageType, Mathf.Max(1, amount));
            }
        }

        // 影子伤害通道直接写 HP 不经过原版 TakeDamage/HPChange，因此由 ApplyShadowDamageToHostHealth 显式调用这里，
        // 与主机原生击杀走同一套广播/防重逻辑（AutoKill 走原版方法时 Postfix 会先广播，这里再调用会被防重跳过）。
        internal void OnHostShadowDamageApplied(int netId, AIComponent ai, Health h, int oldHp, byte deathKind, DamageType damageType, int amount)
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Active || h == null || netId <= 0) return;
            _hostHealthToEnemyNetId[h.GetInstanceID()] = netId;
            if (deathKind == ShadowDeathKindTakeDamage)
            {
                _hostEnemyLastDamageType[netId] = (byte)damageType;
            }
            else if (deathKind == ShadowDeathKindHPChange)
            {
                _hostEnemyLastDamageType[netId] = (byte)DamageType.None;
            }
            if (oldHp > 0 && h.HP <= 0)
            {
                BroadcastHostEnemyDeath(netId, deathKind, (byte)damageType, Mathf.Max(1, amount));
            }
        }

        // 从 Health 反查主机敌方 netId：优先走快照维护的实例 ID 表，其次向上找 AIComponent 再查 _enemyNetIds。
        private bool TryGetHostEnemyContext(Health h, out int netId, out AIComponent ai)
        {
            netId = 0;
            ai = null;
            if (h == null) return false;
            if (_hostHealthToEnemyNetId.TryGetValue(h.GetInstanceID(), out netId) && netId > 0)
            {
                _hostEnemyByNetId.TryGetValue(netId, out ai);
                return true;
            }
            ai = h.GetComponentInParent<AIComponent>();
            if (ai == null) return false;
            if (!_enemyNetIds.TryGetValue(ai.gameObject.GetInstanceID(), out netId) || netId <= 0) return false;
            _hostHealthToEnemyNetId[h.GetInstanceID()] = netId;
            if (!_hostEnemyByNetId.ContainsKey(netId)) _hostEnemyByNetId[netId] = ai;
            return true;
        }

        private void BroadcastHostEnemyDeath(int netId, byte deathKind, byte damageTypeByte, int amount)
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Active || netId <= 0) return;
            // 同一只敌人的同一次死亡只广播一次（原生 Postfix 与影子显式调用可能同时触发；池化复活后由快照活体清除）
            if (!_hostBroadcastDeathNetIds.Add(netId)) return;
            // 0.7.0：死亡时清掉客户端施加的燃烧/诅咒镜像，避免池化复用同一 netId 时旧状态粘到新敌人身上
            _hostClientBurnUntil.Remove(netId);
            _hostClientCurseUntil.Remove(netId);
            try
            {
                using (MemoryStream ms = new MemoryStream(10))
                using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(netId);
                    w.Write(deathKind);
                    w.Write(damageTypeByte);
                    w.Write(Mathf.Clamp(amount, 1, 999999));
                    SendReliableToAllGuests(MsgType.EnemyDeath, ms.ToArray());
                }
                if (_shadowDeathBroadcastLogs < 12)
                {
                    _shadowDeathBroadcastLogs++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] broadcast death netId=" + netId + " kind=" + deathKind
                        + " type=" + (DamageType)damageTypeByte + " amount=" + amount + " total=" + _shadowDeathBroadcastLogs);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][ShadowState] 广播 EnemyDeath 失败: " + ex.Message);
            }
        }

        // ---------------- 客户端侧：快照 HP/冻结镜像与事件补发 ----------------

        // 快照敌人循环读完 motionFlags 后追加读出的 HP/maxHP/最近伤害类型，在客户端影子 Health 上镜像。
        // 首次绑定静默写值；后续快照按 HP 差值补发 TookDamage/onHurt/onHeal/onHealthChange；HP 跌到 0 用普通死亡事件兜底。
        // 0.7.0：motionFlags 的燃烧/诅咒位一并写入木偶，供客户端 BurnSystem.IsBurning / CurseSystem.IsCursed 前缀合并判断。
        private void ApplyShadowEnemySnapshot(NetPuppet puppet, int hp, int maxHp, byte lastDamageType, bool frozen, bool burning, bool cursed)
        {
            if (puppet == null) return;
            puppet.ShadowFrozen = frozen;
            puppet.ShadowBurningFromHost = burning;
            puppet.ShadowCursedFromHost = cursed;
            puppet.SetFrozen(frozen);
            if (puppet.ShadowHealth == null)
            {
                puppet.ShadowHealth = puppet.GetComponentInChildren<Health>(true);
            }
            Health h = puppet.ShadowHealth;
            if (h == null) return;
            if (maxHp > 0) CoopVisuals.SetShadowHealthMaxHp(h, maxHp);
            if (puppet.ShadowKnownHp < 0)
            {
                // 新木偶/池复用后的第一帧快照：只写值，不派发任何“受伤/击杀”副作用
                CoopVisuals.SetShadowHealthValues(h, hp, maxHp);
                puppet.ShadowKnownHp = hp;
                puppet.ShadowKnownMaxHp = maxHp;
                puppet.ShadowLastDamageType = lastDamageType;
                puppet.ShadowDeathNotified = false;
                if (_shadowStateInitLogs < 5)
                {
                    _shadowStateInitLogs++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] client shadow health init netId=" + puppet.EnemyNetId
                        + " hp=" + hp + "/" + maxHp + " frozen=" + frozen + " burn=" + burning + " cursed=" + cursed);
                }
                return;
            }
            int oldHp = puppet.ShadowKnownHp;
            puppet.ShadowKnownMaxHp = maxHp;
            puppet.ShadowLastDamageType = lastDamageType;
            if (oldHp <= 0)
            {
                // 已经进入死亡状态，快照迟到/木偶待回收时只同步值，不重复派发事件
                puppet.ShadowKnownHp = hp;
                CoopVisuals.SetShadowHealthHp(h, hp);
                return;
            }
            if (hp <= 0)
            {
                puppet.ShadowKnownHp = 0;
                CoopVisuals.SetShadowHealthHp(h, 0);
                // 正常情况下可靠的 EnemyDeath 包会先到；如果快照先看到 HP=0，就先按普通死亡补发，EnemyDeath 到达时由标记防重
                ReplayShadowEnemyDeath(puppet, ShadowDeathKindHPChange, lastDamageType, 1);
                return;
            }
            if (hp < oldHp)
            {
                int delta = oldHp - hp;
                puppet.ShadowKnownHp = hp;
                CoopVisuals.SetShadowHealthHp(h, hp);
                if (!puppet.ShadowDeathNotified)
                {
                    try
                    {
                        h.PostNotification(Health.TookDamageEvent, delta);
                        if (h.onHealthChange != null) h.onHealthChange.Invoke(hp);
                        if (h.onHurt != null) h.onHurt.Invoke(delta);
                    }
                    catch (Exception ex)
                    {
                        LogShadowStateError("client hp drop events", ex);
                    }
                }
            }
            else if (hp > oldHp)
            {
                int delta = hp - oldHp;
                puppet.ShadowKnownHp = hp;
                CoopVisuals.SetShadowHealthHp(h, hp);
                if (!puppet.ShadowDeathNotified)
                {
                    try
                    {
                        if (h.onHealthChange != null) h.onHealthChange.Invoke(hp);
                        if (h.onHeal != null) h.onHeal.Invoke(delta);
                    }
                    catch (Exception ex)
                    {
                        LogShadowStateError("client heal events", ex);
                    }
                }
            }
            else
            {
                // HP 没变但 maxHP 可能变了（如精英词条），静默写入即可
                CoopVisuals.SetShadowHealthHp(h, hp);
            }
            if (_shadowSnapshotLogs < 3 && oldHp != hp)
            {
                _shadowSnapshotLogs++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] snapshot hp sync netId=" + puppet.EnemyNetId
                    + " " + oldHp + "->" + hp + "/" + maxHp + " lastType=" + (DamageType)lastDamageType + " frozen=" + frozen);
            }
        }

        // 客户端处理主机广播的 EnemyDeath：在对应木偶的影子 Health 上按原版事件顺序补发通知
        private void HandleEnemyDeath(byte[] payload)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            if (payload == null || payload.Length < 10) return;
            int netId;
            byte deathKind;
            byte damageTypeByte;
            int amount;
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    netId = r.ReadInt32();
                    deathKind = r.ReadByte();
                    damageTypeByte = r.ReadByte();
                    amount = r.ReadInt32();
                }
            }
            catch (Exception ex)
            {
                LogShadowStateError("parse EnemyDeath", ex);
                return;
            }
            NetPuppet puppet;
            if (!_enemyPuppets.TryGetValue(netId, out puppet) || puppet == null)
            {
                if (_shadowDeathReplayLogs < 8)
                {
                    _shadowDeathReplayLogs++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] skip EnemyDeath netId=" + netId + " (puppet already removed)");
                }
                return;
            }
            ReplayShadowEnemyDeath(puppet, deathKind, damageTypeByte, amount);
        }

        private void ReplayShadowEnemyDeath(NetPuppet puppet, byte deathKind, byte damageTypeByte, int amount)
        {
            if (puppet == null || puppet.ShadowDeathNotified) return;
            Health h = puppet.ShadowHealth;
            if (h == null) h = puppet.GetComponentInChildren<Health>(true);
            puppet.ShadowDeathNotified = true;
            puppet.ShadowKnownHp = 0;
            if (h == null) return;
            int amt = Mathf.Max(1, amount);
            CoopVisuals.SetShadowHealthHp(h, 0);
            try
            {
                if (deathKind == ShadowDeathKindTakeDamage)
                {
                    if (h.onDeath != null) h.onDeath.Invoke();
                    DamageType dt = (DamageType)damageTypeByte;
                    h.PostNotification("Health." + dt + "DamageKill", null);
                    h.PostNotification(Health.DeathEvent, null);
                    h.PostNotification(Health.TookDamageEvent, amt);
                    if (h.onHealthChange != null) h.onHealthChange.Invoke(0);
                    if (h.onHurt != null) h.onHurt.Invoke(amt);
                }
                else if (deathKind == ShadowDeathKindHPChange)
                {
                    if (h.onHealthChange != null) h.onHealthChange.Invoke(0);
                    if (h.onHurt != null) h.onHurt.Invoke(-amt);
                    if (h.onDeath != null) h.onDeath.Invoke();
                    h.PostNotification(Health.DeathEvent, null);
                }
                else if (deathKind == ShadowDeathKindAutoKillNotify)
                {
                    if (h.onDeath != null) h.onDeath.Invoke();
                    h.PostNotification(Health.DeathEvent, null);
                }
                else if (deathKind == ShadowDeathKindAutoKillSilent)
                {
                    if (h.onDeath != null) h.onDeath.Invoke();
                }
                _shadowDeathMessagesReplayed++;
                if (_shadowDeathReplayLogs < 12)
                {
                    _shadowDeathReplayLogs++;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] replay death netId=" + puppet.EnemyNetId
                        + " kind=" + deathKind + " type=" + (DamageType)damageTypeByte + " amount=" + amt
                        + " total=" + _shadowDeathMessagesReplayed);
                }
            }
            catch (Exception ex)
            {
                LogShadowStateError("replay death", ex);
            }
        }

        // ---------------- 客户端侧：冻结/击退意图拦截与节流发送 ----------------

        private NetPuppet GetLiveClientEnemyPuppetFromObject(GameObject go, out int netId)
        {
            netId = 0;
            if (go == null) return null;
            NetPuppet p = go.GetComponentInParent<NetPuppet>();
            if (p == null || p.IsBullet || p.EnemyNetId <= 0) return null;
            NetPuppet live;
            if (!_enemyPuppets.TryGetValue(p.EnemyNetId, out live) || live != p) return null;
            if (!p.gameObject.activeInHierarchy) return null;
            netId = p.EnemyNetId;
            return p;
        }

        // 被 Harmony BurnSystem.Burn Postfix 调用：房客本地 BurnSystem 已给影子木偶挂上燃烧并启动本地计时/燃烧特效，
        // 这里只把“燃烧持续到何时”的意图发给主机，让主机真实敌人的 IsBurning 判断（如 ExplosionOnBurningThunder、
        // SpreadStatusRune、第三方模组状态读取）与房客一致；伤害本身仍由本地协程经影子伤害通道权威结算，不重复扣血。
        internal void OnClientShadowBurnInflicted(BurnSystem bs, GameObject target)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            int netId;
            NetPuppet puppet = GetLiveClientEnemyPuppetFromObject(target, out netId);
            if (puppet == null || puppet.ShadowKnownHp == 0 || puppet.ShadowDeathNotified) return;
            float duration = ComputeClientBurnDuration(bs);
            float existing;
            if (_pendingShadowBurn.TryGetValue(netId, out existing)) duration = Mathf.Max(existing, duration);
            _pendingShadowBurn[netId] = duration;
            if (_shadowStatusSentLogs < 12)
            {
                _shadowStatusSentLogs++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] intercept Burn netId=" + netId + " duration=" + duration.ToString("F2"));
            }
        }

        // 被 Harmony CurseSystem.Curse Postfix 调用：仅在本地原版确实新增了一次诅咒时同步（wasCursedBefore=false 且调用后
        // 仍在 _cursedTargets 中）。诅咒伤害仍由房客本地 CurseSystem 的延时结算走影子伤害通道，主机只镜像状态标记。
        internal void OnClientShadowCurseInflicted(CurseSystem cs, GameObject target, bool wasCursedBefore)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            if (wasCursedBefore) return;
            int netId;
            NetPuppet puppet = GetLiveClientEnemyPuppetFromObject(target, out netId);
            if (puppet == null || puppet.ShadowKnownHp == 0 || puppet.ShadowDeathNotified) return;
            if (!IsClientCurseTargetLocal(cs, target)) return;
            float duration = cs != null && !float.IsNaN(cs.duration) && !float.IsInfinity(cs.duration)
                ? Mathf.Clamp(cs.duration, 0.05f, 30f) : 0.7f;
            float existing;
            if (_pendingShadowCurse.TryGetValue(netId, out existing)) duration = Mathf.Max(existing, duration);
            _pendingShadowCurse[netId] = duration;
            if (_shadowStatusSentLogs < 12)
            {
                _shadowStatusSentLogs++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] intercept Curse netId=" + netId + " duration=" + duration.ToString("F2"));
            }
        }

        // 读取本地 CurseSystem 的私有 _cursedTargets 判断目标是否已处于本地诅咒中（绕过 Harmony 的 IsCursed 前缀，
        // 避免把主机镜像的诅咒误当成“本地已诅咒”而漏发状态意图）。
        internal bool IsClientCurseTargetLocal(CurseSystem cs, GameObject target)
        {
            // 0.8.4：单人/非房客战斗阶段没有本地影子诅咒语义，直接返回 false，避免无意义的反射读取
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return false;
            if (cs == null || target == null) return false;
            Health h = target.GetComponent<Health>();
            if (h == null) return false;
            EnsureStatusReflection();
            try
            {
                if (s_curseSystemCursedTargetsField == null) return false;
                IList list = s_curseSystemCursedTargetsField.GetValue(cs) as IList;
                if (list == null) return false;
                for (int i = 0; i < list.Count; i++)
                {
                    if (object.ReferenceEquals(list[i], h)) return true;
                }
            }
            catch (Exception ex)
            {
                LogShadowStateError("IsClientCurseTargetLocal", ex);
            }
            return false;
        }

        // 计算本次燃烧在客户端本地 BurnSystem 中的持续时间（与其 burnDuration 私有属性公式一致：倍率修正 base 后 +0.1）
        private float ComputeClientBurnDuration(BurnSystem bs)
        {
            EnsureStatusReflection();
            float baseDuration = 4f;
            if (bs != null && s_burnSystemBaseDurationField != null)
            {
                try { baseDuration = Convert.ToSingle(s_burnSystemBaseDurationField.GetValue(bs)); }
                catch { }
            }
            float num = baseDuration;
            if (bs != null && bs.burnDurationMultiplier != null)
            {
                try { num = bs.burnDurationMultiplier.Modify(baseDuration); }
                catch { num = baseDuration; }
            }
            num += 0.1f;
            if (float.IsNaN(num) || float.IsInfinity(num)) num = baseDuration + 0.1f;
            return Mathf.Clamp(num, 0.05f, 60f);
        }

        // 被 Harmony FreezeSystem.Freeze Prefix 调用：返回 true 表示已接管（跳过客户端本地冻结协程）。
        // 0.7.0：模仿原版“只在首次冻结时 PostNotification(InflictFreezeEvent)”，补发房客本地监听者
        // （BurnOnFreeze / DamageOnFreeze / OnFreezeTrigger / ElementalShieldRune / ElementalBarrageRune 等），
        // 之前 0.6.0 直接跳过原方法导致这些词条在房客冻结影子木偶时不会触发。
        internal bool TryInterceptClientShadowFreeze(GameObject target)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return false;
            int netId;
            NetPuppet puppet = GetLiveClientEnemyPuppetFromObject(target, out netId);
            if (puppet == null) return false;
            if (puppet.ShadowKnownHp == 0 || puppet.ShadowDeathNotified) return true;
            float duration = ComputeClientFreezeDuration(target);
            float now = Time.time;
            float localUntil;
            bool firstLocalFreeze = !_clientShadowFreezeLocalUntil.TryGetValue(netId, out localUntil) || now >= localUntil;
            _clientShadowFreezeLocalUntil[netId] = Mathf.Max(firstLocalFreeze ? 0f : localUntil, now + duration);
            float existing;
            if (_pendingShadowFreeze.TryGetValue(netId, out existing)) duration = Mathf.Max(existing, duration);
            _pendingShadowFreeze[netId] = duration;
            if (_shadowStatusSentLogs < 12)
            {
                _shadowStatusSentLogs++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] intercept Freeze netId=" + netId + " duration=" + duration.ToString("F2")
                    + " firstLocal=" + firstLocalFreeze);
            }
            if (firstLocalFreeze)
            {
                try
                {
                    FreezeSystem fs = FreezeSystem.SharedInstance;
                    if (fs != null) fs.PostNotification(FreezeSystem.InflictFreezeEvent, target);
                }
                catch (Exception ex)
                {
                    LogShadowStateError("client freeze inflict notification", ex);
                }
            }
            return true;
        }

        // 0.7.0：把“主机侧（真实状态或客户端镜像）是否燃烧/诅咒”与客户端本地状态合并查询。
        // 返回 true 表示前缀应当直接给出 true 并跳过原方法；返回 false 表示交回原版方法继续查本地列表。
        internal bool TryGetMirroredBurning(GameObject target)
        {
            return TryGetMirroredStatus(target, _hostClientBurnUntil, isBurn: true);
        }

        internal bool TryGetMirroredCursed(GameObject target)
        {
            return TryGetMirroredStatus(target, _hostClientCurseUntil, isBurn: false);
        }

        private bool TryGetMirroredStatus(GameObject target, Dictionary<int, float> hostMap, bool isBurn)
        {
            if (target == null) return false;
            if (_role == CoopRole.Host && _phase == CoopPhase.Active)
            {
                return CheckHostMirroredStatus(target, hostMap);
            }
            if (_role == CoopRole.Client && _phase == CoopPhase.Active)
            {
                int netId;
                NetPuppet puppet = GetLiveClientEnemyPuppetFromObject(target, out netId);
                if (puppet == null) return false;
                return isBurn ? puppet.ShadowBurningFromHost : puppet.ShadowCursedFromHost;
            }
            return false;
        }

        // 主机侧查询某真实敌人是否有客户端镜像的燃烧/诅咒且未过期；过期条目顺手清掉。
        private bool CheckHostMirroredStatus(GameObject target, Dictionary<int, float> map)
        {
            if (map == null || map.Count == 0) return false;
            int netId;
            if (!TryGetHostEnemyNetIdByObject(target, out netId)) return false;
            float until;
            if (!map.TryGetValue(netId, out until)) return false;
            if (Time.time < until) return true;
            map.Remove(netId);
            return false;
        }

        // 主机侧 GameObject -> 敌方 netId：依次尝试 Health 实例表、敌人根对象实例表、向上找 AIComponent。
        private bool TryGetHostEnemyNetIdByObject(GameObject go, out int netId)
        {
            netId = 0;
            if (go == null) return false;
            Health h = go.GetComponent<Health>();
            if (h != null && _hostHealthToEnemyNetId.TryGetValue(h.GetInstanceID(), out netId) && netId > 0) return true;
            if (_enemyNetIds.TryGetValue(go.GetInstanceID(), out netId) && netId > 0) return true;
            AIComponent ai = go.GetComponentInParent<AIComponent>();
            if (ai != null && _enemyNetIds.TryGetValue(ai.gameObject.GetInstanceID(), out netId) && netId > 0) return true;
            netId = 0;
            return false;
        }

        // 被 Harmony FreezeSystem.IsFrozen Prefix 调用：影子木偶直接返回主机快照镜像的冻结状态，避免本地误判。
        internal bool TryGetClientShadowFrozen(GameObject target, out bool frozen)
        {
            frozen = false;
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return false;
            int netId;
            NetPuppet puppet = GetLiveClientEnemyPuppetFromObject(target, out netId);
            if (puppet == null) return false;
            frozen = puppet.ShadowFrozen;
            return true;
        }

        // 被 Harmony MoveComponent2D.set_vector Prefix 调用：影子木偶的击退速度写入转为意图发给主机。
        // 木偶上的 MoveComponent2D 已停用，不会自行推动木偶；主机对真实敌人写入同等速度后由快照同步位置。
        internal void TryInterceptClientShadowKnockback(MoveComponent2D mc, Vector2 value)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            if (mc == null) return;
            if (value.sqrMagnitude < 0.0001f) return;
            if (mc.knockbackImmune) return;
            if (float.IsNaN(value.x) || float.IsNaN(value.y) || float.IsInfinity(value.x) || float.IsInfinity(value.y)) return;
            int netId;
            NetPuppet puppet = GetLiveClientEnemyPuppetFromObject(mc.gameObject, out netId);
            if (puppet == null) return;
            if (puppet.ShadowKnownHp == 0 || puppet.ShadowDeathNotified) return;
            _pendingShadowKnockback[netId] = Vector2.ClampMagnitude(value, 100f);
            if (_shadowKnockbackSentLogs < 8)
            {
                _shadowKnockbackSentLogs++;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] intercept Knockback netId=" + netId + " v=" + value.ToString("F2"));
            }
        }

        // 按配置节流把客户端累积的冻结/燃烧/诅咒/击退意图发给主机（与 ShadowDamage 共用 ShadowDamageSendInterval）。
        private void UpdateClientShadowState(float now)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            if (_pendingShadowFreeze.Count == 0 && _pendingShadowBurn.Count == 0 && _pendingShadowCurse.Count == 0
                && _pendingShadowKnockback.Count == 0) return;
            if (now < _nextShadowControlFlushAt) return;
            _nextShadowControlFlushAt = now + Mathf.Max(0.01f, LanCoopPlugin.ShadowDamageSendInterval);

            SendShadowStatusBatch(_pendingShadowFreeze, ShadowStatusKindFreeze, "send ShadowStatus Freeze");
            SendShadowStatusBatch(_pendingShadowBurn, ShadowStatusKindBurn, "send ShadowStatus Burn");
            SendShadowStatusBatch(_pendingShadowCurse, ShadowStatusKindCurse, "send ShadowStatus Curse");

            if (_pendingShadowKnockback.Count > 0)
            {
                List<KeyValuePair<int, Vector2>> batch = new List<KeyValuePair<int, Vector2>>(_pendingShadowKnockback);
                _pendingShadowKnockback.Clear();
                for (int i = 0; i < batch.Count; i++)
                {
                    try
                    {
                        Vector2 v = batch[i].Value;
                        using (MemoryStream ms = new MemoryStream(12))
                        using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                        {
                            w.Write(batch[i].Key);
                            w.Write(v.x);
                            w.Write(v.y);
                            SendToHostReliable(MsgType.ShadowKnockback, ms.ToArray());
                            _shadowKnockbackMessagesSent++;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogShadowStateError("send ShadowKnockback", ex);
                    }
                }
            }
        }

        // 0.7.0：把待发状态意图字典按 ShadowStatus(kind, netId, duration) 批量发送；冻结上限 30s，燃烧/诅咒 60s 内。
        private void SendShadowStatusBatch(Dictionary<int, float> pending, byte kind, string where)
        {
            if (pending == null || pending.Count == 0) return;
            List<KeyValuePair<int, float>> batch = new List<KeyValuePair<int, float>>(pending);
            pending.Clear();
            float maxDuration = kind == ShadowStatusKindFreeze ? 30f : 60f;
            for (int i = 0; i < batch.Count; i++)
            {
                try
                {
                    using (MemoryStream ms = new MemoryStream(9))
                    using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                    {
                        w.Write(kind);
                        w.Write(batch[i].Key);
                        w.Write(Mathf.Clamp(batch[i].Value, 0.05f, maxDuration));
                        SendToHostReliable(MsgType.ShadowStatus, ms.ToArray());
                        if (kind == ShadowStatusKindFreeze) _shadowFreezeMessagesSent++;
                        else if (kind == ShadowStatusKindBurn) _shadowBurnMessagesSent++;
                        else if (kind == ShadowStatusKindCurse) _shadowCurseMessagesSent++;
                    }
                }
                catch (Exception ex)
                {
                    LogShadowStateError(where, ex);
                }
            }
        }

        // 计算客户端这次冻结的持续时间（含房客自己的冻结时长词条/Buff），随 ShadowStatus 一起发给主机。
        private float ComputeClientFreezeDuration(GameObject target)
        {
            float baseDuration = 1.5f;
            FreezeSystem fs = FreezeSystem.SharedInstance;
            EnsureFreezeReflection();
            if (fs != null && s_freezeSystemDurationField != null)
            {
                try { baseDuration = Convert.ToSingle(s_freezeSystemDurationField.GetValue(fs)); }
                catch { }
            }
            float num = (target != null && target.tag != null && target.tag.Contains("Champion")) ? baseDuration / 10f : baseDuration;
            if (fs != null && fs.durationMod != null)
            {
                try { num = fs.durationMod.Modify(num); }
                catch { }
            }
            if (float.IsNaN(num) || float.IsInfinity(num)) num = baseDuration;
            return Mathf.Clamp(num, 0.05f, 30f);
        }

        // ---------------- 主机侧：应用冻结/击退意图 ----------------

        private bool ValidateShadowControlSender(IPEndPoint from, out LobbyMember member)
        {
            member = null;
            if (_role != CoopRole.Host || _phase != CoopPhase.Active) return false;
            member = FindMemberByEndPoint(from);
            if (member == null || member.IsHost || !member.InBattleConnected || member.EndPoint == null) return false;
            if (member.LifeState == CoopLifeState.Offline) return false;
            return true;
        }

        private bool TryFindLiveHostEnemy(int netId, out AIComponent ai, out Health h)
        {
            ai = null;
            h = null;
            if (!_hostEnemyByNetId.TryGetValue(netId, out ai) || ai == null || !ai.gameObject.activeInHierarchy) return false;
            h = ai.GetComponent<Health>();
            if (h == null) h = ai.GetComponentInChildren<Health>();
            return h != null && h.HP > 0;
        }

        // 主机处理客户端 ShadowStatus：冻结用主机 FreezeSystem 权威施加并校正时长；燃烧/诅咒只记录镜像到期时间，
        // 供主机侧 IsBurning/IsCursed（含第三方模组和原版词条判断）一致，伤害仍由施加方本地协程走影子伤害通道。
        private void HandleShadowStatus(byte[] payload, IPEndPoint from)
        {
            LobbyMember m;
            if (!ValidateShadowControlSender(from, out m)) return;
            if (payload == null || payload.Length < 9) return;
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    byte statusKind = r.ReadByte();
                    int netId = r.ReadInt32();
                    float duration = r.ReadSingle();
                    if (statusKind != ShadowStatusKindFreeze && statusKind != ShadowStatusKindBurn && statusKind != ShadowStatusKindCurse) return;
                    AIComponent ai;
                    Health h;
                    if (!TryFindLiveHostEnemy(netId, out ai, out h)) return;
                    string fromName = m != null ? m.Name : "?";
                    if (statusKind == ShadowStatusKindFreeze)
                    {
                        FreezeSystem fs = FreezeSystem.SharedInstance;
                        if (fs == null) return;
                        bool wasFrozen = false;
                        try { wasFrozen = fs.IsFrozen(ai.gameObject); } catch { }
                        fs.Freeze(ai.gameObject);
                        // 新冻结直接用客户端时长；已冻结则保留更长的一方（与 Freeze 只延长不缩短的语义一致）
                        TrySetHostFreezeDuration(ai.gameObject, Mathf.Clamp(duration, 0.05f, 30f), wasFrozen);
                        if (_shadowStatusAppliedLogs < 20)
                        {
                            _shadowStatusAppliedLogs++;
                            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] host applied Freeze from=" + fromName
                                + " netId=" + netId + " duration=" + duration.ToString("F2") + " wasFrozen=" + wasFrozen);
                        }
                    }
                    else if (statusKind == ShadowStatusKindBurn)
                    {
                        float until = Time.time + Mathf.Clamp(duration, 0.05f, 60f);
                        float oldUntil;
                        if (_hostClientBurnUntil.TryGetValue(netId, out oldUntil) && oldUntil > until) until = oldUntil;
                        _hostClientBurnUntil[netId] = until;
                        if (_shadowStatusAppliedLogs < 20)
                        {
                            _shadowStatusAppliedLogs++;
                            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] host applied Burn from=" + fromName
                                + " netId=" + netId + " duration=" + duration.ToString("F2"));
                        }
                    }
                    else if (statusKind == ShadowStatusKindCurse)
                    {
                        float until = Time.time + Mathf.Clamp(duration, 0.05f, 60f);
                        float oldUntil;
                        if (_hostClientCurseUntil.TryGetValue(netId, out oldUntil) && oldUntil > until) until = oldUntil;
                        _hostClientCurseUntil[netId] = until;
                        if (_shadowStatusAppliedLogs < 20)
                        {
                            _shadowStatusAppliedLogs++;
                            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] host applied Curse from=" + fromName
                                + " netId=" + netId + " duration=" + duration.ToString("F2"));
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogShadowStateError("HandleShadowStatus", ex);
            }
        }

        // 主机处理客户端 ShadowKnockback：把意图速度写到真实敌人的 MoveComponent2D.vector，由原版 MoveSystem2D 权威推动。
        private void HandleShadowKnockback(byte[] payload, IPEndPoint from)
        {
            LobbyMember m;
            if (!ValidateShadowControlSender(from, out m)) return;
            if (payload == null || payload.Length < 12) return;
            try
            {
                using (MemoryStream ms = new MemoryStream(payload, false))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    int netId = r.ReadInt32();
                    float vx = r.ReadSingle();
                    float vy = r.ReadSingle();
                    AIComponent ai;
                    Health h;
                    if (!TryFindLiveHostEnemy(netId, out ai, out h)) return;
                    MoveComponent2D mc = ai.moveComponent != null ? ai.moveComponent : ai.GetComponent<MoveComponent2D>();
                    if (mc == null) return;
                    if (mc.knockbackImmune) return;
                    if (float.IsNaN(vx) || float.IsNaN(vy) || float.IsInfinity(vx) || float.IsInfinity(vy)) return;
                    Vector2 v = Vector2.ClampMagnitude(new Vector2(vx, vy), 100f);
                    if (v.sqrMagnitude < 0.0001f) return;
                    mc.vector = v;
                    if (_shadowKnockbackAppliedLogs < 10)
                    {
                        _shadowKnockbackAppliedLogs++;
                        LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop][ShadowState] host applied Knockback from=" + (m != null ? m.Name : "?")
                            + " netId=" + netId + " v=" + v.ToString("F2"));
                    }
                }
            }
            catch (Exception ex)
            {
                LogShadowStateError("HandleShadowKnockback", ex);
            }
        }

        private void EnsureFreezeReflection()
        {
            if (s_freezeReflectionSearched) return;
            s_freezeReflectionSearched = true;
            s_freezeSystemDurationField = typeof(FreezeSystem).GetField("freezeDuration", BindingFlags.Instance | BindingFlags.NonPublic);
            s_freezesTargetsField = typeof(FreezeSystem).GetField("_currentTargets", BindingFlags.Instance | BindingFlags.NonPublic);
        }

        // 0.7.0：缓存 BurnSystem.baseBurnDuration 与 CurseSystem._cursedTargets（均为原版私有成员）
        private void EnsureStatusReflection()
        {
            if (s_statusReflectionSearched) return;
            s_statusReflectionSearched = true;
            s_burnSystemBaseDurationField = typeof(BurnSystem).GetField("baseBurnDuration", BindingFlags.Instance | BindingFlags.NonPublic);
            s_curseSystemCursedTargetsField = typeof(CurseSystem).GetField("_cursedTargets", BindingFlags.Instance | BindingFlags.NonPublic);
        }

        // 在主机 FreezeSystem.Freeze 刚把 FreezeTarget 加入列表后，用反射校正该目标的剩余冻结时间。
        private bool TrySetHostFreezeDuration(GameObject target, float duration, bool extendOnly)
        {
            if (target == null) return false;
            FreezeSystem fs = FreezeSystem.SharedInstance;
            if (fs == null) return false;
            EnsureFreezeReflection();
            try
            {
                if (s_freezesTargetsField == null) return false;
                IList list = s_freezesTargetsField.GetValue(fs) as IList;
                if (list == null) return false;
                for (int i = list.Count - 1; i >= 0; i--)
                {
                    object item = list[i];
                    if (item == null) continue;
                    Type t = item.GetType();
                    if (s_freezeTargetTargetField == null || s_freezeTargetTargetField.DeclaringType != t)
                    {
                        s_freezeTargetTargetField = t.GetField("target", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }
                    if (s_freezeTargetDurationField == null || s_freezeTargetDurationField.DeclaringType != t)
                    {
                        s_freezeTargetDurationField = t.GetField("duration", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    }
                    if (s_freezeTargetTargetField == null || s_freezeTargetDurationField == null) continue;
                    GameObject go = s_freezeTargetTargetField.GetValue(item) as GameObject;
                    if (go != target) continue;
                    float value = Mathf.Clamp(duration, 0.05f, 30f);
                    if (extendOnly)
                    {
                        float current = Convert.ToSingle(s_freezeTargetDurationField.GetValue(item));
                        value = Mathf.Max(current, value);
                    }
                    s_freezeTargetDurationField.SetValue(item, value);
                    return true;
                }
            }
            catch (Exception ex)
            {
                LogShadowStateError("TrySetHostFreezeDuration", ex);
            }
            return false;
        }

        private void LogShadowStateError(string where, Exception ex)
        {
            if (_shadowStateErrorLogs >= 8) return;
            _shadowStateErrorLogs++;
            LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop][ShadowState] " + where + " 失败: " + ex.Message);
        }
    }
}
