using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using flanne;
using flanne.Core;
using flanne.Pickups;
using flanne.Player;
using flanne.TitleScreen;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LMaxLanCoop
{
    /// <summary>
    /// 联机会话核心（0.4.3 / 协议 v6，partial：大厅、连接、网络分发；v6 新增房客技能效果桥与击退消息）。
    /// 主机：开局加载 Battle 前先进入多人游戏大厅，充当权威世界；可同时服务任意数量客户端。
    /// 客户端：通过局域网发现房间 → 双击加入 → 在大厅等待房主开始 → 进入战斗后本地只保留自己的角色模拟，
    /// 世界、怪物、掉落与其它玩家均由主机快照驱动。
    /// </summary>
    internal sealed partial class CoopSession : MonoBehaviour
    {
        // 0.8.5（协议 v12）：BattleJoin/Input 追加房客真实拾取范围半径（float），主机不再使用固定拾取半径
        public const int ProtocolVersion = 12;

        public static CoopSession Instance;

        private UdpPeer _peer;
        private LobbyDiscoveryService _advertiser;
        private LobbyDiscoveryService _browser;
        private readonly List<NetEvent> _events = new List<NetEvent>();

        private CoopRole _role = CoopRole.None;
        private CoopPhase _phase = CoopPhase.Idle;
        private int _port = 47820;
        private int _discoveryPort = 47821;
        private string _connectIp = "127.0.0.1";
        private string _statusText = "未启动";
        private string _lastError;

        private static uint s_localPlayerId;
        public static uint LocalPlayerId
        {
            get
            {
                if (s_localPlayerId == 0)
                {
                    // 进程级唯一 ID：用 Guid 切 32 位，避免多开时 UnityEngine.Random 种子相同造成 ID 冲突
                    byte[] gb = System.Guid.NewGuid().ToByteArray();
                    uint id = BitConverter.ToUInt32(gb, 0) ^ BitConverter.ToUInt32(gb, 4) ^ BitConverter.ToUInt32(gb, 8) ^ BitConverter.ToUInt32(gb, 12);
                    if (id == 0) id = 1;
                    s_localPlayerId = id;
                }
                return s_localPlayerId;
            }
        }

        // ---------------- 大厅数据 ----------------
        private readonly List<LobbyMember> _members = new List<LobbyMember>();
        private readonly List<LobbyPlayerView> _lobbyViews = new List<LobbyPlayerView>();
        private readonly List<RoomInfo> _rooms = new List<RoomInfo>();
        private uint _hostPlayerId;
        private int _selectedModeIdx;
        private int _selectedMapIdx;
        private string _lobbyModeName = "";
        private string _lobbyMapName = "";
        private string _localName = "";
        private bool _clientLocalReady = true;
        private float _nextHeartbeatAt;
        private float _nextSnapAdvertAt;

        // 加入他人房间失败时尝试恢复自己原来的大厅（模式/地图索引，-1 表示不恢复）
        private int _fallbackMode = -1;
        private int _fallbackMap = -1;

        // 结算/返回标题的可靠消息尾巴：短暂保留套接字直到可靠消息发出/确认或被新会话替换
        private float _endedUntil;
        private bool _lingerToIdle;
        private string _lingerReason = "";
        // 结算后全员返回大厅时的超时宽限：场景切换期间客户端还没开始发心跳，不能误删成员
        private float _lobbyGraceUntil;

        // ---------------- 客户端握手/重连 ----------------
        private bool _clientInBattleScene;
        private bool _clientWorldPrepared;
        private bool _clientWaitSceneLoad;
        // 0.8.2：当前本地 Battle 世界是否是远端主机权威的副本（世界角色 RemoteReplica）。
        // 在房客开始加载 Battle 前置位，直到该局 Battle 场景卸载才恢复本地权威；
        // 与“是否还连着主机”解耦，断线重连等待期间、结算界面都仍保持副本，避免把清空过的本地场景重新当成权威世界跑。
        private bool _localWorldReplica;
        private bool _worldReplicaRequested;
        private int _replicaBattleSceneHandle = -1;
        private bool _pendingBattleJoin;
        private float _nextBattleJoinAt;
        private float _connectAttemptAt;
        private float _reconnectDeadline;
        private bool _autoReconnecting;
        private bool _hasJoinedBattleEver;
        private float _lastHostPacketAt;
        private float _nextHelloAt;
        private float _nextInputAt;
        private float _lastHostTimer;
        private float _lastHostTimeLimit = -1f;

        // 客户端离开战斗前缓存的本地构筑（用于重新加入同一房间时恢复等级/经验/词条）
        private bool _hasCachedBuild;
        private string _cachedBuildRoom = "";
        private int _cachedLevel = 1;
        private float _cachedXp;
        private readonly List<string> _cachedPerkNames = new List<string>();

        public CoopRole Role => _role;
        public CoopPhase Phase => _phase;
        public string StatusText => _statusText;
        public string LastError => _lastError;
        public int Port => _port;
        public string ConnectIp => _connectIp;
        public int DiscoveryPort => _discoveryPort;
        public string LocalName => EnsureLocalName();
        public int LobbyModeIndex => _selectedModeIdx;
        public int LobbyMapIndex => _selectedMapIdx;
        public string LobbyModeName => _lobbyModeName;
        public string LobbyMapName => _lobbyMapName;
        public uint HostPlayerId => _hostPlayerId;

        public bool IsHostActive => _role == CoopRole.Host && _phase == CoopPhase.Active;
        public bool IsClientActive => _role == CoopRole.Client && _phase == CoopPhase.Active;
        public bool IsActive => IsHostActive || IsClientActive;
        public bool IsClientConnecting => _role == CoopRole.Client && _phase == CoopPhase.Connecting;
        // 客户端已准备好本地战斗世界（含刚加载完等待 BattleResume 的短暂阶段），用于关闭本地刷怪/计时/原版受击
        public bool IsClientBattle => _role == CoopRole.Client && _clientWorldPrepared;
        // 0.8.2：当前本地 Battle 世界是否由远端主机权威驱动（房客副本世界）。
        // 生命周期绑定 Battle 场景实例而非会话连接状态：房客加载/战斗/结算/断线重连等待期间都为 true，Battle 场景卸载后恢复 false。
        public bool IsLocalWorldReplica => _localWorldReplica;
        // 本地进入联机战斗阶段（主机 Active/LoadingBattle 或客户端已准备战斗世界）：原版拾取物自动吸附一律关闭，由主机统一判定
        public bool ShouldBlockVanillaPickup => (_role == CoopRole.Host && (_phase == CoopPhase.Active || _phase == CoopPhase.LoadingBattle))
            || (_role == CoopRole.Client && _clientWorldPrepared);
        public bool IsHostInLobby => _role == CoopRole.Host && _phase == CoopPhase.Lobby;
        public bool IsClientInLobby => _role == CoopRole.Client && _phase == CoopPhase.Lobby;
        public bool IsInLobby => IsHostInLobby || IsClientInLobby;
        public bool IsClientInBattleConnecting => _role == CoopRole.Client && _phase == CoopPhase.Connecting && _autoReconnecting;
        public bool IsLoadingBattle => _phase == CoopPhase.LoadingBattle;

        public IReadOnlyList<LobbyPlayerView> LobbyPlayers => _lobbyViews;
        public IReadOnlyList<RoomInfo> Rooms => _rooms;

        // 兼容 0.3.0 HUD 的只读属性（0.4 多人化后只返回主机本地视角）
        public int LastEnemyCount { get; private set; }
        public int LastBulletCount { get; private set; }
        public int LastExtrapolatableEnemyCount { get; private set; }
        public int LastMovingBulletCount { get; private set; }
        public int LastSnapshotBytes { get; private set; }
        public int FireRequestsAccepted { get; private set; }
        public int FireRequestsRejected { get; private set; }
        public int ClientEnemyPuppetCount => _enemyPuppets.Count;
        public int ClientBulletPuppetCount => _bulletPuppets.Count;
        public int HostHp => _hostHp;
        public int HostMaxHp => _hostMaxHp;
        public int HostShp => _hostShp;

        // 主机已加载 GunData → 弹体 prefab 的索引（懒构建），用于全枪型弹体池解析。
        private Dictionary<string, GameObject> _gunBulletIndex;
        private bool _gunBulletIndexBuilt;
        private static readonly Dictionary<string, GameObject> s_gunBulletCatalog = new Dictionary<string, GameObject>(StringComparer.Ordinal);
        private static int s_gunCatalogLoggedCount;
        // 0.4.0：角色/枪械资源强引用缓存。战斗场景只加载了本地玩家的角色与枪，远端玩家代理需要按名字拿模板，
        // 在标题页菜单还活着时抓一份，避免切场景后资源被卸载导致找不到别人的角色/枪。
        // 0.8.4：不再于标题页常驻每秒扫描，只在玩家真正进入多人流程（开房/加入房间）时抓取，会话结束即释放；
        // 单人不触发抓取、也不持有这些资源的静态强引用。
        private static readonly List<CharacterData> s_characterCatalog = new List<CharacterData>();
        private static readonly List<GunData> s_gunDataCatalog = new List<GunData>();

        public static void CaptureGunCatalog()
        {
            try
            {
                GunData[] all = Resources.FindObjectsOfTypeAll<GunData>();
                int before = s_gunBulletCatalog.Count;
                for (int i = 0; i < all.Length; i++)
                {
                    GunData gd = all[i];
                    if (gd == null) continue;
                    if (!s_gunDataCatalog.Contains(gd)) s_gunDataCatalog.Add(gd);
                    if (gd.bullet == null) continue;
                    string tag = gd.bullet.name;
                    if (!string.IsNullOrEmpty(tag) && !s_gunBulletCatalog.ContainsKey(tag)) s_gunBulletCatalog[tag] = gd.bullet;
                }
                CharacterData[] chars = Resources.FindObjectsOfTypeAll<CharacterData>();
                for (int i = 0; i < chars.Length; i++)
                {
                    CharacterData cd = chars[i];
                    if (cd != null && !s_characterCatalog.Contains(cd)) s_characterCatalog.Add(cd);
                }
                if (s_gunBulletCatalog.Count != before && s_gunBulletCatalog.Count != s_gunCatalogLoggedCount)
                {
                    s_gunCatalogLoggedCount = s_gunBulletCatalog.Count;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] captured gun bullet catalog size=" + s_gunCatalogLoggedCount);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] capture gun catalog failed: " + ex.Message);
            }
        }

        // 0.8.4：会话结束回 Idle 时释放标题页抓取的全枪/角色/弹体强引用缓存，避免单人游玩（包括联机后再打单人）
        // 一直保活这些资源；下次再进多人流程会在 EnterLobbyAsHost / JoinRoom 重新抓取（标题页资源仍在）。
        public static void ReleaseGunCatalog()
        {
            s_gunBulletCatalog.Clear();
            s_gunDataCatalog.Clear();
            s_characterCatalog.Clear();
            s_gunCatalogLoggedCount = 0;
        }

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
            _pickupPool = new PuppetPool(false);
            EnsureLocalName();
            // 0.8.2：房客副本 Battle 世界随场景卸载自动结束，避免依赖会话连接状态导致过渡帧/断线后误恢复本地权威
            SceneManager.sceneLoaded += OnSceneLoadedForWorldRole;
            SceneManager.sceneUnloaded += OnSceneUnloadedForWorldRole;
        }

        private void OnDestroy()
        {
            SceneManager.sceneLoaded -= OnSceneLoadedForWorldRole;
            SceneManager.sceneUnloaded -= OnSceneUnloadedForWorldRole;
            if (Instance == this) Instance = null;
            CleanupSessionObjects();
            DisposeNetwork();
            // 0.8.4：插件卸载/退出时一并释放联机目录强引用
            ReleaseGunCatalog();
        }

        // ---------------- 世界角色（0.8.2：LocalAuthority / RemoteReplica） ----------------

        // 世界角色只在真正发生变化时记录日志并通知组合根监听器（如 LMaxMonstersAndSpawning 的模拟作用域）
        private void SetLocalWorldReplica(bool replica, string reason)
        {
            if (_localWorldReplica == replica) return;
            _localWorldReplica = replica;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 世界角色切换 -> " + (replica ? "RemoteReplica" : "LocalAuthority") + " (" + reason + ")");
            LanCoopPlugin.NotifyWorldRoleChanged(replica);
        }

        // 房客即将从标题/大厅加载 Battle：在场景加载前先把世界标记为副本，保证场景 Start/Awake 阶段本地环境模拟不启动
        private void BeginClientReplicaBattleLoad(string reason)
        {
            _worldReplicaRequested = true;
            SetLocalWorldReplica(true, reason);
        }

        // 房客已经处于（或重连回到）自己的 Battle 场景：补齐场景句柄并确保副本标记生效
        private void EnsureClientReplicaBattleWorld(string reason)
        {
            _worldReplicaRequested = true;
            Scene active = SceneManager.GetActiveScene();
            if (active.name == "Battle" && active.handle != _replicaBattleSceneHandle)
            {
                _replicaBattleSceneHandle = active.handle;
            }
            SetLocalWorldReplica(true, reason);
        }

        // 会话在非 Battle 阶段结束/重置时撤销尚未落地的副本标记；若仍在 Battle 场景则由场景卸载事件负责恢复本地权威
        private void ClearClientReplicaRequestIfNotInBattle(string reason)
        {
            if (SceneManager.GetActiveScene().name == "Battle") return;
            _worldReplicaRequested = false;
            _replicaBattleSceneHandle = -1;
            SetLocalWorldReplica(false, reason);
        }

        private void OnSceneLoadedForWorldRole(Scene scene, LoadSceneMode mode)
        {
            if (scene.name != "Battle") return;
            // 只有带着“房客副本加载意图”且当前仍是房客时才把新 Battle 记为副本世界；会话已结束时加载的 Battle 是本地权威
            if (_worldReplicaRequested && _role == CoopRole.Client)
            {
                _replicaBattleSceneHandle = scene.handle;
                SetLocalWorldReplica(true, "房客 Battle 场景加载完成");
            }
        }

        private void OnSceneUnloadedForWorldRole(Scene scene)
        {
            if (scene.name != "Battle") return;
            if (_replicaBattleSceneHandle != -1 && scene.handle == _replicaBattleSceneHandle)
            {
                _replicaBattleSceneHandle = -1;
                _worldReplicaRequested = false;
                SetLocalWorldReplica(false, "房客 Battle 场景卸载");
            }
        }

        public void Configure(int port, string connectIp)
        {
            _port = Mathf.Clamp(port, 1, 65535);
            _connectIp = string.IsNullOrEmpty(connectIp) ? "127.0.0.1" : connectIp;
        }

        public void ConfigureDiscovery(int discoveryPort)
        {
            _discoveryPort = Mathf.Clamp(discoveryPort, 1, 65535);
        }

        // ---------------- 本地身份/构筑显示 ----------------

        private string EnsureLocalName()
        {
            if (string.IsNullOrEmpty(_localName))
            {
                _localName = PlayerPrefs.GetString("LMaxLanCoop.PlayerName", "");
                if (string.IsNullOrEmpty(_localName))
                {
                    string user = Environment.UserName;
                    _localName = string.IsNullOrEmpty(user) ? "玩家" : user;
                }
            }
            return _localName;
        }

        public void SetLocalName(string name)
        {
            EnsureLocalName();
            name = SanitizeName(name);
            if (name == _localName) return;
            _localName = name;
            PlayerPrefs.SetString("LMaxLanCoop.PlayerName", _localName);
            PlayerPrefs.Save();
            if (_role == CoopRole.Host && _phase == CoopPhase.Lobby)
            {
                LobbyMember host = FindHostMember();
                if (host != null)
                {
                    host.Name = _localName;
                    BroadcastLobbyState();
                    UpdateHostAdvertisement();
                }
            }
            else if (_role == CoopRole.Client && _phase == CoopPhase.Lobby)
            {
                using (MemoryStream ms = new MemoryStream())
                using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(LocalPlayerId);
                    w.Write(_localName);
                    SendToHostReliable(MsgType.Rename, ms.ToArray());
                }
            }
        }

        private static string SanitizeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "玩家";
            name = name.Trim();
            if (name.Length > 16) name = name.Substring(0, 16);
            return name.Length == 0 ? "玩家" : name;
        }

        public string GetSelectedCharName()
        {
            try
            {
                CharacterData cd = Loadout.CharacterSelection;
                if (cd != null)
                {
                    string n = cd.nameString;
                    if (!string.IsNullOrEmpty(n)) return n;
                    return cd.name;
                }
            }
            catch { }
            return "夏娜";
        }

        public string GetSelectedGunName()
        {
            try
            {
                GunData gd = Loadout.GunSelection;
                if (gd != null)
                {
                    string n = gd.nameString;
                    if (!string.IsNullOrEmpty(n)) return n;
                    return gd.name;
                }
            }
            catch { }
            return "手枪";
        }

        public string GetSelectedGunTag()
        {
            try
            {
                GunData gd = Loadout.GunSelection;
                if (gd != null && !string.IsNullOrEmpty(gd.bulletOPTag)) return gd.bulletOPTag;
            }
            catch { }
            return "unknown";
        }

        // 按显示名/资产名查找角色数据（用于远端玩家代理的动画控制器）；找不到返回 null，由代理退回本地模板。
        public static CharacterData FindCharacterAsset(string charName)
        {
            if (string.IsNullOrEmpty(charName)) return null;
            try
            {
                CaptureGunCatalog();
                for (int i = 0; i < s_characterCatalog.Count; i++)
                {
                    CharacterData cd = s_characterCatalog[i];
                    if (cd == null) continue;
                    string disp = null;
                    try { disp = cd.nameString; } catch { }
                    if (disp == charName || cd.name == charName) return cd;
                }
                CharacterData[] all = Resources.FindObjectsOfTypeAll<CharacterData>();
                for (int i = 0; i < all.Length; i++)
                {
                    CharacterData cd = all[i];
                    if (cd == null) continue;
                    string disp = null;
                    try { disp = cd.nameString; } catch { }
                    if (disp == charName || cd.name == charName)
                    {
                        if (!s_characterCatalog.Contains(cd)) s_characterCatalog.Add(cd);
                        return cd;
                    }
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] FindCharacterAsset('" + charName + "') 失败: " + ex.Message);
            }
            return null;
        }

        // 按显示名/资产名查找枪械数据（用于远端玩家代理的枪模型与开火动画）；找不到返回 null，由代理退回本地模板。
        public static GunData FindGunAsset(string gunName)
        {
            if (string.IsNullOrEmpty(gunName)) return null;
            try
            {
                CaptureGunCatalog();
                for (int i = 0; i < s_gunDataCatalog.Count; i++)
                {
                    GunData gd = s_gunDataCatalog[i];
                    if (gd == null) continue;
                    string disp = null;
                    try { disp = gd.nameString; } catch { }
                    if (disp == gunName || gd.name == gunName) return gd;
                }
                GunData[] all = Resources.FindObjectsOfTypeAll<GunData>();
                for (int i = 0; i < all.Length; i++)
                {
                    GunData gd = all[i];
                    if (gd == null) continue;
                    string disp = null;
                    try { disp = gd.nameString; } catch { }
                    if (disp == gunName || gd.name == gunName)
                    {
                        if (!s_gunDataCatalog.Contains(gd)) s_gunDataCatalog.Add(gd);
                        return gd;
                    }
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] FindGunAsset('" + gunName + "') 失败: " + ex.Message);
            }
            return null;
        }

        // 战斗 HUD 头顶名牌：只给存活玩家显示；倒地/离线尸体改由救援条或边缘头像显示，避免名字与救援条文字重叠
        public void CollectPlayerNameTags(List<NameTagInfo> outList)
        {
            if (outList == null) return;
            outList.Clear();
            if (_phase != CoopPhase.Active) return;
            if (_role == CoopRole.Host)
            {
                PlayerController local = _localPlayer != null ? _localPlayer : PlayerController.Instance;
                LobbyMember host = FindHostMember();
                if (local != null && host != null && host.LifeState == CoopLifeState.Alive)
                {
                    // 0.4.1：房主本地名牌以内存名为准，避免成员对象历史名造成自己显示成房客的名字
                    outList.Add(new NameTagInfo { WorldPos = local.transform.position, Name = string.IsNullOrEmpty(_localName) ? host.Name : _localName, IsLocal = true });
                }
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost || !m.InBattleConnected || m.Avatar == null || m.LifeState != CoopLifeState.Alive) continue;
                    outList.Add(new NameTagInfo { WorldPos = m.Avatar.transform.position, Name = m.Name, IsLocal = false });
                }
            }
            else if (_role == CoopRole.Client)
            {
                PlayerController local = _localPlayer != null ? _localPlayer : PlayerController.Instance;
                for (int i = 0; i < _parsedSnapshotPlayers.Count; i++)
                {
                    SnapshotPlayer sp = _parsedSnapshotPlayers[i];
                    if (sp.LifeState != CoopLifeState.Alive) continue;
                    if (sp.PlayerId == LocalPlayerId)
                    {
                        if (local != null) outList.Add(new NameTagInfo { WorldPos = local.transform.position, Name = string.IsNullOrEmpty(sp.Name) ? LocalName : sp.Name, IsLocal = true });
                    }
                    else
                    {
                        CoopProxyAvatar av;
                        if (_clientAvatars.TryGetValue(sp.PlayerId, out av) && av != null)
                        {
                            outList.Add(new NameTagInfo { WorldPos = av.transform.position, Name = sp.Name, IsLocal = false });
                        }
                    }
                }
            }
        }

        public static Sprite FindCharacterPortrait(string charName)
        {
            try
            {
                CharacterData[] all = Resources.FindObjectsOfTypeAll<CharacterData>();
                for (int i = 0; i < all.Length; i++)
                {
                    CharacterData cd = all[i];
                    if (cd == null) continue;
                    if (cd.nameString == charName || cd.name == charName)
                    {
                        return cd.portrait != null ? cd.portrait : cd.icon;
                    }
                }
                if (Loadout.CharacterSelection != null)
                {
                    return Loadout.CharacterSelection.portrait != null ? Loadout.CharacterSelection.portrait : Loadout.CharacterSelection.icon;
                }
            }
            catch { }
            return null;
        }

        public static Sprite FindGunIcon(string gunName)
        {
            try
            {
                GunData[] all = Resources.FindObjectsOfTypeAll<GunData>();
                for (int i = 0; i < all.Length; i++)
                {
                    GunData gd = all[i];
                    if (gd != null && (gd.nameString == gunName || gd.name == gunName)) return gd.icon;
                }
                if (Loadout.GunSelection != null) return Loadout.GunSelection.icon;
            }
            catch { }
            return null;
        }

        public string GetLocalLanIp()
        {
            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                string fallback = null;
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface ni = nics[i];
                    if (ni == null || ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string s = ua.Address.ToString();
                        if (s.StartsWith("169.254.")) continue;
                        if (ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet)
                        {
                            return s;
                        }
                        if (fallback == null) fallback = s;
                    }
                }
                if (!string.IsNullOrEmpty(fallback)) return fallback;
            }
            catch { }
            return "127.0.0.1";
        }

        public string CurrentEndpointText
        {
            get
            {
                if (_role == CoopRole.Host) return GetLocalLanIp() + ":" + _port;
                return _connectIp + ":" + _port;
            }
        }

        // ---------------- 网络对象生命周期 ----------------

        private void DisposeNetwork()
        {
            try { _advertiser?.Dispose(); } catch { }
            _advertiser = null;
            try { _browser?.Dispose(); } catch { }
            _browser = null;
            try { _peer?.Dispose(); } catch { }
            _peer = null;
        }

        private void ResetForNewSession()
        {
            DisposeNetwork();
            CleanupSessionObjects();
            _members.Clear();
            _lobbyViews.Clear();
            _rooms.Clear();
            _role = CoopRole.None;
            _phase = CoopPhase.Idle;
            _lastError = null;
            _hostPlayerId = 0;
            _selectedModeIdx = 0;
            _selectedMapIdx = 0;
            _lobbyModeName = "";
            _lobbyMapName = "";
            _clientLocalReady = true;
            _endedUntil = 0f;
            _lingerToIdle = false;
            _lingerReason = "";
            _lobbyGraceUntil = 0f;
            _clientInBattleScene = false;
            _clientWorldPrepared = false;
            _clientWaitSceneLoad = false;
            _pendingBattleJoin = false;
            _autoReconnecting = false;
            _hasJoinedBattleEver = false;
            _lastHostPacketAt = 0f;
            _lastHostTimer = 0f;
            _lastHostTimeLimit = -1f;
            _hostDowned = false;
            _hostReviveProgress = 0f;
            _runEndedSent = false;
            _clientEndedApplied = false;
            _frameId = 0;
            _nextNetId = 1;
            _enemyNetIds.Clear();
            _hostEnemyByNetId.Clear();
            _bulletNetIds.Clear();
            _objectTagMap.Clear();
            _projectileTags.Clear();
            _lastPoolItemCount = -1;
            _nextPoolRefreshAt = 0f;
            _loggedMissingPool = false;
            _boundSceneHandle = -1;
            _gunBulletIndex = null;
            _gunBulletIndexBuilt = false;
            _localPlayer = null;
            _localBaseline = null;
            _pendingPickups.Clear();
            _pickupSeenIds.Clear();
            LastEnemyCount = 0;
            LastBulletCount = 0;
            LastExtrapolatableEnemyCount = 0;
            LastMovingBulletCount = 0;
            LastSnapshotBytes = 0;
            FireRequestsAccepted = 0;
            FireRequestsRejected = 0;
            // 0.8.2：新会话开始前若不在 Battle 场景，撤销上一次未落地的副本加载意图（Battle 内仍交由场景卸载收尾）
            ClearClientReplicaRequestIfNotInBattle("开始新会话");
        }

        private void StopSessionInternal(string reason, bool sendGoodbye)
        {
            if (sendGoodbye && _role == CoopRole.Client && _peer != null)
            {
                try { _peer.SendReliable(MsgType.Goodbye, Array.Empty<byte>()); } catch { }
            }
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] stop session: " + reason);
            DisposeNetwork();
            CleanupSessionObjects();
            _members.Clear();
            _lobbyViews.Clear();
            _rooms.Clear();
            _role = CoopRole.None;
            _phase = CoopPhase.Idle;
            _autoReconnecting = false;
            _clientInBattleScene = false;
            _clientWorldPrepared = false;
            _clientWaitSceneLoad = false;
            _pendingBattleJoin = false;
            _hostDowned = false;
            _localDowned = false;
            _hostReviveProgress = 0f;
            _pendingPickups.Clear();
            _pickupSeenIds.Clear();
            _statusText = "已断开: " + reason;
            CoopPause.ResetForSession();
            // 0.8.4：会话彻底结束（Role=None/Phase=Idle）后释放多人流程抓取的资源强引用，后续单人不再常驻占用
            ReleaseGunCatalog();
            // 0.8.2：标题/大厅阶段结束会话时撤销副本加载意图；若当前仍在房客 Battle 场景内（断线等待、F10 断开等），
            // 保持副本世界直到该 Battle 场景卸载，避免把已被联机准备清空过的本地场景重新当成权威世界运行
            ClearClientReplicaRequestIfNotInBattle("会话结束且不在 Battle 场景");
        }

        // 兼容旧调用：按当前角色/阶段选择正确的退出语义
        public void StopSession(string reason)
        {
            if (_role == CoopRole.Host && _phase == CoopPhase.Active)
            {
                HostEndBattleAndClose(reason ?? "主机退出");
                return;
            }
            if (_role == CoopRole.Host && _phase == CoopPhase.Lobby)
            {
                LeaveLobby();
                return;
            }
            if (_role == CoopRole.Client && _clientInBattleScene && _clientWorldPrepared && _phase == CoopPhase.Active)
            {
                CacheClientBuildIfNeeded();
            }
            StopSessionInternal(reason ?? "已断开", true);
        }

        public void HandleManualDisconnect()
        {
            if (_role == CoopRole.None && _phase == CoopPhase.Idle) return;
            if (_role == CoopRole.Host && _phase == CoopPhase.Active)
            {
                // 房主手动退出直接结束整局：广播失败结算并通知房间关闭
                HostEndBattleAndClose("房主退出，对局结束");
                return;
            }
            if (_role == CoopRole.Host && _phase == CoopPhase.Lobby)
            {
                LeaveLobby();
                return;
            }
            if (_phase == CoopPhase.Ended)
            {
                // 结算界面按 F10 等同于退出房间：关闭/离开后回到选枪界面，避免留在无房间的结算界面
                bool inBattleScene = SceneManager.GetActiveScene().name == "Battle";
                if (_role == CoopRole.Host)
                {
                    HostLeaveRoomAfterRun("手动退出房间");
                    CoopLobbyUi.RequestGunSelectOnTitle();
                    TransitionToTitleForGunSelect();
                    return;
                }
                StopSessionInternal("手动退出联机", true);
                CoopLobbyUi.RequestGunSelectOnTitle();
                if (inBattleScene) TransitionToTitleForGunSelect();
                return;
            }
            if (_role == CoopRole.Client && _clientInBattleScene && _clientWorldPrepared)
            {
                // 房客主动退出：变成不可救的离线尸体，主机保留退出前状态等待重连
                CacheClientBuildIfNeeded();
            }
            StopSessionInternal("手动断开", true);
        }

        // ---------------- 大厅：主机入口 ----------------

        /// <summary>进入多人游戏大厅并自动创建房间（主机身份）。</summary>
        public bool EnterLobbyAsHost(int modeIndex, int mapIndex)
        {
            // 0.8.4：开房是多人流程入口，此时仍在标题页（全量角色/枪械资源在场），在此一次性抓取联机代理需要的目录
            CaptureGunCatalog();
            ResetForNewSession();
            _role = CoopRole.Host;
            _phase = CoopPhase.Lobby;
            _selectedModeIdx = Mathf.Clamp(modeIndex, 0, 2);
            _selectedMapIdx = Mathf.Clamp(mapIndex, 0, 2);
            _lobbyModeName = CoopBattleMap.ModeName(_selectedModeIdx);
            _lobbyMapName = CoopBattleMap.MapName(_selectedMapIdx);
            _hostPlayerId = LocalPlayerId;
            _localName = EnsureLocalName();

            _peer = new UdpPeer(true, true);
            // 同一台电脑多开时，后进入大厅的实例会遇到配置端口被占用：自动改用临时端口开自己的房间（仍可扫描并双击加入主机房间）
            bool portBusy = IsUdpPortLikelyBusy(_port);
            bool bound = !portBusy && _peer.BindAny(_port);
            if (!bound)
            {
                if (_peer.BindAny(0))
                {
                    _port = _peer.BoundPort;
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 默认端口被占用，本实例改用临时端口 " + _port + " 开房");
                }
                else
                {
                    _phase = CoopPhase.Failed;
                    _lastError = "UDP 端口绑定失败";
                    _statusText = _lastError;
                    LanCoopPlugin.Log?.LogError("[LMaxLanCoop] " + _lastError);
                    return false;
                }
            }

            LobbyMember host = new LobbyMember
            {
                PlayerId = LocalPlayerId,
                Name = _localName,
                CharName = GetSelectedCharName(),
                GunName = GetSelectedGunName(),
                GunTag = GetSelectedGunTag(),
                Ready = true,
                IsHost = true,
                LastPacketAt = Time.unscaledTime,
            };
            _members.Clear();
            _members.Add(host);
            RebuildLobbyViews();

            // 发现服务本身已启用 ReuseAddress；同一台电脑多开时多个实例都绑定发现端口并广播房间。
            // 之前用 IsUdpPortLikelyBusy 拦住后开实例，导致双开时后开的一侧看不到房间、先开的一侧也看不到它。
            _advertiser = new LobbyDiscoveryService(true, _discoveryPort);
            if (!_advertiser.Start())
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 房间广播端口 " + _discoveryPort + " 启动失败，其他机器可能无法发现本房间（仍可通过 IP 直连）");
            }
            _browser = new LobbyDiscoveryService(false, _discoveryPort);
            _browser.Start();
            UpdateHostAdvertisement();

            _statusText = "多人游戏大厅：已创建房间（UDP " + _port + "，发现端口 " + _discoveryPort + "）";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] host lobby created mode=" + _lobbyModeName + " map=" + _lobbyMapName + " port=" + _port + " discovery=" + _discoveryPort);
            return true;
        }

        /// <summary>房主在大厅点击“返回”：通知房客房间关闭并短暂保留套接字后回到标题选择页。</summary>
        public void LeaveLobby()
        {
            if (_role != CoopRole.Host || _phase != CoopPhase.Lobby) return;
            BroadcastRoomClosedToGuests(0);
            _phase = CoopPhase.Ended;
            _endedUntil = Time.unscaledTime + 0.8f;
            _lingerToIdle = true;
            _lingerReason = "房主返回标题";
            if (_advertiser != null) _advertiser.SetAdvertisement(null);
            _statusText = "房间已关闭";
        }

        /// <summary>客户端在大厅/战斗点击返回或退出：发送 Goodbye 并立刻停止会话。</summary>
        public void LeaveLobbyOrBattle()
        {
            if (_role == CoopRole.Client && _phase == CoopPhase.Lobby)
            {
                StopSessionInternal("离开房间", true);
                return;
            }
            if (_role == CoopRole.Client && _clientInBattleScene && _clientWorldPrepared)
            {
                CacheClientBuildIfNeeded();
                StopSessionInternal("离开房间", true);
                return;
            }
            StopSessionInternal("离开房间", true);
        }

        // ---------------- 大厅：客户端连接/房间切换 ----------------

        /// <summary>双击局域网房间列表中的某房间：若自己正在开房则先关闭自己的房间，再连接该房间。</summary>
        public bool JoinRoom(RoomInfo room)
        {
            if (room == null || room.HostEndPoint == null) return false;
            // 0.8.4：加入房间同样是多人流程入口，在标题页一次性抓取联机代理目录（单人不会走到这里）
            CaptureGunCatalog();
            // 记下自己原来的模式/地图：加入失败时尝试重建自己的大厅
            if (_role == CoopRole.Host && _phase == CoopPhase.Lobby)
            {
                _fallbackMode = _selectedModeIdx;
                _fallbackMap = _selectedMapIdx;
            }
            else if (_role == CoopRole.Client && _phase == CoopPhase.Lobby)
            {
                _fallbackMode = _selectedModeIdx;
                _fallbackMap = _selectedMapIdx;
            }
            CloseCurrentBeforeReconnect(room.HostEndPoint.Address.ToString(), room.HostEndPoint.Port);
            return true;
        }

        private void CloseCurrentBeforeReconnect(string ip, int port)
        {
            if (_role == CoopRole.Host)
            {
                // 关闭自己的房间并通知还在等待的房客
                BroadcastRoomClosedToGuests(0);
            }
            DisposeNetwork();
            CleanupSessionObjects();
            _members.Clear();
            _lobbyViews.Clear();
            _rooms.Clear();
            _autoReconnecting = false;
            _clientInBattleScene = false;
            _clientWorldPrepared = false;
            _clientWaitSceneLoad = false;
            _pendingBattleJoin = false;

            _connectIp = string.IsNullOrEmpty(ip) ? "127.0.0.1" : ip;
            _port = Mathf.Clamp(port, 1, 65535);
            _role = CoopRole.Client;
            _phase = CoopPhase.Connecting;
            _peer = new UdpPeer(false, false);
            if (!_peer.BindAny(0))
            {
                _phase = CoopPhase.Failed;
                _lastError = "客户端本地 UDP 端口绑定失败";
                _statusText = _lastError;
                return;
            }
            _peer.SetRemote(_connectIp, _port);
            _nextHelloAt = 0f;
            _connectAttemptAt = Time.unscaledTime;
            _sessionJoinStartAt = Time.unscaledTime;
            _reconnectDeadline = 0f;
            _lastHostPacketAt = Time.unscaledTime;
            _lastError = null;
            _statusText = "正在加入房间 " + _connectIp + ":" + _port + " ...";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client joining room " + _connectIp + ":" + _port);
        }

        // ---------------- 大厅：房间扫描与发现 ----------------

        private void UpdateHostAdvertisement()
        {
            if (_advertiser == null) return;
            if (_role != CoopRole.Host) return;
            if (_phase == CoopPhase.Ended || _phase == CoopPhase.Idle)
            {
                _advertiser.SetAdvertisement(null);
                return;
            }
            LobbyMember host = FindHostMember();
            RoomAdvertisement adv = new RoomAdvertisement
            {
                GamePort = _port,
                HostName = host != null ? host.Name : _localName,
                HostCharName = host != null ? host.CharName : GetSelectedCharName(),
                HostGunName = host != null ? host.GunName : GetSelectedGunName(),
                ModeName = _lobbyModeName,
                MapName = _lobbyMapName,
                PlayerCount = CountVisibleMembers(),
                IsPlaying = _phase != CoopPhase.Lobby,
                InstanceId = LocalPlayerId.ToString(),
            };
            _advertiser.SetAdvertisement(adv);
        }

        private int CountVisibleMembers()
        {
            int n = 0;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                // 0.8.0：大厅人机也是在线可见成员，计入房间人数
                if (m.IsHost || m.IsBot || m.EndPoint != null) n++;
            }
            return Mathf.Max(1, n);
        }

        public bool IsOwnRoom(RoomInfo r)
        {
            if (r == null || r.HostEndPoint == null) return false;
            if (_role != CoopRole.Host) return false;
            // 优先用实例 ID 判重：同一台电脑的回环/局域网双路径广播回复会被合并为同一条房间
            if (!string.IsNullOrEmpty(r.InstanceId) && r.InstanceId == LocalPlayerId.ToString()) return true;
            LobbyMember host = FindHostMember();
            return r.HostEndPoint.Port == _port && host != null && r.HostName == host.Name;
        }

        private void StartBrowser()
        {
            if (_browser != null) return;
            _browser = new LobbyDiscoveryService(false, _discoveryPort);
            _browser.Start();
        }

        private void PollDiscovery(float now)
        {
            if (_browser != null && (_phase == CoopPhase.Lobby || _role == CoopRole.Host && _phase == CoopPhase.Lobby))
            {
                _browser.Poll(now, _rooms);
            }
            if (_advertiser != null && _role == CoopRole.Host)
            {
                if (now >= _nextSnapAdvertAt)
                {
                    _nextSnapAdvertAt = now + 1f;
                    UpdateHostAdvertisement();
                }
                _advertiser.Poll(now, null);
            }
        }

        // 用一个不带 ReuseAddress 的临时套接字探测端口是否已被本机其它进程占用
        private static bool IsUdpPortLikelyBusy(int port)
        {
            try
            {
                using (Socket probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp))
                {
                    probe.Bind(new IPEndPoint(IPAddress.Any, port));
                    return false;
                }
            }
            catch (SocketException)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        // ---------------- 大厅：主机端成员/状态 ----------------

        private LobbyMember FindHostMember()
        {
            for (int i = 0; i < _members.Count; i++)
            {
                if (_members[i].IsHost) return _members[i];
            }
            return null;
        }

        private LobbyMember FindMemberById(uint pid)
        {
            for (int i = 0; i < _members.Count; i++)
            {
                if (_members[i].PlayerId == pid) return _members[i];
            }
            return null;
        }

        private LobbyMember FindMemberByEndPoint(IPEndPoint ep)
        {
            if (ep == null) return null;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m != null && m.EndPoint != null && m.EndPoint.Port == ep.Port && m.EndPoint.Address.Equals(ep.Address)) return m;
            }
            return null;
        }

        private void RebuildLobbyViews()
        {
            _lobbyViews.Clear();
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                bool online = m.IsHost || m.IsBot || m.EndPoint != null;
                if (!online && !m.HasSavedRecord) continue;
                // 大厅中只展示在线成员（含主机与大厅人机）；主机端用于 UI 时过滤掉离线尸体记录
                if (_phase == CoopPhase.Lobby && !online) continue;
                LobbyPlayerView v = new LobbyPlayerView
                {
                    PlayerId = m.PlayerId,
                    Name = m.Name,
                    CharName = m.CharName,
                    GunName = m.GunName,
                    Ready = m.Ready,
                    IsHost = m.IsHost,
                    IsBot = m.IsBot,
                    LifeState = m.LifeState,
                };
                _lobbyViews.Add(v);
            }
        }

        public bool CanStartLobby
        {
            get
            {
                if (_role != CoopRole.Host || _phase != CoopPhase.Lobby) return false;
                int connected = 0;
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    // 人机在大厅算在线且始终就绪；真人客户端必须已连接且已准备
                    if (!m.IsHost && !m.IsBot && m.EndPoint == null) continue;
                    connected++;
                    if (!m.Ready) return false;
                }
                return connected >= 2;
            }
        }

        public int ConnectedLobbyPlayerCount
        {
            get
            {
                // 客户端的大厅成员表由主机 LobbyState 下发到 _lobbyViews，本地 _members 不维护成员列表
                if (_role == CoopRole.Client) return _lobbyViews.Count;
                int n = 0;
                for (int i = 0; i < _members.Count; i++)
                {
                    LobbyMember m = _members[i];
                    if (m.IsHost || m.IsBot || m.EndPoint != null) n++;
                }
                return n;
            }
        }

        public void SetLocalReady(bool ready)
        {
            if (_role == CoopRole.Host && _phase == CoopPhase.Lobby)
            {
                LobbyMember host = FindHostMember();
                if (host != null)
                {
                    host.Ready = ready;
                    RebuildLobbyViews();
                    BroadcastLobbyState();
                }
                return;
            }
            if (_role == CoopRole.Client && _phase == CoopPhase.Lobby)
            {
                _clientLocalReady = ready;
                using (MemoryStream ms = new MemoryStream())
                using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(LocalPlayerId);
                    w.Write((byte)(ready ? 1 : 0));
                    SendToHostReliable(MsgType.SetReady, ms.ToArray());
                }
                // 本地先行反映，主机 LobbyState 回来后再以主机为准
                for (int i = 0; i < _lobbyViews.Count; i++)
                {
                    if (_lobbyViews[i].PlayerId == LocalPlayerId) _lobbyViews[i].Ready = ready;
                }
            }
        }

        public bool IsLocalReadyInLobby
        {
            get
            {
                for (int i = 0; i < _lobbyViews.Count; i++)
                {
                    if (_lobbyViews[i].PlayerId == LocalPlayerId) return _lobbyViews[i].Ready;
                }
                return _clientLocalReady;
            }
        }

        /// <summary>房主开始游戏：校验全员准备后向所有客户端广播 StartBattle 并加载战斗场景。</summary>
        public bool StartBattleFromLobby()
        {
            if (!CanStartLobby)
            {
                _lastError = "需要至少 2 名玩家且全部已准备";
                return false;
            }
            if (!CoopBattleMap.ApplyToSelected(_selectedModeIdx, _selectedMapIdx))
            {
                _lastError = "无法解析所选模式与地图";
                return false;
            }
            _phase = CoopPhase.LoadingBattle;
            byte[] startPayload = BuildStartBattlePayload();
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || m.EndPoint == null) continue;
                m.InBattleConnected = false;
                m.PendingBattleJoin = false;
                m.LifeState = CoopLifeState.Alive;
                m.Avatar = null;
                m.ReturnedToLobby = true; // 开局后重置“结算后已返回房间”标记
                _peer.SendReliable(m.EndPoint, MsgType.StartBattle, startPayload);
            }
            UpdateHostAdvertisement();
            _statusText = "房主已开始游戏，正在加载战斗场景...";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] host starting battle mode=" + _lobbyModeName + " map=" + _lobbyMapName + " players=" + _members.Count);

            // 收起标题界面并走原版加载流程
            TitleScreenController tsc = FindObjectOfType<TitleScreenController>();
            if (tsc != null)
            {
                try
                {
                    if (tsc.selectPanel != null) tsc.selectPanel.Hide();
                    if (tsc.gunMenu != null) tsc.gunMenu.Hide();
                    tsc.ChangeState<WaitToLoadIntoBattleState>();
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 通过标题控制器加载战斗失败，直接切场景: " + ex.Message);
                    SceneManager.LoadScene("Battle", LoadSceneMode.Single);
                }
            }
            else
            {
                SceneManager.LoadScene("Battle", LoadSceneMode.Single);
            }
            return true;
        }

        private byte[] BuildStartBattlePayload()
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                w.Write(_selectedModeIdx);
                w.Write(_selectedMapIdx);
                w.Write(_lobbyModeName ?? "");
                w.Write(_lobbyMapName ?? "");
                return ms.ToArray();
            }
        }

        // ---------------- 大厅：广播 ----------------

        private void SendToHostReliable(MsgType type, byte[] payload)
        {
            if (_peer == null || _role != CoopRole.Client) return;
            _peer.SendReliable(type, payload);
        }

        private void SendToHostFast(MsgType type, byte[] payload)
        {
            if (_peer == null || _role != CoopRole.Client) return;
            _peer.SendFast(type, payload);
        }

        private void BroadcastLobbyState()
        {
            if (_role != CoopRole.Host || _peer == null) return;
            RebuildLobbyViews();
            byte[] payload = BuildLobbyStatePayload();
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || m.EndPoint == null) continue;
                _peer.SendReliable(m.EndPoint, MsgType.LobbyState, payload);
            }
            UpdateHostAdvertisement();
        }

        private void SendLobbyStateTo(LobbyMember m)
        {
            if (m == null || m.IsHost || m.EndPoint == null || _peer == null) return;
            _peer.SendReliable(m.EndPoint, MsgType.LobbyState, BuildLobbyStatePayload());
        }

        private void SendReliableToAllGuests(MsgType type, byte[] payload)
        {
            if (_peer == null || _role != CoopRole.Host) return;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || m.EndPoint == null) continue;
                _peer.SendReliable(m.EndPoint, type, payload);
            }
        }

        private void BroadcastRoomClosedToGuests(byte reason)
        {
            if (_peer == null || _role != CoopRole.Host) return;
            byte[] payload = { reason };
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost) continue;
                if (m.EndPoint != null) _peer.SendReliable(m.EndPoint, MsgType.RoomClosed, payload);
            }
        }

        private byte[] BuildLobbyStatePayload()
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                WriteLobbyStateBody(w);
                return ms.ToArray();
            }
        }

        private void WriteLobbyStateBody(BinaryWriter w)
        {
            w.Write(ProtocolVersion);
            w.Write(_hostPlayerId);
            w.Write(_selectedModeIdx);
            w.Write(_selectedMapIdx);
            w.Write(_lobbyModeName ?? "");
            w.Write(_lobbyMapName ?? "");
            w.Write((byte)(CanStartLobby ? 1 : 0));
            int count = 0;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                // 0.8.0：大厅状态包含人机条目，让房客也能在玩家列表看到 [人机]
                if (!m.IsHost && !m.IsBot && m.EndPoint == null) continue;
                count++;
            }
            w.Write((ushort)count);
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (!m.IsHost && !m.IsBot && m.EndPoint == null) continue;
                w.Write(m.PlayerId);
                w.Write(m.Name ?? "");
                w.Write(m.CharName ?? "");
                w.Write(m.GunName ?? "");
                w.Write((byte)(m.Ready ? 1 : 0));
                w.Write((byte)(m.IsHost ? 1 : 0));
                w.Write((byte)(m.IsBot ? 1 : 0));
            }
        }

        private static void ReadLobbyStateBody(BinaryReader r, out uint hostPid, out int modeIdx, out int mapIdx,
            out string modeName, out string mapName, out bool canStart, List<LobbyPlayerView> views)
        {
            r.ReadInt32(); // protocol
            hostPid = r.ReadUInt32();
            modeIdx = r.ReadInt32();
            mapIdx = r.ReadInt32();
            modeName = r.ReadString();
            mapName = r.ReadString();
            canStart = r.ReadByte() != 0;
            int count = Mathf.Clamp(r.ReadUInt16(), 0, 256);
            views.Clear();
            for (int i = 0; i < count; i++)
            {
                LobbyPlayerView v = new LobbyPlayerView
                {
                    PlayerId = r.ReadUInt32(),
                    Name = r.ReadString(),
                    CharName = r.ReadString(),
                    GunName = r.ReadString(),
                    Ready = r.ReadByte() != 0,
                    IsHost = r.ReadByte() != 0,
                    // 协议 v11：人机标志
                    IsBot = r.ReadByte() != 0,
                };
                views.Add(v);
            }
        }

        // ---------------- 主循环 ----------------

        private void Update()
        {
            float now = Time.unscaledTime;
            if (_role == CoopRole.None && _phase == CoopPhase.Idle) return;

            if (_phase == CoopPhase.Failed) return;

            // 结算尾巴：继续收包处理（重玩回大厅 / 心跳 / Goodbye / 可靠层 ACK）；
            // 只有短暂 linger 路径（例如房主关闭房间/退出）到期后才清理。结算界面停留期间保持会话不断开。
            if (_phase == CoopPhase.Ended)
            {
                ProcessNetworkEvents(now);
                // 客户端在结算界面等待期间仍要维持心跳：房主可能已经先点了重玩回到大厅，
                // 如果此时不发心跳，会被大厅的成员超时检测误删（点重玩不影响别人，但连接必须保住）
                if (_role == CoopRole.Client && now >= _nextHeartbeatAt)
                {
                    _nextHeartbeatAt = now + 1f;
                    SendLobbyHeartbeat();
                }
                if (_lingerToIdle && now >= _endedUntil)
                {
                    StopSessionInternal(_lingerReason, false);
                }
                return;
            }

            // 场景变化检测（客户端离开战斗 / 主机离开战斗）
            if (_role == CoopRole.Client && _clientInBattleScene && _clientWorldPrepared
                && (_phase == CoopPhase.Active || _phase == CoopPhase.LoadingBattle || _phase == CoopPhase.Connecting))
            {
                if (SceneManager.GetActiveScene().handle != _boundSceneHandle)
                {
                    CacheClientBuildIfNeeded();
                    StopSessionInternal("客户端离开战斗场景", true);
                    return;
                }
            }
            if (_role == CoopRole.Host && _phase == CoopPhase.Active)
            {
                if (SceneManager.GetActiveScene().name != "Battle" || PlayerController.Instance == null)
                {
                    HostNotifyLeftBattleAndEnd("房主离开战斗场景");
                    return;
                }
            }

            // 1. 网络事件
            ProcessNetworkEvents(now);

            // 2. 房间发现轮询
            PollDiscovery(now);

            // 3. 各阶段驱动
            switch (_phase)
            {
                case CoopPhase.Lobby:
                    UpdateLobby(now);
                    break;
                case CoopPhase.Connecting:
                    UpdateConnecting(now);
                    break;
                case CoopPhase.LoadingBattle:
                    UpdateLoadingBattle(now);
                    break;
                case CoopPhase.Active:
                    UpdateActive(now);
                    break;
            }
        }

        // 统一的网络收包事件循环（正常阶段与结算停留阶段共用）
        private void ProcessNetworkEvents(float now)
        {
            _events.Clear();
            _peer?.Poll(_events);
            for (int i = 0; i < _events.Count; i++)
            {
                NetEvent ev = _events[i];
                if (_role == CoopRole.Client) _lastHostPacketAt = now;
                if (_role == CoopRole.Host && ev.From != null)
                {
                    LobbyMember fm = FindMemberByEndPoint(ev.From);
                    if (fm != null) fm.LastPacketAt = now;
                }
                try
                {
                    if (ev.Type == MsgType.Snapshot)
                    {
                        if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleSnapshot(ev.Payload, now);
                    }
                    else
                    {
                        HandleMessage(ev.Type, ev.Payload, ev.From, now);
                    }
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogError("[LMaxLanCoop] 处理 " + ev.Type + " 异常: " + ex);
                }
            }
        }

        private void PollNetworkOnly(float now)
        {
            _events.Clear();
            _peer?.Poll(_events);
            // 结算尾巴只关心可靠层 Ack（Poll 内部已经处理），其他事件忽略即可
            _events.Clear();
        }

        private void UpdateLobby(float now)
        {
            if (_role == CoopRole.Host)
            {
                float timeout = Mathf.Max(1.5f, LanCoopPlugin.PeerTimeout);
                bool changed = false;
                // 重新回到大厅的超时宽限：等客户端完成场景切换并开始发心跳
                bool inGrace = now < _lobbyGraceUntil;
                for (int i = _members.Count - 1; i >= 1 && !inGrace; i--)
                {
                    LobbyMember m = _members[i];
                    if (m.EndPoint == null) continue;
                    if (now - m.LastPacketAt > timeout)
                    {
                        LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 大厅成员超时移除: " + m.Name + " (" + m.EndPoint + ")");
                        _peer?.RemoveRemote(m.EndPoint);
                        if (m.LocalPaused) { m.LocalPaused = false; }
                        _members.RemoveAt(i);
                        changed = true;
                    }
                }
                if (changed)
                {
                    BroadcastLobbyState();
                }
            }
            else if (_role == CoopRole.Client)
            {
                // 大厅心跳，避免主机误判超时
                if (now >= _nextHeartbeatAt)
                {
                    _nextHeartbeatAt = now + 1f;
                    SendLobbyHeartbeat();
                }
                // 主机若长时间完全没有消息也视为掉线（例如异常断网）
                float timeout = Mathf.Max(3f, LanCoopPlugin.PeerTimeout * 2f);
                if (now - _lastHostPacketAt > timeout)
                {
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端在大厅与主机失联，返回连接流程");
                    TryFallbackOrIdle("与主机连接中断");
                }
            }
        }

        private void SendLobbyHeartbeat()
        {
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(LocalPlayerId);
                SendToHostFast(MsgType.Heartbeat, ms.ToArray());
            }
        }

        private void UpdateConnecting(float now)
        {
            if (_role != CoopRole.Client) return;
            if (now >= _nextHelloAt)
            {
                _nextHelloAt = now + 0.35f;
                _peer?.SendReliable(MsgType.Hello, BuildHelloPayload());
            }
            // 单次握手尝试 4 秒无响应：重置可靠层序号后重发（主机可能刚重启/端口还没就绪）
            if (now - _connectAttemptAt > 4f)
            {
                _connectAttemptAt = now;
                _peer?.ResetProtocolState();
                _nextHelloAt = 0f;
                if (_autoReconnecting)
                {
                    int left = Mathf.Max(0, Mathf.CeilToInt(_reconnectDeadline - now));
                    _statusText = "战斗重连中...（剩余 " + left + " 秒）";
                }
                // 每次尝试也持续发心跳
                SendLobbyHeartbeat();
            }
            if (_autoReconnecting)
            {
                if (!LanCoopPlugin.AutoReconnect || now >= _reconnectDeadline)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 战斗重连超时，停止会话");
                    StopSessionInternal("重连超时：无法联系主机", false);
                }
            }
            else
            {
                // 从大厅双击加入他人房间：总超时 6 秒
                if (now - _sessionJoinStartAt > 6f)
                {
                    TryFallbackOrIdle("加入房间超时: " + _connectIp + ":" + _port);
                }
            }
        }

        private float _sessionJoinStartAt;
        private void SetJoinStartTime(float t) { _sessionJoinStartAt = t; _connectAttemptAt = t; }

        private void TryFallbackOrIdle(string error)
        {
            _lastError = error;
            int fm = _fallbackMode;
            int fmp = _fallbackMap;
            _fallbackMode = -1;
            _fallbackMap = -1;
            if (fm >= 0 && fmp >= 0 && SceneManager.GetActiveScene().name == "TitleScreen")
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] " + error + "，恢复自己的大厅");
                EnterLobbyAsHost(fm, fmp);
            }
            else
            {
                StopSessionInternal(error, true);
                _lastError = error;
                _phase = CoopPhase.Failed;
                _statusText = error;
            }
        }

        private void UpdateLoadingBattle(float now)
        {
            if (_role == CoopRole.Host)
            {
                UpdateHostLoadBattle(now);
                return;
            }
            if (_role != CoopRole.Client) return;

            // 客户端：等待场景加载完成
            if (_clientWaitSceneLoad)
            {
                if (SceneManager.GetActiveScene().name == "Battle"
                    && PlayerController.Instance != null
                    && PlayerController.Instance.playerHealth != null
                    && FindObjectOfType<GameController>() != null)
                {
                    _sceneReadyFrameCount++;
                    if (_sceneReadyFrameCount >= 3)
                    {
                        InitializeClientBattleWorld();
                    }
                }
                else
                {
                    _sceneReadyFrameCount = 0;
                }
            }
            if (_clientWorldPrepared)
            {
                if (now >= _nextBattleJoinAt)
                {
                    _nextBattleJoinAt = now + 4f;
                    SendBattleJoin();
                }
                if (now >= _nextHeartbeatAt)
                {
                    _nextHeartbeatAt = now + 1f;
                    SendLobbyHeartbeat();
                }
                // 如果主机一直不回 BattleResume，超过 PeerTimeout*2 后认为连接失效并进入重连
                if (now - _lastHostPacketAt > Mathf.Max(6f, LanCoopPlugin.PeerTimeout * 2f))
                {
                    if (LanCoopPlugin.AutoReconnect)
                    {
                        BeginClientBattleReconnect(now, "等待战斗同步超时");
                    }
                    else
                    {
                        StopSessionInternal("等待战斗同步超时", true);
                    }
                }
            }
        }

        private int _sceneReadyFrameCount;

        private void UpdateActive(float now)
        {
            if (_role == CoopRole.Host)
            {
                UpdateHostBattle(now);
            }
            else if (_role == CoopRole.Client)
            {
                if (now - _lastHostPacketAt > Mathf.Max(2f, LanCoopPlugin.PeerTimeout))
                {
                    if (LanCoopPlugin.AutoReconnect)
                    {
                        BeginClientBattleReconnect(now, "主机超时（" + LanCoopPlugin.PeerTimeout.ToString("F1") + " 秒未收到数据）");
                    }
                    else
                    {
                        StopSessionInternal("与主机连接超时", true);
                    }
                    return;
                }
                if (now >= _nextInputAt)
                {
                    _nextInputAt = now + 1f / Mathf.Max(1f, LanCoopPlugin.InputRate);
                    SendInput();
                }
                // 定期缓存客户端本地构筑（等级/经验/词条），用于离开战斗后重新加入同一房间时恢复
                if (now >= _nextBuildCacheAt)
                {
                    _nextBuildCacheAt = now + 0.5f;
                    CacheClientBuildIfNeeded();
                }
            }
            // 0.4.1：宿主/房客统一在 Active 每帧检查本地新激活的池化特效并同步
            UpdateLocalFxWatch(now);
            // 0.4.2：客户端维护本地预测弹道的超时回收
            UpdatePredictedClientShots();
            // 0.4.3：本地玩家倒地视觉同步（染灰/隐藏守护与被动特效）；房客技能伤害场/技能弹体转发
            UpdateLocalDownedState(now);
            UpdateClientSkillBridge(now);
            // 0.5.0：把影子受击体拦截到的本地伤害按节流合并后发给主机权威结算
            UpdateClientShadowDamage(now);
            // 0.6.0：把影子受击体拦截到的冻结/击退意图按节流合并后发给主机权威结算
            UpdateClientShadowState(now);
        }

        // ---------------- 消息分发 ----------------

        private void HandleMessage(MsgType type, byte[] payload, IPEndPoint from, float now)
        {
            switch (type)
            {
                case MsgType.Hello:
                    if (_role == CoopRole.Host) HandleHello(payload, from, now);
                    break;
                case MsgType.Welcome:
                    if (_role == CoopRole.Client) HandleWelcome(payload, now);
                    break;
                case MsgType.Input:
                    if (_role == CoopRole.Host && (_phase == CoopPhase.Active || _phase == CoopPhase.LoadingBattle)) HandleInput(payload, from);
                    break;
                case MsgType.Fire:
                    if (_role == CoopRole.Host && _phase == CoopPhase.Active) HandleFire(payload, from);
                    break;
                case MsgType.Pause:
                    if (_role == CoopRole.Host) HandleClientPauseReport(payload, from, now);
                    else if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleHostPauseAggregate(payload);
                    break;
                case MsgType.RunEnded:
                    if (_role == CoopRole.Client && (_phase == CoopPhase.Active || _phase == CoopPhase.LoadingBattle)) HandleRunEnded(payload);
                    break;
                case MsgType.Goodbye:
                    if (_role == CoopRole.Host) HandleGoodbye(from, now);
                    break;
                case MsgType.LobbyState:
                    if (_role == CoopRole.Client && _phase == CoopPhase.Lobby) HandleLobbyState(payload);
                    break;
                case MsgType.StartBattle:
                    if (_role == CoopRole.Client) HandleStartBattle(payload, now);
                    break;
                case MsgType.BattleJoin:
                    if (_role == CoopRole.Host) HandleBattleJoin(payload, from, now);
                    break;
                case MsgType.BattleResume:
                    if (_role == CoopRole.Client) HandleBattleResume(payload, now);
                    break;
                case MsgType.PickupAward:
                    if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandlePickupAward(payload);
                    break;
                case MsgType.RevivePlayer:
                    if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleRevivePlayer();
                    break;
                case MsgType.RoomClosed:
                    if (_role == CoopRole.Client) HandleRoomClosed(payload);
                    break;
                case MsgType.Rename:
                    if (_role == CoopRole.Host) HandleRename(payload, from);
                    break;
                case MsgType.SetReady:
                    if (_role == CoopRole.Host) HandleSetReady(payload, from);
                    break;
                case MsgType.Heartbeat:
                    // 主机回一个轻量应答：客户端以此刷新主机存活计时，大厅静置不会误判断线
                    if (_role == CoopRole.Host && from != null && _peer != null)
                    {
                        _peer.SendFast(from, MsgType.Heartbeat, Array.Empty<byte>());
                    }
                    break;
                case MsgType.ReturnToLobby:
                    if (_role == CoopRole.Client) HandleReturnToLobby();
                    break;
                case MsgType.ReturnToLobbyRequest:
                    if (_role == CoopRole.Host) HandleReturnToLobbyRequest(from);
                    break;
                case MsgType.FxEvent:
                    if (_phase == CoopPhase.Active) HandleFxEvent(payload, from);
                    break;
                case MsgType.Knockback:
                    if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleKnockback(payload);
                    break;
                case MsgType.SkillField:
                    if (_role == CoopRole.Host && _phase == CoopPhase.Active) HandleSkillField(payload, from, now);
                    break;
                case MsgType.SkillHit:
                    if (_role == CoopRole.Host && _phase == CoopPhase.Active) HandleSkillHit(payload, from);
                    break;
                case MsgType.FxStop:
                    if (_phase == CoopPhase.Active) HandleFxStop(payload, from);
                    break;
                case MsgType.ShadowDamage:
                    if (_role == CoopRole.Host && _phase == CoopPhase.Active) HandleShadowDamage(payload, from);
                    break;
                case MsgType.ShadowStatus:
                    if (_role == CoopRole.Host && _phase == CoopPhase.Active) HandleShadowStatus(payload, from);
                    break;
                case MsgType.ShadowKnockback:
                    if (_role == CoopRole.Host && _phase == CoopPhase.Active) HandleShadowKnockback(payload, from);
                    break;
                case MsgType.EnemyDeath:
                    if (_role == CoopRole.Client && _phase == CoopPhase.Active) HandleEnemyDeath(payload);
                    break;
            }
        }

        // ---------------- Hello / Welcome ----------------

        private byte[] BuildHelloPayload()
        {
            EnsureLocalName();
            PlayerController p = PlayerController.Instance;
            PlayerHealth ph = p != null ? p.playerHealth : null;
            bool inBattle = _clientInBattleScene && _clientWorldPrepared
                && SceneManager.GetActiveScene().name == "Battle" && p != null;
            string charName = inBattle && p.loadedCharacter != null ? (string.IsNullOrEmpty(p.loadedCharacter.nameString) ? p.loadedCharacter.name : p.loadedCharacter.nameString) : GetSelectedCharName();
            string gunName = GetSelectedGunName();
            string gunTag = "unknown";
            try
            {
                if (inBattle && p.gun != null && p.gun.gunData != null && !string.IsNullOrEmpty(p.gun.gunData.bulletOPTag)) gunTag = p.gun.gunData.bulletOPTag;
                else gunTag = GetSelectedGunTag();
            }
            catch { }

            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                w.Write(LocalPlayerId);
                w.Write(_localName ?? "");
                w.Write(charName ?? "");
                w.Write(gunName ?? "");
                w.Write(gunTag ?? "unknown");
                w.Write((byte)(_clientLocalReady ? 1 : 0));
                w.Write((byte)(inBattle ? 1 : 0));
                Vector3 pos = p != null ? p.transform.position : Vector3.zero;
                w.Write(pos.x); w.Write(pos.y);
                w.Write(GetLocalFacing());
                WriteVec(w, GetLocalAimDir());
                w.Write(ph != null ? ph.hp : 3);
                w.Write(ph != null ? ph.maxHP : 3);
                w.Write(ph != null ? ph.maxSHP : 3);
                w.Write(ph != null ? ph.shp : 0);
                w.Write((byte)(_localDowned ? 1 : 0));
                return ms.ToArray();
            }
        }

        private sealed class HelloData
        {
            public uint PlayerId;
            public string Name, CharName, GunName, GunTag;
            public bool Ready;
            public bool InBattleScene;
            public Vector3 Pos;
            public float Facing;
            public Vector2 Aim;
            public int Hp, MaxHp, MaxShp, Shp;
            public bool Downed;
        }

        private static HelloData ParseHello(byte[] payload)
        {
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                int proto = r.ReadInt32();
                if (proto != ProtocolVersion) return null;
                HelloData d = new HelloData();
                d.PlayerId = r.ReadUInt32();
                if (d.PlayerId == 0) d.PlayerId = (uint)UnityEngine.Random.Range(1, int.MaxValue);
                d.Name = r.ReadString();
                d.CharName = r.ReadString();
                d.GunName = r.ReadString();
                d.GunTag = r.ReadString();
                d.Ready = r.ReadByte() != 0;
                d.InBattleScene = r.ReadByte() != 0;
                float x = r.ReadSingle(), y = r.ReadSingle();
                d.Pos = new Vector3(x, y, 0f);
                d.Facing = r.ReadSingle();
                d.Aim = ReadVec(r);
                d.Hp = r.ReadInt32();
                d.MaxHp = r.ReadInt32();
                d.MaxShp = r.ReadInt32();
                d.Shp = r.ReadInt32();
                d.Downed = r.ReadByte() != 0;
                return d;
            }
        }

        private void HandleHello(byte[] payload, IPEndPoint from, float now)
        {
            HelloData d = ParseHello(payload);
            if (d == null)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 忽略协议版本不一致的 Hello");
                return;
            }
            _localPlayer = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            LobbyMember member = FindMemberById(d.PlayerId);
            // 0.4.1 加固：客户端 PlayerId 偶然撞上房主时，绝不能让 Hello 覆盖房主成员的名字/状态
            if (member != null && member.IsHost)
            {
                LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 忽略与房主 ID 冲突的 Hello pid=" + d.PlayerId + " from=" + from);
                return;
            }
            bool newMember = member == null;
            if (newMember)
            {
                member = new LobbyMember { PlayerId = d.PlayerId };
                _members.Add(member);
            }
            member.Name = SanitizeName(d.Name);
            member.CharName = d.CharName ?? "夏娜";
            member.GunName = d.GunName ?? "手枪";
            member.GunTag = string.IsNullOrEmpty(d.GunTag) ? "unknown" : d.GunTag;
            member.EndPoint = new IPEndPoint(from.Address, from.Port);
            member.LastPacketAt = now;

            if (_phase == CoopPhase.Lobby)
            {
                if (newMember) member.Ready = d.Ready;
                else member.Ready = d.Ready;
                RebuildLobbyViews();
                // 先发 Welcome（大厅状态内嵌），再广播给所有人
                SendWelcomeLobby(member);
                BroadcastLobbyState();
                _statusText = "多人游戏大厅：已创建房间（" + ConnectedLobbyPlayerCount + " 人）";
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] host accepted lobby hello from " + member.Name + " (" + member.EndPoint + ")");
                return;
            }

            if (_phase == CoopPhase.LoadingBattle || _phase == CoopPhase.Active)
            {
                // 战斗阶段收到 Hello：重连或中途加入
                bool isExisting = !newMember;
                if (!isExisting)
                {
                    // 中途新加入：先用 Hello 的初始状态建档
                    member.LifeState = d.Downed ? CoopLifeState.Downed : CoopLifeState.Alive;
                    member.MaxHp = Mathf.Clamp(d.MaxHp, 1, 20);
                    member.Hp = member.LifeState == CoopLifeState.Alive ? Mathf.Clamp(d.Hp, 1, member.MaxHp) : 0;
                    member.MaxShp = Mathf.Clamp(d.MaxShp, 0, 20 - member.MaxHp);
                    member.Shp = Mathf.Clamp(d.Shp, 0, member.MaxShp);
                    member.Pos = d.Pos;
                    member.Facing = d.Facing;
                    member.Aim = d.Aim;
                    member.Ready = true;
                    member.HasSavedRecord = false;
                    member.InBattleConnected = false;
                }
                else
                {
                    // 已有成员：保留退出前记录（HasSavedRecord 或当前存活状态）；若他在 6 秒超时前快速重连则状态仍有效
                    if (member.LifeState == CoopLifeState.Offline && !member.HasSavedRecord)
                    {
                        // 理论上 MarkMemberOffline 会设置 HasSavedRecord；兜底设为存活
                        member.HasSavedRecord = true;
                        member.SavedLifeState = CoopLifeState.Alive;
                        member.SavedHp = Mathf.Max(1, member.Hp);
                        member.SavedMaxHp = Mathf.Max(1, member.MaxHp);
                        member.SavedShp = member.Shp;
                        member.SavedMaxShp = member.MaxShp;
                        member.SavedPos = member.Pos;
                        member.SavedFacing = member.Facing;
                        member.SavedAim = member.Aim;
                    }
                    member.InBattleConnected = false;
                }
                member.LocalPaused = false;
                CoopPause.OnHostMemberPauseChanged(now, reason: "成员重连");
                SendWelcomeBattle(member, isExisting);
                if (_phase == CoopPhase.Active) UpdateHostAdvertisement();
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] host battle hello from " + member.Name + " existing=" + isExisting + " state=" + member.LifeState + " saved=" + member.HasSavedRecord);
            }
        }

        private byte[] BuildLobbyWelcomePayload()
        {
            byte[] lobby = BuildLobbyStatePayload();
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                w.Write(_hostPlayerId);
                w.Write((byte)0); // inBattle = 0
                w.Write(lobby.Length);
                w.Write(lobby);
                return ms.ToArray();
            }
        }

        private void SendWelcomeLobby(LobbyMember member)
        {
            if (member == null || member.EndPoint == null) return;
            _peer.SendReliable(member.EndPoint, MsgType.Welcome, BuildLobbyWelcomePayload());
        }

        private void SendWelcomeBattle(LobbyMember member, bool resumed)
        {
            if (member == null || member.EndPoint == null) return;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                w.Write(_hostPlayerId);
                w.Write((byte)1); // inBattle = 1
                w.Write(_selectedModeIdx);
                w.Write(_selectedMapIdx);
                w.Write(_lobbyModeName ?? "");
                w.Write(_lobbyMapName ?? "");
                w.Write((byte)(resumed ? 1 : 0));
                w.Write(_lastSentTimer);
                w.Write(_lastSentTimeLimit);
                _peer.SendReliable(member.EndPoint, MsgType.Welcome, ms.ToArray());
            }
        }

        private void HandleWelcome(byte[] payload, float now)
        {
            if (_role != CoopRole.Client) return;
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
                _hostPlayerId = r.ReadUInt32();
                byte inBattle = r.ReadByte();
                _lastHostPacketAt = now;
                if (inBattle == 0)
                {
                    int len = r.ReadInt32();
                    byte[] lobbyPayload = r.ReadBytes(len);
                    HandleLobbyState(lobbyPayload);
                    _localInLobbyConnected = true;
                    _fallbackMode = -1;
                    _fallbackMap = -1;
                    StartBrowser();
                    _statusText = "已加入 " + _connectIp + ":" + _port + " 的多人游戏大厅";
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client entered lobby host=" + _connectIp + ":" + _port);
                    return;
                }

                // 战斗阶段 Welcome：可能是新加入（需要加载 Battle）或重连（场景已在）
                _selectedModeIdx = r.ReadInt32();
                _selectedMapIdx = r.ReadInt32();
                _lobbyModeName = r.ReadString();
                _lobbyMapName = r.ReadString();
                bool resumed = r.ReadByte() != 0;
                _lastHostTimer = r.ReadSingle();
                _lastHostTimeLimit = r.ReadSingle();

                bool alreadyInBattle = _clientInBattleScene && _clientWorldPrepared
                    && SceneManager.GetActiveScene().name == "Battle" && PlayerController.Instance != null;
                _autoReconnecting = false;
                _clientEndedApplied = false;
                _pendingBattleJoin = false;
                _nextBattleJoinAt = now;
                if (alreadyInBattle)
                {
                    // 0.8.2：同局重连仍是同一个房客副本 Battle 世界，补齐副本场景句柄与角色标记
                    EnsureClientReplicaBattleWorld("房客重连回到副本战斗世界");
                    // 同一局战斗内重连：保留场景、本地角色与视觉，只需重新上报 BattleJoin 等待主机恢复
                    _phase = CoopPhase.LoadingBattle;
                    _clientWaitSceneLoad = false;
                    _nextHeartbeatAt = 0f;
                    _statusText = "战斗重连：正在恢复同步...";
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client battle reconnect welcome (already in scene) resumed=" + resumed);
                }
                else
                {
                    // 0.8.2：从标题加载房客战斗前先切到 RemoteReplica，保证 Battle 场景 Start 阶段本地环境模拟作用域处于关闭状态
                    BeginClientReplicaBattleLoad("房客收到战斗 Welcome，开始加载战斗");
                    // 新加入或退回标题后重新加入：加载战斗场景
                    _phase = CoopPhase.LoadingBattle;
                    _clientWaitSceneLoad = true;
                    _clientInBattleScene = false;
                    _clientWorldPrepared = false;
                    _sceneReadyFrameCount = 0;
                    _fallbackMode = -1;
                    _fallbackMap = -1;
                    _selectedModeIdx = Mathf.Clamp(_selectedModeIdx, 0, 2);
                    _selectedMapIdx = Mathf.Clamp(_selectedMapIdx, 0, 2);
                    CoopBattleMap.ApplyToSelected(_selectedModeIdx, _selectedMapIdx);
                    _statusText = "已被房主带入战斗，正在加载...";
                    LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client loading battle from host welcome mode=" + _lobbyModeName + " map=" + _lobbyMapName + " resumed=" + resumed);
                    LoadBattleFromTitle();
                }
            }
        }

        private bool _localInLobbyConnected;

        private void LoadBattleFromTitle()
        {
            TitleScreenController tsc = FindObjectOfType<TitleScreenController>();
            if (tsc != null)
            {
                try
                {
                    if (tsc.selectPanel != null) tsc.selectPanel.Hide();
                    if (tsc.gunMenu != null) tsc.gunMenu.Hide();
                    tsc.ChangeState<WaitToLoadIntoBattleState>();
                    return;
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 客户端标题控制器加载战斗失败: " + ex.Message);
                }
            }
            SceneManager.LoadScene("Battle", LoadSceneMode.Single);
        }

        private void HandleLobbyState(byte[] payload)
        {
            List<LobbyPlayerView> views = new List<LobbyPlayerView>();
            uint hostPid; int modeIdx, mapIdx; string modeName, mapName; bool canStart;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                ReadLobbyStateBody(r, out hostPid, out modeIdx, out mapIdx, out modeName, out mapName, out canStart, views);
            }
            _hostPlayerId = hostPid;
            _selectedModeIdx = Mathf.Clamp(modeIdx, 0, 2);
            _selectedMapIdx = Mathf.Clamp(mapIdx, 0, 2);
            _lobbyModeName = modeName ?? "";
            _lobbyMapName = mapName ?? "";
            _lobbyViews.Clear();
            _lobbyViews.AddRange(views);
            for (int i = 0; i < _lobbyViews.Count; i++)
            {
                if (_lobbyViews[i].PlayerId == LocalPlayerId) _clientLocalReady = _lobbyViews[i].Ready;
            }
            if (_role == CoopRole.Client && _phase == CoopPhase.Connecting)
            {
                // 极端情况：LobbyState 比 Welcome 先到（都在可靠有序流内，正常不会发生）
                _phase = CoopPhase.Lobby;
            }
        }

        // ---------------- 开始战斗 / 加入战斗 / 恢复 ----------------

        private void HandleStartBattle(byte[] payload, float now)
        {
            if (_role != CoopRole.Client || _phase != CoopPhase.Lobby) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                int proto = r.ReadInt32();
                if (proto != ProtocolVersion) return;
                _selectedModeIdx = Mathf.Clamp(r.ReadInt32(), 0, 2);
                _selectedMapIdx = Mathf.Clamp(r.ReadInt32(), 0, 2);
                _lobbyModeName = r.ReadString();
                _lobbyMapName = r.ReadString();
            }
            _phase = CoopPhase.LoadingBattle;
            // 0.4.4：新一局是全新开局，清掉上一局遗留的“退出前构筑”缓存；真正的中途重连走 Welcome(inBattle) 不经过这里，仍可恢复构筑
            ClearCachedBuild();
            _clientWaitSceneLoad = true;
            _clientInBattleScene = false;
            _clientWorldPrepared = false;
            _sceneReadyFrameCount = 0;
            _clientEndedApplied = false;
            _hasJoinedBattleEver = false;
            _lastHostPacketAt = now;
            // 离开大厅：停止浏览扫描（战斗重连后的房间列表由界面自己处理）
            try { _browser?.Dispose(); } catch { }
            _browser = null;
            _rooms.Clear();
            CoopBattleMap.ApplyToSelected(_selectedModeIdx, _selectedMapIdx);
            _statusText = "房主开始了游戏，正在加载战斗...";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client received StartBattle mode=" + _lobbyModeName + " map=" + _lobbyMapName);
            // 0.8.2：加载 Battle 前切到 RemoteReplica，让本地环境模拟作用域在场景初始化前就关闭
            BeginClientReplicaBattleLoad("房客收到 StartBattle，开始加载战斗");
            LoadBattleFromTitle();
        }

        private void InitializeClientBattleWorld()
        {
            PlayerController p = PlayerController.Instance;
            if (p == null || p.playerHealth == null) return;
            _localPlayer = p;
            _boundSceneHandle = SceneManager.GetActiveScene().handle;
            _clientWaitSceneLoad = false;
            _clientInBattleScene = true;
            _clientWorldPrepared = true;
            // 0.8.2：房客战斗世界就绪时再次确保副本角色（兜底处理场景加载完成先于 StartBattle 意图标记的极端情况）
            EnsureClientReplicaBattleWorld("房客战斗世界就绪");
            _sceneReadyFrameCount = 0;
            // 0.4.7：新一局战斗加载完成，清空本地暂存升级/菜单残留。
            CoopBattleMenu.ResetLocalPendingForNewBattle();

            // 清掉上一局残留的木偶与代理体（Battle 场景重建后旧对象已被销毁）
            ReleaseAllPuppetsForSceneReset();
            DestroyClientAvatars();

            float limit = _lastHostTimeLimit > 0f ? _lastHostTimeLimit : 0f;
            PrepareClientWorld(0f, limit);
            // 基线必须在应用缓存构筑之前捕获：复活清空升级要回到真正的裸装开局
            _localBaseline = CoopBuildBaseline.Capture(p);
            if (_hasCachedBuild && _cachedBuildRoom == (_connectIp + ":" + _port))
            {
                ApplyCachedBuildToLocal();
            }
            _localDowned = false;
            _snapLocalOnNextSnapshot = true;
            ResetFxRuntimeForNewBattle();
            _nextBattleJoinAt = 0f;
            _nextHeartbeatAt = 0f;
            _clientEndedApplied = false;
            _hasJoinedBattleEver = true;
            _nextBuildCacheAt = 0f;
            _statusText = "战斗已加载，正在向主机报到...";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client battle world prepared, sending BattleJoin");
        }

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
            // 客户端本地不处理原版拾取物：全部隐藏，改由主机统一判定并下发奖励
            Pickup[] pickups = FindObjectsOfType<Pickup>();
            for (int i = 0; i < pickups.Length; i++)
            {
                if (pickups[i] != null) pickups[i].gameObject.SetActive(false);
            }
            GameTimer gt = GameTimer.SharedInstance;
            if (gt != null)
            {
                if (timeLimit > 0f) gt.timeLimit = timeLimit;
                CoopPatches.SetGameTimer(gt, timer);
            }
            CoopPause.ResetForSession();
        }

        private void SendBattleJoin()
        {
            PlayerController p = _localPlayer != null ? _localPlayer : PlayerController.Instance;
            if (p == null) return;
            PlayerHealth ph = p.playerHealth;
            PlayerXP xp = p.GetComponentInChildren<PlayerXP>();
            _localDowned = _localDowned;
            using (MemoryStream ms = new MemoryStream())
            using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
            {
                w.Write(ProtocolVersion);
                w.Write(LocalPlayerId);
                Vector3 pos = p.transform.position;
                w.Write(pos.x); w.Write(pos.y);
                w.Write(GetLocalFacing());
                WriteVec(w, GetLocalAimDir());
                w.Write(ph != null ? ph.hp : 1);
                w.Write(ph != null ? ph.maxHP : 3);
                w.Write(ph != null ? ph.maxSHP : 3);
                w.Write(ph != null ? ph.shp : 0);
                w.Write((byte)(_localDowned ? 1 : 0));
                w.Write(xp != null ? xp.level : 1);
                // 0.8.5（协议 v12）：附带本机玩家当前真实拾取范围世界半径（含拾取范围升级/Buff 缩放）
                w.Write(Mathf.Max(0f, GetLocalPlayerPickupRadius(p)));
                _peer.SendReliable(MsgType.BattleJoin, ms.ToArray());
            }
            _pendingBattleJoin = false;
        }

        private void HandleBattleResume(byte[] payload, float now)
        {
            if (_role != CoopRole.Client) return;
            if (_phase != CoopPhase.LoadingBattle && _phase != CoopPhase.Connecting) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                int proto = r.ReadInt32();
                if (proto != ProtocolVersion) return;
                float timer = r.ReadSingle();
                float timeLimit = r.ReadSingle();
                _lastHostTimer = timer;
                _lastHostTimeLimit = timeLimit;
            }
            _phase = CoopPhase.Active;
            // 0.4.2：新一局战斗开始，清空预测弹道/主机速度采样历史
            ResetPredictionRuntime();
            _lastHostPacketAt = now;
            _nextInputAt = 0f;
            _nextHeartbeatAt = now + 1f;
            _autoReconnecting = false;
            _clientEndedApplied = false;
            _snapLocalOnNextSnapshot = true;
            _clientWorldPrepared = true;
            _clientInBattleScene = true;
            // 0.8.2：重连恢复也仍处于房客副本 Battle 世界，确保副本标记未丢失
            EnsureClientReplicaBattleWorld("房客重连恢复战斗");
            // 0.4.7：新一局/重连进入战斗时清空本地暂存升级，避免跨局残留。
            CoopBattleMenu.ResetLocalPendingForNewBattle();
            CoopPause.ResetForSession();
            GameTimer gt = GameTimer.SharedInstance;
            if (gt != null)
            {
                if (_lastHostTimeLimit > 0f) gt.timeLimit = _lastHostTimeLimit;
                CoopPatches.SetGameTimer(gt, _lastHostTimer);
            }
            _statusText = "已进入联机战斗（主机 " + _connectIp + ":" + _port + "）";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client BattleResume -> Active timer=" + _lastHostTimer.ToString("F1"));
        }

        // 客户端战斗重连：保留当前 Battle 场景与本地角色状态，重置协议层后重新 Hello
        private void BeginClientBattleReconnect(float now, string reason)
        {
            if (_role != CoopRole.Client) return;
            _autoReconnecting = true;
            _reconnectDeadline = now + Mathf.Max(3f, LanCoopPlugin.ReconnectTimeout);
            _phase = CoopPhase.Connecting;
            _sessionJoinStartAt = now;
            _connectAttemptAt = now;
            _nextHelloAt = 0f;
            _lastHostPacketAt = now;
            _peer?.ResetProtocolState();
            ReleaseAllPuppets(); // 断线期间不再显示旧快照的木偶，等待恢复
            _statusText = "连接中断，正在自动重连...";
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client lost host (" + reason + "), reconnect window=" + Mathf.Max(3f, LanCoopPlugin.ReconnectTimeout).ToString("F1") + "s");
        }

        // ---------------- Goodbye / RoomClosed / Rename / SetReady ----------------

        private void HandleGoodbye(IPEndPoint from, float now)
        {
            LobbyMember m = FindMemberByEndPoint(from);
            if (m == null || m.IsHost) return;
            if (_phase == CoopPhase.Lobby || _phase == CoopPhase.Ended)
            {
                // 大厅/结算期间主动退出房间：移除成员并同步给其他已回大厅的玩家
                _peer?.RemoveRemote(m.EndPoint);
                _members.Remove(m);
                RebuildLobbyViews();
                BroadcastLobbyState();
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 成员主动离开房间(" + _phase + "): " + m.Name);
            }
            else if (_phase == CoopPhase.LoadingBattle || _phase == CoopPhase.Active)
            {
                MarkMemberOffline(m, "主动退出", now);
            }
        }

        private void MarkMemberOffline(LobbyMember m, string reason, float now)
        {
            if (m == null || m.IsHost) return;
            // 保存退出前状态（若已经在离线中则保留原记录）
            if (m.LifeState != CoopLifeState.Offline)
            {
                m.HasSavedRecord = true;
                m.SavedLifeState = m.LifeState;
                m.SavedHp = m.Hp;
                m.SavedMaxHp = Mathf.Max(1, m.MaxHp);
                m.SavedShp = m.Shp;
                m.SavedMaxShp = m.MaxShp;
                m.SavedPos = m.Pos;
                m.SavedFacing = m.Facing;
                m.SavedAim = m.Aim;
                m.SavedReviveProgress = m.ReviveProgress;
            }
            m.LifeState = CoopLifeState.Offline;
            m.ReviveProgress = 0f;
            m.Hp = 0;
            m.InBattleConnected = false;
            m.PendingBattleJoin = false;
            if (m.Avatar != null)
            {
                m.Avatar.SetOfflineVisual(true);
                m.Avatar.LifeState = CoopLifeState.Offline;
                m.Avatar.Hp = 0;
                m.Avatar.ReviveProgress = 0f;
            }
            IPEndPoint ep = m.EndPoint;
            m.EndPoint = null;
            if (ep != null) _peer?.RemoveRemote(ep);
            bool wasPaused = m.LocalPaused;
            m.LocalPaused = false;
            if (wasPaused) CoopPause.OnHostMemberPauseChanged(now, "成员离线");
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端 " + m.Name + " 变更为离线尸体 (" + reason + ")，退出前状态已保存");
        }

        private void HandleRoomClosed(byte[] payload)
        {
            if (_role != CoopRole.Client) return;
            byte code = payload != null && payload.Length > 0 ? payload[0] : (byte)0;
            string reason = code == 1 ? "主机结束了对局" : "房主退出了房间";
            CoopPhase phaseBefore = _phase;
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] client received RoomClosed code=" + code + ": " + reason);
            if (_phase == CoopPhase.Active && _clientInBattleScene && _clientWorldPrepared)
            {
                // 房主在对局中退出 = 本局立即结束（按失败结算）
                HandleRunEnded(new byte[] { 0 });
            }
            else
            {
                CacheClientBuildIfNeeded();
            }
            StopSessionInternal(reason, false);
            // 已在大厅或结算界面（打完退出房间）：房间关闭后直接回选枪界面，不能留在失效的结算/大厅里
            if (phaseBefore == CoopPhase.Ended || phaseBefore == CoopPhase.Lobby)
            {
                CoopLobbyUi.RequestGunSelectOnTitle();
                if (phaseBefore == CoopPhase.Ended && SceneManager.GetActiveScene().name == "Battle")
                {
                    TransitionToTitleForGunSelect();
                }
            }
        }

        // ---------------- 结算后各自重玩 / 各自返回大厅 ----------------

        // Harmony 拦截原版 PlayerDeadState.OnClickRetry / PlayerSurvivedState.OnClickRetry 后转到这里。
        // 返回 true 表示已接管（联机结算中），原版重开逻辑不再执行。
        public bool HandleRetryClick()
        {
            if (_phase != CoopPhase.Ended) return false;
            if (_role == CoopRole.Host)
            {
                HostReturnToLobbyAfterRun("结算后重玩");
                return true;
            }
            if (_role == CoopRole.Client)
            {
                // 只请求房主让自己回房间；房主只给点重玩的人发 ReturnToLobby，不打扰还在结算界面的其他人
                SendToHostReliable(MsgType.ReturnToLobbyRequest, Array.Empty<byte>());
                _statusText = "正在返回多人游戏房间…";
                LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端结算界面点击重玩，已请求房主让自己返回大厅");
                return true;
            }
            return false;
        }

        // Harmony 拦截原版 PlayerDeadState.OnClickQuit / PlayerSurvivedState.OnClickQuit 后转到这里：
        // 联机结算中退出房间 = 离开房间并回到选枪界面，房主还会关闭房间通知所有房客。
        public bool HandleQuitToTitleClick()
        {
            if (_role == CoopRole.None) return false;
            if (_phase != CoopPhase.Ended && _phase != CoopPhase.Lobby) return false;
            if (_role == CoopRole.Host)
            {
                HostLeaveRoomAfterRun("退出房间");
            }
            else
            {
                StopSessionInternal("退出房间", true);
            }
            CoopLobbyUi.RequestGunSelectOnTitle();
            TransitionToTitleForGunSelect();
            return true;
        }

        // 房主自己点重玩：只退回自己的大厅视图；不向所有房客广播 ReturnToLobby，未点重玩的房客留在结算界面。
        private void HostReturnToLobbyAfterRun(string reason)
        {
            if (_role != CoopRole.Host) return;
            float now = Time.unscaledTime;
            ResetSessionToLobbyAfterRun();
            _lobbyGraceUntil = now + 12f;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                m.LastPacketAt = now;
                if (m.IsHost)
                {
                    m.ReturnedToLobby = true;
                    m.Ready = true;
                    continue;
                }
                // 0.8.0：大厅人机不是真人，不参与“是否已点重玩”的等待，回房间后始终保持已返回且已准备
                if (m.IsBot)
                {
                    m.ReturnedToLobby = true;
                    m.Ready = true;
                }
                else if (!m.ReturnedToLobby) m.Ready = false;
                m.LocalPaused = false;
                m.InBattleConnected = false;
                m.PendingBattleJoin = false;
                m.LifeState = CoopLifeState.Alive;
                m.Pos = Vector3.zero;
                m.Facing = 0f;
                m.Aim = Vector2.right;
                m.ReviveProgress = 0f;
                m.NetFiringUntil = 0f;
            }
            _phase = CoopPhase.Lobby;
            _statusText = "房间已就绪，等待房主开始";
            UpdateHostAdvertisement();
            RebuildLobbyViews();
            BroadcastLobbyState();
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 房主结算后返回大厅: " + reason + "，成员数 " + _members.Count);
            TransitionToTitleForLobby();
        }

        // 房主收到单个房客的“我要回房间”：只把这名成员标为已返回并向他定向发 ReturnToLobby。
        // 房主此时可能仍在结算界面（Ended）或已经在自己先开的房间里（Lobby），两种情况都要处理。
        private void HandleReturnToLobbyRequest(IPEndPoint from)
        {
            if (_role != CoopRole.Host) return;
            if (_phase != CoopPhase.Ended && _phase != CoopPhase.Lobby) return;
            LobbyMember m = FindMemberByEndPoint(from);
            if (m == null || m.IsHost) return;
            float now = Time.unscaledTime;
            bool already = m.ReturnedToLobby;
            m.ReturnedToLobby = true;
            m.Ready = true;
            m.LastPacketAt = now;
            // 可靠包顺序：先 ReturnToLobby（让客户端进入 Lobby 阶段），再广播 LobbyState 更新房间列表
            if (m.EndPoint != null) _peer?.SendReliable(m.EndPoint, MsgType.ReturnToLobby, Array.Empty<byte>());
            RebuildLobbyViews();
            BroadcastLobbyState();
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 成员 " + m.Name + (already ? " 再次" : "") + " 请求重玩，已单独返回房间（房主阶段=" + _phase + "）");
        }

        // 房主在结算界面/大厅退出房间：通知所有房客房间关闭，短暂保留套接字发完可靠包后清理会话
        private void HostLeaveRoomAfterRun(string reason)
        {
            if (_role != CoopRole.Host) return;
            // code=2 表示“打完退出房间”，客户端可据此区分对局中强退与结算后关房
            BroadcastRoomClosedToGuests(2);
            float now = Time.unscaledTime;
            BeginEndedLinger(now + 0.8f, reason, true);
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 房主退出房间(" + reason + ")，已通知房客并返回选枪界面");
        }

        private void HandleReturnToLobby()
        {
            if (_role != CoopRole.Client) return;
            if (_phase != CoopPhase.Ended && _phase != CoopPhase.Active) return;
            float now = Time.unscaledTime;
            ResetSessionToLobbyAfterRun();
            _phase = CoopPhase.Lobby;
            _clientLocalReady = true;
            _lastHostPacketAt = now;
            _nextHeartbeatAt = now;
            _statusText = "已返回房间，等待房主开始";
            _browser?.SetAdvertisement(null);
            PollDiscovery(now);
            LanCoopPlugin.Log?.LogInfo("[LMaxLanCoop] 客户端收到返回大厅通知，回到多人游戏房间");
            TransitionToTitleForLobby();
        }

        // 清理一局战斗残留（傀儡/代理体/拾取缓存/结算标志），但保留网络层、成员列表与身份字段
        private void ResetSessionToLobbyAfterRun()
        {
            CleanupSessionObjects();
            _pendingBattleJoin = false;
            _clientInBattleScene = false;
            _clientWorldPrepared = false;
            _clientWaitSceneLoad = false;
            // 0.8.2：房客副本标记不在这里清除；旧 Battle 场景还要经历返回标题的过渡，
            // 等场景卸载事件触发后再恢复本地权威，避免过渡帧里本地怪物导演误启动
            _autoReconnecting = false;
            _runEndedSent = false;
            _clientEndedApplied = false;
            _lingerToIdle = false;
            _endedUntil = 0f;
            _hostDowned = false;
            _hostReviveProgress = 0f;
            _hostHp = 0;
            _hostMaxHp = 0;
            _hostShp = 0;
            _localDowned = false;
            _snapLocalOnNextSnapshot = false;
            _nextSnapshotAt = 0f;
            _lastSentTimer = 0f;
            _lastSentTimeLimit = -1f;
            _hostSceneReadyFrames = 0;
            // 0.4.1：结算回大厅不重置 _frameId，保持会话内快照帧号单调递增（否则第二局客户端会丢弃全部快照）
            _nextNetId = 1;
            _enemyNetIds.Clear();
            _hostEnemyByNetId.Clear();
            _bulletNetIds.Clear();
            _objectTagMap.Clear();
            _projectileTags.Clear();
            _lastPoolItemCount = -1;
            _nextPoolRefreshAt = 0f;
            LastEnemyCount = 0;
            LastBulletCount = 0;
            LastExtrapolatableEnemyCount = 0;
            LastMovingBulletCount = 0;
            LastSnapshotBytes = 0;
            FireRequestsAccepted = 0;
            FireRequestsRejected = 0;
            CoopPause.ResetForSession();
            _lastSentAggregatePause = false;
        }

        // 走原版 TransitionToTitleState：它会隐藏结算 UI、等 1.5 秒、恢复时间并加载 TitleScreen
        private void TransitionToTitleForLobby()
        {
            GameController gc = FindObjectOfType<GameController>();
            if (gc != null)
            {
                try
                {
                    gc.ChangeState<TransitionToTitleState>();
                    return;
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 切回标题页失败，降级直载 TitleScreen: " + ex.Message);
                }
            }
            SceneManager.LoadScene("TitleScreen", LoadSceneMode.Single);
        }

        // 退出房间回选枪界面：同样走原版 TransitionToTitleState，新 TitleScreen 加载后由 CoopLobbyUi 的
        // “待回选枪”标记在 TitleMainMenuState 的 0.3 秒入场协程前直接切到 GunSelectState，避免主菜单与模式页重叠
        private void TransitionToTitleForGunSelect()
        {
            GameController gc = FindObjectOfType<GameController>();
            if (gc != null)
            {
                try
                {
                    gc.ChangeState<TransitionToTitleState>();
                    return;
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[LMaxLanCoop] 回选枪界面失败，降级直载 TitleScreen: " + ex.Message);
                }
            }
            SceneManager.LoadScene("TitleScreen", LoadSceneMode.Single);
        }

        private void HandleRename(byte[] payload, IPEndPoint from)
        {
            // 允许 Ended：房主先回了大厅在结算界面看不到大厅，但先回了房间的房客仍可改名
            if (_phase != CoopPhase.Lobby && _phase != CoopPhase.Ended) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                uint pid = r.ReadUInt32();
                string name = r.ReadString();
                LobbyMember m = FindMemberById(pid);
                if (m == null || m.IsHost) return;
                if (m.EndPoint == null || m.EndPoint.Port != from.Port || !m.EndPoint.Address.Equals(from.Address)) return;
                m.Name = SanitizeName(name);
                BroadcastLobbyState();
            }
        }

        private void HandleSetReady(byte[] payload, IPEndPoint from)
        {
            // 允许 Ended：房主还在结算界面时，先回了房间的房客也能正常取消/勾选准备
            if (_phase != CoopPhase.Lobby && _phase != CoopPhase.Ended) return;
            using (MemoryStream ms = new MemoryStream(payload))
            using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
            {
                uint pid = r.ReadUInt32();
                bool ready = r.ReadByte() != 0;
                LobbyMember m = FindMemberById(pid);
                if (m == null || m.IsHost) return;
                if (m.EndPoint == null || m.EndPoint.Port != from.Port || !m.EndPoint.Address.Equals(from.Address)) return;
                m.Ready = ready;
                BroadcastLobbyState();
            }
        }

        // ---------------- 暂停同步（主机聚合 / 客户端上报） ----------------

        public void OnLocalPauseChanged(bool paused)
        {
            if (_role == CoopRole.Host && (_phase == CoopPhase.Active || _phase == CoopPhase.LoadingBattle))
            {
                CoopPause.OnHostMemberPauseChanged(Time.unscaledTime, paused ? "房主暂停" : "房主恢复");
                return;
            }
            if (_role == CoopRole.Client && _phase == CoopPhase.Active)
            {
                using (MemoryStream ms = new MemoryStream())
                using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8, true))
                {
                    w.Write(LocalPlayerId);
                    w.Write((byte)(paused ? 1 : 0));
                    SendToHostReliable(MsgType.Pause, ms.ToArray());
                }
            }
        }

        private bool _lastSentAggregatePause;
        private void HandleClientPauseReport(byte[] payload, IPEndPoint from, float now)
        {
            if (_phase != CoopPhase.Active && _phase != CoopPhase.LoadingBattle) return;
            if (payload == null || payload.Length < 5) return;
            uint pid = BitConverter.ToUInt32(payload, 0);
            bool paused = payload[4] != 0;
            LobbyMember m = FindMemberById(pid);
            if (m == null || m.IsHost) return;
            if (m.EndPoint == null || m.EndPoint.Port != from.Port || !m.EndPoint.Address.Equals(from.Address)) return;
            m.LocalPaused = paused;
            CoopPause.OnHostMemberPauseChanged(now, "成员暂停状态变化");
        }

        public bool ComputeAggregatePause()
        {
            if (CoopPause.LocalPaused) return true;
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost) continue;
                if (m.EndPoint != null && m.LocalPaused) return true;
            }
            return false;
        }

        // 主机侧是否存在任意在线成员本地暂停（聚合计算不含主机自己的 LocalPaused）
        public bool HostHasMemberPause()
        {
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost) continue;
                if (m.EndPoint != null && m.LocalPaused) return true;
            }
            return false;
        }

        public void BroadcastPauseAggregate(bool paused)
        {
            if (_role != CoopRole.Host || _peer == null) return;
            byte[] payload = { (byte)(paused ? 1 : 0) };
            for (int i = 0; i < _members.Count; i++)
            {
                LobbyMember m = _members[i];
                if (m.IsHost || m.EndPoint == null) continue;
                _peer.SendReliable(m.EndPoint, MsgType.Pause, payload);
            }
        }

        private void HandleHostPauseAggregate(byte[] payload)
        {
            if (payload == null || payload.Length < 1) return;
            CoopPause.HandleRemotePause(payload[0] != 0);
        }

        // ---------------- 工具 ----------------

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

        public void SetLocalPlayer(PlayerController pc)
        {
            _localPlayer = pc;
        }

        // 占位：由 CoopSession.Battle.cs 提供
        private void CleanupSessionObjects()
        {
            CleanupSessionObjectsBattle();
        }
    }
}
