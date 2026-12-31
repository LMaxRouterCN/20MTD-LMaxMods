using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace LMaxLanCoop
{
    /// <summary>局域网房间列表中的一条房间信息（由客户端通过发现协议收到）。</summary>
    public sealed class RoomInfo
    {
        public IPEndPoint HostEndPoint;     // 实际游戏 UDP 端口
        public string HostName;
        public string HostCharName;
        public string HostGunName;
        public string ModeName;
        public string MapName;
        public int PlayerCount;
        public bool IsPlaying;              // true = 对局进行中（双击可中途加入/回连）
        public string InstanceId;           // 房主实例唯一 ID，用于合并回环/局域网双路径的重复回复
        public float LastSeenRealtime;
        public string Key => HostEndPoint != null ? HostEndPoint.Address + ":" + HostEndPoint.Port : "";
    }

    /// <summary>主机向局域网广播的房间概况。</summary>
    public sealed class RoomAdvertisement
    {
        public int GamePort;
        public string HostName = "";
        public string HostCharName = "";
        public string HostGunName = "";
        public string ModeName = "";
        public string MapName = "";
        public int PlayerCount = 1;
        public bool IsPlaying;
        public string InstanceId = "";
    }

    /// <summary>
    /// 局域网房间发现：
    /// - 主机绑定 DiscoveryPort（独立于游戏端口），收到 QUERY 后单播回复 ROOM 概况；
    /// - 客户端绑定临时端口，每 0.5 秒向 255.255.255.255 与本机回环发送 QUERY，收集回复。
    /// 不使用客户端固定端口，因此同一台电脑多开多个客户端也不会抢端口。
    /// </summary>
    public sealed class LobbyDiscoveryService : IDisposable
    {
        private const byte MagicL = (byte)'L';
        private const byte MagicM = (byte)'M';
        private const byte KindQuery = (byte)'Q';
        private const byte KindReply = (byte)'R';
        private const byte ProtocolVersion = 2; // v2：回复包追加房主实例唯一 ID
        private const float QueryInterval = 0.5f;
        private const float RoomExpireSeconds = 2.0f;

        private readonly int _discoveryPort;
        private readonly bool _hostMode;
        private Socket _socket;
        private bool _disposed;

        private RoomAdvertisement _advert;
        private readonly object _gate = new object();

        // 客户端浏览器状态
        private float _nextQueryAt;
        private readonly Dictionary<string, RoomInfo> _rooms = new Dictionary<string, RoomInfo>();
        private readonly byte[] _recvBuf = new byte[4096];
        private readonly List<string> _expired = new List<string>();

        public LobbyDiscoveryService(bool hostMode, int discoveryPort)
        {
            _hostMode = hostMode;
            _discoveryPort = discoveryPort;
        }

        public bool Start()
        {
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.ExclusiveAddressUse = false;
                _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _socket.EnableBroadcast = true;
                _socket.Blocking = false;
                if (_hostMode)
                {
                    _socket.Bind(new IPEndPoint(IPAddress.Any, _discoveryPort));
                }
                else
                {
                    _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                }
                return true;
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[Discovery] 启动失败 (host=" + _hostMode + ", port=" + _discoveryPort + "): " + ex.Message);
                Close();
                return false;
            }
        }

        public void SetAdvertisement(RoomAdvertisement advert)
        {
            lock (_gate)
            {
                _advert = advert;
            }
        }

        /// <summary>主机轮询查询并回复；客户端轮询回复并维护房间列表。</summary>
        public void Poll(float unscaledNow, List<RoomInfo> outRooms)
        {
            if (_disposed || _socket == null) return;

            if (!_hostMode)
            {
                // 定期发查询
                if (unscaledNow >= _nextQueryAt)
                {
                    _nextQueryAt = unscaledNow + QueryInterval;
                    SendQuery();
                }
            }

            // 收包（每帧最多处理一小批，避免异常流量卡帧）
            for (int i = 0; i < 64; i++)
            {
                try
                {
                    if (_socket.Available == 0) break;
                    EndPoint fromEp = new IPEndPoint(IPAddress.Any, 0);
                    int len = _socket.ReceiveFrom(_recvBuf, ref fromEp);
                    if (len <= 0) continue;
                    IPEndPoint from = (IPEndPoint)fromEp;
                    if (_hostMode)
                    {
                        HandleQuery(from, len);
                    }
                    else
                    {
                        HandleReply(from, len, unscaledNow);
                    }
                }
                catch (SocketException) { break; }
                catch (ObjectDisposedException) { break; }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[Discovery] Poll 异常: " + ex.Message);
                    break;
                }
            }

            if (!_hostMode && outRooms != null)
            {
                outRooms.Clear();
                _expired.Clear();
                foreach (var kv in _rooms)
                {
                    if (unscaledNow - kv.Value.LastSeenRealtime > RoomExpireSeconds)
                    {
                        _expired.Add(kv.Key);
                    }
                    else
                    {
                        outRooms.Add(kv.Value);
                    }
                }
                for (int i = 0; i < _expired.Count; i++) _rooms.Remove(_expired[i]);
                _expired.Clear();
            }
        }

        private void SendQuery()
        {
            try
            {
                byte[] q = { MagicL, MagicM, KindQuery, ProtocolVersion };
                IPEndPoint broadcast = new IPEndPoint(IPAddress.Broadcast, _discoveryPort);
                IPEndPoint loopback = new IPEndPoint(IPAddress.Loopback, _discoveryPort);
                try { _socket.SendTo(q, broadcast); } catch { }
                try { _socket.SendTo(q, loopback); } catch { }
            }
            catch (Exception) { }
        }

        private void HandleQuery(IPEndPoint from, int len)
        {
            if (len < 4 || _recvBuf[0] != MagicL || _recvBuf[1] != MagicM || _recvBuf[2] != KindQuery) return;
            RoomAdvertisement a;
            lock (_gate) { a = _advert; }
            if (a == null) return;
            try
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    using (BinaryWriter w = new BinaryWriter(ms, Encoding.UTF8))
                    {
                        w.Write(MagicL);
                        w.Write(MagicM);
                        w.Write(KindReply);
                        w.Write(ProtocolVersion);
                        w.Write((ushort)MathfClamp(a.GamePort, 0, 65535));
                        w.Write((byte)(a.IsPlaying ? 1 : 0));
                        w.Write((ushort)MathfClamp(a.PlayerCount, 0, 65535));
                        WriteString(w, a.HostName);
                        WriteString(w, a.HostCharName);
                        WriteString(w, a.HostGunName);
                        WriteString(w, a.ModeName);
                        WriteString(w, a.MapName);
                        WriteString(w, a.InstanceId ?? "");
                    }
                    byte[] packet = ms.ToArray();
                    _socket.SendTo(packet, packet.Length, SocketFlags.None, from);
                }
            }
            catch (Exception) { }
        }

        private void HandleReply(IPEndPoint from, int len, float now)
        {
            if (len < 4 || _recvBuf[0] != MagicL || _recvBuf[1] != MagicM || _recvBuf[2] != KindReply) return;
            try
            {
                using (MemoryStream ms = new MemoryStream(_recvBuf, 0, len, false))
                using (BinaryReader r = new BinaryReader(ms, Encoding.UTF8))
                {
                    r.ReadByte(); r.ReadByte(); r.ReadByte(); // 头部
                    byte ver = r.ReadByte();
                    if (ver != ProtocolVersion) return;
                    ushort gamePort = r.ReadUInt16();
                    bool playing = r.ReadByte() != 0;
                    ushort count = r.ReadUInt16();
                    string hostName = ReadString(r);
                    string hostChar = ReadString(r);
                    string hostGun = ReadString(r);
                    string modeName = ReadString(r);
                    string mapName = ReadString(r);
                    string instanceId = ReadString(r);

                    IPEndPoint ep = new IPEndPoint(from.Address, gamePort);
                    // 同一房主会分别从回环和局域网地址回复，用实例 ID 作为字典键合并成一条
                    string key = !string.IsNullOrEmpty(instanceId) ? "i:" + instanceId : ep.Address + ":" + ep.Port;
                    bool existed = _rooms.TryGetValue(key, out RoomInfo info);
                    if (!existed)
                    {
                        info = new RoomInfo();
                        _rooms[key] = info;
                    }
                    // 已有局域网地址时不要被回环地址覆盖，保证大厅显示和加入优先走局域网 IP
                    bool keepOldEp = existed && info.HostEndPoint != null
                        && !IPAddress.IsLoopback(info.HostEndPoint.Address) && IPAddress.IsLoopback(ep.Address);
                    if (!keepOldEp) info.HostEndPoint = ep;
                    info.InstanceId = instanceId;
                    info.HostName = hostName;
                    info.HostCharName = hostChar;
                    info.HostGunName = hostGun;
                    info.ModeName = modeName;
                    info.MapName = mapName;
                    info.PlayerCount = count;
                    info.IsPlaying = playing;
                    info.LastSeenRealtime = now;
                }
            }
            catch (Exception) { }
        }

        private static ushort MathfClamp(int v, int min, int max)
        {
            if (v < min) return (ushort)min;
            if (v > max) return (ushort)max;
            return (ushort)v;
        }

        private static void WriteString(BinaryWriter w, string s)
        {
            w.Write(s ?? "");
        }

        private static string ReadString(BinaryReader r)
        {
            // BinaryWriter.Write(string) 使用 7 位压缩长度前缀，BinaryReader.ReadString 对称读取
            return r.ReadString();
        }

        private void Close()
        {
            try { _socket?.Close(); } catch { }
            _socket = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }
    }
}
