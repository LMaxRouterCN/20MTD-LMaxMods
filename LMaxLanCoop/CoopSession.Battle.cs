using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using flanne;
using flanne.Core;
using flanne.PerkSystem;
using flanne.Pickups;
using flanne.Player;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LMaxLanCoop
{
    // 联机会话核心（0.4.2 / 协议 v5，partial：战斗世界、快照、独立掉落、倒地救援、重连缓存）
    internal sealed partial class CoopSession
    {
        private PlayerController _localPlayer;
        private CoopBuildBaseline _localBaseline;
        private bool _localDowned;
        private bool _snapLocalOnNextSnapshot;
        private int _boundSceneHandle = -1;
        private bool _hostDowned;
        private float _hostReviveProgress;
        private bool _runEndedSent;
        private bool _clientEndedApplied;
        private float _nextSnapshotAt;
        private float _lastSentTimer;
        private float _lastSentTimeLimit = -1f;
        private float _nextBuildCacheAt;
        private int _hostSceneReadyFrames;

        private int _hostHp;
        private int _hostMaxHp;
        private int _hostShp;

        // 客户端木偶管理
        private readonly Dictionary<int, NetPuppet> _enemyPuppets = new Dictionary<int, NetPuppet>();
        private readonly Dictionary<int, NetPuppet> _bulletPuppets = new Dictionary<int, NetPuppet>();
        private readonly Dictionary<int, NetPuppet> _pickupPuppets = new Dictionary<int, NetPuppet>();
        private readonly Dictionary<uint, CoopProxyAvatar> _clientAvatars = new Dictionary<uint, CoopProxyAvatar>();
        private readonly List<uint> _staleAvatarIds = new List<uint>();
        private PuppetPool _enemyPool;
        private PuppetPool _bulletPool;
        private PuppetPool _pickupPool;
        private readonly List<int> _staleIds = new List<int>();
        private readonly HashSet<int> _seenIds = new HashSet<int>();
        private readonly List<SnapshotPlayer> _snapshotPlayers = new List<SnapshotPlayer>();
        private readonly List<SnapshotPlayer> _parsedSnapshotPlayers = new List<SnapshotPlayer>();

        // 主机对象池到网络标识的映射
        private readonly Dictionary<int, int> _enemyNetIds = new Dictionary<int, int>();
        // 0.4.5：敌方 netId 反向索引（netId -> AIComponent），供附着型特效逐帧跟随宿主与技能结算复用，避免每帧复制敌人列表
        private readonly Dictionary<int, AIComponent> _hostEnemyByNetId = new Dictionary<int, AIComponent>();
        private readonly Dictionary<int, int> _bulletNetIds = new Dictionary<int, int>();
        private readonly Dictionary<int, int> _pickupNetIds = new Dictionary<int, int>();
        private readonly Dictionary<int, string> _objectTagMap = new Dictionary<int, string>();
        private readonly List<string> _projectileTags = new List<string>();
        private int _nextNetId = 1;
        private uint _frameId = 0;
        private float _nextPoolRefreshAt;
        private int _lastPoolItemCount = -1;
        private bool _loggedMissingPool;

        // 主机地面拾取物（统一权威：谁先碰到归谁，全局只有一份）
        // 0.4.3：被认领后不再立刻结算，而是保留条目飞向拾取者播完吸附动画，到达后才发奖并隐藏销毁。
        private sealed class HostPickupEntry
        {
            public int NetId;
            public Pickup Pickup;
            public byte Kind;
            public bool Claimed;
            public float FlightStartTime;
            public Vector3 FlightStartPos;
            public Vector3 FlightTargetPos;
            public bool FlightToMember;
            public LobbyMember FlightMember;
            public byte AwardKind;
            public float AwardAmount;
            // 0.8.5：拾取物自身触发器碰撞体的世界半径（原版判定是玩家 Pickupper 与拾取物碰撞体重叠）
            public float ColliderRadius;
        }
        private readonly Dictionary<int, HostPickupEntry> _hostPickups = new Dictionary<int, HostPickupEntry>();
        private readonly List<HostPickupEntry> _hostPickupList = new List<HostPickupEntry>();
        private float _nextPickupScanAt;
        private readonly HashSet<int> _pendingPickups = new HashSet<int>();
        private readonly HashSet<int> _pickupSeenIds = new HashSet<int>();
        // 0.8.5：本机玩家 PickupRange 碰撞体引用缓存（缩放随升级变化，每次直接读实时世界半径；避免反复 GetComponentsInChildren 分配）
        private Collider2D _localPickupCollider;
        private PlayerController _localPickupColliderOwner;

        // 反射工具
        private static readonly FieldInfo PlayerXpField = typeof(PlayerXP).GetField("xp", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly PropertyInfo PlayerXpToLevelProp = typeof(PlayerXP).GetProperty("xpToLevel", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo PlayerLevelBackingField = typeof(PlayerXP).GetField("<level>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo EquippedPerksField = typeof(PlayerPerks).GetField("_equippedPerks", BindingFlags.Instance | BindingFlags.NonPublic);

        public bool IsHostDowned => _hostDowned;
        public bool IsLocalClientDowned => _localDowned;

        // ---------------- 清理 ----------------

        private void CleanupSessionObjectsBattle()
        {
            // 0.8.0：战斗结束/回大厅时清空人机运行时控制器与共享扫描列表
            ResetHostBotRuntime();
            ResetPredictionRuntime();
            // 0.4.3：清空技能桥状态并恢复本地玩家倒地视觉
            ResetSkillBridgeRuntime();
            ResetLocalDownedVisual();
            DestroyClientAvatars();
            ReleaseAllPuppets();
            _enemyPool?.DestroyAll();
            _bulletPool?.DestroyAll();
            _pickupPool?.DestroyAll();
            _hostPickups.Clear();
            _hostPickupList.Clear();
            _pendingPickups.Clear();
            _pickupSeenIds.Clear();
            _snapshotPlayers.Clear();
            _parsedSnapshotPlayers.Clear();
            _localBaseline = null;
            _localPickupCollider = null;
            _localPickupColliderOwner = null;
            _localPlayer = null;
        }

        private void ReleaseAllPuppets()
        {
            // 预测弹道不在 _bulletPuppets 里，必须单独还给 _bulletPool，防止池销毁后留下孤儿对象
            ReleaseAllPredictedClientShots();
            foreach (var kv in _enemyPuppets) { if (kv.Value != null) _enemyPool?.Release(kv.Value); }
            _enemyPuppets.Clear();
            foreach (var kv in _bulletPuppets) { if (kv.Value != null) _bulletPool?.Release(kv.Value); }
            _bulletPuppets.Clear();
            foreach (var kv in _pickupPuppets) { if (kv.Value != null) _pickupPool?.Release(kv.Value); }
            _pickupPuppets.Clear();
        }

        // 新 Battle 场景载入后：旧木偶已经随场景销毁，必须把对象池里失效的引用清掉再重建
        private void ReleaseAllPuppetsForSceneReset()
        {
            ResetPredictionRuntime();
            // 0.4.3：新场景重建时一并清空技能桥临时状态（旧场景的对象引用已失效）
            ResetSkillBridgeRuntime();
            ReleaseAllPuppets();
            _enemyPool?.DestroyAll();
            _bulletPool?.DestroyAll();
            _pickupPool?.DestroyAll();
        }

        private void DestroyClientAvatars()
        {
            foreach (var kv in _clientAvatars)
            {
                if (kv.Value != null) Destroy(kv.Value.gameObject);
            }
            _clientAvatars.Clear();
        }

        // ---------------- 主机：加载战斗 & 初始化 ----------------

        private void UpdateHostLoadBattle(float now)
        {
            if (SceneManager.GetActiveScene().name != "Battle") return;
            PlayerController p = PlayerController.Instance;
            if (p == null || p.playerHealth == null) return;
            if (FindObjectOfType<GameController>() == null) return;
            _hostSceneReadyFrames++;
            if (_hostSceneReadyFrames < 3) return;
            _hostSceneReadyFrames = 0;
            StartHostBattleWorld(now);
        }

        private void StartHostBattleWorld(float now)
        {
            ResetPredictionRuntime();
            _localPlayer = PlayerController.Instance;
            PlayerHealth ph = _localPlayer.playerHealth;
            _boundSceneHandle = SceneManager.GetActiveScene().handle;
            _phase = CoopPhase.Active;
            // 0.4.7：新一局战斗开始，清空本地待选升级队列/残留菜单（防止上一局暂存的升级带到下一局）。
            CoopBattleMenu.ResetLocalPendingForNewBattle();
            // 0.4.1：_frameId 在整个会话内保持单调递增，不能每局重开都归零。
            // 客户端 NetTransport 用 LastDeliveredSnapshot 去重，归零会导致第二局所有快照都被当成旧帧丢弃（房客画面空白）。
            _runEndedSent = false;
            _clientEndedApplied = false;
            _hostDowned = false;
            _hostReviveProgress = 0f;
            _hostSceneReadyFrames = 0;
            _nextSnapshotAt = 0f;
            _nextPickupScanAt = 0f;
            _hostPickups.Clear();
            _hostPickupList.Clear();

            LobbyMember host = FindHostMember();
            if (host != null)
            {
                CharacterData cd = _localPlayer.loadedCharacter;
                if (cd != null)
                {
                    string cn = cd.nameString;
                    host.CharName = string.IsNullOrEmpty(cn) ? cd.name : cn;
                }
                GunData gd = _localPlayer.gun != null ? _localPlayer.gun.gunData : null;
                if (gd != null)
                {
                    string gn = gd.nameString;
                    host.GunName = string.IsNullOrEmpty(gn) ? gd.name : gn;
                    if (!string.IsNullOrEmpty(gd.bulletOPTag)) host.GunTag = gd.bulletOPTag;
                }
                host.LifeState = CoopLifeState.Alive;
                // 0.4.1：房主成员名始终以本地内存名为准，进战斗时做一次对齐，避免大厅历史状态造成名牌串名
                host.Name = _localName;
                host.Hp = ph.hp;
                host.MaxHp = ph.maxHP;
                host.Shp = ph.shp;
                host.MaxShp = ph.maxSHP;
                host.Pos = _localPlayer.transform.position;
                host.Facing = GetLocalFacing();
                host.Aim = GetLocalAimDir();
                host.ReviveProgress = 0f;
                host.LocalPaused = false;
                host.Ready = true;
            }

            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost) continue;
                m.Avatar = null;
                m.LifeState = CoopLifeState.Alive;
                m.Hp = 0;
                m.MaxHp = 3;
                m.Shp = 0;
                m.MaxShp = 3;
                m.ReviveProgress = 0f;
                m.LocalPaused = false;
                m.HasSavedRecord = false;
                m.PendingBattleJoin = false;
                // 0.8.5：新一局先清空上一局同步的真实拾取范围，等客户端 BattleJoin/Input 重新上报
                m.PickupRadius = 0f;
                // InBattleConnected 保持 false，等客户端 BattleJoin 后建立代理体
                m.InBattleConnected = false;
            }

            // 0.8.0：人机没有网络握手，战斗世界一就绪就由主机直接生成代理体并接管
            ResetHostBotRuntime();
            SpawnHostBotsForBattle(now);

            _localBaseline = CoopBuildBaseline.Capture(_localPlayer);
            CoopPause.ResetForSession();
            GameTimer gt = GameTimer.SharedInstance;
            _lastSentTimer = gt != null ? gt.timer : 0f;
            _lastSentTimeLimit = gt != null ? gt.timeLimit : -1f;
            _hostHp = ph.hp;
            _hostMaxHp = ph.maxHP;
            _hostShp = ph.shp;
            _statusText = "主机联机中（" + ConnectedLobbyPlayerCount + " 人）";
            UpdateHostAdvertisement();
            ResetFxRuntimeForNewBattle();
            string nameList = "";
            for (int i = 0; i < _members.Count; i++)
            {
                if (_members[i] == null) continue;
                if (nameList.Length > 0) nameList += ",";
                nameList += (_members[i].IsHost ? "[主]" : "[客]") + _members[i].Name;
            }
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] host battle world ready mode=" + _lobbyModeName + " map=" + _lobbyMapName + " members=" + _members.Count + " names=" + nameList);

            // 处理在主机加载场景期间就提前到达的 BattleJoin
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (!m.IsHost && m.PendingBattleJoin) CompleteMemberBattleJoin(m, now);
            }
        }

        // ---------------- 主机：战斗主循环 ----------------

        private void UpdateHostBattle(float now)
        {
            if (_localPlayer == null) _localPlayer = PlayerController.Instance;
            if (_localPlayer == null || _localPlayer.playerHealth == null)
            {
                HostNotifyLeftBattleAndEnd("主机角色丢失");
                return;
            }
            PlayerHealth ph = _localPlayer.playerHealth;
            _hostHp = _hostDowned ? 0 : ph.hp;
            _hostMaxHp = ph.maxHP;
            _hostShp = ph.shp;

            GameTimer gt = GameTimer.SharedInstance;
            if (gt != null)
            {
                _lastSentTimer = gt.timer;
                _lastSentTimeLimit = gt.timeLimit;
            }

            // 更新主机玩家自身在大厅成员表里的位置/血量（用于快照与救援判定）
            LobbyMember host = FindHostMember();
            if (host != null)
            {
                host.LifeState = _hostDowned ? CoopLifeState.Downed : CoopLifeState.Alive;
                host.Hp = _hostDowned ? 0 : ph.hp;
                host.MaxHp = ph.maxHP;
                host.Shp = ph.shp;
                host.MaxShp = ph.maxSHP;
                host.Pos = _localPlayer.transform.position;
                host.Facing = GetLocalFacing();
                host.Aim = GetLocalAimDir();
                host.ReviveProgress = _hostReviveProgress;
            }

            // 成员超时 → 离线尸体（保存退出前状态等待重连）
            float timeout = Mathf.Max(1.5f, LanCoopPlugin.PeerTimeout);
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || m.EndPoint == null) continue;
                if (!m.InBattleConnected && !m.PendingBattleJoin) continue;
                if (now - m.LastPacketAt > timeout)
                {
                    MarkMemberOffline(m, "超时（" + timeout.ToString("F1") + " 秒未收到数据）", now);
                }
            }

            // 代理体缺失兜底重建（防止场景或异常销毁）
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || !m.InBattleConnected || m.LifeState == CoopLifeState.Offline) continue;
                if (m.Avatar == null && _localPlayer != null)
                {
                    m.Avatar = CoopProxyAvatar.Create(_localPlayer, m.Pos, true, "NetProxy_" + m.Name, m.CharName, m.GunName);
                    if (m.LifeState == CoopLifeState.Downed)
                    {
                        m.Avatar.InitHostHealth(1, Mathf.Max(1, m.MaxHp), m.MaxShp, 0);
                        m.Avatar.SetHostDowned();
                        m.Avatar.SetPositionImmediate(m.Pos);
                    }
                    else
                    {
                        m.Avatar.InitHostHealth(Mathf.Max(1, m.Hp), Mathf.Max(1, m.MaxHp), m.MaxShp, m.Shp);
                        m.Avatar.ApplyPeerInput(m.Pos, m.Facing, m.Aim, m.MaxHp, m.MaxShp);
                    }
                }
            }

            bool paused = PauseController.isPaused;
            if (!paused)
            {
                // 0.8.0：先驱动人机走位/救援/开火，再结算救援与拾取，保证同帧位置用于后续权威判定
                UpdateHostBots(now, Time.deltaTime);
                UpdateHostRevives(Time.deltaTime, now);
                UpdateHostPickups(now);
                // 0.4.3：房客上报的技能伤害场（HarmfulOnContact）由主机权威对敌人做进入判定
                UpdateHostSkillFields(now);
            }

            // 全员倒地/离线且无存活者 → 判负
            if (!AnyPlayerAlive())
            {
                FailBattle("全员倒地，无人可救援");
                return;
            }

            if (now >= _nextSnapshotAt)
            {
                _nextSnapshotAt = now + 1f / Mathf.Max(5f, LanCoopPlugin.SnapshotRate);
                SendHostSnapshot();
            }
        }

        public bool HostPlayerAlive()
        {
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            return p != null && p.playerHealth != null && p.playerHealth.hp > 0 && !_hostDowned;
        }

        private bool AnyPlayerAlive()
        {
            if (HostPlayerAlive()) return true;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost) continue;
                // 0.8.0：人机也算存活玩家（只要未倒地），全灭判负要等真人与全部人机都倒地
                if (m.InBattleConnected && (m.IsBot || m.EndPoint != null) && m.LifeState == CoopLifeState.Alive && (m.Avatar == null || m.Avatar.Hp > 0)) return true;
            }
            return false;
        }

        // 主机本地玩家被打到 0 血：由 CombatState.OnDeath 补丁调用，转为倒地而不是直接结束
        public bool InterceptHostDeath()
        {
            if (!IsHostActive) return false;
            if (_hostDowned) return true;
            _hostDowned = true;
            _hostReviveProgress = 0f;
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p != null && p.playerHealth != null) p.playerHealth.hp = 0;
            LobbyMember host = FindHostMember();
            if (host != null)
            {
                host.LifeState = CoopLifeState.Downed;
                host.Hp = 0;
                host.ReviveProgress = 0f;
            }
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 主机玩家倒地，等待队友救援");
            return true;
        }

        // 主机侧客户端代理体受击：把代理体当前血量同步回成员权威数据，供大厅/快照/HUD 使用
        public void OnHostProxyHurt(CoopProxyAvatar avatar)
        {
            if (avatar == null || !IsHostActive) return;
            LobbyMember m = FindMemberByAvatar(avatar);
            if (m == null) return;
            m.Hp = avatar.Hp;
            m.Shp = avatar.Shp;
            m.MaxHp = avatar.MaxHp;
            m.MaxShp = avatar.MaxShp;
            if (m.LifeState == CoopLifeState.Alive && avatar.Hp > 0)
            {
                m.Pos = avatar.transform.position;
            }
        }

        // 主机侧客户端代理体血量归零：成员进入倒地状态（等待队友救援），清空救援进度
        public void OnHostProxyDowned(CoopProxyAvatar avatar)
        {
            if (avatar == null || !IsHostActive) return;
            LobbyMember m = FindMemberByAvatar(avatar);
            if (m == null) return;
            m.LifeState = CoopLifeState.Downed;
            m.Hp = 0;
            m.Shp = avatar.Shp;
            m.MaxHp = avatar.MaxHp;
            m.MaxShp = avatar.MaxShp;
            m.ReviveProgress = 0f;
            m.Pos = avatar.transform.position;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端代理体倒地: " + m.Name);
        }

        private LobbyMember FindMemberByAvatar(CoopProxyAvatar avatar)
        {
            if (avatar == null) return null;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m != null && m.Avatar == avatar) return m;
            }
            return null;
        }

        private Vector3 GetMemberWorldPos(LobbyMember m)
        {
            if (m == null) return Vector3.zero;
            if (m.Avatar != null) return m.Avatar.transform.position;
            return m.Pos;
        }

        private void UpdateHostRevives(float dt, float now)
        {
            float seconds = Mathf.Max(0.5f, LanCoopPlugin.ReviveSeconds);
            float radiusSqr = Mathf.Max(0.3f, LanCoopPlugin.ReviveRadius);
            radiusSqr *= radiusSqr;

            // 1. 主机倒地：由存活客户端代理体站在附近救援
            if (_hostDowned && _localPlayer != null)
            {
                Vector3 hostPos = _localPlayer.transform.position;
                int rescuers = 0;
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost || !m.InBattleConnected || (!m.IsBot && m.EndPoint == null) || m.Avatar == null) continue;
                    if (m.LifeState != CoopLifeState.Alive) continue;
                    if ((m.Avatar.transform.position - hostPos).sqrMagnitude <= radiusSqr) rescuers++;
                }
                if (rescuers > 0)
                {
                    _hostReviveProgress += dt * rescuers / seconds;
                    if (_hostReviveProgress >= 1f) ReviveHostLocal();
                }
            }

            // 2. 客户端成员倒地：由主机（若存活）与其他存活客户端代理体救援
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || !m.InBattleConnected || (!m.IsBot && m.EndPoint == null)) continue;
                if (m.LifeState != CoopLifeState.Downed) continue;
                Vector3 corpsePos = GetMemberWorldPos(m);
                int rescuers = 0;
                if (HostPlayerAlive() && _localPlayer != null)
                {
                    if ((_localPlayer.transform.position - corpsePos).sqrMagnitude <= radiusSqr) rescuers++;
                }
                for (int j = 0; j < _members.Count; j++)
                {
                    if (j == i) continue;
                    LobbyMember o = _members[j];
                    if (o.IsHost || !o.InBattleConnected || (!o.IsBot && o.EndPoint == null) || o.Avatar == null) continue;
                    if (o.LifeState != CoopLifeState.Alive) continue;
                    if ((o.Avatar.transform.position - corpsePos).sqrMagnitude <= radiusSqr) rescuers++;
                }
                if (rescuers > 0)
                {
                    m.ReviveProgress += dt * rescuers / seconds;
                    if (m.Avatar != null) m.Avatar.ReviveProgress = m.ReviveProgress;
                    if (m.ReviveProgress >= 1f) ReviveMember(m);
                }
            }
        }

        private void ReviveHostLocal()
        {
            _hostDowned = false;
            _hostReviveProgress = 0f;
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null) return;
            if (_localBaseline != null) _localBaseline.ApplyRevivePenalty(p, LanCoopPlugin.DropLevelsOnRevive, 1);
            else if (p.playerHealth != null) { p.playerHealth.hp = 1; p.playerHealth.shp = 0; }
            LobbyMember host = FindHostMember();
            if (host != null)
            {
                host.LifeState = CoopLifeState.Alive;
                host.Hp = p.playerHealth != null ? p.playerHealth.hp : 1;
                host.ReviveProgress = 0f;
            }
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 主机玩家被队友救起，掉 " + LanCoopPlugin.DropLevelsOnRevive + " 级并清空升级");
        }

        private void ReviveMember(LobbyMember m)
        {
            if (m == null || m.IsHost) return;
            m.LifeState = CoopLifeState.Alive;
            m.Hp = 1;
            m.Shp = 0;
            m.ReviveProgress = 0f;
            if (m.Avatar != null)
            {
                m.Avatar.ReviveHostSide(1);
                m.Avatar.ReviveProgress = 0f;
                // 客户端清空升级后最大血量会下降，下一次 Input 会带回新的 maxHp；先把上限对齐到当前代理体
                m.MaxHp = m.Avatar.MaxHp;
                m.MaxShp = m.Avatar.MaxShp;
            }
            if (m.EndPoint != null) _peer.SendReliable(m.EndPoint, MsgType.RevivePlayer, Array.Empty<byte>());
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 成员 " + m.Name + " 被队友救起");
        }

        private void FailBattle(string reason)
        {
            if (_runEndedSent) return;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 主机判定对局失败: " + reason);
            SendRunEndedInternal(false);
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            GameController gc = FindObjectOfType<GameController>();
            if (gc != null && !(gc.CurrentState is PlayerDeadState))
            {
                gc.ChangeState<PlayerDeadState>();
            }
            else if (p != null && p.playerHealth != null && p.playerHealth.hp > 0)
            {
                p.playerHealth.AutoKill();
            }
        }

        // 仅自动测试使用：房主强制判负，模拟全员死亡结算
        public void DebugForceFailBattleForTest()
        {
            if (!IsHostActive) return;
            FailBattle("自动测试强制全灭");
        }

        public void OnLocalRunEnded(bool survived)
        {
            if (!IsHostActive) return;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 主机本地对局结束 survived=" + survived + " -> 广播");
            SendRunEndedInternal(survived);
        }

        private void SendRunEndedInternal(bool survived)
        {
            if (_runEndedSent) return;
            _runEndedSent = true;
            byte[] payload = { (byte)(survived ? 1 : 0) };
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || m.EndPoint == null) continue;
                // 新一局结算后每个房客都要各自点“重玩”回到房间；房客先回来时会把该标记置回 true
                m.ReturnedToLobby = false;
                _peer?.SendReliable(m.EndPoint, MsgType.RunEnded, payload);
            }
            // 联机对局结束：保持会话存活直到有人点“重玩/返回房间”，由房主统一发起回大厅；
            // 不再自动 linger 销毁房间（旧逻辑 1.5 秒后拆房，导致点重玩只能走单人重开）。
            BeginEndedLinger(0f, "对局结束", false);
        }

        private void HostEndBattleAndClose(string reason)
        {
            if (_role != CoopRole.Host) return;
            if (_phase == CoopPhase.Lobby) { LeaveLobby(); return; }
            if (_phase != CoopPhase.Active && _phase != CoopPhase.LoadingBattle) return;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 房主退出，立即结束整局: " + reason);
            byte[] ended = { 0 };
            byte[] closed = { 1 };
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || m.EndPoint == null) continue;
                _peer?.SendReliable(m.EndPoint, MsgType.RunEnded, ended);
                _peer?.SendReliable(m.EndPoint, MsgType.RoomClosed, closed);
            }
            _runEndedSent = true;
            // 记录置为 Ended 之前是否处于对局中：BeginEndedLinger 会把 _phase 改成 Ended，之后判断会失效
            bool wasActive = _phase == CoopPhase.Active;
            BeginEndedLinger(Time.unscaledTime + 1.2f, reason, true);
            // 让房主本地也进入死亡结算，避免停在一个失去同步的战斗里
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (wasActive && p != null && p.playerHealth != null)
            {
                // _phase 已由 BeginEndedLinger 置为 Ended，死亡拦截补丁因此放行
                if (p.playerHealth.hp > 0) p.playerHealth.AutoKill();
                else
                {
                    GameController gc = FindObjectOfType<GameController>();
                    if (gc != null && !(gc.CurrentState is PlayerDeadState)) gc.ChangeState<PlayerDeadState>();
                }
            }
        }

        private void HostNotifyLeftBattleAndEnd(string reason)
        {
            if (_role != CoopRole.Host) return;
            if (_phase == CoopPhase.Active || _phase == CoopPhase.LoadingBattle)
            {
                byte[] ended = { 0 };
                byte[] closed = { 1 };
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost || m.EndPoint == null) continue;
                    _peer?.SendReliable(m.EndPoint, MsgType.RunEnded, ended);
                    _peer?.SendReliable(m.EndPoint, MsgType.RoomClosed, closed);
                }
                _runEndedSent = true;
            }
            BeginEndedLinger(Time.unscaledTime + 1.0f, reason, true);
        }

        private void BeginEndedLinger(float until, string reason, bool toIdle)
        {
            _phase = CoopPhase.Ended;
            _endedUntil = until;
            _lingerToIdle = toIdle;
            _lingerReason = reason;
            if (_advertiser != null) _advertiser.SetAdvertisement(null);
            _statusText = reason;
        }

        // ---------------- 主机：地面拾取物统一结算 ----------------

        private void RefreshHostPickupList()
        {
            Pickup[] all = FindObjectsOfType<Pickup>();
            _pickupSeenIds.Clear();
            for (int i = 0; i < all.Length; i++)
            {
                Pickup pk = all[i];
                if (pk == null || !pk.gameObject.activeInHierarchy) continue;
                int id = pk.gameObject.GetInstanceID();
                if (!_hostPickups.ContainsKey(id))
                {
                    HostPickupEntry entry = new HostPickupEntry
                    {
                        Pickup = pk,
                        Kind = 255,
                    };
                    entry.Kind = ClassifyPickup(pk);
                    if (entry.Kind > 2) continue; // 只接管原版 XP/HP/SHP 拾取物
                    entry.NetId = GetNetId(pk.gameObject, _pickupNetIds);
                    // 0.8.5：记录拾取物自身碰撞半径，和玩家实际拾取范围相加
                    entry.ColliderRadius = CoopPickupRange.PickupColliderRadius(pk);
                    _hostPickups[id] = entry;
                }
                _pickupSeenIds.Add(id);
            }
            if (_hostPickups.Count > 0)
            {
                List<int> stale = null;
                foreach (var kv in _hostPickups)
                {
                    if (!_pickupSeenIds.Contains(kv.Key))
                    {
                        if (stale == null) stale = new List<int>();
                        stale.Add(kv.Key);
                    }
                }
                if (stale != null) for (int i = 0; i < stale.Count; i++) _hostPickups.Remove(stale[i]);
            }
            _hostPickupList.Clear();
            foreach (var kv in _hostPickups) _hostPickupList.Add(kv.Value);
        }

        private static byte ClassifyPickup(Pickup pk)
        {
            if (pk is XPPickup) return 0;
            if (pk is HPPickup) return 1;
            if (pk is SHPPickup) return 2;
            return 255;
        }

        private void UpdateHostPickups(float now)
        {
            if (now >= _nextPickupScanAt)
            {
                _nextPickupScanAt = now + Mathf.Max(0.05f, LanCoopPlugin.PickupScanInterval);
                RefreshHostPickupList();
            }
            if (_hostPickupList.Count == 0) return;
            // 0.8.5：不再使用固定半径；优先读取本机玩家真实 PickupRange 碰撞体的世界半径（含升级/Buff 缩放），
            // 只有碰撞体缺失时才退回配置兜底值。人机没有属性升级，用原版基础半径。
            float fallbackRadius = Mathf.Max(0.3f, LanCoopPlugin.PickupRadius);
            PlayerController localPickupOwner = _localPlayer;
            float hostRadius = GetLocalPlayerPickupRadius(localPickupOwner);
            if (hostRadius <= 0.001f) hostRadius = fallbackRadius;
            float botBaseRadius = CoopPickupRange.BaseRadius(GetCachedPickupCollider(localPickupOwner));
            if (botBaseRadius <= 0.001f) botBaseRadius = fallbackRadius;

            for (int i = _hostPickupList.Count - 1; i >= 0; i--)
            {
                HostPickupEntry entry = _hostPickupList[i];
                if (entry == null || entry.Pickup == null || !entry.Pickup.gameObject.activeInHierarchy)
                {
                    _hostPickupList.RemoveAt(i);
                    continue;
                }

                // 0.4.3：已被认领的拾取物正在飞向拾取者，期间仍留在列表与快照里让房客看到吸附动画
                if (entry.Claimed)
                {
                    float duration = Mathf.Max(0.05f, LanCoopPlugin.PickupFlyDuration);
                    float t = Mathf.Clamp01((now - entry.FlightStartTime) / duration);
                    Vector3 target = entry.FlightTargetPos;
                    if (entry.FlightToMember)
                    {
                        if (entry.FlightMember != null && entry.FlightMember.Avatar != null)
                            target = entry.FlightMember.Avatar.transform.position;
                    }
                    else if (_localPlayer != null)
                    {
                        target = _localPlayer.transform.position;
                    }
                    // smoothstep 缓动：起步柔和、到达前减速，接近原版吸附观感
                    float eased = t * t * (3f - 2f * t);
                    entry.Pickup.transform.position = Vector3.Lerp(entry.FlightStartPos, target, eased);
                    if (t >= 1f)
                    {
                        if (entry.FlightToMember)
                        {
                            if (entry.FlightMember != null && (entry.FlightMember.IsBot || entry.FlightMember.EndPoint != null)
                                && entry.FlightMember.LifeState == CoopLifeState.Alive)
                            {
                                AwardPickupToMember(entry.FlightMember, entry.AwardKind, entry.AwardAmount);
                            }
                        }
                        else
                        {
                            AwardPickupToHost(entry.AwardKind, entry.AwardAmount);
                        }
                        _hostPickups.Remove(entry.Pickup.gameObject.GetInstanceID());
                        entry.Pickup.gameObject.SetActive(false);
                        _hostPickupList.RemoveAt(i);
                    }
                    continue;
                }

                Vector3 ppos = entry.Pickup.transform.position;
                // 原版触发条件：玩家 Pickupper 碰撞体与拾取物碰撞体重叠，所以判定距离 = 玩家半径 + 拾取物半径
                float pickupColliderRadius = entry.ColliderRadius > 0f ? entry.ColliderRadius : 0f;
                float bestSqr = float.MaxValue;
                int bestKind = -1; // 0 host, 1 member
                LobbyMember bestMember = null;

                if (HostPlayerAlive() && _localPlayer != null)
                {
                    float d = (_localPlayer.transform.position - ppos).sqrMagnitude;
                    float reach = hostRadius + pickupColliderRadius;
                    if (d <= reach * reach && d <= bestSqr) { bestSqr = d; bestKind = 0; bestMember = null; }
                }
                for (int mi = 0; mi < _members.Count; mi++)
                {
                    LobbyMember m = _members[mi];
                    if (m.IsHost || !m.InBattleConnected || (!m.IsBot && m.EndPoint == null) || m.LifeState != CoopLifeState.Alive) continue;
                    // 人机没有经验/升级系统，不去抢经验球，只允许拾取回血/护盾
                    if (m.IsBot && entry.Kind == 0) continue;
                    if (m.Avatar == null) continue;
                    // 房客使用其随 Input/BattleJoin 上报的真实世界半径（含升级缩放）；尚未上报时退回兜底半径
                    float memberRadius = m.IsBot ? botBaseRadius
                        : (m.PickupRadius > 0.001f ? m.PickupRadius : fallbackRadius);
                    float reach = memberRadius + pickupColliderRadius;
                    float d = (m.Avatar.transform.position - ppos).sqrMagnitude;
                    if (d <= reach * reach && d < bestSqr) { bestSqr = d; bestKind = 1; bestMember = m; }
                }
                if (bestKind < 0) continue;

                float amount = 1f;
                if (entry.Kind == 0 && entry.Pickup is XPPickup xpPickup) amount = xpPickup.amount;
                else if (entry.Kind == 1 && entry.Pickup is HPPickup hpPickup) amount = hpPickup.amount;
                else if (entry.Kind == 2) amount = 1f;

                // 0.4.3：先锁定归属并录制飞行起点/目标，不立刻结算；关闭碰撞体防止再次被认领
                entry.Claimed = true;
                entry.AwardKind = entry.Kind;
                entry.AwardAmount = amount;
                entry.FlightToMember = bestKind == 1;
                entry.FlightMember = bestMember;
                entry.FlightStartTime = now;
                entry.FlightStartPos = ppos;
                entry.FlightTargetPos = bestKind == 0 || _localPlayer == null
                    ? (_localPlayer != null ? _localPlayer.transform.position : ppos)
                    : (bestMember != null && bestMember.Avatar != null ? bestMember.Avatar.transform.position : ppos);
                Collider2D[] cols = entry.Pickup.GetComponentsInChildren<Collider2D>(true);
                for (int ci = 0; ci < cols.Length; ci++)
                {
                    if (cols[ci] != null) cols[ci].enabled = false;
                }
            }
        }

        /// <summary>0.8.5：取本机玩家的 PickupRange 碰撞体引用（同一玩家只查一次，升级只改缩放不影响引用）。</summary>
        private Collider2D GetCachedPickupCollider(PlayerController p)
        {
            if (p == null)
            {
                _localPickupCollider = null;
                _localPickupColliderOwner = null;
                return null;
            }
            if (_localPickupColliderOwner != p || _localPickupCollider == null)
            {
                _localPickupColliderOwner = p;
                _localPickupCollider = CoopPickupRange.FindPickupper(p);
            }
            return _localPickupCollider;
        }

        /// <summary>0.8.5：本机玩家当前真实拾取范围世界半径（随升级/Buff 缩放实时变化）；缺失返回 0。</summary>
        private float GetLocalPlayerPickupRadius(PlayerController p)
        {
            return CoopPickupRange.WorldRadius(GetCachedPickupCollider(p));
        }

        private void AwardPickupToHost(byte kind, float amount)
        {
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null) return;
            PlayerHealth ph = p.playerHealth;
            if (kind == 0)
            {
                PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
                if (xp != null) xp.GainXP(amount);
            }
            else if (kind == 1 && ph != null)
            {
                ph.Heal(Mathf.Max(1, Mathf.RoundToInt(amount)));
            }
            else if (kind == 2 && ph != null)
            {
                ph.shp = Mathf.Clamp(ph.shp + 1, 0, ph.maxSHP);
            }
        }

        private void AwardPickupToMember(LobbyMember m, byte kind, float amount)
        {
            if (m == null || (!m.IsBot && m.EndPoint == null)) return;
            LobbyMember host = FindHostMember();
            // 主机端先落地到代理体权威状态，并把“结算后的绝对值”随可靠消息一起发给客户端，避免与快照先后顺序造成重复加血
            int newHp = m.Avatar != null ? m.Avatar.Hp : m.Hp;
            int newShp = m.Avatar != null ? m.Avatar.Shp : m.Shp;
            int maxHp = m.Avatar != null ? m.Avatar.MaxHp : m.MaxHp;
            int maxShp = m.Avatar != null ? m.Avatar.MaxShp : m.MaxShp;
            if (kind == 1)
            {
                newHp = Mathf.Clamp(newHp + Mathf.Max(1, Mathf.RoundToInt(amount)), 1, Mathf.Max(1, maxHp));
            }
            else if (kind == 2)
            {
                newShp = Mathf.Clamp(newShp + 1, 0, Mathf.Max(0, maxShp));
            }
            if (m.Avatar != null)
            {
                m.Avatar.Hp = newHp;
                m.Avatar.Shp = newShp;
            }
            m.Hp = newHp;
            m.Shp = newShp;
            // 人机奖励只在主机侧生效，不需要发网络消息
            if (m.IsBot) return;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(kind);
                w.Write(amount);
                w.Write(newHp);
                w.Write(newShp);
                _peer.SendReliable(m.EndPoint, MsgType.PickupAward, ms.ToArray());
            }
            // 给主机本地玩家反馈：声音/日志可省略
        }

        // ---------------- 主机：快照发送 ----------------

        private void RefreshPoolCaches()
        {
            float now = Time.unscaledTime;
            ObjectPooler op = ObjectPooler.SharedInstance;
            if (op == null) return;
            if (now < _nextPoolRefreshAt && _lastPoolItemCount == op.itemDictionary.Count) return;
            _nextPoolRefreshAt = now + 1f;
            _lastPoolItemCount = op.itemDictionary.Count;
            _projectileTags.Clear();
            _objectTagMap.Clear();
            foreach (var kv in op.itemDictionary)
            {
                string tag = kv.Key;
                ObjectPoolItem item = kv.Value;
                if (item == null || item.objectToPool == null) continue;
                bool isProjectile = item.objectToPool.GetComponent<Projectile>() != null
                    || tag.IndexOf("Projectile", StringComparison.OrdinalIgnoreCase) >= 0;
                if (isProjectile) _projectileTags.Add(tag);
                if (op.pooledObjectsDictionary.TryGetValue(tag, out List<GameObject> list))
                {
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (list[i] != null) _objectTagMap[list[i].GetGameInstanceIdCompat()] = tag;
                    }
                }
            }
        }

        private void SendHostSnapshot()
        {
            if (_localPlayer == null || _localPlayer.playerHealth == null) return;
            PlayerHealth ph = _localPlayer.playerHealth;
            GameTimer timer = GameTimer.SharedInstance;
            RefreshPoolCaches();
            // 0.4.2：速度采样与位置差兜底共用同一时间基准
            float motionNow = Time.time;

            using (MemoryStream ms = new MemoryStream(8192))
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                _frameId++;
                w.Write(_frameId);
                w.Write(timer != null ? timer.timer : 0f);
                w.Write(timer != null ? timer.timeLimit : -1f);

                // 玩家列表（含主机自己、所有在线客户端、离线尸体）
                int playerCount = 1;
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost) continue;
                    if (m.InBattleConnected || m.LifeState == CoopLifeState.Offline || m.HasSavedRecord) playerCount++;
                }
                w.Write((ushort)playerCount);

                LobbyMember host = FindHostMember();
                bool hostFiring = false;
                try { hostFiring = _localPlayer.gun != null && _localPlayer.gun.isShooting; } catch { }
                WriteSnapshotPlayer(w, host != null ? host.PlayerId : LocalPlayerId, true,
                    _localPlayer.transform.position, GetLocalFacing(), GetLocalAimDir(),
                    _hostDowned ? 0 : ph.hp, ph.maxHP, ph.shp, ph.maxSHP,
                    _hostDowned ? CoopLifeState.Downed : CoopLifeState.Alive, _hostReviveProgress,
                    string.IsNullOrEmpty(_localName) ? (host != null ? host.Name : "") : _localName,
                    host != null ? host.CharName : "",
                    host != null ? host.GunName : "",
                    hostFiring);

                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost) continue;
                    if (!m.InBattleConnected && m.LifeState != CoopLifeState.Offline && !m.HasSavedRecord) continue;
                    CoopLifeState st = m.LifeState;
                    if (m.Avatar != null && st != CoopLifeState.Offline)
                    {
                        // 代理体权威血量优先
                        m.Hp = m.Avatar.Hp;
                        m.MaxHp = m.Avatar.MaxHp;
                        m.Shp = m.Avatar.Shp;
                        m.MaxShp = m.Avatar.MaxShp;
                    }
                    int hp = st == CoopLifeState.Alive ? Mathf.Max(0, m.Hp) : 0;
                    int shp = st == CoopLifeState.Alive ? Mathf.Max(0, m.Shp) : 0;
                    float progress = st == CoopLifeState.Downed ? m.ReviveProgress : 0f;
                    bool memberFiring = st == CoopLifeState.Alive && Time.unscaledTime <= m.NetFiringUntil;
                    WriteSnapshotPlayer(w, m.PlayerId, false, m.Pos, m.Facing, m.Aim, hp, Mathf.Max(1, m.MaxHp), shp, Mathf.Max(0, m.MaxShp), st, progress, m.Name, m.CharName, m.GunName, memberFiring);
                }

                // 敌人：同步所有激活的 AIComponent（包含场景里不在对象池的静态树 PF_TreeMonster），
                // 池内对象优先用对象池 tag，其余用标准化后的预制体名（客户端按名字找模板克隆）。
                List<AIComponent> enemies = AIController.SharedInstance != null ? AIController.SharedInstance.enemies : null;
                int enemyCount = 0;
                if (enemies != null)
                {
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        AIComponent ai = enemies[i];
                        if (ai != null && ai.gameObject.activeInHierarchy) enemyCount++;
                    }
                }
                w.Write((ushort)Mathf.Min(enemyCount, ushort.MaxValue));
                int written = 0;
                int extrapolatableEnemies = 0;
                if (enemies != null)
                {
                    for (int i = 0; i < enemies.Count && written < enemyCount && written < ushort.MaxValue; i++)
                    {
                        AIComponent ai = enemies[i];
                        if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                        string tag;
                        if (!_objectTagMap.TryGetValue(ai.gameObject.GetInstanceID(), out tag) || string.IsNullOrEmpty(tag))
                        {
                            tag = NormalizeAssetName(ai.gameObject.name);
                            if (string.IsNullOrEmpty(tag)) tag = "PF_TreeMonster";
                        }
                        Transform t = ai.transform;
                        int netId = GetNetId(ai.gameObject, _enemyNetIds);
                        _hostEnemyByNetId[netId] = ai;
                        w.Write(netId);
                        w.Write(tag);
                        w.Write(t.position.x); w.Write(t.position.y);
                        w.Write(t.rotation.eulerAngles.z);
                        w.Write(t.localScale.x); w.Write(t.localScale.y);
                        // 动画状态（0 层当前状态 + 归一化时间）：客户端木偶按状态哈希同步行走/攻击/蓄力等动画
                        int stateHash = 0;
                        float stateTime = 0f;
                        Animator anim = ai.animator;
                        if (anim == null) anim = ai.GetComponentInChildren<Animator>();
                        if (anim != null && anim.isActiveAndEnabled && anim.runtimeAnimatorController != null)
                        {
                            AnimatorStateInfo si = anim.GetCurrentAnimatorStateInfo(0);
                            stateHash = si.fullPathHash;
                            stateTime = si.normalizedTime;
                        }
                        w.Write(stateHash);
                        w.Write(stateTime);
                        // 0.4.2 / 协议 v5：速度 + 可外推标志（冻结/特殊蓄力中不外推，避免冲刺/蓄力期间预测错位）
                        // 0.6.0 / 协议 v9：motionFlags bit1 表示主机冻结标记；随后追加 HP / maxHP / 最近伤害类型
                        // 0.7.0 / 协议 v10：motionFlags bit2=燃烧、bit3=诅咒（主机真实状态与房客状态镜像合并后的查询结果）
                        Vector3 enemyVel = SampleHostVelocity(ai.gameObject, netId, false, motionNow);
                        bool hostBurning = false;
                        bool hostCursed = false;
                        try
                        {
                            BurnSystem hostBurn = BurnSystem.SharedInstance;
                            if (hostBurn != null) hostBurning = hostBurn.IsBurning(ai.gameObject);
                        }
                        catch { }
                        try
                        {
                            CurseSystem hostCurse = CurseSystem.Instance;
                            if (hostCurse != null) hostCursed = hostCurse.IsCursed(ai.gameObject);
                        }
                        catch { }
                        byte enemyFlags = (byte)(((!ai.frozen && ai.specialTimer <= 0f) ? 1 : 0)
                            | (ai.frozen ? 2 : 0) | (hostBurning ? 4 : 0) | (hostCursed ? 8 : 0));
                        w.Write(enemyVel.x); w.Write(enemyVel.y);
                        w.Write(enemyFlags);
                        WriteSnapshotEnemyShadowState(w, ai, netId);
                        if ((enemyFlags & 1) != 0 && enemyVel.sqrMagnitude > 0.01f) extrapolatableEnemies++;
                        written++;
                    }
                }
                LastEnemyCount = written;
                LastExtrapolatableEnemyCount = extrapolatableEnemies;

                // 弹体
                int bulletCount = 0;
                ObjectPooler op = ObjectPooler.SharedInstance;
                if (op != null)
                {
                    for (int ti = 0; ti < _projectileTags.Count; ti++)
                    {
                        string tag = _projectileTags[ti];
                        if (!op.pooledObjectsDictionary.TryGetValue(tag, out List<GameObject> objs)) continue;
                        for (int j = 0; j < objs.Count; j++)
                        {
                            GameObject go = objs[j];
                            if (go != null && go.activeInHierarchy) bulletCount++;
                        }
                    }
                }
                w.Write((ushort)Mathf.Min(bulletCount, ushort.MaxValue));
                int bWritten = 0;
                int movingBullets = 0;
                if (op != null)
                {
                    for (int ti = 0; ti < _projectileTags.Count && bWritten < bulletCount; ti++)
                    {
                        string tag = _projectileTags[ti];
                        if (!op.pooledObjectsDictionary.TryGetValue(tag, out List<GameObject> objs)) continue;
                        for (int j = 0; j < objs.Count && bWritten < bulletCount; j++)
                        {
                            GameObject go = objs[j];
                            if (go == null || !go.activeInHierarchy) continue;
                            Transform t = go.transform;
                            int netId = GetNetId(go, _bulletNetIds);
                            w.Write(netId);
                            w.Write(tag);
                            w.Write(t.position.x); w.Write(t.position.y);
                            w.Write(t.rotation.eulerAngles.z);
                            w.Write(t.localScale.x); w.Write(t.localScale.y);
                            // 0.4.2 / 协议 v5：弹体速度 + 发起玩家 pid + 客户端开火 shotId（shotId=0 表示主机原生弹体）
                            Vector3 bulletVel = SampleHostVelocity(go, netId, true, motionNow);
                            w.Write(bulletVel.x); w.Write(bulletVel.y);
                            uint shotOwnerPid;
                            uint shotId = GetHostBulletShotBinding(netId, out shotOwnerPid);
                            w.Write(shotOwnerPid);
                            w.Write(shotId);
                            if (bulletVel.sqrMagnitude > 0.01f) movingBullets++;
                            bWritten++;
                        }
                    }
                }
                LastBulletCount = bWritten;
                LastMovingBulletCount = movingBullets;

                // 地面拾取物：0.4.3 按实际激活条目计数并回填，避免写出的 count 包含已失活条目导致客户端整包错位
                int pkActive = 0;
                for (int i = 0; i < _hostPickupList.Count; i++)
                {
                    HostPickupEntry e = _hostPickupList[i];
                    if (e != null && e.Pickup != null && e.Pickup.gameObject.activeInHierarchy) pkActive++;
                }
                int pkToWrite = Mathf.Min(pkActive, ushort.MaxValue);
                w.Write((ushort)pkToWrite);
                int pkWritten = 0;
                for (int i = 0; i < _hostPickupList.Count && pkWritten < pkToWrite; i++)
                {
                    HostPickupEntry e = _hostPickupList[i];
                    if (e == null || e.Pickup == null || !e.Pickup.gameObject.activeInHierarchy) continue;
                    Vector3 pp = e.Pickup.transform.position;
                    w.Write(e.NetId);
                    w.Write(e.Kind);
                    w.Write(pp.x); w.Write(pp.y);
                    pkWritten++;
                }

                byte[] payload = ms.ToArray();
                LastSnapshotBytes = payload.Length;
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost || !m.InBattleConnected || m.EndPoint == null) continue;
                    _peer.SendSnapshot(m.EndPoint, _frameId, payload);
                }
            }
        }

        private static void WriteSnapshotPlayer(BinaryWriter w, uint pid, bool isHost, Vector3 pos, float facing, Vector2 aim,
            int hp, int maxHp, int shp, int maxShp, CoopLifeState lifeState, float reviveProgress, string name, string charName, string gunName, bool firing)
        {
            w.Write(pid);
            w.Write((byte)(isHost ? 1 : 0));
            w.Write(pos.x); w.Write(pos.y);
            w.Write(facing);
            WriteVec(w, aim);
            w.Write(hp); w.Write(maxHp); w.Write(shp); w.Write(maxShp);
            w.Write((byte)lifeState);
            w.Write(reviveProgress);
            w.Write(name ?? "");
            w.Write(charName ?? "");
            w.Write(gunName ?? "");
            w.Write((byte)(firing ? 1 : 0));
        }

        private static SnapshotPlayer ReadSnapshotPlayer(BinaryReader r)
        {
            SnapshotPlayer p = new SnapshotPlayer();
            p.PlayerId = r.ReadUInt32();
            p.IsHost = r.ReadByte() != 0;
            float x = r.ReadSingle(), y = r.ReadSingle();
            p.Pos = new Vector3(x, y, 0f);
            p.Facing = r.ReadSingle();
            p.Aim = ReadVec(r);
            p.Hp = r.ReadInt32(); p.MaxHp = r.ReadInt32(); p.Shp = r.ReadInt32(); p.MaxShp = r.ReadInt32();
            p.LifeState = (CoopLifeState)r.ReadByte();
            p.ReviveProgress = r.ReadSingle();
            p.Name = r.ReadString();
            p.CharName = r.ReadString();
            p.GunName = r.ReadString();
            p.Firing = r.ReadByte() != 0;
            return p;
        }

        private int GetNetId(GameObject go, Dictionary<int, int> map)
        {
            int instanceId = go.GetInstanceID();
            int netId;
            if (!map.TryGetValue(instanceId, out netId))
            {
                netId = _nextNetId++;
                map[instanceId] = netId;
            }
            return netId;
        }

        // ---------------- 主机：接收输入/开火/BattleJoin ----------------

        private void HandleInput(byte[] payload, IPEndPoint from)
        {
            if (_role != CoopRole.Host) return;
            LobbyMember m = FindMemberByEndPoint(from);
            if (m == null || m.IsHost) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                float x = r.ReadSingle(), y = r.ReadSingle();
                float facing = r.ReadSingle();
                Vector2 aim = ReadVec(r);
                int maxHp = r.ReadInt32();
                int maxShp = r.ReadInt32();
                // 0.8.5（协议 v12）：读取房客上报的真实拾取范围世界半径（旧长度缺省为 0，走兜底）
                if (ms.Position < ms.Length)
                {
                    float reportedPickupRadius = r.ReadSingle();
                    if (reportedPickupRadius > 0.001f) m.PickupRadius = Mathf.Clamp(reportedPickupRadius, 0.3f, 20f);
                }
                Vector3 pos = new Vector3(x, y, 0f);
                if (m.LifeState == CoopLifeState.Alive)
                {
                    m.Pos = pos;
                    m.Facing = facing;
                    m.Aim = aim;
                }
                if (m.Avatar != null)
                {
                    m.Avatar.ApplyPeerInput(pos, facing, aim, maxHp, maxShp);
                }
            }
        }

        private void HandleBattleJoin(byte[] payload, IPEndPoint from, float now)
        {
            if (_role != CoopRole.Host) return;
            if (_phase != CoopPhase.Active && _phase != CoopPhase.LoadingBattle) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                int proto = r.ReadInt32();
                if (proto != ProtocolVersion) return;
                uint pid = r.ReadUInt32();
                LobbyMember m = FindMemberById(pid);
                if (m == null || m.IsHost) return;
                if (m.EndPoint == null || m.EndPoint.Port != from.Port || !m.EndPoint.Address.Equals(from.Address)) return;
                float x = r.ReadSingle(), y = r.ReadSingle();
                float facing = r.ReadSingle();
                Vector2 aim = ReadVec(r);
                int hp = r.ReadInt32(), maxHp = r.ReadInt32(), maxShp = r.ReadInt32(), shp = r.ReadInt32();
                bool downed = r.ReadByte() != 0;
                int level = r.ReadInt32();
                // 0.8.5（协议 v12）：读取房客进战时的真实拾取范围世界半径
                float reportedPickupRadius = r.ReadSingle();
                m.PendingPickupRadius = reportedPickupRadius > 0.001f ? Mathf.Clamp(reportedPickupRadius, 0.3f, 20f) : 0f;

                m.PendingPos = new Vector3(x, y, 0f);
                m.PendingFacing = facing;
                m.PendingAim = aim;
                m.PendingMaxHp = Mathf.Clamp(maxHp, 1, 20);
                m.PendingMaxShp = Mathf.Clamp(maxShp, 0, 20 - m.PendingMaxHp);
                m.PendingHp = downed ? 0 : Mathf.Clamp(hp, 1, m.PendingMaxHp);
                m.PendingShp = downed ? 0 : Mathf.Clamp(shp, 0, m.PendingMaxShp);
                m.PendingLevel = level;

                if (m.InBattleConnected && !m.HasSavedRecord && !m.PendingBattleJoin)
                {
                    // 重复/重传的 BattleJoin：直接补发 BattleResume，不重置玩家状态
                    SendBattleResume(m);
                    return;
                }
                m.PendingBattleJoin = true;
                if (_phase == CoopPhase.Active)
                {
                    CompleteMemberBattleJoin(m, now);
                }
                else
                {
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 主机尚未就绪，暂存 BattleJoin: " + m.Name);
                }
            }
        }

        private void SendBattleResume(LobbyMember m)
        {
            if (m == null || m.EndPoint == null || _peer == null) return;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                w.Write(_lastSentTimer);
                w.Write(_lastSentTimeLimit);
                _peer.SendReliable(m.EndPoint, MsgType.BattleResume, ms.ToArray());
            }
            // 同步当前暂停聚合状态
            _peer.SendReliable(m.EndPoint, MsgType.Pause, new[] { (byte)(ComputeAggregatePause() ? 1 : 0) });
        }

        private void CompleteMemberBattleJoin(LobbyMember m, float now)
        {
            if (m == null || m.IsHost) return;
            m.PendingBattleJoin = false;
            bool restored = m.HasSavedRecord;
            if (restored)
            {
                m.LifeState = m.SavedLifeState == CoopLifeState.Offline ? CoopLifeState.Alive : m.SavedLifeState;
                m.MaxHp = Mathf.Clamp(m.SavedMaxHp, 1, 20);
                m.MaxShp = Mathf.Clamp(m.SavedMaxShp, 0, 20 - m.MaxHp);
                if (m.LifeState == CoopLifeState.Downed)
                {
                    m.Hp = 0;
                    m.Shp = 0;
                    m.ReviveProgress = m.SavedReviveProgress;
                }
                else
                {
                    m.Hp = Mathf.Clamp(m.SavedHp, 1, m.MaxHp);
                    m.Shp = Mathf.Clamp(m.SavedShp, 0, m.MaxShp);
                    m.ReviveProgress = 0f;
                }
                m.Pos = m.SavedPos;
                m.Facing = m.SavedFacing;
                m.Aim = m.SavedAim;
                m.HasSavedRecord = false;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 重连恢复退出前状态: " + m.Name + " state=" + m.LifeState + " hp=" + m.Hp + "/" + m.MaxHp + " pos=" + m.Pos.ToString("F1"));
            }
            else
            {
                m.MaxHp = Mathf.Clamp(m.PendingMaxHp, 1, 20);
                m.MaxShp = Mathf.Clamp(m.PendingMaxShp, 0, 20 - m.MaxHp);
                m.Hp = Mathf.Clamp(m.PendingHp, 1, m.MaxHp);
                m.Shp = Mathf.Clamp(m.PendingShp, 0, m.MaxShp);
                m.LifeState = CoopLifeState.Alive;
                m.Pos = m.PendingPos;
                m.Facing = m.PendingFacing;
                m.Aim = m.PendingAim;
                m.ReviveProgress = 0f;
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 新成员加入战斗: " + m.Name + " hp=" + m.Hp + "/" + m.MaxHp + " pos=" + m.Pos.ToString("F1"));
            }
            // 0.8.5：用 BattleJoin 携带的真实拾取范围初始化房客半径（重连恢复也刷新）
            if (m.PendingPickupRadius > 0.001f) m.PickupRadius = m.PendingPickupRadius;

            if (m.Avatar != null)
            {
                Destroy(m.Avatar.gameObject);
                m.Avatar = null;
            }
            PlayerController local = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (local != null)
            {
                m.Avatar = CoopProxyAvatar.Create(local, m.Pos, true, "NetProxy_" + m.Name, m.CharName, m.GunName);
                if (m.LifeState == CoopLifeState.Downed)
                {
                    m.Avatar.InitHostHealth(1, Mathf.Max(1, m.MaxHp), m.MaxShp, 0);
                    m.Avatar.SetHostDowned();
                    m.Avatar.ReviveProgress = m.ReviveProgress;
                    m.Avatar.SetPositionImmediate(m.Pos);
                }
                else
                {
                    m.Avatar.InitHostHealth(Mathf.Max(1, m.Hp), Mathf.Max(1, m.MaxHp), m.MaxShp, m.Shp);
                    m.Avatar.ApplyPeerInput(m.Pos, m.Facing, m.Aim, m.MaxHp, m.MaxShp);
                }
            }
            m.InBattleConnected = true;
            m.LastPacketAt = now;
            m.LocalPaused = false;
            SendBattleResume(m);
            _nextSnapshotAt = 0f;
            CoopPause.OnHostMemberPauseChanged(now, "成员加入战斗");
        }

        private void HandleFire(byte[] payload, IPEndPoint from)
        {
            LobbyMember m = FindMemberByEndPoint(from);
            if (m == null || m.IsHost) return;
            if (m.LifeState != CoopLifeState.Alive || m.Avatar == null || !m.InBattleConnected) return;
            // 远端开火视觉：记录开火窗口（快照据此发 Firing 给其他客户端），并立即在主机端代理枪上触发开火动画
            m.NetFiringUntil = Time.unscaledTime + 0.3f;
            m.Avatar.TriggerShoot();
            ProjectileFactory pf = ProjectileFactory.SharedInstance;
            if (pf == null) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                string tag = r.ReadString();
                ProjectileRecipe recipe = new ProjectileRecipe
                {
                    damage = r.ReadSingle(),
                    projectileSpeed = r.ReadSingle(),
                    size = r.ReadSingle(),
                    knockback = r.ReadSingle(),
                    bounce = r.ReadInt32(),
                    piercing = r.ReadInt32(),
                };
                Vector2 dir = ReadVec(r);
                float px = r.ReadSingle(), py = r.ReadSingle(), pz = r.ReadSingle();
                float damageMultiplier = r.ReadSingle();
                bool isSecondary = r.ReadByte() != 0;
                // 0.4.2 / 协议 v5：客户端开火请求的 shotId，用于把本地预测弹道与主机权威弹体匹配起来
                uint shotId = r.ReadUInt32();

                string resolved = ResolveProjectilePoolTag(tag);
                if (resolved == null)
                {
                    FireRequestsRejected++;
                    if (!_loggedMissingPool)
                    {
                        _loggedMissingPool = true;
                        LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] cannot resolve client bullet pool '" + tag + "', fire request dropped");
                    }
                    return;
                }
                recipe.objectPoolTag = resolved;
                recipe.owner = m.Avatar.gameObject;
                if (dir.sqrMagnitude < 0.0001f) dir = Vector2.right;
                Projectile proj = pf.SpawnProjectile(recipe, dir, new Vector3(px, py, pz), damageMultiplier, isSecondary);
                if (proj != null)
                {
                    FireRequestsAccepted++;
                    // 0.4.2：把 (客户端玩家, shotId) 绑定到刚生成的权威弹体，随下一帧快照回传用于接管预测木偶
                    BindHostClientShot(proj.gameObject, shotId, m.PlayerId);
                }
                else FireRequestsRejected++;
            }
        }

        public bool TrySendClientFire(ProjectileRecipe recipe, Vector2 direction, Vector3 position, float damageMultiplier, bool isSecondary)
        {
            // 0.4.3：枪械开火仍要求弹体 owner 是本地玩家；技能直接生成的池化弹体走 TrySendClientSkillFire 跳过这项检查
            return TrySendClientFireInternal(recipe, direction, position, damageMultiplier, isSecondary, true);
        }

        internal bool TrySendClientFireInternal(ProjectileRecipe recipe, Vector2 direction, Vector3 position, float damageMultiplier, bool isSecondary, bool requireLocalOwner)
        {
            if (!IsClientActive || recipe == null) return false;
            if (string.IsNullOrEmpty(recipe.objectPoolTag)) return false;
            PlayerController local = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (requireLocalOwner && (local == null || recipe.owner != local.gameObject)) return false;
            // 0.4.2：本次开火请求的唯一 shotId（本地预测弹道与主机权威弹体匹配用）
            uint shotId = AllocateClientShotId();
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(recipe.objectPoolTag);
                w.Write(recipe.damage);
                w.Write(recipe.projectileSpeed);
                w.Write(recipe.size);
                w.Write(recipe.knockback);
                w.Write(recipe.bounce);
                w.Write(recipe.piercing);
                w.Write(direction.x); w.Write(direction.y);
                w.Write(position.x); w.Write(position.y); w.Write(position.z);
                w.Write(damageMultiplier);
                w.Write((byte)(isSecondary ? 1 : 0));
                w.Write(shotId);
                SendToHostReliable(MsgType.Fire, ms.ToArray());
            }
            // 0.4.2：发送成功后立刻渲染本地预测弹道（纯视觉，不改伤害/命中判定）
            SpawnPredictedClientShot(shotId, recipe, direction, position);
            return true;
        }

        // ---------------- 枪械弹体池解析（保持 0.3.0 全枪型兼容） ----------------

        private void EnsureGunBulletIndex()
        {
            if (_gunBulletIndexBuilt) return;
            _gunBulletIndexBuilt = true;
            _gunBulletIndex = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            try
            {
                foreach (var kv in s_gunBulletCatalog)
                {
                    if (kv.Value != null) _gunBulletIndex[kv.Key] = kv.Value;
                }
                AddGunDataToIndex(Resources.FindObjectsOfTypeAll<GunData>());
                AddGunDataToIndex(Resources.LoadAll<GunData>(""));
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] build gun bullet index failed: " + ex.Message);
            }
        }

        private void AddGunDataToIndex(GunData[] all)
        {
            if (all == null) return;
            for (int i = 0; i < all.Length; i++)
            {
                GunData gd = all[i];
                if (gd == null || gd.bullet == null) continue;
                string tag = gd.bullet.name;
                if (string.IsNullOrEmpty(tag)) continue;
                if (!_gunBulletIndex.ContainsKey(tag)) _gunBulletIndex[tag] = gd.bullet;
            }
        }

        private string ResolveProjectilePoolTag(string tag)
        {
            ObjectPooler op = ObjectPooler.SharedInstance;
            if (op == null || string.IsNullOrEmpty(tag)) return null;
            if (op.itemDictionary.TryGetValue(tag, out ObjectPoolItem item) && item != null && item.objectToPool != null
                && item.objectToPool.GetComponent<Projectile>() != null)
            {
                return tag;
            }
            try
            {
                EnsureGunBulletIndex();
                if (_gunBulletIndex.TryGetValue(tag, out GameObject bulletPrefab) && bulletPrefab != null)
                {
                    op.AddObject(tag, bulletPrefab, 300, true);
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] registered client bullet pool '" + tag + "' from GunData");
                    return tag;
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] resolve gun data failed: " + ex.Message);
            }
            PlayerController local = PlayerController.Instance;
            if (local != null && local.gun != null && local.gun.gunData != null)
            {
                string fallback = local.gun.gunData.bulletOPTag;
                if (!string.IsNullOrEmpty(fallback) && op.itemDictionary.ContainsKey(fallback)) return fallback;
            }
            return null;
        }

        // ---------------- 客户端：发送输入 & 解析快照 ----------------

        private void SendInput()
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            PlayerController p = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
            if (p == null || p.playerHealth == null) return;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                Vector3 pos = p.transform.position;
                w.Write(pos.x); w.Write(pos.y);
                w.Write(GetLocalFacing());
                WriteVec(w, GetLocalAimDir());
                w.Write(p.playerHealth.maxHP);
                w.Write(p.playerHealth.maxSHP);
                // 0.8.5（协议 v12）：持续同步本机玩家当前真实拾取范围半径，升级/符石改变缩放后主机立即跟随
                w.Write(Mathf.Max(0f, GetLocalPlayerPickupRadius(p)));
                SendToHostFast(MsgType.Input, ms.ToArray());
            }
        }

        private void HandleSnapshot(byte[] payload, float now)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                r.ReadUInt32(); // frameId（分片层已保证递增）
                float timer = r.ReadSingle();
                float timeLimit = r.ReadSingle();
                _lastHostTimer = timer;
                _lastHostTimeLimit = timeLimit;

                int playerCount = r.ReadUInt16();
                _parsedSnapshotPlayers.Clear();
                for (int i = 0; i < playerCount; i++)
                {
                    _parsedSnapshotPlayers.Add(ReadSnapshotPlayer(r));
                }

                // 敌人
                int enemyCount = r.ReadUInt16();
                _seenIds.Clear();
                bool enemyExtrapGlobal = LanCoopPlugin.ExtrapolationEnabled && LanCoopPlugin.EnemyExtrapolationMs > 0;
                float enemyMaxExtrapSeconds = LanCoopPlugin.EnemyExtrapolationMs / 1000f;
                for (int i = 0; i < enemyCount; i++)
                {
                    int netId = r.ReadInt32();
                    string tag = r.ReadString();
                    float x = r.ReadSingle(), y = r.ReadSingle();
                    float rot = r.ReadSingle();
                    float sx = r.ReadSingle(), sy = r.ReadSingle();
                    int animState = r.ReadInt32();
                    float animTime = r.ReadSingle();
                    // 0.4.2 / 协议 v5：主机速度 + 可外推标志（0=冻结/特殊蓄力，只纠正不外推）
                    float vx = r.ReadSingle(), vy = r.ReadSingle();
                    byte motionFlags = r.ReadByte();
                    // 0.6.0 / 协议 v9：追加读取影子 Health 镜像值与冻结标记（bit1）
                    // 0.7.0 / 协议 v10：motionFlags bit2=燃烧镜像、bit3=诅咒镜像
                    int shadowHp = r.ReadInt32();
                    int shadowMaxHp = r.ReadInt32();
                    byte shadowLastDamageType = r.ReadByte();
                    bool shadowFrozen = (motionFlags & 2) != 0;
                    bool shadowBurning = (motionFlags & 4) != 0;
                    bool shadowCursed = (motionFlags & 8) != 0;
                    Vector3 pos = new Vector3(x, y, 0f);
                    Vector3 vel = new Vector3(vx, vy, 0f);
                    bool allowExtrap = enemyExtrapGlobal && (motionFlags & 1) != 0;
                    _seenIds.Add(netId);
                    NetPuppet puppet;
                    if (!_enemyPuppets.TryGetValue(netId, out puppet) || puppet == null)
                    {
                        puppet = _enemyPool.Acquire(tag);
                        _enemyPuppets[netId] = puppet;
                        puppet.SetState(pos, rot, sx, sy, true, vel, allowExtrap, enemyMaxExtrapSeconds);
                        puppet.SetAnimState(animState, animTime, true);
                    }
                    else
                    {
                        puppet.SetState(pos, rot, sx, sy, false, vel, allowExtrap, enemyMaxExtrapSeconds);
                        puppet.SetAnimState(animState, animTime, false);
                    }
                    // 0.5.0：绑定主机敌方 netId，影子受击体上的 Health 被本地模组逻辑命中时据此上报伤害意图
                    puppet.EnemyNetId = netId;
                    // 0.6.0：镜像主机敌人的 HP/maxHP/冻结状态，并按 HP 差值补发房客本地受伤/治疗事件
                    // 0.7.0：一并镜像燃烧/诅咒状态位
                    ApplyShadowEnemySnapshot(puppet, shadowHp, shadowMaxHp, shadowLastDamageType, shadowFrozen, shadowBurning, shadowCursed);
                }
                _staleIds.Clear();
                foreach (var kv in _enemyPuppets) if (!_seenIds.Contains(kv.Key)) _staleIds.Add(kv.Key);
                for (int i = 0; i < _staleIds.Count; i++)
                {
                    NetPuppet stale;
                    if (_enemyPuppets.TryGetValue(_staleIds[i], out stale))
                    {
                        _enemyPool.Release(stale);
                        _enemyPuppets.Remove(_staleIds[i]);
                    }
                }

                // 弹体
                int bulletCount = r.ReadUInt16();
                _seenIds.Clear();
                bool bulletExtrapGlobal = LanCoopPlugin.ExtrapolationEnabled && LanCoopPlugin.BulletExtrapolationMs > 0;
                float bulletMaxExtrapSeconds = LanCoopPlugin.BulletExtrapolationMs / 1000f;
                for (int i = 0; i < bulletCount; i++)
                {
                    int netId = r.ReadInt32();
                    string tag = r.ReadString();
                    float x = r.ReadSingle(), y = r.ReadSingle();
                    float rot = r.ReadSingle();
                    float sx = r.ReadSingle(), sy = r.ReadSingle();
                    // 0.4.2 / 协议 v5：弹体速度 + 发起玩家 pid + 客户端开火 shotId（shotId=0 表示主机原生弹体）
                    float vx = r.ReadSingle(), vy = r.ReadSingle();
                    uint shotOwnerPid = r.ReadUInt32();
                    uint clientShotId = r.ReadUInt32();
                    Vector3 pos = new Vector3(x, y, 0f);
                    Vector3 vel = new Vector3(vx, vy, 0f);
                    _seenIds.Add(netId);
                    // 只有“本机发起的 shotId”才能接管本地预测木偶，避免同名 shotId 的其他房客弹体误接管
                    if (clientShotId != 0 && shotOwnerPid == LocalPlayerId
                        && TryConsumePredictedClientShot(shotOwnerPid, clientShotId, netId, pos, rot, sx, sy, vel, bulletExtrapGlobal, bulletMaxExtrapSeconds))
                    {
                        continue;
                    }
                    NetPuppet puppet;
                    if (!_bulletPuppets.TryGetValue(netId, out puppet) || puppet == null)
                    {
                        puppet = _bulletPool.Acquire(tag);
                        _bulletPuppets[netId] = puppet;
                        puppet.SetState(pos, rot, sx, sy, true, vel, bulletExtrapGlobal, bulletMaxExtrapSeconds);
                    }
                    else
                    {
                        puppet.SetState(pos, rot, sx, sy, false, vel, bulletExtrapGlobal, bulletMaxExtrapSeconds);
                    }
                }
                _staleIds.Clear();
                foreach (var kv in _bulletPuppets) if (!_seenIds.Contains(kv.Key)) _staleIds.Add(kv.Key);
                for (int i = 0; i < _staleIds.Count; i++)
                {
                    NetPuppet stale;
                    if (_bulletPuppets.TryGetValue(_staleIds[i], out stale))
                    {
                        _bulletPool.Release(stale);
                        _bulletPuppets.Remove(_staleIds[i]);
                    }
                }

                // 地面拾取物（主机权威，一份）
                int pkCount = r.ReadUInt16();
                _seenIds.Clear();
                for (int i = 0; i < pkCount; i++)
                {
                    int netId = r.ReadInt32();
                    byte kind = r.ReadByte();
                    float px = r.ReadSingle(), py = r.ReadSingle();
                    _seenIds.Add(netId);
                    string ptag = CoopVisuals.PickupPuppetTags[kind > 2 ? 0 : kind];
                    NetPuppet puppet;
                    if (!_pickupPuppets.TryGetValue(netId, out puppet) || puppet == null)
                    {
                        puppet = _pickupPool.Acquire(ptag);
                        _pickupPuppets[netId] = puppet;
                        puppet.SetState(new Vector3(px, py, 0f), 0f, 1f, 1f, true);
                    }
                    else
                    {
                        puppet.SetState(new Vector3(px, py, 0f), 0f, 1f, 1f, false);
                    }
                }
                _staleIds.Clear();
                foreach (var kv in _pickupPuppets) if (!_seenIds.Contains(kv.Key)) _staleIds.Add(kv.Key);
                for (int i = 0; i < _staleIds.Count; i++)
                {
                    NetPuppet stale;
                    if (_pickupPuppets.TryGetValue(_staleIds[i], out stale))
                    {
                        _pickupPool.Release(stale);
                        _pickupPuppets.Remove(_staleIds[i]);
                    }
                }

                ApplyClientSnapshotPlayers(now);
                UpdateClientGameTimer(timer, timeLimit);
            }
        }

        private void ApplyClientSnapshotPlayers(float now)
        {
            PlayerController local = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
            if (local == null || local.playerHealth == null) return;
            PlayerHealth ph = local.playerHealth;

            _snapshotPlayers.Clear();
            _snapshotPlayers.AddRange(_parsedSnapshotPlayers);
            _seenIds.Clear();
            // 复用 _staleIds 不合适（int 列表），另用临时 uin 列表；字段在下面声明
            _seenAvatarPids.Clear();

            for (int i = 0; i < _snapshotPlayers.Count; i++)
            {
                SnapshotPlayer sp = _snapshotPlayers[i];
                if (sp.PlayerId == LocalPlayerId)
                {
                    ApplySelfSnapshot(local, ph, sp);
                    continue;
                }
                _seenAvatarPids.Add(sp.PlayerId);
                if (sp.IsHost)
                {
                    _hostHp = sp.Hp;
                    _hostMaxHp = sp.MaxHp;
                    _hostShp = sp.Shp;
                }
                CoopProxyAvatar av;
                bool isNew = !_clientAvatars.TryGetValue(sp.PlayerId, out av) || av == null;
                if (isNew)
                {
                    if (local == null) continue;
                    av = CoopProxyAvatar.Create(local, sp.Pos, false, "NetProxy_" + (sp.Name ?? "Player"), sp.CharName, sp.GunName);
                    _clientAvatars[sp.PlayerId] = av;
                }
                CoopLifeState prevState = av.LifeState;
                av.LifeState = sp.LifeState;
                av.Hp = sp.Hp;
                av.MaxHp = sp.MaxHp;
                av.Shp = sp.Shp;
                av.MaxShp = sp.MaxShp;
                av.ReviveProgress = sp.ReviveProgress;
                if (sp.LifeState == CoopLifeState.Offline)
                {
                    av.SetOfflineVisual(true);
                    av.SetDownedVisual(false);
                    av.SetPositionImmediate(sp.Pos);
                }
                else
                {
                    av.SetOfflineVisual(false);
                    // 0.4.3：客户端本地的其他玩家代理体在快照标记为倒地时也要染灰
                    av.SetDownedVisual(sp.LifeState == CoopLifeState.Downed);
                    if (sp.LifeState == CoopLifeState.Downed)
                    {
                        av.SetPositionImmediate(sp.Pos);
                    }
                    else
                    {
                        bool snap = isNew || prevState != CoopLifeState.Alive;
                        av.ApplyRemotePose(sp.Pos, sp.Facing, sp.Aim, snap);
                        if (snap) av.SetPositionImmediate(sp.Pos);
                        if (sp.Firing) av.TriggerShoot();
                    }
                }
            }

            _staleAvatarIds.Clear();
            foreach (var kv in _clientAvatars)
            {
                if (!_seenAvatarPids.Contains(kv.Key)) _staleAvatarIds.Add(kv.Key);
            }
            for (int i = 0; i < _staleAvatarIds.Count; i++)
            {
                CoopProxyAvatar av;
                if (_clientAvatars.TryGetValue(_staleAvatarIds[i], out av) && av != null) Destroy(av.gameObject);
                _clientAvatars.Remove(_staleAvatarIds[i]);
            }
        }

        private readonly HashSet<uint> _seenAvatarPids = new HashSet<uint>();

        private void ApplySelfSnapshot(PlayerController local, PlayerHealth ph, SnapshotPlayer self)
        {
            if (_snapLocalOnNextSnapshot)
            {
                _snapLocalOnNextSnapshot = false;
                local.SetPosition(new Vector2(self.Pos.x, self.Pos.y));
            }
            if (self.LifeState == CoopLifeState.Downed || self.LifeState == CoopLifeState.Offline)
            {
                if (!_localDowned)
                {
                    _localDowned = true;
                    int oldHp = ph.hp;
                    ph.hp = 0;
                    ph.shp = 0;
                    if (oldHp > 0 && ph.onHurt != null) ph.onHurt.Invoke();
                }
                else
                {
                    if (ph.hp != 0) ph.hp = 0;
                    if (ph.shp != 0) ph.shp = 0;
                }
                return;
            }
            // 存活：镜像主机权威血量/护盾
            int oldHp2 = ph.hp;
            int oldShp2 = ph.shp;
            int targetHp = Mathf.Clamp(self.Hp, 1, ph.maxHP);
            int targetShp = Mathf.Clamp(self.Shp, 0, Mathf.Min(ph.maxSHP, Mathf.Max(0, 20 - ph.maxHP)));
            if (ph.hp != targetHp) ph.hp = targetHp;
            if (ph.shp != targetShp) ph.shp = targetShp;
            if ((ph.hp < oldHp2 || ph.shp < oldShp2) && ph.onHurt != null) ph.onHurt.Invoke();
        }

        private void UpdateClientGameTimer(float timer, float timeLimit)
        {
            GameTimer gt = GameTimer.SharedInstance;
            if (gt == null) return;
            if (timeLimit > 0f) gt.timeLimit = timeLimit;
            CoopPatches.SetGameTimer(gt, timer);
        }

        // ---------------- 客户端：拾取奖励 / 救援 / 结算 ----------------

        private void HandlePickupAward(byte[] payload)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            if (payload == null || payload.Length < 1) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                byte kind = r.ReadByte();
                float amount = r.ReadSingle();
                int newHp = r.ReadInt32();
                int newShp = r.ReadInt32();
                PlayerController p = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
                if (p == null) return;
                PlayerHealth ph = p.playerHealth;
                if (kind == 0)
                {
                    PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
                    if (xp != null) xp.GainXP(amount);
                }
                else if (kind == 1 && ph != null)
                {
                    int old = ph.hp;
                    ph.hp = Mathf.Clamp(newHp, 1, ph.maxHP);
                    if (ph.hp > old && ph.onHealed != null) ph.onHealed.Invoke();
                }
                else if (kind == 2 && ph != null)
                {
                    ph.shp = Mathf.Clamp(newShp, 0, Mathf.Min(ph.maxSHP, Mathf.Max(0, 20 - ph.maxHP)));
                }
            }
        }

        private void HandleRevivePlayer()
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Active) return;
            _localDowned = false;
            PlayerController p = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
            if (p == null) return;
            if (_localBaseline != null) _localBaseline.ApplyRevivePenalty(p, LanCoopPlugin.DropLevelsOnRevive, 1);
            else if (p.playerHealth != null) { p.playerHealth.hp = 1; p.playerHealth.shp = 0; }
            _snapLocalOnNextSnapshot = true;
            _statusText = "已被队友救起，掉 " + LanCoopPlugin.DropLevelsOnRevive + " 级并清空升级";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端被救起：等级/升级已清空，1 血复活");
        }

        private void HandleRunEnded(byte[] payload)
        {
            if (_clientEndedApplied) return;
            bool survived = payload != null && payload.Length > 0 && payload[0] == 1;
            _clientEndedApplied = true;
            _phase = CoopPhase.Ended;
            _endedUntil = 0f;
            _nextHeartbeatAt = 0f; // 结算界面等待期间立即开始发心跳，防止房主先回大厅后被超时移除
            // 结算界面保持房间会话，等待结算后重玩回大厅；Error/主动退出路径会显式再设 toIdle=true 短暂清理
            _lingerToIdle = false;
            _lingerReason = survived ? "对局胜利" : "对局失败";
            _statusText = _lingerReason;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端收到 RunEnded survived=" + survived);
            PlayerController p = PlayerController.Instance;
            GameController gc = FindObjectOfType<GameController>();
            if (survived)
            {
                if (gc != null && !(gc.CurrentState is PlayerSurvivedState)) gc.ChangeState<PlayerSurvivedState>();
            }
            else
            {
                if (p != null && p.playerHealth != null && p.playerHealth.hp > 0)
                {
                    p.playerHealth.AutoKill();
                }
                else if (gc != null && !(gc.CurrentState is PlayerDeadState))
                {
                    gc.ChangeState<PlayerDeadState>();
                }
            }
        }

        // ---------------- 客户端：断线重连 / 缓存构筑 ----------------

        private static string NormalizeAssetName(string assetName)
        {
            if (string.IsNullOrEmpty(assetName)) return string.Empty;
            string n = assetName;
            int idx = n.IndexOf(" (Clone)", StringComparison.Ordinal);
            if (idx >= 0) n = n.Substring(0, idx);
            idx = n.IndexOf("(Clone)", StringComparison.Ordinal);
            if (idx >= 0) n = n.Substring(0, idx);
            return n.Trim();
        }

        private static List<string> CollectPerkNames(PlayerPerks perks)
        {
            List<string> names = new List<string>();
            if (perks == null || EquippedPerksField == null) return names;
            try
            {
                List<Powerup> equipped = EquippedPerksField.GetValue(perks) as List<Powerup>;
                if (equipped != null)
                {
                    for (int i = 0; i < equipped.Count; i++)
                    {
                        Powerup pu = equipped[i];
                        if (pu == null) continue;
                        string n = NormalizeAssetName(pu.name);
                        if (!string.IsNullOrEmpty(n)) names.Add(n);
                    }
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] collect perks failed: " + ex.Message);
            }
            return names;
        }

        private static Powerup FindPowerupAsset(string normalizedName)
        {
            if (string.IsNullOrEmpty(normalizedName)) return null;
            Powerup[] all = Resources.FindObjectsOfTypeAll<Powerup>();
            for (int i = 0; i < all.Length; i++)
            {
                Powerup pu = all[i];
                if (pu != null && NormalizeAssetName(pu.name) == normalizedName) return pu;
            }
            Powerup[] loaded = Resources.LoadAll<Powerup>("");
            for (int i = 0; i < loaded.Length; i++)
            {
                Powerup pu = loaded[i];
                if (pu != null && NormalizeAssetName(pu.name) == normalizedName) return pu;
            }
            return null;
        }

        // 0.4.4：清空客户端“退出前构筑”缓存。缓存只用于“同一局战斗中掉线/放弃后重新加入”时恢复等级与词条；
        // 房主发起新一局（StartBattle）时必须清掉，否则上一局选过的升级/等级会被 ApplyCachedBuildToLocal 原样装到新一局开局。
        private void ClearCachedBuild()
        {
            _hasCachedBuild = false;
            _cachedBuildRoom = "";
            _cachedPerkNames.Clear();
            _cachedLevel = 1;
            _cachedXp = 0f;
        }

        private void CacheClientBuildIfNeeded()
        {
            if (_role != CoopRole.Client) return;
            if (!_clientInBattleScene && !(_clientWorldPrepared && SceneManager.GetActiveScene().name == "Battle")) return;
            if (SceneManager.GetActiveScene().name != "Battle") return;
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null) return;
            PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
            _cachedLevel = xp != null ? xp.level : 1;
            try
            {
                _cachedXp = xp != null && PlayerXpField != null ? (float)PlayerXpField.GetValue(xp) : 0f;
            }
            catch { _cachedXp = 0f; }
            _cachedPerkNames.Clear();
            _cachedPerkNames.AddRange(CollectPerkNames(p.playerPerks));
            _cachedBuildRoom = _connectIp + ":" + _port;
            _hasCachedBuild = true;
        }

        private void ApplyCachedBuildToLocal()
        {
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null) return;
            PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
            if (xp != null)
            {
                if (PlayerLevelBackingField != null) PlayerLevelBackingField.SetValue(xp, Mathf.Max(1, _cachedLevel));
                if (PlayerXpField != null) PlayerXpField.SetValue(xp, Mathf.Max(0f, _cachedXp));
                float toNext = 0f;
                if (PlayerXpToLevelProp != null)
                {
                    try { toNext = (float)PlayerXpToLevelProp.GetValue(xp, null); } catch { }
                }
                if (xp.OnXPToLevelChanged != null) xp.OnXPToLevelChanged.Invoke(toNext);
                if (xp.OnXPChanged != null) xp.OnXPChanged.Invoke(Mathf.Max(0f, _cachedXp));
            }
            if (p.playerPerks != null)
            {
                int equipped = 0, missing = 0;
                for (int i = 0; i < _cachedPerkNames.Count; i++)
                {
                    Powerup asset = FindPowerupAsset(_cachedPerkNames[i]);
                    if (asset != null) { p.playerPerks.Equip(asset); equipped++; }
                    else missing++;
                }
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端恢复退出前构筑: level=" + _cachedLevel + " perks=" + equipped + " missing=" + missing);
            }
        }

        // ---------------- 暂停接口（给 CoopPause 调用） ----------------

        // ---------------- 世界查询：索敌 / 共享镜头 / 救援条 ----------------

        // 面向 LMaxAutoGame 的敌人目标桥（0.3.0 保留）：客户端把快照同步到的敌人木偶中心与近似半径暴露出去
        public int CollectClientEnemyTargets(List<Vector3> centers, List<float> radii)
        {
            if (_role != CoopRole.Client || centers == null || radii == null) return 0;
            int count = 0;
            foreach (var kv in _enemyPuppets)
            {
                NetPuppet puppet = kv.Value;
                if (puppet == null || !puppet.gameObject.activeInHierarchy) continue;
                centers.Add(puppet.transform.position);
                radii.Add(puppet.TargetRadius);
                count++;
            }
            return count;
        }

        public void CollectAliveTargets(List<Transform> targets)
        {
            if (targets == null) return;
            if (_role == CoopRole.Host && _phase == CoopPhase.Active)
            {
                PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
                if (p != null && p.playerHealth != null && p.playerHealth.hp > 0 && !_hostDowned) targets.Add(p.transform);
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost || !m.InBattleConnected || (!m.IsBot && m.EndPoint == null) || m.Avatar == null) continue;
                    if (m.LifeState != CoopLifeState.Alive) continue;
                    targets.Add(m.Avatar.transform);
                }
            }
        }

        public bool CollectSharedCameraAnchors(List<Vector3> anchors)
        {
            if (anchors == null || !IsActive) return false;
            if (_role == CoopRole.Host)
            {
                PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
                if (p != null) anchors.Add(p.transform.position);
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost || !m.InBattleConnected || (!m.IsBot && m.EndPoint == null)) continue;
                    if (m.LifeState == CoopLifeState.Offline) continue;
                    if (m.Avatar != null) anchors.Add(m.Avatar.transform.position);
                    else anchors.Add(m.Pos);
                }
            }
            else if (_role == CoopRole.Client)
            {
                PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
                if (p != null) anchors.Add(p.transform.position);
                foreach (var kv in _clientAvatars)
                {
                    CoopProxyAvatar av = kv.Value;
                    if (av != null && av.LifeState != CoopLifeState.Offline) anchors.Add(av.transform.position);
                }
            }
            return anchors.Count >= 2;
        }

        public void CollectReviveBars(List<ReviveBarInfo> bars)
        {
            if (bars == null) return;
            if (_role == CoopRole.Host && _phase == CoopPhase.Active)
            {
                PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
                LobbyMember host = FindHostMember();
                if (_hostDowned && p != null)
                {
                    bars.Add(new ReviveBarInfo
                    {
                        WorldPos = p.transform.position,
                        Progress = Mathf.Clamp01(_hostReviveProgress),
                        IsLocal = true,
                        Name = host != null ? host.Name : _localName,
                    });
                }
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost || !m.InBattleConnected || (!m.IsBot && m.EndPoint == null)) continue;
                    if (m.LifeState != CoopLifeState.Downed) continue;
                    bars.Add(new ReviveBarInfo
                    {
                        WorldPos = GetMemberWorldPos(m),
                        Progress = Mathf.Clamp01(m.ReviveProgress),
                        IsLocal = false,
                        Name = m.Name,
                    });
                }
            }
            else if (_role == CoopRole.Client && _phase == CoopPhase.Active)
            {
                for (int i = 0; i < _snapshotPlayers.Count; i++)
                {
                    SnapshotPlayer sp = _snapshotPlayers[i];
                    if (sp.LifeState != CoopLifeState.Downed) continue;
                    bars.Add(new ReviveBarInfo
                    {
                        WorldPos = sp.Pos,
                        Progress = Mathf.Clamp01(sp.ReviveProgress),
                        IsLocal = sp.PlayerId == LocalPlayerId,
                        Name = sp.Name ?? "",
                    });
                }
            }
        }

        public bool IsClientReconnectingOrWaiting
        {
            get { return _role == CoopRole.Client && (_phase == CoopPhase.Connecting || _phase == CoopPhase.LoadingBattle); }
        }

        // ---------------- 本地朝向/瞄准读取 ----------------

        public float GetLocalFacing()
        {
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p != null && p.playerSprite != null) return p.playerSprite.flipX ? -1f : 1f;
            return 1f;
        }

        public Vector2 GetLocalAimDir()
        {
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null) return Vector2.right;
            if (Camera.main != null && ShootingCursor.Instance != null)
            {
                Vector3 wp = Camera.main.ScreenToWorldPoint(ShootingCursor.Instance.cursorPosition);
                Vector2 d = (Vector2)(wp - p.transform.position);
                if (d.sqrMagnitude > 0.0001f) return d.normalized;
            }
            return Vector2.right;
        }
    }

    internal static class GameObjectCompatExtensions
    {
        // 兼容旧调用名，保持意图清晰
        public static int GetGameInstanceIdCompat(this GameObject go)
        {
            return go.GetInstanceID();
        }
    }
}
