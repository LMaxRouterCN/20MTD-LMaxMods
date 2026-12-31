using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace LMaxLanCoop
{
    /// <summary>
    /// 联机协议的消息类型（0.7.0 / 协议 v10；v10 扩展 ShadowStatus 支持燃烧/诅咒状态意图，并在快照 motionFlags 追加燃烧/诅咒镜像位；0.6.0 为协议 v9）。
    /// 相比 0.3.0：支持大厅、多远端、独立属性、拾取归属、倒地救援与断线重连。
    /// </summary>
    public enum MsgType : byte
    {
        Snapshot = 0,      // 仅内部使用：完整快照重组完成后的事件类型
        Hello = 1,         // 客户端 -> 主机：加入大厅 / 战斗中重连 / 中途加入
        Welcome = 2,       // 主机 -> 客户端：接受加入，携带大厅状态或战斗恢复信息
        Input = 3,         // 客户端 -> 主机：快速输入（位置、朝向、最大血量等）
        Fire = 4,          // 客户端 -> 主机：请求代发子弹
        Pause = 6,         // 双向：暂停状态同步（多玩家聚合）
        RunEnded = 7,      // 主机 -> 客户端：对局结束（胜利/失败）
        Goodbye = 8,       // 客户端 -> 主机：主动退出大厅或战斗
        LobbyState = 10,   // 主机 -> 客户端：大厅成员/准备/模式地图全量同步
        Rename = 11,       // 客户端 -> 主机：改名
        SetReady = 12,     // 客户端 -> 主机：设置准备状态
        StartBattle = 13,  // 主机 -> 客户端：开始战斗，携带模式/地图
        BattleJoin = 14,   // 客户端 -> 主机：战斗场景已就绪，上报初始状态
        BattleResume = 15, // 主机 -> 客户端：确认恢复战斗同步
        PickupAward = 16,  // 主机 -> 客户端：地面拾取物归属结算给该客户端
        RevivePlayer = 17, // 主机 -> 客户端：你已被救起，请扣除等级并清空升级
        RoomClosed = 18,   // 主机 -> 客户端：房间关闭/房主退出，立即结束
        Heartbeat = 19,    // 客户端 -> 主机：大厅/加载阶段心跳，避免被误判超时；主机收到后回同类型包作为存活应答
        ReturnToLobby = 20,        // 主机 -> 客户端：结算后全员回房间（保留同一房间会话）
        ReturnToLobbyRequest = 21, // 客户端 -> 主机：结算界面点了“重玩”，请求房主带全员回房间
        FxEvent = 22,              // 双向：池化特效激活回放（主机广播给房客；房客本地触发的特效发给主机可见并转发给其他房客）
        Knockback = 23,            // 主机 -> 客户端：房客代理体被怪物/敌方弹体击退（客户端本地对自身角色施加衰减冲量）
        SkillField = 24,           // 客户端 -> 主机：房客本地持续伤害场（HarmfulOnContact 等）位置/半径/伤害，主机权威对敌人结算
        SkillHit = 25,             // 客户端 -> 主机：房客本地召唤武器（魔剑/乌鸦等 WeaponSummon）碰撞到木偶时上报伤害与击退，主机权威结算
        FxStop = 26,               // 双向：结束某个池化特效回放（originId+fxId），用于附着在敌人身上的持续特效随源对象停用而消失
        ShadowDamage = 27,         // 0.5.0：客户端 -> 主机：影子受击体拦截到的本地伤害意图（netId + kind + damageType + 合并后伤害值），主机权威结算
        ShadowStatus = 28,         // 0.6.0：客户端 -> 主机：影子受击体上的非 HP 状态意图（kind=1 冻结 / 2 燃烧 / 3 诅咒：netId + duration）；0.7.0 扩展燃烧/诅咒
        ShadowKnockback = 29,      // 0.6.0：客户端 -> 主机：影子受击体上的击退意图（netId + 速度向量）
        EnemyDeath = 30,           // 0.6.0：主机 -> 客户端：主机真实敌人死亡通知（netId + 死法 + 伤害类型 + 数值），用于房客本地击杀/死亡事件被动补桥
    }

    /// <summary>传输层向上交付的一个事件。</summary>
    public sealed class NetEvent
    {
        public MsgType Type;
        public byte[] Payload;
        public uint SnapshotFrame;
        public IPEndPoint From;
    }

    /// <summary>
    /// UDP 传输层（0.4.0 多远端版）。
    /// 主机侧用 AllowRemoteAdopt=true，可同时服务任意数量客户端（每个远端各自维护可靠序号、重发队列、快照分片重组）。
    /// 客户端侧用 SetRemote 指定唯一主机；只有该主机的数据会被接受。
    /// 可靠消息：120ms 重发直到收到 Ack；Hello 会重置接收窗口以支持客户端崩溃/重连后从序号 1 重新开始。
    /// </summary>
    public sealed class UdpPeer : IDisposable
    {
        private const byte PacketReliable = 1;
        private const byte PacketFast = 2;
        private const byte PacketAck = 3;
        private const byte PacketSnapshot = 4;

        private const int SnapshotChunkSize = 1000;
        private const int ResendIntervalMs = 120;

        private sealed class PendingReliable
        {
            public uint Seq;
            public byte[] Packet;
            public long NextSendAtMs;
        }

        private sealed class SnapshotAssembly
        {
            public ushort Total;
            public byte[][] Chunks;
            public int Received;
        }

        private sealed class RemoteState
        {
            public IPEndPoint EndPoint;
            public uint NextSeq = 1;
            public uint RecvNextSeq = 1;
            public readonly Dictionary<uint, PendingReliable> Pending = new Dictionary<uint, PendingReliable>();
            public readonly Dictionary<uint, NetEvent> RecvBuffer = new Dictionary<uint, NetEvent>();
            public readonly Dictionary<uint, SnapshotAssembly> Assemblies = new Dictionary<uint, SnapshotAssembly>();
            public uint LastDeliveredSnapshot;
            public long LastReceiveMs;
        }

        private readonly object _gate = new object();
        private Socket _socket;
        private readonly bool _hostMode;
        private RemoteState _clientRemote;
        private readonly Dictionary<string, RemoteState> _remotes = new Dictionary<string, RemoteState>();
        private readonly List<NetEvent> _pendingPoll; // 预留：未来若需要跨线程收包可使用
        private bool _disposed;

        public bool AllowRemoteAdopt { get; set; }
        public int BoundPort { get; private set; }

        public UdpPeer(bool hostMode, bool allowRemoteAdopt)
        {
            _hostMode = hostMode;
            AllowRemoteAdopt = allowRemoteAdopt;
        }

        /// <summary>绑定任意地址的指定端口（主机监听端口或客户端本地端口）。</summary>
        public bool BindAny(int port)
        {
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.ExclusiveAddressUse = false;
                _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _socket.ReceiveBufferSize = 1 << 20;
                _socket.SendBufferSize = 1 << 20;
                _socket.Bind(new IPEndPoint(IPAddress.Any, port));
                BoundPort = ((IPEndPoint)_socket.LocalEndPoint).Port;
                _socket.Blocking = false;
                return true;
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[Net] BindAny(" + port + ") 失败: " + ex.Message);
                CloseSocket();
                return false;
            }
        }

        /// <summary>绑定到指定本地地址与端口（保留旧接口，便于以后指定网卡）。</summary>
        public bool Bind(IPAddress address, int port)
        {
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.ExclusiveAddressUse = false;
                _socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _socket.ReceiveBufferSize = 1 << 20;
                _socket.SendBufferSize = 1 << 20;
                _socket.Bind(new IPEndPoint(address ?? IPAddress.Any, port));
                BoundPort = ((IPEndPoint)_socket.LocalEndPoint).Port;
                _socket.Blocking = false;
                return true;
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[Net] Bind(" + address + ":" + port + ") 失败: " + ex.Message);
                CloseSocket();
                return false;
            }
        }

        /// <summary>客户端设置唯一主机地址；会清空该连接旧的协议状态。</summary>
        public void SetRemote(string ip, int port)
        {
            lock (_gate)
            {
                _clientRemote = null;
                IPAddress addr;
                if (!IPAddress.TryParse(ip, out addr))
                {
                    addr = IPAddress.Loopback;
                }
                _clientRemote = new RemoteState { EndPoint = new IPEndPoint(addr, port) };
            }
        }

        public IPEndPoint GetClientRemoteEndpoint()
        {
            lock (_gate)
            {
                return _clientRemote?.EndPoint;
            }
        }

        /// <summary>客户端保留套接字、清空协议状态（用于网络恢复后从序号 1 重新握手）。</summary>
        public void ResetProtocolState()
        {
            lock (_gate)
            {
                if (_clientRemote != null)
                {
                    IPEndPoint ep = _clientRemote.EndPoint;
                    _clientRemote = new RemoteState { EndPoint = ep };
                }
                else
                {
                    _remotes.Clear();
                }
            }
        }

        public void ClearRemoteKeepSocket()
        {
            ResetProtocolState();
        }

        public void Reset()
        {
            ResetProtocolState();
        }

        public void RemoveRemote(IPEndPoint ep)
        {
            if (ep == null) return;
            lock (_gate)
            {
                _remotes.Remove(KeyOf(ep));
            }
        }

        public bool TryGetRemoteLastReceive(IPEndPoint ep, out long lastMs)
        {
            lock (_gate)
            {
                RemoteState r;
                if (ep != null && _remotes.TryGetValue(KeyOf(ep), out r))
                {
                    lastMs = r.LastReceiveMs;
                    return true;
                }
            }
            lastMs = 0;
            return false;
        }

        private static string KeyOf(IPEndPoint ep)
        {
            return ep.Address.ToString() + ":" + ep.Port;
        }

        private static bool SameEndPoint(IPEndPoint a, IPEndPoint b)
        {
            return a != null && b != null && a.Port == b.Port && a.Address.Equals(b.Address);
        }

        private RemoteState GetOrCreateRemote(IPEndPoint ep, bool create)
        {
            string key = KeyOf(ep);
            RemoteState r;
            if (_remotes.TryGetValue(key, out r)) return r;
            if (!create) return null;
            r = new RemoteState { EndPoint = new IPEndPoint(ep.Address, ep.Port) };
            _remotes[key] = r;
            return r;
        }

        // 单调毫秒时钟：.NET 4.6.2 没有 Environment.TickCount64，用 Stopwatch 替代
        private static readonly System.Diagnostics.Stopwatch s_monoClock = System.Diagnostics.Stopwatch.StartNew();

        private static long NowMs()
        {
            return s_monoClock.ElapsedMilliseconds;
        }

        private IPEndPoint ClientRemoteForSend()
        {
            return _clientRemote?.EndPoint;
        }

        private RemoteState ResolveTarget(IPEndPoint to)
        {
            if (_hostMode)
            {
                if (to == null) return null;
                return GetOrCreateRemote(to, true);
            }
            return _clientRemote;
        }

        // ---------- 发送接口 ----------

        public void SendReliable(IPEndPoint to, MsgType type, byte[] payload)
        {
            SendReliableCore(to, type, payload, true);
        }

        public void SendFast(IPEndPoint to, MsgType type, byte[] payload)
        {
            SendReliableCore(to, type, payload, false);
        }

        public void SendSnapshot(IPEndPoint to, uint frame, byte[] payload)
        {
            if (_disposed || _socket == null) return;
            try
            {
                int total = Math.Max(1, (payload.Length + SnapshotChunkSize - 1) / SnapshotChunkSize);
                for (int i = 0; i < total; i++)
                {
                    int offset = i * SnapshotChunkSize;
                    int len = Math.Min(SnapshotChunkSize, payload.Length - offset);
                    byte[] packet = new byte[1 + 4 + 2 + 2 + len];
                    packet[0] = PacketSnapshot;
                    WriteUInt(packet, 1, frame);
                    packet[5] = (byte)(total & 0xFF);
                    packet[6] = (byte)((total >> 8) & 0xFF);
                    packet[7] = (byte)(i & 0xFF);
                    packet[8] = (byte)((i >> 8) & 0xFF);
                    if (len > 0) Buffer.BlockCopy(payload, offset, packet, 9, len);
                    RemoteState target;
                    lock (_gate) { target = ResolveTarget(to); }
                    if (target == null) return;
                    SendRaw(packet, target.EndPoint);
                }
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[Net] SendSnapshot 失败: " + ex.Message);
            }
        }

        // 客户端便捷重载：默认发给唯一主机
        public void SendReliable(MsgType type, byte[] payload)
        {
            SendReliable(ClientRemoteForSend(), type, payload);
        }

        public void SendFast(MsgType type, byte[] payload)
        {
            SendFast(ClientRemoteForSend(), type, payload);
        }

        private void SendReliableCore(IPEndPoint to, MsgType type, byte[] payload, bool reliable)
        {
            if (_disposed || _socket == null) return;
            try
            {
                byte[] pl = payload ?? Array.Empty<byte>();
                RemoteState target;
                lock (_gate) { target = ResolveTarget(to); }
                if (target == null) return;
                IPEndPoint ep = target.EndPoint;
                if (!reliable)
                {
                    byte[] packet = new byte[2 + pl.Length];
                    packet[0] = PacketFast;
                    packet[1] = (byte)type;
                    if (pl.Length > 0) Buffer.BlockCopy(pl, 0, packet, 2, pl.Length);
                    SendRaw(packet, ep);
                    return;
                }
                uint seq;
                byte[] rp;
                long now;
                lock (_gate)
                {
                    seq = target.NextSeq++;
                    rp = new byte[6 + pl.Length];
                    rp[0] = PacketReliable;
                    WriteUInt(rp, 1, seq);
                    rp[5] = (byte)type;
                    if (pl.Length > 0) Buffer.BlockCopy(pl, 0, rp, 6, pl.Length);
                    now = NowMs();
                    target.Pending[seq] = new PendingReliable { Seq = seq, Packet = rp, NextSendAtMs = now + ResendIntervalMs };
                }
                SendRaw(rp, ep);
            }
            catch (Exception ex)
            {
                LanCoopPlugin.Log?.LogWarning("[Net] SendReliable 失败: " + ex.Message);
            }
        }

        private void SendRaw(byte[] packet, IPEndPoint ep)
        {
            try
            {
                if (_socket != null && ep != null)
                {
                    _socket.SendTo(packet, packet.Length, SocketFlags.None, ep);
                }
            }
            catch (SocketException) { /* 对端暂时不可达：可靠层会重发，非可靠直接丢弃 */ }
            catch (ObjectDisposedException) { }
            catch (Exception) { }
        }

        private void SendAck(IPEndPoint to, uint seq)
        {
            byte[] packet = new byte[5];
            packet[0] = PacketAck;
            WriteUInt(packet, 1, seq);
            SendRaw(packet, to);
        }

        // ---------- 接收接口 ----------

        public void Poll(List<NetEvent> events)
        {
            if (events == null) return;
            if (_disposed || _socket == null) return;

            byte[] buf = new byte[65535];
            while (true)
            {
                try
                {
                    if (_socket.Available == 0) break;
                    EndPoint fromEp = new IPEndPoint(IPAddress.Any, 0);
                    int len = _socket.ReceiveFrom(buf, ref fromEp);
                    if (len <= 0) continue;
                    IPEndPoint from = (IPEndPoint)fromEp;
                    HandlePacket(buf, len, from, events);
                }
                catch (SocketException)
                {
                    break;
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LanCoopPlugin.Log?.LogWarning("[Net] Poll 异常: " + ex.Message);
                    break;
                }
            }

            // 统一处理各远端的可靠重发
            long now = NowMs();
            List<KeyValuePair<RemoteState, uint[]>> toResend = null;
            lock (_gate)
            {
                IEnumerable<RemoteState> targets;
                if (_hostMode)
                {
                    targets = new List<RemoteState>(_remotes.Values);
                }
                else
                {
                    targets = _clientRemote != null ? new[] { _clientRemote } : new RemoteState[0];
                }
                foreach (RemoteState r in targets)
                {
                    foreach (PendingReliable p in r.Pending.Values)
                    {
                        if (p.NextSendAtMs <= now)
                        {
                            if (toResend == null) toResend = new List<KeyValuePair<RemoteState, uint[]>>();
                            toResend.Add(new KeyValuePair<RemoteState, uint[]>(r, new[] { p.Seq }));
                        }
                    }
                }
            }
            if (toResend != null)
            {
                foreach (var item in toResend)
                {
                    PendingReliable p;
                    byte[] packet = null;
                    lock (_gate)
                    {
                        if (item.Key.Pending.TryGetValue(item.Value[0], out p))
                        {
                            p.NextSendAtMs = now + ResendIntervalMs;
                            packet = p.Packet;
                        }
                    }
                    if (packet != null) SendRaw(packet, item.Key.EndPoint);
                }
            }
        }

        private void HandlePacket(byte[] data, int len, IPEndPoint from, List<NetEvent> events)
        {
            if (len < 1) return;
            byte kind = data[0];

            if (kind == PacketAck)
            {
                if (len < 5) return;
                uint ackSeq = ReadUInt(data, 1);
                lock (_gate)
                {
                    RemoteState r;
                    if (_hostMode)
                    {
                        r = GetOrCreateRemote(from, false);
                    }
                    else
                    {
                        r = _clientRemote;
                        if (r == null || !SameEndPoint(r.EndPoint, from)) return;
                    }
                    if (r != null) r.Pending.Remove(ackSeq);
                }
                return;
            }

            RemoteState remote;
            lock (_gate)
            {
                if (_hostMode)
                {
                    remote = GetOrCreateRemote(from, AllowRemoteAdopt);
                    if (remote == null) return;
                }
                else
                {
                    remote = _clientRemote;
                    if (remote == null || !SameEndPoint(remote.EndPoint, from)) return;
                }
                remote.LastReceiveMs = NowMs();
            }

            if (kind == PacketReliable)
            {
                if (len < 6) return;
                uint seq = ReadUInt(data, 1);
                MsgType type = (MsgType)data[5];
                byte[] pl = new byte[len - 6];
                if (pl.Length > 0) Buffer.BlockCopy(data, 6, pl, 0, pl.Length);

                // 可靠消息始终回 Ack，便于发送端尽快释放重发队列
                SendAck(from, seq);

                bool deliver = false;
                lock (_gate)
                {
                    // Hello 是重连/新建链路的同步点：双向重置可靠序号与快照去重窗口。
                    // 客户端重置协议后 RecvNextSeq/LastDeliveredSnapshot 都从 1/0 重新开始，
                    // 主机发往该客户端的可靠流也必须从序号 1 重新开始并清掉待重发队列，
                    // 否则 Welcome/BattleResume 的旧递增高序号会被客户端新窗口缓存，重连握手永远收不到。
                    if (type == MsgType.Hello)
                    {
                        remote.RecvBuffer.Clear();
                        remote.Assemblies.Clear();
                        remote.RecvNextSeq = seq + 1;
                        remote.NextSeq = 1;
                        remote.Pending.Clear();
                        remote.LastDeliveredSnapshot = 0;
                        deliver = true;
                    }
                    else if (seq >= remote.RecvNextSeq)
                    {
                        if (seq == remote.RecvNextSeq)
                        {
                            remote.RecvNextSeq = seq + 1;
                            deliver = true;
                            RemoteState rr = remote;
                            // 连续交付已缓存的后续消息
                            while (rr.RecvBuffer.TryGetValue(rr.RecvNextSeq, out NetEvent buffered))
                            {
                                rr.RecvBuffer.Remove(rr.RecvNextSeq);
                                rr.RecvNextSeq++;
                                buffered.From = from;
                                events.Add(buffered);
                            }
                        }
                        else if (!remote.RecvBuffer.ContainsKey(seq))
                        {
                            remote.RecvBuffer[seq] = new NetEvent { Type = type, Payload = pl, From = from };
                        }
                    }
                }
                if (deliver)
                {
                    events.Add(new NetEvent { Type = type, Payload = pl, From = from });
                }
                return;
            }

            if (kind == PacketFast)
            {
                if (len < 2) return;
                MsgType type = (MsgType)data[1];
                byte[] pl = new byte[len - 2];
                if (pl.Length > 0) Buffer.BlockCopy(data, 2, pl, 0, pl.Length);
                events.Add(new NetEvent { Type = type, Payload = pl, From = from });
                return;
            }

            if (kind == PacketSnapshot)
            {
                if (len < 9) return;
                uint frame = ReadUInt(data, 1);
                ushort total = (ushort)(data[5] | (data[6] << 8));
                ushort index = (ushort)(data[7] | (data[8] << 8));
                if (total == 0 || index >= total) return;
                byte[] pl = new byte[len - 9];
                if (pl.Length > 0) Buffer.BlockCopy(data, 9, pl, 0, pl.Length);
                byte[] complete = null;
                lock (_gate)
                {
                    SnapshotAssembly asm;
                    if (!remote.Assemblies.TryGetValue(frame, out asm))
                    {
                        asm = new SnapshotAssembly { Total = total, Chunks = new byte[total][] };
                        remote.Assemblies[frame] = asm;
                    }
                    if (asm.Total != total) return;
                    if (asm.Chunks[index] == null)
                    {
                        asm.Chunks[index] = pl;
                        asm.Received++;
                    }
                    if (asm.Received == asm.Total)
                    {
                        int totalLen = 0;
                        for (int i = 0; i < asm.Total; i++) totalLen += asm.Chunks[i] != null ? asm.Chunks[i].Length : 0;
                        complete = new byte[totalLen];
                        int off = 0;
                        for (int i = 0; i < asm.Total; i++)
                        {
                            byte[] c = asm.Chunks[i];
                            if (c != null && c.Length > 0)
                            {
                                Buffer.BlockCopy(c, 0, complete, off, c.Length);
                                off += c.Length;
                            }
                        }
                        remote.Assemblies.Remove(frame);
                        // 清掉更旧帧的未完成分片，避免迟到分片占内存
                        List<uint> stale = null;
                        foreach (uint f in remote.Assemblies.Keys)
                        {
                            if (f < frame)
                            {
                                if (stale == null) stale = new List<uint>();
                                stale.Add(f);
                            }
                        }
                        if (stale != null) foreach (uint f in stale) remote.Assemblies.Remove(f);
                        if (frame <= remote.LastDeliveredSnapshot) complete = null;
                        else remote.LastDeliveredSnapshot = frame;
                    }
                }
                if (complete != null)
                {
                    events.Add(new NetEvent { Type = MsgType.Snapshot, Payload = complete, SnapshotFrame = frame, From = from });
                }
            }
        }

        private static void WriteUInt(byte[] b, int off, uint v)
        {
            b[off] = (byte)(v & 0xFF);
            b[off + 1] = (byte)((v >> 8) & 0xFF);
            b[off + 2] = (byte)((v >> 16) & 0xFF);
            b[off + 3] = (byte)((v >> 24) & 0xFF);
        }

        private static uint ReadUInt(byte[] b, int off)
        {
            return (uint)(b[off] | (b[off + 1] << 8) | (b[off + 2] << 16) | (b[off + 3] << 24));
        }

        private void CloseSocket()
        {
            try { _socket?.Close(); } catch { }
            _socket = null;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CloseSocket();
            lock (_gate)
            {
                _remotes.Clear();
                _clientRemote = null;
            }
        }
    }
}
