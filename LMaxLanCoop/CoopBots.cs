using System;
using System.Collections.Generic;
using System.Reflection;
using flanne;
using flanne.Player;
using HarmonyLib;
using LMaxBotCore;
using UnityEngine;

namespace LMaxLanCoop
{
    // 0.8.0：联机大厅人机可调参数（由 LanCoopPlugin 从 BepInEx 配置写入；配置自播种）。
    internal static class CoopBotTuning
    {
        public static int MaxCount = 3;
        public static int MaxHp = 3;
        public static int MaxShp = 3;
        public static float MoveSpeed = 7.8f;
        public static float PreferredRange = 4.2f;
        public static float FireRange = 8.5f;
        public static float RangeHysteresis = 0.9f;
        public static float StandoffStrength = 1.4f;
        public static float ApproachStrength = 0.9f;
        public static float EnemyAvoidPadding = 3.2f;
        public static float EnemyAvoidStrength = 2.4f;
        public static float EnemyPredictionTime = 0.2f;
        public static float OrbitDistance = 4.2f;
        public static float OrbitStrength = 0.65f;
        public static float EnemyDensityRadius = 7f;
        public static float EnemyDensityStrength = 1.1f;
        public static float ProjectileAvoidRadius = 4.5f;
        public static float ProjectileClearance = 1.0f;
        public static float ProjectileAvoidStrength = 3.0f;
        public static float ObstacleClearance = 0.25f;
        public static float ObstacleAvoidPadding = 1.4f;
        public static float ObstacleAvoidStrength = 3.5f;
        public static float HazardClearance = 0.35f;
        public static float HazardAvoidStrength = 4.0f;
        public static float HazardScanInterval = 0.06f;
        public static float LeashReturnRange = 3f;
        public static float LeashStrength = 2.0f;
        public static float RescueAttractStrength = 3.2f;
        public static float RescueHoldRadius = 0.45f;
        public static float RescueRiskRadius = 4.0f;
        public static int RescueRiskEnemyCount = 3;
        public static float RescueEnemyAvoidScale = 0.65f;
        public static float RescueEnemyHardPadding = 0.45f;
        public static float RescueSearchRadius = 20f;
        public static int RescueCommitHp = 2;
        public static float CautiousLeashRadius = 5.5f;
        public static float FollowLeashRadius = 14f;
        public static float TurnSharpness = 16f;
        public static float StopDeceleration = 12f;
        public static float DamageMultiplier = 1f;
        public static bool VerboseLog = false;
    }

    // 主机侧单个联机人机的运行时状态（只存纯数据与计时器，不挂 Unity 组件）。
    internal sealed class HostBotController
    {
        public uint MemberId;
        public GunData GunData;
        public int Ammo;
        public float NextShotAt;
        public float ReloadUntil;
        public Vector2 SmoothedMove;
        public Vector2 AimDir = Vector2.right;
        public int OrbitSign = 1;
        public string DebugTargetName;
        public float NextDebugLogAt;
        public int ShotsFired;
        public readonly List<BotProjectileInfo> Projectiles = new List<BotProjectileInfo>(32);
    }

    // 0.8.0：联机人机的成员管理、战斗生成、每帧驱动、救援判定与开火。
    // 设计：人机是主机本机成员（IsBot=true，EndPoint=null），复用 CoopProxyAvatar 受击体 + ProjectileFactory 权威弹体，
    // 客户端通过既有玩家快照与敌人/弹体快照自然看到人机；不新增网络协议消息（协议 v11 只在大厅成员条目追加 IsBot）。
    internal sealed partial class CoopSession
    {
        private readonly Dictionary<uint, HostBotController> _hostBots = new Dictionary<uint, HostBotController>();
        private readonly List<BotEnemyInfo> _hostBotEnemies = new List<BotEnemyInfo>(64);
        private readonly List<BotObstacleInfo> _hostBotObstacles = new List<BotObstacleInfo>(16);
        private readonly List<BotHazardInfo> _hostBotHazards = new List<BotHazardInfo>(16);
        private readonly HashSet<int> _hostBotHazardSeenIds = new HashSet<int>();
        private readonly Collider2D[] _hostBotProjectileCols = new Collider2D[64];
        private float _hostBotNextHazardScanAt;
        private int _hostBotProjectileMask = -1;
        private uint _hostBotPidCounter = 1;
        private static readonly FieldInfo HostBotEnemyIndicatorField = AccessTools.Field(typeof(EnemyAreaProjectile), "_indicator");

        // 判断某个成员是否是主机本机人机（无网络端点，但参与大厅与战斗）
        private static bool IsHostBot(LobbyMember m)
        {
            return m != null && m.IsBot && !m.IsHost;
        }

