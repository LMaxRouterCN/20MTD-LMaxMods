using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using flanne;
using flanne.Core;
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
        public const int ProtocolVersion = 1;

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
            _statusText = "已断开: " + reason;
            CoopPause.ResetForSession();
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
                    case MsgType.Pause: CoopPause.HandleRemotePause(payload.Length > 0 && payload[0] != 0); break;
                    case MsgType.RunEnded: if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleRunEnded(payload); break;
                    case MsgType.Goodbye:
                        StopSession("对端离开了会话");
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
                _statusText = "已连接：客户端（主机 " + _connectIp + ":" + _port + "）";
                LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] client connected. hostPos=" + _hostAvatarPos.ToString("F2") + " timer=" + timer + " limit=" + timeLimit);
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

        private string ResolveProjectilePoolTag(string tag)
        {
            ObjectPooler op = ObjectPooler.SharedInstance;
            if (op == null || string.IsNullOrEmpty(tag)) return null;
            if (op.itemDictionary.TryGetValue(tag, out ObjectPoolItem item) && item != null && item.objectToPool != null
                && item.objectToPool.GetComponent<Projectile>() != null)
            {
                return tag;
            }
            // 主机没选客户端那把枪时，本地没有对应弹体池：尝试从已加载的 GunData 里找同名的 projectile prefab 并建小池。
            try
            {
                GunData[] all = Resources.FindObjectsOfTypeAll<GunData>();
                for (int i = 0; i < all.Length; i++)
                {
                    GunData gd = all[i];
                    if (gd == null || gd.bullet == null) continue;
                    if (gd.bullet.name == tag)
                    {
                        op.AddObject(tag, gd.bullet, 300, true);
                        LanCoopPlugin.Log.LogInfo("[LMaxLanCoop] registered client bullet pool '" + tag + "' from GunData");
                        return tag;
                    }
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
