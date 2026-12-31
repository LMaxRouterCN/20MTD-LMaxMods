using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using flanne;
using flanne.Core;
using flanne.PerkSystem;
using flanne.Player;
using HarmonyLib;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LMaxLanCoop
{
    internal enum CoopRole { None, Host, Client }
    internal enum CoopPhase { Idle, Listening, Connecting, Active, Failed }

    // 联机会话核心：主机权威世界快照 + 客户端输入/开火请求。
    // 主机：保持原版完整模拟，额外生成客户端玩家的代理体并接收其输入与开火请求。
    // 客户端：保留自己的本地玩家与 UI，但关闭本地刷怪、用主机快照的木偶替换整个世界。
    internal sealed class CoopSession : MonoBehaviour
    {
        public const int ProtocolVersion = 2;

        public static CoopSession Instance;

        private readonly UdpPeer _peer = new UdpPeer();
        private readonly List<NetEvent> _events = new List<NetEvent>();
        private CoopRole _role = CoopRole.None;
        private CoopPhase _phase = CoopPhase.Idle;
        private int _port = 47820;
        private string _connectIp = "127.0.0.1";
        private float _nextSnapshotAt;
        private float _nextInputAt;
        private float _nextHelloAt;
        private float _lastPeerPacketAt;
        private float _sessionStartAt;
        private uint _frameId;
        private bool _runEndedSent;
        private bool _clientEndedApplied;
        private string _statusText = "未启动";
        private string _lastError;

        private PlayerController _localPlayer;
        private CoopProxyAvatar _remoteAvatar;
        private Vector3 _hostAvatarPos;
        private float _hostAvatarFacing = 1f;
        private Vector2 _hostAvatarAim = Vector2.right;
        private int _hostHp;
        private int _hostMaxHp;
        private int _hostShp;

        // 客户端木偶管理
        private readonly Dictionary<int, NetPuppet> _enemyPuppets = new Dictionary<int, NetPuppet>();
        private readonly Dictionary<int, NetPuppet> _bulletPuppets = new Dictionary<int, NetPuppet>();
        private PuppetPool _enemyPool;
        private PuppetPool _bulletPool;
        private readonly List<int> _staleIds = new List<int>();
        private readonly HashSet<int> _seenIds = new HashSet<int>();

        // 主机对象池到网络标识的映射
        private readonly Dictionary<int, int> _enemyNetIds = new Dictionary<int, int>();
        private readonly Dictionary<int, int> _bulletNetIds = new Dictionary<int, int>();
        private readonly Dictionary<int, string> _objectTagMap = new Dictionary<int, string>();
        private readonly List<string> _projectileTags = new List<string>();
        private int _nextNetId = 1;
        private float _nextPoolRefreshAt;
        private int _lastPoolItemCount = -1;
        private bool _loggedMissingPool;
        // 会话开始时绑定的战斗场景句柄：重试/重开关卡时会变，用来强制结束旧会话，避免旧代理体被销毁后仍显示“联机中”。
        private int _boundSceneHandle = -1;
        // 主机缓存客户端最后一次 Hello 的外观/初始状态：代理体意外缺失时可按缓存重建，重复 Hello 也不会重置暂停状态。
        private bool _hasHello;
        private Vector3 _helloPos;
        private float _helloFacing = 1f;
        private Vector2 _helloAim = Vector2.right;
        private int _helloHp, _helloMaxHp, _helloMaxShp, _helloShp;
        private string _helloGunTag = "unknown";

        // 客户端自动重连：保留同一局战斗与本地 Socket，只重置协议层并在窗口期内重发 Hello。
        private bool _autoReconnecting;
        private float _reconnectDeadline;
        private bool _hasJoinedEver;
        private bool _applyHostPerksOnNextSync;
        // 仅测试用：模拟客户端网络中断到指定时间（期间不轮询也不发包），用于验证主机超时回监听与客户端自动重连。
        private float _simulatedOfflineUntil;

        // 主机已加载 GunData → 弹体 prefab 的索引（懒构建），用于全枪型弹体池解析。
        private Dictionary<string, GameObject> _gunBulletIndex;
        private bool _gunBulletIndexBuilt;
        // 在主菜单阶段抓取的全部枪械弹体目录：静态引用既能跨场景保留资源，也避免战斗场景只加载了当前枪的数据。
        private static readonly Dictionary<string, GameObject> s_gunBulletCatalog = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static int s_gunCatalogLoggedCount;

        // 在标题界面（TitleScreen）GunMenu 已把全部 GunData 加载进内存，一次扫描即可缓存全枪型弹体目录；静态引用保持资源不被卸载。
        public static void CaptureGunCatalog()
        {
            try
            {
                GunData[] all = Resources.FindObjectsOfTypeAll<GunData>();
                int before = s_gunBulletCatalog.Count;
                for (int i = 0; i < all.Length; i++)
                {
                    GunData gd = all[i];
                    if (gd == null || gd.bullet == null) continue;
                    string tag = gd.bullet.name;
                    if (!string.IsNullOrEmpty(tag) && !s_gunBulletCatalog.ContainsKey(tag)) s_gunBulletCatalog[tag] = gd.bullet;
                }
                if (s_gunBulletCatalog.Count != before && s_gunBulletCatalog.Count != s_gunCatalogLoggedCount)
                {
                    s_gunCatalogLoggedCount = s_gunBulletCatalog.Count;
                    LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] captured gun bullet catalog size=" + s_gunCatalogLoggedCount);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] capture gun catalog failed: " + ex.Message);
            }
        }

        private static readonly FieldInfo PlayerXpField = typeof(PlayerXP).GetField("xp", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly PropertyInfo PlayerXpToLevelProp = typeof(PlayerXP).GetProperty("xpToLevel", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly PropertyInfo PlayerLevelProp = typeof(PlayerXP).GetProperty("level", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly FieldInfo EquippedPerksField = typeof(PlayerPerks).GetField("_equippedPerks", BindingFlags.Instance | BindingFlags.NonPublic);

        // 供 HUD 读取的统计
        public int LastEnemyCount { get; private set; }
        public int LastBulletCount { get; private set; }
        public int LastSnapshotBytes { get; private set; }
        public int FireRequestsAccepted { get; private set; }
        public int FireRequestsRejected { get; private set; }
        public int ClientEnemyPuppetCount => _enemyPuppets.Count;
        public int ClientBulletPuppetCount => _bulletPuppets.Count;
        public int HostHp => _hostHp;
        public int HostMaxHp => _hostMaxHp;
        public int HostShp => _hostShp;
        public CoopRole Role => _role;
        public CoopPhase Phase => _phase;
        public string StatusText => _statusText;
        public string LastError => _lastError;
        public int Port => _port;
        public string ConnectIp => _connectIp;

        public bool IsHostActive => _role == CoopRole.Host && _phase == CoopPhase.Active;
        public bool IsClientActive => _role == CoopRole.Client && _phase == CoopPhase.Active;
        public bool IsActive => IsHostActive || IsClientActive;
        public bool IsClientConnecting => _role == CoopRole.Client && _phase == CoopPhase.Connecting;
        public CoopProxyAvatar RemoteAvatar => _remoteAvatar;

        public static CoopSession Ensure()
        {
            if (Instance != null) return Instance;
            GameObject go = new GameObject("LMaxLanCoopSession");
            DontDestroyOnLoad(go);
            Instance = go.AddComponent<CoopSession>();
            return Instance;
        }

        private void Awake()
        {
            Instance = this;
            _enemyPool = new PuppetPool(false);
            _bulletPool = new PuppetPool(true);
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            CleanupSessionObjects();
            _peer.Dispose();
        }

        public void Configure(int port, string connectIp)
        {
            _port = port;
            _connectIp = connectIp;
        }

        public bool CanStartFromHere(out string reason)
        {
            if (_role != CoopRole.None && _phase != CoopPhase.Idle && _phase != CoopPhase.Failed)
            {
                reason = "会话已在进行中";
                return false;
            }
            PlayerController pc = PlayerController.Instance;
            if (pc == null || pc.playerHealth == null || SceneManager.GetActiveScene().name != "Battle")
            {
                reason = "需要先进入一局战斗";
                return false;
            }
            if (pc.playerHealth.hp <= 0)
            {
                reason = "玩家已死亡";
                return false;
            }
            reason = null;
            return true;
        }

        public bool StartHost()
        {
            if (!CanStartFromHere(out string reason)) { _lastError = reason; _statusText = reason; return false; }
            ResetStateForNewSession();
            try
            {
                _peer.AllowRemoteAdopt = true;
                _peer.BindAny(_port);
            }
            catch (Exception ex)
            {
                _phase = CoopPhase.Failed;
                _lastError = "端口绑定失败: " + ex.Message;
                _statusText = _lastError;
                LanCoopPlugin.Log.LogError("[LMaxLanCoop] " + _lastError);
                return false;
            }
            _role = CoopRole.Host;
            _phase = CoopPhase.Listening;
            _boundSceneHandle = SceneManager.GetActiveScene().handle;
            _sessionStartAt = Time.unscaledTime;
            _statusText = "主机已开启，等待客户端连接（UDP " + _port + "）";
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] host listening on UDP " + _port);
            return true;
        }

        public bool StartClient(string ip)
        {
            if (!CanStartFromHere(out string reason)) { _lastError = reason; _statusText = reason; return false; }
            if (!string.IsNullOrEmpty(ip)) _connectIp = ip;
            ResetStateForNewSession();
            try
            {
                _peer.AllowRemoteAdopt = false;
                _peer.BindAny(0);
                _peer.SetRemote(_connectIp, _port);
            }
            catch (Exception ex)
            {
                _phase = CoopPhase.Failed;
                _lastError = "客户端初始化失败: " + ex.Message;
                _statusText = _lastError;
                LanCoopPlugin.Log.LogError("[LMaxLanCoop] " + _lastError);
                return false;
            }
            _role = CoopRole.Client;
            _phase = CoopPhase.Connecting;
            _boundSceneHandle = SceneManager.GetActiveScene().handle;
            _sessionStartAt = Time.unscaledTime;
            _nextHelloAt = 0f;
            _statusText = "正在连接主机 " + _connectIp + ":" + _port + " ...";
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client connecting to " + _connectIp + ":" + _port);
            return true;
        }

        private void ResetStateForNewSession()
        {
            _peer.Dispose();
            // UdpPeer 的 Socket 被关闭后内部状态需要新实例承载，因此用一个可重置的包装方法。
            _peer.Reset();
            CleanupSessionObjects();
            _role = CoopRole.None;
            _phase = CoopPhase.Idle;
            _lastError = null;
            _runEndedSent = false;
            _clientEndedApplied = false;
            _frameId = 0;
            _nextNetId = 1;
            _enemyNetIds.Clear();
            _bulletNetIds.Clear();
            _objectTagMap.Clear();
            _projectileTags.Clear();
            _lastPoolItemCount = -1;
            _nextPoolRefreshAt = 0f;
            _loggedMissingPool = false;
            _boundSceneHandle = -1;
            _hasHello = false;
            _helloPos = Vector3.zero;
            _helloFacing = 1f;
            _helloAim = Vector2.right;
            _helloHp = _helloMaxHp = _helloMaxShp = _helloShp = 0;
            _helloGunTag = "unknown";
            _autoReconnecting = false;
            _reconnectDeadline = 0f;
            _hasJoinedEver = false;
            _applyHostPerksOnNextSync = false;
            _simulatedOfflineUntil = 0f;
            _gunBulletIndex = null;
            _gunBulletIndexBuilt = false;
            LastEnemyCount = 0;
            LastBulletCount = 0;
            LastSnapshotBytes = 0;
            FireRequestsAccepted = 0;
            FireRequestsRejected = 0;
        }

        public void StopSession(string reason)
        {
            if (_role == CoopRole.None && _phase == CoopPhase.Idle) return;
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] stop session: " + reason);
            try { _peer.SendReliable(MsgType.Goodbye, Array.Empty<byte>()); } catch { }
            _peer.Dispose();
            _peer.Reset();
            CleanupSessionObjects();
            _role = CoopRole.None;
            _phase = CoopPhase.Idle;
            _autoReconnecting = false;
            _statusText = "已断开: " + reason;
            CoopPause.ResetForSession();
        }

        // 主机对端断线：保留战斗与 UDP 端口，只清理客户端代理体和协议状态，回到 Listening 等待任意客户端重新加入。
        private void ReturnHostToListening(string reason)
        {
            if (_role != CoopRole.Host) return;
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] host lost client (" + reason + "), keep listening for reconnect on UDP " + _port);
            if (_remoteAvatar != null)
            {
                Destroy(_remoteAvatar.gameObject);
                _remoteAvatar = null;
            }
            _hasHello = false;
            CoopPause.OnPeerLost();
            _peer.ClearRemoteKeepSocket();
            _peer.AllowRemoteAdopt = true;
            _phase = CoopPhase.Listening;
            _sessionStartAt = Time.unscaledTime;
            _lastPeerPacketAt = _sessionStartAt;
            _nextSnapshotAt = 0f;
            _runEndedSent = false;
            _statusText = "客户端已断开，主机继续战斗并等待重连（UDP " + _port + "）";
        }

        // 客户端失联：不结束本局战斗，重置协议层后在窗口期内持续重发 Hello，等待主机 Welcome。
        private void BeginClientAutoReconnect(float now, string reason)
        {
            if (_role != CoopRole.Client) return;
            _autoReconnecting = true;
            _reconnectDeadline = now + Mathf.Max(3f, LanCoopPlugin.ReconnectTimeout);
            _sessionStartAt = now;
            _lastPeerPacketAt = now;
            _nextHelloAt = 0f;
            _phase = CoopPhase.Connecting;
            _peer.ResetProtocolState();
            if (_remoteAvatar != null)
            {
                Destroy(_remoteAvatar.gameObject);
                _remoteAvatar = null;
            }
            ReleaseAllPuppets();
            _clientEndedApplied = false;
            _statusText = "连接中断，正在自动重连...";
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client lost connection (" + reason + "), auto reconnect window="
                + Mathf.Max(3f, LanCoopPlugin.ReconnectTimeout).ToString("F1") + "s");
        }

        // 单次 Hello 握手 5 秒无响应：重置可靠层序号后立刻开启下一轮握手，直到到达重连截止时间。
        private void RestartClientReconnectAttempt(float now)
        {
            _peer.ResetProtocolState();
            _sessionStartAt = now;
            _nextHelloAt = 0f;
            int left = Mathf.Max(0, Mathf.CeilToInt(_reconnectDeadline - now));
            _statusText = "正在自动重连...（剩余 " + left + " 秒）";
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client reconnect attempt timed out, retrying (remaining " + left + "s)");
        }

        // 只读查询：共享相机在当前帧是否有两个可用的世界坐标锚点。
        public bool TryGetSharedCameraPlayers(out Vector3 a, out Vector3 b)
        {
            a = Vector3.zero;
            b = Vector3.zero;
            if (!IsActive) return false;
            PlayerController local = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
            if (local == null || _remoteAvatar == null) return false;
            a = local.transform.position;
            b = _remoteAvatar.transform.position;
            return true;
        }

        // 仅自动化测试：让客户端假装断网若干秒，用于覆盖主机超时回 Listening 与客户端自动重连全链路。
        public void DebugSimulateClientNetworkDrop(float seconds)
        {
            if (!IsClientActive) return;
            _simulatedOfflineUntil = Time.unscaledTime + Mathf.Max(0.5f, seconds);
            _peer.BlockTraffic = true;
            _statusText = "测试模拟断网 " + seconds.ToString("F1") + " 秒";
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client simulated network drop for " + seconds.ToString("F1") + "s");
        }

        // 仅自动化测试：遍历已加载/可加载的全部 GunData，验证每个弹体 tag 都能解析到可用的主机弹体池。
        public string DebugVerifyAllGunPools()
        {
            EnsureGunBulletIndex();
            ObjectPooler op = ObjectPooler.SharedInstance;
            int total = 0;
            int ok = 0;
            string failed = "";
            foreach (var kv in _gunBulletIndex)
            {
                total++;
                bool hasPool = op != null && op.itemDictionary.TryGetValue(kv.Key, out ObjectPoolItem item)
                    && item != null && item.objectToPool != null && item.objectToPool.GetComponent<Projectile>() != null;
                if (hasPool || (kv.Value != null && kv.Value.GetComponent<Projectile>() != null)) ok++;
                else failed += (failed.Length > 0 ? "," : "") + kv.Key;
            }
            return "gunPools=" + ok + "/" + total + (failed.Length > 0 ? " failed=" + failed : "");
        }

        private void CleanupSessionObjects()
        {
            if (_remoteAvatar != null)
            {
                Destroy(_remoteAvatar.gameObject);
                _remoteAvatar = null;
            }
            ReleaseAllPuppets();
            _enemyPool?.DestroyAll();
            _bulletPool?.DestroyAll();
        }

        private void ReleaseAllPuppets()
        {
            foreach (var kv in _enemyPuppets) _enemyPool?.Release(kv.Value);
            _enemyPuppets.Clear();
            foreach (var kv in _bulletPuppets) _bulletPool?.Release(kv.Value);
            _bulletPuppets.Clear();
        }

        // 只读目标桥：把客户端当前同步到的敌人木偶位置/半径交给 CoopTargetFeed（供自动托管模组可选接入）。
        public int CollectClientEnemyTargets(List<Vector3> centers, List<float> radii)
        {
            if (!IsClientActive || centers == null || radii == null) return 0;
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

        private void Update()
        {
            if (_role == CoopRole.None && _phase == CoopPhase.Idle) return;
            // 战斗场景被重建（死亡后重试/重开等）时旧会话里的代理体与木偶都已随旧场景销毁，
            // 必须在同一帧立刻结束会话，不能等 PlayerController.Instance 短暂为空的时机。
            if (_boundSceneHandle != -1 && SceneManager.GetActiveScene().handle != _boundSceneHandle)
            {
                StopSession("战斗场景已重建");
                return;
            }
            float now = Time.unscaledTime;

            // 仅自动化测试用：模拟客户端断网窗口，窗口内不读包也不发包；结束后立即触发自动重连。
            if (_simulatedOfflineUntil > 0f)
            {
                if (now < _simulatedOfflineUntil) return;
                _simulatedOfflineUntil = 0f;
                _peer.BlockTraffic = false;
                if (_role == CoopRole.Client && _phase == CoopPhase.Active)
                {
                    BeginClientAutoReconnect(now, "测试模拟断网结束");
                }
            }

            // 1. 收取网络事件
            _events.Clear();
            _peer.Poll(_events);
            for (int i = 0; i < _events.Count; i++)
            {
                NetEvent ev = _events[i];
                if (ev.Type == 0)
                {
                    _lastPeerPacketAt = now;
                    if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleSnapshot(ev.Payload);
                }
                else
                {
                    _lastPeerPacketAt = now;
                    HandleMessage(ev.Type, ev.Payload);
                }
            }

            // 2. 会话阶段驱动
            if (_phase == CoopPhase.Connecting)
            {
                if (now >= _nextHelloAt)
                {
                    _peer.SendReliable(MsgType.Hello, BuildHelloPayload());
                    _nextHelloAt = now + 0.35f;
                }
                if (now - _sessionStartAt > 5f)
                {
                    if (_autoReconnecting && LanCoopPlugin.AutoReconnect && now < _reconnectDeadline)
                    {
                        RestartClientReconnectAttempt(now);
                        return;
                    }
                    if (_autoReconnecting)
                    {
                        StopSession("重连超时：主机无响应（" + _connectIp + ":" + _port + "）");
                        return;
                    }
                    _phase = CoopPhase.Failed;
                    _lastError = "连接超时：主机无响应（" + _connectIp + ":" + _port + "）";
                    _statusText = _lastError;
                    LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] " + _lastError);
                    _peer.Dispose();
                    _peer.Reset();
                }
                return;
            }

            if (_phase == CoopPhase.Listening)
            {
                // 主机等待 Hello；没有其他周期工作
                if (now - _sessionStartAt > 3600f)
                {
                    StopSession("等待连接超时");
                }
                return;
            }

            if (_phase != CoopPhase.Active) return;

            // 离开战斗场景（重试/返回主菜单）时结束会话
            if (PlayerController.Instance == null || SceneManager.GetActiveScene().name != "Battle")
            {
                StopSession("已离开战斗场景");
                return;
            }

            if (now - _lastPeerPacketAt > 6f)
            {
                if (_role == CoopRole.Host)
                {
                    // 主机不再直接结束整局：继续自己的战斗并保留 UDP 监听，客户端可重新 Hello 中途加入/重连。
                    ReturnHostToListening("客户端超时（6 秒未收到数据）");
                    return;
                }
                if (_role == CoopRole.Client && LanCoopPlugin.AutoReconnect)
                {
                    BeginClientAutoReconnect(now, "主机超时（6 秒未收到数据）");
                    return;
                }
                StopSession("对端超时（6 秒未收到数据）");
                return;
            }

            if (_role == CoopRole.Host)
            {
                // 代理体若因异常被销毁（但会话仍 Active），用缓存的 Hello 信息重建，避免一直显示“客户端代理体未就绪”。
                if (_remoteAvatar == null && _hasHello)
                {
                    EnsureHostProxyFromHello();
                }
                if (now >= _nextSnapshotAt)
                {
                    _nextSnapshotAt = now + 1f / Mathf.Max(1f, LanCoopPlugin.SnapshotRate);
                    SendSnapshot();
                }
            }
            else if (_role == CoopRole.Client)
            {
                if (now >= _nextInputAt)
                {
                    _nextInputAt = now + 1f / Mathf.Max(1f, LanCoopPlugin.InputRate);
                    SendInput();
                }
            }
        }

        // ---------------- 消息构造 ----------------

        private static void WriteVec(BinaryWriter w, Vector2 v)
        {
            w.Write(v.x); w.Write(v.y);
        }

        private static Vector2 ReadVec(BinaryReader r)
        {
            float x = r.ReadSingle();
            float y = r.ReadSingle();
            return new Vector2(x, y);
        }

        private byte[] BuildHelloPayload()
        {
            PlayerController p = PlayerController.Instance;
            PlayerHealth ph = p != null ? p.playerHealth : null;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                Vector3 pos = p != null ? p.transform.position : Vector3.zero;
                w.Write(pos.x); w.Write(pos.y);
                w.Write(GetLocalFacing());
                WriteVec(w, GetLocalAimDir());
                w.Write(ph != null ? ph.hp : 3);
                w.Write(ph != null ? ph.maxHP : 3);
                w.Write(ph != null ? ph.maxSHP : 3);
                w.Write(ph != null ? ph.shp : 0);
                string gunTag = "unknown";
                try { gunTag = p != null && p.gun != null && p.gun.gunData != null ? p.gun.gunData.bulletOPTag : "unknown"; } catch { }
                w.Write(gunTag ?? "unknown");
                return ms.ToArray();
            }
        }

        private byte[] BuildWelcomePayload()
        {
            PlayerController p = PlayerController.Instance;
            PlayerHealth ph = p != null ? p.playerHealth : null;
            GameTimer timer = GameTimer.SharedInstance;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                Vector3 pos = p != null ? p.transform.position : Vector3.zero;
                w.Write(pos.x); w.Write(pos.y);
                w.Write(GetLocalFacing());
                WriteVec(w, GetLocalAimDir());
                w.Write(timer != null ? timer.timer : 0f);
                w.Write(timer != null ? timer.timeLimit : -1f);
                w.Write(ph != null ? ph.hp : 3);
                w.Write(ph != null ? ph.maxHP : 3);
                w.Write(ph != null ? ph.shp : 0);
                return ms.ToArray();
            }
        }

        // 中途加入追赶：主机把自己的等级、经验与当前已选词条名列表发给客户端。
        private byte[] BuildSyncStatePayload()
        {
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            PlayerXP xp = p != null ? p.GetComponentInChildren<PlayerXP>() : null;
            int level = xp != null ? xp.level : 1;
            float xpValue = 0f;
            if (xp != null && PlayerXpField != null)
            {
                try { xpValue = (float)PlayerXpField.GetValue(xp); } catch { }
            }
            List<string> perkNames = CollectPerkNames(p != null ? p.playerPerks : null);
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                w.Write(level);
                w.Write(xpValue);
                w.Write(perkNames.Count);
                for (int i = 0; i < perkNames.Count; i++) w.Write(perkNames[i] ?? string.Empty);
                return ms.ToArray();
            }
        }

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
                LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] collect perks failed: " + ex.Message);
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

        private byte[] BuildInputPayload()
        {
            PlayerController p = PlayerController.Instance;
            PlayerHealth ph = p != null ? p.playerHealth : null;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                Vector3 pos = p != null ? p.transform.position : Vector3.zero;
                w.Write(pos.x); w.Write(pos.y);
                w.Write(GetLocalFacing());
                WriteVec(w, GetLocalAimDir());
                w.Write(ph != null ? ph.maxHP : 3);
                w.Write(ph != null ? ph.maxSHP : 3);
                return ms.ToArray();
            }
        }

        private void SendInput()
        {
            _peer.SendFast(MsgType.Input, BuildInputPayload());
        }

        private void SendSnapshot()
        {
            PlayerController p = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
            if (p == null) return;
            PlayerHealth ph = p.playerHealth;
            GameTimer timer = GameTimer.SharedInstance;
            RefreshPoolCaches();

            using (MemoryStream ms = new MemoryStream(8192))
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(++_frameId);
                w.Write(timer != null ? timer.timer : 0f);
                w.Write(timer != null ? timer.timeLimit : -1f);
                Vector3 hp = p.transform.position;
                w.Write(hp.x); w.Write(hp.y);
                w.Write(GetLocalFacing());
                WriteVec(w, GetLocalAimDir());
                w.Write(ph != null ? ph.hp : 0);
                w.Write(ph != null ? ph.maxHP : 0);
                w.Write(ph != null ? ph.shp : 0);
                w.Write((byte)(ph != null && ph.hp > 0 ? 1 : 0));

                if (_remoteAvatar != null)
                {
                    _remoteAvatar.MarkSnapshotHealth();
                    w.Write(_remoteAvatar.LastHp);
                    w.Write(_remoteAvatar.LastMaxHp);
                    w.Write(_remoteAvatar.LastShp);
                    w.Write((byte)(_remoteAvatar.IsAlive ? 1 : 0));
                }
                else
                {
                    w.Write(0); w.Write(0); w.Write(0); w.Write((byte)0);
                }

                // 敌人
                List<AIComponent> enemies = AIController.SharedInstance != null ? AIController.SharedInstance.enemies : null;
                int enemyCount = 0;
                if (enemies != null)
                {
                    for (int i = 0; i < enemies.Count; i++)
                    {
                        AIComponent ai = enemies[i];
                        if (ai != null && ai.gameObject.activeInHierarchy && _objectTagMap.ContainsKey(ai.gameObject.GetInstanceID())) enemyCount++;
                    }
                }
                w.Write((ushort)Mathf.Min(enemyCount, ushort.MaxValue));
                int written = 0;
                if (enemies != null)
                {
                    for (int i = 0; i < enemies.Count && written < enemyCount; i++)
                    {
                        AIComponent ai = enemies[i];
                        if (ai == null || !ai.gameObject.activeInHierarchy) continue;
                        if (!_objectTagMap.TryGetValue(ai.gameObject.GetInstanceID(), out string tag)) continue;
                        Transform t = ai.transform;
                        int netId = GetNetId(ai.gameObject, _enemyNetIds);
                        w.Write(netId);
                        w.Write(tag);
                        w.Write(t.position.x); w.Write(t.position.y);
                        w.Write(t.rotation.eulerAngles.z);
                        w.Write(t.localScale.x); w.Write(t.localScale.y);
                        written++;
                    }
                }
                LastEnemyCount = written;

                // 弹体/投射物（对象池里的枪弹与部分敌方弹体）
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
                            bWritten++;
                        }
                    }
                }
                LastBulletCount = bWritten;

                byte[] payload = ms.ToArray();
                LastSnapshotBytes = payload.Length;
                _peer.SendSnapshot(_frameId, payload);
            }
        }

        private int GetNetId(GameObject go, Dictionary<int, int> map)
        {
            int instanceId = go.GetInstanceID();
            if (!map.TryGetValue(instanceId, out int netId))
            {
                netId = _nextNetId++;
                map[instanceId] = netId;
            }
            return netId;
        }

        // 定期扫描对象池：建立 运行时对象 -> 池标签 映射，并找出所有弹体池标签。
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
                        if (list[i] != null) _objectTagMap[list[i].GetInstanceID()] = tag;
                    }
                }
            }
        }

        // ---------------- 消息处理 ----------------

        private void HandleMessage(MsgType type, byte[] payload)
        {
            try
            {
                switch (type)
                {
                    case MsgType.Hello: if (_role == CoopRole.Host) HandleHello(payload); break;
                    case MsgType.Welcome: if (_role == CoopRole.Client) HandleWelcome(payload); break;
                    case MsgType.Input: if (_role == CoopRole.Host && _phase == CoopPhase.Active) HandleInput(payload); break;
                    case MsgType.Fire: if (_role == CoopRole.Host && _phase == CoopPhase.Active) HandleFire(payload); break;
                    case MsgType.Xp: if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleXp(payload); break;
                    case MsgType.SyncState: if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleSyncState(payload); break;
                    case MsgType.Pause: CoopPause.HandleRemotePause(payload.Length > 0 && payload[0] != 0); break;
                    case MsgType.RunEnded: if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleRunEnded(payload); break;
                    case MsgType.Goodbye:
                        if (_role == CoopRole.Host && _phase == CoopPhase.Active) ReturnHostToListening("客户端离开");
                        else StopSession("对端离开了会话");
                        break;
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log.LogError("[LMaxLanCoop] handle " + type + " failed: " + ex);
            }
        }

        private void HandleHello(byte[] payload)
        {
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                int proto = r.ReadInt32();
                if (proto != ProtocolVersion)
                {
                    LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] protocol mismatch client=" + proto + " host=" + ProtocolVersion);
                    return;
                }
                float x = r.ReadSingle(), y = r.ReadSingle();
                float facing = r.ReadSingle();
                Vector2 aim = ReadVec(r);
                int hp = r.ReadInt32(), maxHp = r.ReadInt32(), maxShp = r.ReadInt32(), shp = r.ReadInt32();
                string gunTag = r.ReadString();

                // 缓存最后一次 Hello：重复收到 Hello 时不能重置暂停状态/代理体血量，只补发 Welcome。
                _helloPos = new Vector3(x, y, 0f);
                _helloFacing = facing;
                _helloAim = aim;
                _helloHp = hp;
                _helloMaxHp = maxHp;
                _helloMaxShp = maxShp;
                _helloShp = shp;
                _helloGunTag = gunTag ?? "unknown";
                _hasHello = true;

                if (_phase != CoopPhase.Active)
                {
                    if (EnsureHostProxyFromHello() != null)
                    {
                        _phase = CoopPhase.Active;
                        _lastPeerPacketAt = Time.unscaledTime;
                        _nextSnapshotAt = 0f;
                        CoopPause.ResetForSession();
                        _statusText = "已连接：客户端加入（枪池 " + _helloGunTag + "）";
                        LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] host accepted client. pos=" + _helloPos.ToString("F2") + " hp=" + hp + "/" + maxHp + " gunPool=" + _helloGunTag);
                        // 握手成功后紧接着补发主机进度/已知词条；可靠层保证它排在 Welcome 之后到达。
                        _peer.SendReliable(MsgType.Welcome, BuildWelcomePayload());
                        _peer.SendReliable(MsgType.SyncState, BuildSyncStatePayload());
                        return;
                    }
                }
                _peer.SendReliable(MsgType.Welcome, BuildWelcomePayload());
            }
        }

        private CoopProxyAvatar EnsureHostProxyFromHello()
        {
            if (_remoteAvatar != null) return _remoteAvatar;
            if (!_hasHello) return null;
            _localPlayer = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (_localPlayer == null) return null;
            _remoteAvatar = CoopProxyAvatar.Create(_localPlayer, _helloPos, true, "NetProxy_Client");
            _remoteAvatar.InitHostHealth(_helloHp, _helloMaxHp, _helloMaxShp, _helloShp);
            _remoteAvatar.ApplyPeerInput(_helloPos, _helloFacing, _helloAim, _helloMaxHp, _helloMaxShp);
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] host created/recreated client proxy from cached hello");
            return _remoteAvatar;
        }

        private void HandleWelcome(byte[] payload)
        {
            if (_phase == CoopPhase.Active) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                int proto = r.ReadInt32();
                if (proto != ProtocolVersion)
                {
                    _phase = CoopPhase.Failed;
                    _lastError = "协议版本不一致: 主机=" + proto + " 客户端=" + ProtocolVersion;
                    _statusText = _lastError;
                    return;
                }
                float x = r.ReadSingle(), y = r.ReadSingle();
                float facing = r.ReadSingle();
                Vector2 aim = ReadVec(r);
                float timer = r.ReadSingle(), timeLimit = r.ReadSingle();
                _hostHp = r.ReadInt32(); _hostMaxHp = r.ReadInt32(); _hostShp = r.ReadInt32();

                bool firstJoin = !_hasJoinedEver;
                bool wasReconnect = _autoReconnecting;
                _hasJoinedEver = true;
                _autoReconnecting = false;
                _reconnectDeadline = 0f;
                _applyHostPerksOnNextSync = firstJoin;
                _clientEndedApplied = false;
                _localPlayer = PlayerController.Instance;
                _hostAvatarPos = new Vector3(x, y, 0f);
                _hostAvatarFacing = facing;
                _hostAvatarAim = aim;
                _phase = CoopPhase.Active;
                _lastPeerPacketAt = Time.unscaledTime;
                _nextInputAt = 0f;
                CoopPause.ResetForSession();

                if (_remoteAvatar == null && _localPlayer != null)
                {
                    _remoteAvatar = CoopProxyAvatar.Create(_localPlayer, _hostAvatarPos, false, "NetProxy_Host");
                    _remoteAvatar.ApplyRemotePose(_hostAvatarPos, _hostAvatarFacing, _hostAvatarAim, true);
                }

                PrepareClientWorld(timer, timeLimit);
                _statusText = wasReconnect
                    ? "已重连：客户端（主机 " + _connectIp + ":" + _port + "）"
                    : "已连接：客户端（主机 " + _connectIp + ":" + _port + "）";
                LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client " + (wasReconnect ? "reconnected" : "connected")
                    + ". hostPos=" + _hostAvatarPos.ToString("F2") + " timer=" + timer + " limit=" + timeLimit);
            }
        }

        private void HandleSyncState(byte[] payload)
        {
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                int proto = r.ReadInt32();
                if (proto != ProtocolVersion) return;
                int hostLevel = r.ReadInt32();
                float hostXp = r.ReadSingle();
                int count = Mathf.Clamp(r.ReadInt32(), 0, 512);
                List<string> names = new List<string>(count);
                for (int i = 0; i < count; i++) names.Add(r.ReadString());

                bool applyPerks = _applyHostPerksOnNextSync;
                _applyHostPerksOnNextSync = false;

                PlayerController p = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
                if (p == null) return;
                PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
                if (xp != null && PlayerLevelProp != null && PlayerXpField != null)
                {
                    float localXp = 0f;
                    try { localXp = (float)PlayerXpField.GetValue(xp); } catch { }
                    if (hostLevel > xp.level || (hostLevel == xp.level && hostXp > localXp + 0.01f))
                    {
                        // 只补齐等级/经验数值并通知 HUD 刷新；故意不触发 OnLevelChanged，避免中途加入者被弹窗轰炸。
                        PlayerLevelProp.SetValue(xp, hostLevel, null);
                        PlayerXpField.SetValue(xp, hostXp);
                        float toNext = 0f;
                        if (PlayerXpToLevelProp != null) toNext = (float)PlayerXpToLevelProp.GetValue(xp, null);
                        if (xp.OnXPToLevelChanged != null) xp.OnXPToLevelChanged.Invoke(toNext);
                        if (xp.OnXPChanged != null) xp.OnXPChanged.Invoke(hostXp);
                        LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client caught up progress level=" + hostLevel + " xp=" + hostXp.ToString("F1"));
                    }
                }

                if (!applyPerks || p.playerPerks == null) return;
                int equipped = 0;
                int missing = 0;
                for (int i = 0; i < names.Count; i++)
                {
                    Powerup asset = FindPowerupAsset(names[i]);
                    if (asset != null)
                    {
                        p.playerPerks.Equip(asset);
                        equipped++;
                    }
                    else
                    {
                        missing++;
                    }
                }
                LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client catch-up perks equipped=" + equipped + " missing=" + missing + " hostPerkCount=" + names.Count);
            }
        }

        // 客户端进入联机会话：停用本地刷怪器与本地既有敌人，禁止本地计时器推进（由主机快照驱动）。
        private void PrepareClientWorld(float timer, float timeLimit)
        {
            HordeSpawner[] spawners = FindObjectsOfType<HordeSpawner>();
            for (int i = 0; i < spawners.Length; i++)
            {
                spawners[i].StopAllCoroutines();
                spawners[i].enabled = false;
            }
            BossSpawner[] bosses = FindObjectsOfType<BossSpawner>();
            for (int i = 0; i < bosses.Length; i++)
            {
                bosses[i].StopAllCoroutines();
                bosses[i].enabled = false;
            }
            if (AIController.SharedInstance != null)
            {
                List<AIComponent> enemies = AIController.SharedInstance.enemies;
                for (int i = enemies.Count - 1; i >= 0; i--)
                {
                    if (enemies[i] != null && enemies[i].gameObject.activeSelf) enemies[i].gameObject.SetActive(false);
                }
            }
            GameTimer gt = GameTimer.SharedInstance;
            if (gt != null)
            {
                gt.timeLimit = timeLimit;
                CoopPatches.SetGameTimer(gt, timer);
            }
        }

        private void HandleInput(byte[] payload)
        {
            if (_remoteAvatar == null || !IsHostActive) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                float x = r.ReadSingle(), y = r.ReadSingle();
                float facing = r.ReadSingle();
                Vector2 aim = ReadVec(r);
                int maxHp = r.ReadInt32();
                int maxShp = r.ReadInt32();
                _remoteAvatar.ApplyPeerInput(new Vector3(x, y, 0f), facing, aim, maxHp, maxShp);
            }
        }

        private void HandleSnapshot(byte[] payload)
        {
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                r.ReadUInt32(); // frameId（分片层已经保证递增）
                float timer = r.ReadSingle();
                float timeLimit = r.ReadSingle();

                float hx = r.ReadSingle(), hy = r.ReadSingle();
                float hFacing = r.ReadSingle();
                Vector2 hAim = ReadVec(r);
                _hostHp = r.ReadInt32(); _hostMaxHp = r.ReadInt32(); _hostShp = r.ReadInt32();
                bool hostAlive = r.ReadByte() != 0;

                int proxyHp = r.ReadInt32(), proxyMaxHp = r.ReadInt32(), proxyShp = r.ReadInt32();
                bool proxyAlive = r.ReadByte() != 0;

                int enemyCount = r.ReadUInt16();
                _seenIds.Clear();
                for (int i = 0; i < enemyCount; i++)
                {
                    int netId = r.ReadInt32();
                    string tag = r.ReadString();
                    float x = r.ReadSingle(), y = r.ReadSingle();
                    float rot = r.ReadSingle();
                    float sx = r.ReadSingle(), sy = r.ReadSingle();
                    _seenIds.Add(netId);
                    if (!_enemyPuppets.TryGetValue(netId, out NetPuppet puppet))
                    {
                        puppet = _enemyPool.Acquire(tag);
                        _enemyPuppets[netId] = puppet;
                        puppet.SetState(new Vector3(x, y, 0f), rot, sx, sy, true);
                    }
                    else
                    {
                        puppet.SetState(new Vector3(x, y, 0f), rot, sx, sy, false);
                    }
                }
                _staleIds.Clear();
                foreach (var kv in _enemyPuppets) if (!_seenIds.Contains(kv.Key)) _staleIds.Add(kv.Key);
                for (int i = 0; i < _staleIds.Count; i++)
                {
                    if (_enemyPuppets.TryGetValue(_staleIds[i], out NetPuppet stale))
                    {
                        _enemyPool.Release(stale);
                        _enemyPuppets.Remove(_staleIds[i]);
                    }
                }

                int bulletCount = r.ReadUInt16();
                _seenIds.Clear();
                for (int i = 0; i < bulletCount; i++)
                {
                    int netId = r.ReadInt32();
                    string tag = r.ReadString();
                    float x = r.ReadSingle(), y = r.ReadSingle();
                    float rot = r.ReadSingle();
                    float sx = r.ReadSingle(), sy = r.ReadSingle();
                    _seenIds.Add(netId);
                    if (!_bulletPuppets.TryGetValue(netId, out NetPuppet puppet))
                    {
                        puppet = _bulletPool.Acquire(tag);
                        _bulletPuppets[netId] = puppet;
                        puppet.SetState(new Vector3(x, y, 0f), rot, sx, sy, true);
                    }
                    else
                    {
                        puppet.SetState(new Vector3(x, y, 0f), rot, sx, sy, false);
                    }
                }
                _staleIds.Clear();
                foreach (var kv in _bulletPuppets) if (!_seenIds.Contains(kv.Key)) _staleIds.Add(kv.Key);
                for (int i = 0; i < _staleIds.Count; i++)
                {
                    if (_bulletPuppets.TryGetValue(_staleIds[i], out NetPuppet stale))
                    {
                        _bulletPool.Release(stale);
                        _bulletPuppets.Remove(_staleIds[i]);
                    }
                }

                // 主机头像
                if (_remoteAvatar != null)
                {
                    _remoteAvatar.ApplyRemotePose(new Vector3(hx, hy, 0f), hFacing, hAim, false);
                }

                // 同步时间：客户端本地 GameTimer.Update 已被补丁停掉，这里直接写入权威值。
                GameTimer gt = GameTimer.SharedInstance;
                if (gt != null)
                {
                    gt.timeLimit = timeLimit;
                    CoopPatches.SetGameTimer(gt, timer);
                }

                // 同步客户端自己的血量/护盾（主机权威）
                PlayerController p = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
                PlayerHealth ph = p != null ? p.playerHealth : null;
                if (ph != null && !_clientEndedApplied)
                {
                    int oldHp = ph.hp;
                    int oldShp = ph.shp;
                    int clampedHp = Mathf.Clamp(proxyHp, 0, ph.maxHP);
                    if (clampedHp != ph.hp) ph.hp = clampedHp;
                    if (proxyShp != ph.shp) ph.shp = proxyShp;
                    if ((clampedHp < oldHp || ph.shp < oldShp) && ph.onHurt != null) ph.onHurt.Invoke();
                }
                if (!proxyAlive && !_clientEndedApplied)
                {
                    // 主机侧代理体死亡事件通常已经由 RunEnded 可靠消息到达；此处只做兜底。
                }
            }
        }

        private void HandleXp(byte[] payload)
        {
            if (payload.Length < 4) return;
            float amount = BitConverter.ToSingle(payload, 0);
            PlayerController p = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
            if (p == null) return;
            PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
            if (xp != null) xp.GainXP(amount);
        }

        private void HandleRunEnded(byte[] payload)
        {
            if (_clientEndedApplied) return;
            bool survived = payload.Length > 0 && payload[0] == 1;
            _clientEndedApplied = true;
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client received RunEnded survived=" + survived);
            PlayerController p = PlayerController.Instance;
            if (p == null) return;
            if (survived)
            {
                GameController gc = FindObjectOfType<GameController>();
                if (gc != null && !(gc.CurrentState is PlayerSurvivedState))
                {
                    gc.ChangeState<PlayerSurvivedState>();
                }
            }
            else
            {
                if (p.playerHealth != null && p.playerHealth.hp > 0)
                {
                    p.playerHealth.AutoKill();
                }
            }
        }

        // ---------------- 对外钩子 ----------------

        // 主机拾取 XP 后把经验同步给客户端（MVP 采用共享经验）。
        public void OnHostXpPickup(float amount)
        {
            if (!IsHostActive || amount <= 0f) return;
            byte[] payload = BitConverter.GetBytes(amount);
            _peer.SendReliable(MsgType.Xp, payload);
        }

        // 客户端拦截自己的开火：把弹体配方发给主机，由主机权威生成与命中。
        public bool TrySendClientFire(ProjectileRecipe recipe, Vector2 direction, Vector3 position, float damageMultiplier, bool isSecondary)
        {
            if (!IsClientActive || recipe == null) return false;
            if (string.IsNullOrEmpty(recipe.objectPoolTag)) return false;
            // 只拦截属于本地玩家的子弹；本地其他来源（如果有）仍走原逻辑。
            PlayerController local = _localPlayer != null ? _localPlayer : (_localPlayer = PlayerController.Instance);
            if (local == null || recipe.owner != local.gameObject) return false;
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
                _peer.SendReliable(MsgType.Fire, ms.ToArray());
            }
            return true;
        }

        private void HandleFire(byte[] payload)
        {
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

                string resolved = ResolveProjectilePoolTag(tag);
                if (resolved == null)
                {
                    FireRequestsRejected++;
                    if (!_loggedMissingPool)
                    {
                        _loggedMissingPool = true;
                        LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] cannot resolve client bullet pool '" + tag + "', fire request dropped");
                    }
                    return;
                }
                recipe.objectPoolTag = resolved;
                recipe.owner = _remoteAvatar != null ? _remoteAvatar.gameObject : gameObject;
                if (dir.sqrMagnitude < 0.0001f) dir = Vector2.right;
                Projectile proj = pf.SpawnProjectile(recipe, dir, new Vector3(px, py, pz), damageMultiplier, isSecondary);
                if (proj != null) FireRequestsAccepted++;
                else FireRequestsRejected++;
            }
        }

        // 懒构建全枪型弹体索引：优先已加载的 GunData，再用 Resources.LoadAll 补齐菜单未加载的资源。
        private void EnsureGunBulletIndex()
        {
            if (_gunBulletIndexBuilt) return;
            _gunBulletIndexBuilt = true;
            _gunBulletIndex = new Dictionary<string, GameObject>(StringComparer.Ordinal);
            try
            {
                // 主菜单阶段抓取的全量目录优先合并进来（即使战斗场景已卸载那些资源引用也仍被静态字典持有）。
                foreach (var kv in s_gunBulletCatalog)
                {
                    if (kv.Value != null) _gunBulletIndex[kv.Key] = kv.Value;
                }
                AddGunDataToIndex(Resources.FindObjectsOfTypeAll<GunData>());
                AddGunDataToIndex(Resources.LoadAll<GunData>(""));
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] build gun bullet index failed: " + ex.Message);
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
            // 主机没选客户端那把枪时，本地没有对应弹体池：从全枪型 GunData 索引里找同名弹体 prefab 并建小池。
            try
            {
                EnsureGunBulletIndex();
                if (_gunBulletIndex.TryGetValue(tag, out GameObject bulletPrefab) && bulletPrefab != null)
                {
                    op.AddObject(tag, bulletPrefab, 300, true);
                    LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] registered client bullet pool '" + tag + "' from GunData");
                    return tag;
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log.LogWarning("[LMaxLanCoop] resolve gun data failed: " + ex.Message);
            }
            // 最后兜底：使用主机当前枪的弹体池，保证伤害与命中仍然生效（仅外观不同）。
            PlayerController local = PlayerController.Instance;
            if (local != null && local.gun != null && local.gun.gunData != null)
            {
                string fallback = local.gun.gunData.bulletOPTag;
                if (!string.IsNullOrEmpty(fallback) && op.itemDictionary.ContainsKey(fallback)) return fallback;
            }
            return null;
        }

        public void OnLocalPauseChanged(bool paused)
        {
            if (!IsActive) return;
            _peer.SendReliable(MsgType.Pause, new[] { (byte)(paused ? 1 : 0) });
        }

        public void OnHostProxyHurt()
        {
            if (!IsHostActive) return;
            // 客户端本地会通过血量变化触发受击反馈；这里不需要额外事件。
        }

        public void OnHostProxyDied()
        {
            if (!IsHostActive) return;
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] host proxy (client player) died -> ending run");
            SendRunEnded(false);
            PlayerController p = PlayerController.Instance;
            if (p != null && p.playerHealth != null && p.playerHealth.hp > 0)
            {
                p.playerHealth.AutoKill();
            }
        }

        public void OnLocalRunEnded(bool survived)
        {
            if (!IsHostActive) return;
            LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] host local run ended survived=" + survived + " -> notify client");
            SendRunEnded(survived);
        }

        private void SendRunEnded(bool survived)
        {
            if (_runEndedSent) return;
            _runEndedSent = true;
            _peer.SendReliable(MsgType.RunEnded, new[] { (byte)(survived ? 1 : 0) });
        }

        // ---------------- 本地状态读取 ----------------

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

        public void SetLocalPlayer(PlayerController pc)
        {
            _localPlayer = pc;
        }
    }
}