        // 判断某个非主机成员是否属于当前主机战斗（真人客户端或人机）
        private static bool IsHostBattleMember(LobbyMember m)
        {
            return m != null && !m.IsHost && m.InBattleConnected && (m.IsBot || m.EndPoint != null);
        }

        // 清理一局战斗的人机运行时（成员列表/大厅中的 IsBot 标记保留，跨结算回大厅继续存在）
        private void ResetHostBotRuntime()
        {
            _hostBots.Clear();
            _hostBotEnemies.Clear();
            _hostBotObstacles.Clear();
            _hostBotHazards.Clear();
            _hostBotHazardSeenIds.Clear();
            _hostBotNextHazardScanAt = 0f;
            _hostBotProjectileMask = -1;
        }

        // ---------------- 大厅：添加 / 移除人机 ----------------

        // 大厅左上玩家列表末尾的“添加人机”按钮调用（仅房主可用）
        public bool AddBotToLobby()
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Lobby) return false;
            int botCount = 0;
            for (int i = 0; i < _members.Count; i++)
            {
                if (IsHostBot(_members[i])) botCount++;
            }
            if (botCount >= Mathf.Max(1, CoopBotTuning.MaxCount))
            {
                _statusText = "最多添加 " + Mathf.Max(1, CoopBotTuning.MaxCount) + " 个人机";
                return false;
            }
            LobbyMember host = FindHostMember();
            string charName = host != null && !string.IsNullOrEmpty(host.CharName) ? host.CharName : GetSelectedCharName();
            string gunName = host != null && !string.IsNullOrEmpty(host.GunName) ? host.GunName : GetSelectedGunName();
            string gunTag = host != null ? host.GunTag : "";
            GunData gd = FindGunAsset(gunName);
            if (gd != null && !string.IsNullOrEmpty(gd.bulletOPTag)) gunTag = gd.bulletOPTag;
            if (string.IsNullOrEmpty(gunTag)) gunTag = GetSelectedGunTag();

            // 选一个当前未被占用的最小人机编号，避免移除再添加后重名
            int number = 1;
            while (number < 100 && MemberNameExists("人机" + number)) number++;
            string botName = "人机" + number;

            // 生成不与本地玩家/现有成员冲突的进程内唯一 PlayerId（高位置 1，客户端按普通玩家显示）
            uint pid = 0;
            for (int guard = 0; guard < 4096; guard++)
            {
                uint candidate = 0x80000000u | (_hostBotPidCounter++ & 0x7FFFFFFFu);
                if (candidate == 0u || candidate == LocalPlayerId || candidate == _hostPlayerId) continue;
                if (FindMemberById(candidate) != null) continue;
                pid = candidate;
                break;
            }
            if (pid == 0u)
            {
                _statusText = "无法分配人机编号";
                return false;
            }

            // 大厅成员条目就用配置的生命值/护盾初始化，保证大厅显示与战斗出生值一致
            int botMaxHp = Mathf.Clamp(CoopBotTuning.MaxHp, 1, 20);
            int botMaxShp = Mathf.Clamp(CoopBotTuning.MaxShp, 0, 20 - botMaxHp);
            LobbyMember m = new LobbyMember
            {
                PlayerId = pid,
                Name = botName,
                CharName = charName,
                GunName = gunName,
                GunTag = string.IsNullOrEmpty(gunTag) ? "unknown" : gunTag,
                Ready = true,
                IsHost = false,
                IsBot = true,
                EndPoint = null,
                LastPacketAt = Time.unscaledTime,
                ReturnedToLobby = true,
                LifeState = CoopLifeState.Alive,
                Hp = botMaxHp,
                MaxHp = botMaxHp,
                Shp = 0,
                MaxShp = botMaxShp,
            };
            _members.Add(m);
            RebuildLobbyViews();
            BroadcastLobbyState();
            _statusText = "已添加 " + botName + "（" + charName + " / " + gunName + "）";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 大厅添加人机: " + botName + " pid=" + pid + " char=" + charName + " gun=" + gunName + " totalMembers=" + _members.Count);
            return true;
        }

        // 房主移除指定人机（仅大厅阶段；客户端请求无效）
        public bool RemoveBotFromLobby(uint pid)
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Lobby) return false;
            LobbyMember m = FindMemberById(pid);
            if (m == null || !IsHostBot(m)) return false;
            _members.Remove(m);
            _hostBots.Remove(pid);
            RebuildLobbyViews();
            BroadcastLobbyState();
            _statusText = "已移除 " + m.Name;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 大厅移除人机: " + m.Name + " pid=" + pid);
            return true;
        }

        private bool MemberNameExists(string name)
        {
            for (int i = 0; i < _members.Count; i++)
            {
                if (_members[i] != null && _members[i].Name == name) return true;
            }
            return false;
        }

        // ---------------- 战斗：生成人机代理体 ----------------

        // 主机战斗世界就绪时调用：为所有 IsBot 成员创建代理体、满血状态与控制器
        private void SpawnHostBotsForBattle(float now)
        {
            PlayerController local = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (local == null) return;
            Vector3 origin = local.transform.position;
            int index = 0;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (!IsHostBot(m)) continue;
                // 围绕房主分散站开，后续每帧由人机控制器接管
                float angle = (45f + index * (360f / Mathf.Max(1, CoopBotTuning.MaxCount))) * Mathf.Deg2Rad;
                Vector3 pos = origin + new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f) * 1.7f;
                SpawnHostBotForBattle(m, pos, now);
                index++;
            }
        }

        private void SpawnHostBotForBattle(LobbyMember m, Vector3 pos, float now)
        {
            PlayerController local = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (m == null || local == null) return;
            if (m.Avatar != null)
            {
                Destroy(m.Avatar.gameObject);
                m.Avatar = null;
            }
            GunData gd = FindGunAsset(m.GunName);
            if (gd == null && local.gun != null) gd = local.gun.gunData;
            int maxHp = Mathf.Clamp(CoopBotTuning.MaxHp, 1, 20);
            int maxShp = Mathf.Clamp(CoopBotTuning.MaxShp, 0, 20 - maxHp);
            m.Avatar = CoopProxyAvatar.Create(local, pos, true, "BotProxy_" + m.Name, m.CharName, m.GunName);
            m.Avatar.InitHostHealth(maxHp, maxHp, maxShp, 0);
            m.MaxHp = maxHp;
            m.MaxShp = maxShp;
            m.Hp = maxHp;
            m.Shp = 0;
            m.LifeState = CoopLifeState.Alive;
            m.ReviveProgress = 0f;
            m.Pos = pos;
            m.Facing = 1f;
            m.Aim = Vector2.right;
            m.NetFiringUntil = 0f;
            m.LocalPaused = false;
            m.PendingBattleJoin = false;
            m.InBattleConnected = true;
            m.LastPacketAt = now;

            HostBotController bot;
            if (!_hostBots.TryGetValue(m.PlayerId, out bot) || bot == null)
            {
                bot = new HostBotController();
                _hostBots[m.PlayerId] = bot;
            }
            bot.MemberId = m.PlayerId;
            bot.GunData = gd;
            bot.Ammo = gd != null ? Mathf.Max(1, gd.maxAmmo) : 1;
            bot.NextShotAt = 0f;
            bot.ReloadUntil = 0f;
            bot.SmoothedMove = Vector2.zero;
            bot.AimDir = Vector2.right;
            // 不同人机错开绕行方向，避免整队挤成一条线
            bot.OrbitSign = (m.PlayerId & 1u) == 0u ? 1 : -1;
            bot.DebugTargetName = null;
            bot.NextDebugLogAt = 0f;
            bot.ShotsFired = 0;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 人机进入战斗: " + m.Name + " pid=" + m.PlayerId + " gun=" + (gd != null ? gd.name : "null") + " pos=" + pos.ToString("F1"));
        }

        // ---------------- 战斗：每帧驱动所有人机 ----------------

        private void UpdateHostBots(float now, float dt)
        {
            if (_localPlayer == null || _phase != CoopPhase.Active) return;
            if (dt <= 0f) return;

            // 1) 共享世界采集（所有主机人机看到同一份敌人/障碍/危险区）
            CollectHostBotWorld(now);

            // 2) 逐个存活人机求解走位、瞄准、开火
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (!IsHostBot(m)) continue;
                if (!m.InBattleConnected || m.Avatar == null || m.LifeState != CoopLifeState.Alive) continue;
                HostBotController bot;
                if (!_hostBots.TryGetValue(m.PlayerId, out bot) || bot == null)
                {
                    bot = new HostBotController { MemberId = m.PlayerId };
                    _hostBots[m.PlayerId] = bot;
                }
                if (bot.GunData == null)
                {
                    bot.GunData = FindGunAsset(m.GunName);
                    if (bot.GunData == null && _localPlayer.gun != null) bot.GunData = _localPlayer.gun.gunData;
                    if (bot.Ammo <= 0) bot.Ammo = bot.GunData != null ? Mathf.Max(1, bot.GunData.maxAmmo) : 1;
                }
                GunData gd = bot.GunData;
                if (gd == null) continue;

                Vector2 botPos = new Vector2(m.Pos.x, m.Pos.y);

                // 2.1 救援决策：最近倒地队友 + 风险评估（高血量/接应/怪少则坚决救，1 血且被怪围且无人接应则先周旋清怪）
                LobbyMember rescueTarget = null;
                Vector2 rescuePos = Vector2.zero;
                float rescueDist = 0f;
                bool rescueActive = false;
                bool cautious = false;
                if (TryFindHostBotRescueTarget(m, botPos, out rescueTarget, out rescuePos, out rescueDist))
                {
                    int nearEnemies = CountHostBotEnemiesNear(rescuePos, CoopBotTuning.RescueRiskRadius);
                    int helpers = CountAliveRescuersNear(rescueTarget, m, rescuePos);
                    bool alreadyReviving = rescueTarget.ReviveProgress > 0.01f
                        || rescueDist <= Mathf.Max(0.3f, LanCoopPlugin.ReviveRadius) * 0.9f;
                    bool hpHigh = m.Avatar.Hp >= Mathf.Max(1, CoopBotTuning.RescueCommitHp);
                    rescueActive = hpHigh || nearEnemies <= CoopBotTuning.RescueRiskEnemyCount || helpers > 0 || alreadyReviving;
                    cautious = !rescueActive;
                }

                // 2.2 敌方弹幕局部扫描（每个位置不同，按人机自身位置采样）
                bot.Projectiles.Clear();
                if (CoopBotTuning.ProjectileAvoidStrength > 0f)
                {
                    if (_hostBotProjectileMask < 0)
                    {
                        int layer = (int)TagLayerUtil.EnemyProjectile;
                        if (layer < 0) layer = LayerMask.NameToLayer("EnemyProjectile");
                        _hostBotProjectileMask = layer >= 0 ? (1 << layer) : 0;
                    }
                    if (_hostBotProjectileMask != 0)
                    {
                        float scanRad = Mathf.Max(0.5f, CoopBotTuning.ProjectileAvoidRadius) + 2f;
                        int count = Physics2D.OverlapCircleNonAlloc(botPos, scanRad, _hostBotProjectileCols, _hostBotProjectileMask);
                        for (int pi = 0; pi < count; pi++)
                        {
                            Collider2D col = _hostBotProjectileCols[pi];
                            if (col == null) continue;
                            Vector2 pp = col.bounds.center;
                            Vector2 pv = Vector2.zero;
                            MoveComponent2D mc = col.GetComponentInParent<MoveComponent2D>();
                            if (mc != null) pv = mc.vector;
                            if (pv.sqrMagnitude < 0.01f)
                            {
                                Rigidbody2D rb = col.attachedRigidbody;
                                if (rb != null) pv = rb.velocity;
                            }
                            float pr = Mathf.Clamp(Mathf.Max(col.bounds.extents.x, col.bounds.extents.y), 0.08f, 2f);
                            bot.Projectiles.Add(new BotProjectileInfo { Position = pp, Velocity = pv, Radius = pr });
                        }
                    }
                }

                // 2.3 走位求解（与 LMaxAutoGame 同一份 Shared/BotSteeringCore.cs）
                Vector2 anchor = rescueTarget != null ? rescuePos : new Vector2(_localPlayer.transform.position.x, _localPlayer.transform.position.y);
                BotSteeringParams sp = BuildHostBotParams(cautious);
                Vector2 desired = BotSteering.Solve(_hostBotEnemies, bot.Projectiles, _hostBotObstacles, _hostBotHazards,
                    botPos, anchor, false, Vector2.zero, rescueActive, rescuePos, bot.OrbitSign, sp);

                // 方向平滑：与 LMaxAutoGame 相同的指数平滑/刹停模型，避免抖动
                if (desired.sqrMagnitude < 1e-5f)
                {
                    bot.SmoothedMove = Vector2.MoveTowards(bot.SmoothedMove, Vector2.zero, CoopBotTuning.StopDeceleration * dt);
                }
                else
                {
                    float smoothT = 1f - Mathf.Exp(-CoopBotTuning.TurnSharpness * dt);
                    bot.SmoothedMove = Vector2.Lerp(bot.SmoothedMove, desired, smoothT);
                    if (bot.SmoothedMove.sqrMagnitude > 1e-5f) bot.SmoothedMove.Normalize();
                }
                if (bot.SmoothedMove.sqrMagnitude > 1e-5f)
                {
                    Vector2 next = botPos + bot.SmoothedMove * CoopBotTuning.MoveSpeed * dt;
                    m.Pos = new Vector3(next.x, next.y, 0f);
                }

                // 2.4 索敌与瞄准：选最近敌人（含超出射程的，用于接近朝向）
                bool hasEnemy = false;
                Vector2 targetCenter = Vector2.zero;
                Vector2 targetVelocity = Vector2.zero;
                float nearestSurface = float.PositiveInfinity;
                for (int ei = 0; ei < _hostBotEnemies.Count; ei++)
                {
                    BotEnemyInfo e = _hostBotEnemies[ei];
                    Vector2 delta = e.Position - botPos;
                    float surface = delta.magnitude - e.Radius;
                    if (surface < nearestSurface)
                    {
                        nearestSurface = surface;
                        hasEnemy = true;
                        targetCenter = e.Position;
                        targetVelocity = e.Velocity;
                    }
                }

                Vector2 aimDir = bot.AimDir;
                if (hasEnemy)
                {
                    Vector2 toTarget = targetCenter - botPos;
                    float dist = toTarget.magnitude;
                    Vector2 aimPoint = targetCenter;
                    if (gd.projectileSpeed > 0.5f && dist > 0.01f)
                    {
                        float travel = Mathf.Clamp(dist / gd.projectileSpeed * 0.9f, 0f, 0.35f);
                        aimPoint += targetVelocity * travel;
                    }
                    Vector2 aimVec = aimPoint - botPos;
                    if (aimVec.sqrMagnitude > 1e-5f) aimDir = aimVec.normalized;
                }
                else if (bot.SmoothedMove.sqrMagnitude > 1e-4f)
                {
                    aimDir = bot.SmoothedMove.normalized;
                }
                if (aimDir.sqrMagnitude < 1e-4f) aimDir = bot.AimDir;
                bot.AimDir = aimDir;

                // 2.5 开火：敌人进入 FireRange 且不在换弹期间，按原版 GunData 属性生成权威弹体
                // 冷却/换弹按游戏时间（Time.time）计算，受慢动作/顿帧影响时保持与游戏节奏一致
                float timeNow = Time.time;
                bool canFire = hasEnemy && nearestSurface <= CoopBotTuning.FireRange
                    && timeNow >= bot.NextShotAt && timeNow >= bot.ReloadUntil;
                if (canFire)
                {
                    if (bot.Ammo <= 0) bot.Ammo = Mathf.Max(1, gd.maxAmmo);
                    FireHostBotShot(m, bot, gd, aimDir);
                    bot.NextShotAt = timeNow + Mathf.Max(0.05f, gd.shotCooldown);
                    bot.Ammo--;
                    if (bot.Ammo <= 0)
                    {
                        // 弹匣打空：按原版换弹时长进入装填，期间不开火
                        bot.ReloadUntil = timeNow + Mathf.Max(0.05f, gd.reloadDuration);
                    }
                }

                // 2.6 写回成员状态与主机侧代理体（朝向/瞄准/朝向动画），客户端通过快照同步看到
                m.Facing = aimDir.x >= 0f ? 1f : -1f;
                m.Aim = aimDir;
                m.Avatar.ApplyPeerInput(m.Pos, m.Facing, m.Aim, m.MaxHp, m.MaxShp);

                if (CoopBotTuning.VerboseLog && now >= bot.NextDebugLogAt)
                {
                    bot.NextDebugLogAt = now + 1f;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] bot=" + m.Name + " hp=" + m.Avatar.Hp + "/" + m.Avatar.MaxHp
                        + " pos=" + m.Pos.ToString("F1") + " rescue=" + (rescueTarget != null ? (rescueActive ? "commit:" : "cautious:") + rescueTarget.Name : "none")
                        + " enemies=" + _hostBotEnemies.Count + " obstacles=" + _hostBotObstacles.Count + " hazards=" + _hostBotHazards.Count
                        + " nearest=" + nearestSurface.ToString("F2") + " ammo=" + bot.Ammo + " shots=" + bot.ShotsFired);
                }
            }
        }

        // 所有主机人机共用一份配置快照；cautious 时加大缰绳约束，让谨慎人机在倒地队友附近清怪而不是跑远
        private static BotSteeringParams BuildHostBotParams(bool cautious)
        {
            BotSteeringParams p = new BotSteeringParams();
            p.BodyRadius = 0.35f;
            p.EnemyAvoidPadding = CoopBotTuning.EnemyAvoidPadding;
            p.EnemyAvoidStrength = CoopBotTuning.EnemyAvoidStrength;
            p.EnemyPredictionTime = CoopBotTuning.EnemyPredictionTime;
            p.OrbitDistance = CoopBotTuning.OrbitDistance;
            p.OrbitStrength = CoopBotTuning.OrbitStrength;
            p.StandoffStrength = CoopBotTuning.StandoffStrength;
            p.ApproachStrength = CoopBotTuning.ApproachStrength;
            p.PreferredRange = CoopBotTuning.PreferredRange;
            p.RangeHysteresis = CoopBotTuning.RangeHysteresis;
            p.EnemyDensityRadius = CoopBotTuning.EnemyDensityRadius;
            p.EnemyDensityStrength = CoopBotTuning.EnemyDensityStrength;
            p.ProjectileAvoidRadius = CoopBotTuning.ProjectileAvoidRadius;
            p.ProjectileClearance = CoopBotTuning.ProjectileClearance;
            p.ProjectileAvoidStrength = CoopBotTuning.ProjectileAvoidStrength;
            p.ObstacleClearance = CoopBotTuning.ObstacleClearance;
            p.ObstacleAvoidPadding = CoopBotTuning.ObstacleAvoidPadding;
            p.ObstacleAvoidStrength = CoopBotTuning.ObstacleAvoidStrength;
            p.HazardClearance = CoopBotTuning.HazardClearance;
            p.HazardAvoidStrength = CoopBotTuning.HazardAvoidStrength;
            p.PickupSeekRadius = 0f;
            p.PickupWeight = 0f;
            p.PickupMaxDanger = 0.25f;
            p.LeashRadius = cautious ? CoopBotTuning.CautiousLeashRadius : CoopBotTuning.FollowLeashRadius;
            p.LeashReturnRange = CoopBotTuning.LeashReturnRange;
            p.LeashStrength = CoopBotTuning.LeashStrength;
            p.RescueAttractStrength = CoopBotTuning.RescueAttractStrength;
            p.RescueHoldRadius = CoopBotTuning.RescueHoldRadius;
            p.RescueEnemyAvoidScale = CoopBotTuning.RescueEnemyAvoidScale;
            p.RescueEnemyHardPadding = CoopBotTuning.RescueEnemyHardPadding;
            return p;
        }

        // 找最近的倒地队友（含房主）；返回目标成员、尸体位置与距离
        private bool TryFindHostBotRescueTarget(LobbyMember self, Vector2 botPos, out LobbyMember target, out Vector2 targetPos, out float targetDist)
        {
            target = null;
            targetPos = Vector2.zero;
            targetDist = float.PositiveInfinity;
            float maxDist = Mathf.Max(1f, CoopBotTuning.RescueSearchRadius);

            if (_hostDowned && _localPlayer != null)
            {
                Vector3 hp = _localPlayer.transform.position;
                float d = Vector2.Distance(botPos, hp);
                if (d <= maxDist)
                {
                    target = FindHostMember();
                    targetPos = hp;
                    targetDist = d;
                }
            }

            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m == null || m == self || m.IsHost) continue;
                if (!m.InBattleConnected || (!m.IsBot && m.EndPoint == null)) continue;
                if (m.LifeState != CoopLifeState.Downed || m.Avatar == null) continue;
                Vector2 pos = m.Avatar.transform.position;
                float d = Vector2.Distance(botPos, pos);
                if (d <= maxDist && d < targetDist)
                {
                    target = m;
                    targetPos = pos;
                    targetDist = d;
                }
            }
            return target != null;
        }

        private int CountHostBotEnemiesNear(Vector2 center, float radius)
        {
            int n = 0;
            float r = Mathf.Max(0.1f, radius);
            for (int i = 0; i < _hostBotEnemies.Count; i++)
            {
                BotEnemyInfo e = _hostBotEnemies[i];
                if ((e.Position - center).magnitude <= r + e.Radius) n++;
            }
            return n;
        }

        // 统计除自己之外已经在倒地队友附近准备救援/接应的存活友军（房主或其他真人/人机队友）
        private int CountAliveRescuersNear(LobbyMember target, LobbyMember self, Vector2 targetPos)
        {
            int helpers = 0;
            float radius = Mathf.Max(0.3f, LanCoopPlugin.ReviveRadius) * 1.15f;
            if (target != null && !target.IsHost && HostPlayerAlive() && _localPlayer != null)
            {
                if (Vector2.Distance(_localPlayer.transform.position, targetPos) <= radius) helpers++;
            }
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember o = _members[i];
                if (o == null || o == self || o == target || o.IsHost) continue;
                if (!o.InBattleConnected || (!o.IsBot && o.EndPoint == null)) continue;
                if (o.LifeState != CoopLifeState.Alive || o.Avatar == null) continue;
                if (Vector2.Distance(o.Avatar.transform.position, targetPos) <= radius) helpers++;
            }
            return helpers;
        }

        // 人机开火：按 GunData 的弹体/伤害/弹速/散射/多重弹模式生成主机权威弹体，并触发代理枪开火特效
        private void FireHostBotShot(LobbyMember m, HostBotController bot, GunData gd, Vector2 baseDir)
        {
            if (m == null || m.Avatar == null || gd == null) return;
            ProjectileFactory pf = ProjectileFactory.SharedInstance;
            if (pf == null) return;
            string resolved = ResolveProjectilePoolTag(gd.bulletOPTag);
            if (resolved == null) return;
            if (baseDir.sqrMagnitude < 1e-4f) baseDir = Vector2.right;
            baseDir.Normalize();

            // 与 Shooter.Shoot 一致：先对基准方向做 ±inaccuracy/2 随机偏转，再多弹按 spread 均分
            float inaccuracy = Mathf.Max(0f, gd.inaccuracy);
            Vector2 aimed = inaccuracy > 0f
                ? RotateVector(baseDir, UnityEngine.Random.Range(-inaccuracy * 0.5f, inaccuracy * 0.5f))
                : baseDir;
            int num = Mathf.Max(1, gd.numOfProjectiles);
            float spread = gd.spread;
            Vector3 origin = m.Avatar.transform.position;

            ProjectileRecipe recipe = new ProjectileRecipe
            {
                objectPoolTag = resolved,
                damage = gd.damage,
                projectileSpeed = gd.projectileSpeed,
                size = 1f,
                knockback = gd.knockback,
                bounce = Mathf.Max(0, gd.bounce),
                piercing = Mathf.Max(0, gd.piercing),
                owner = m.Avatar.gameObject,
            };

            if (num > 1)
            {
                spread = Mathf.Max(spread, 5f);
                float start = -spread * 0.5f;
                for (int i = 0; i < num; i++)
                {
                    float deg = num > 1 ? start + (float)i / (float)(num - 1) * spread : 0f;
                    Vector2 dir = RotateVector(aimed, deg);
                    pf.SpawnProjectile(recipe, dir, origin, CoopBotTuning.DamageMultiplier, false);
                }
            }
            else
            {
                pf.SpawnProjectile(recipe, aimed, origin, CoopBotTuning.DamageMultiplier, false);
            }

            m.NetFiringUntil = Time.unscaledTime + 0.3f;
            m.Avatar.TriggerShoot();
            bot.ShotsFired++;
            try { if (gd.gunshotSFX != null) gd.gunshotSFX.Play(); } catch { }
        }

        private static Vector2 RotateVector(Vector2 v, float degrees)
        {
            float rad = degrees * Mathf.Deg2Rad;
            float c = Mathf.Cos(rad);
            float s = Mathf.Sin(rad);
            return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
        }

        // ---------------- 战斗：共享世界采集（敌人/障碍/危险区） ----------------

        private void CollectHostBotWorld(float now)
        {
            _hostBotEnemies.Clear();
            _hostBotObstacles.Clear();

            // 1) 敌人与被动障碍（行走的树等）
            List<AIComponent> aiList = AIController.SharedInstance != null ? AIController.SharedInstance.enemies : null;
            if (aiList != null)
            {
                for (int i = 0; i < aiList.Count; i++)
                {
                    AIComponent e = aiList[i];
                    if (ReferenceEquals(e, null)) continue;
                    GameObject go = e.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    Health health = e.GetComponentInParent<Health>();
                    if (health != null && health.isDead) continue;

                    Vector2 center;
                    float radius;
                    GetHostBotShapeCenter(e, out center, out radius);
                    string tag = go.tag;
                    bool passive = !string.IsNullOrEmpty(tag) && tag.IndexOf("Passive", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (passive)
                    {
                        _hostBotObstacles.Add(new BotObstacleInfo { Position = center, Radius = radius });
                        continue;
                    }
                    Vector2 vel = e.moveComponent != null ? e.moveComponent.vector : Vector2.zero;
                    _hostBotEnemies.Add(new BotEnemyInfo { Position = center, Velocity = vel, Radius = radius });
                }
            }

            // 2) 静态爆炸/范围危险区与敌人范围投掷落点预警（按游戏时间节流）
            if (CoopBotTuning.HazardAvoidStrength <= 0f) return;
            float scanNow = Time.time;
            if (scanNow < _hostBotNextHazardScanAt) return;
            _hostBotNextHazardScanAt = scanNow + Mathf.Max(0.02f, CoopBotTuning.HazardScanInterval);
            _hostBotHazards.Clear();
            _hostBotHazardSeenIds.Clear();

            try
            {
                GameObject[] tagged = GameObject.FindGameObjectsWithTag("HarmfulToPlayer");
                for (int i = 0; i < tagged.Length; i++) AddHostBotHazardFromObject(tagged[i], 1f);
            }
            catch (Exception) { }

            try
            {
                Harmful[] harmfuls = FindObjectsOfType<Harmful>();
                for (int i = 0; i < harmfuls.Length; i++)
                {
                    Harmful h = harmfuls[i];
                    if (ReferenceEquals(h, null) || h.damageAmount <= 0) continue;
                    GameObject go = h.gameObject;
                    if (go == null || !go.activeInHierarchy) continue;
                    string tag = go.tag;
                    if (string.IsNullOrEmpty(tag) || tag.IndexOf("HarmfulToPlayer", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    AddHostBotHazardFromObject(go, 1f);
                }
            }
            catch (Exception) { }

            try
            {
                EnemyAreaProjectile[] areas = FindObjectsOfType<EnemyAreaProjectile>();
                for (int i = 0; i < areas.Length; i++)
                {
                    EnemyAreaProjectile area = areas[i];
                    if (ReferenceEquals(area, null) || !area.gameObject.activeInHierarchy) continue;
                    GameObject indicator = HostBotEnemyIndicatorField != null ? HostBotEnemyIndicatorField.GetValue(area) as GameObject : null;
                    if (indicator != null && indicator.activeInHierarchy)
                    {
                        Vector2 center;
                        float radius;
                        if (TryGetHostBotDangerBounds(indicator, out center, out radius))
                        {
                            AddHostBotHazard(center, radius, 0.85f, indicator.GetInstanceID());
                        }
                    }
                    else
                    {
                        AddHostBotHazardFromObject(area.gameObject, 0.85f);
                    }
                }
            }
            catch (Exception) { }
        }

        private void AddHostBotHazardFromObject(GameObject go, float weight)
        {
            if (go == null || !go.activeInHierarchy) return;
            if (_localPlayer != null && (go.transform.IsChildOf(_localPlayer.transform) || _localPlayer.transform.IsChildOf(go.transform))) return;
            Vector2 center;
            float radius;
            if (!TryGetHostBotDangerBounds(go, out center, out radius)) return;
            AddHostBotHazard(center, radius, weight, go.GetInstanceID());
        }

        private void AddHostBotHazard(Vector2 center, float radius, float weight, int instanceId)
        {
            if (!_hostBotHazardSeenIds.Add(instanceId)) return;
            _hostBotHazards.Add(new BotHazardInfo
            {
                Position = center,
                Radius = Mathf.Clamp(radius, 0.2f, 4f),
                Weight = weight,
            });
        }

        private static bool TryGetHostBotDangerBounds(GameObject go, out Vector2 center, out float radius)
        {
            center = go.transform.position;
            radius = 0.8f;
            bool has = false;
            Bounds combined = new Bounds(go.transform.position, Vector3.zero);
            Collider2D[] cols = go.GetComponentsInChildren<Collider2D>();
            for (int i = 0; i < cols.Length; i++)
            {
                Collider2D c = cols[i];
                if (c == null || !c.enabled) continue;
                if (!has) { combined = c.bounds; has = true; }
                else combined.Encapsulate(c.bounds);
            }
            if (!has)
            {
                SpriteRenderer[] renderers = go.GetComponentsInChildren<SpriteRenderer>();
                for (int i = 0; i < renderers.Length; i++)
                {
                    SpriteRenderer r = renderers[i];
                    if (r == null || !r.enabled) continue;
                    if (!has) { combined = r.bounds; has = true; }
                    else combined.Encapsulate(r.bounds);
                }
            }
            if (!has) return false;
            center = combined.center;
            radius = Mathf.Max(0.2f, Mathf.Max(combined.extents.x, combined.extents.y));
            return true;
        }

        // 计算主机 AI 的中心与近似半径（与 UI/走位共用）：取激活子碰撞体包围盒的最大半长
        private static void GetHostBotShapeCenter(AIComponent e, out Vector2 center, out float radius)
        {
            Transform t = e.transform;
            center = t.position;
            radius = 0.45f;
            bool has = false;
            Bounds combined = new Bounds(t.position, Vector3.zero);
            Collider2D[] cols = e.GetComponentsInChildren<Collider2D>();
            for (int i = 0; i < cols.Length; i++)
            {
                Collider2D c = cols[i];
                if (c == null || !c.enabled) continue;
                if (!has) { combined = c.bounds; has = true; }
                else combined.Encapsulate(c.bounds);
            }
            if (!has) return;
            center = combined.center;
            radius = Mathf.Clamp(Mathf.Max(combined.extents.x, combined.extents.y), 0.15f, 8f);
        }
    }
}
