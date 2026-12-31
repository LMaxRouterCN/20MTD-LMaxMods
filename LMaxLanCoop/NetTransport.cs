using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;

namespace LMaxLanCoop
{
    // 消息类型：可靠消息与快消息共用一个字节的类型头。
    internal enum MsgType : byte
    {
        Hello = 1,
        Welcome = 2,
        Input = 3,
        Fire = 4,
        Xp = 5,
        Pause = 6,
        RunEnded = 7,
        Goodbye = 8,
        // 主机在中途加入/重连握手后补发的进度与已选词条（等级、经验、主机当前 build）。
        SyncState = 9,
    }

    internal struct NetEvent
    {
        public MsgType Type;
        public byte[] Payload;
        public uint SnapshotFrame;
    }

    // 一个极简的 UDP 节点：可靠消息（ack + 重发）、不可靠快消息（输入）、分片快照（只保留最新完整帧）。
    // 单线程、非阻塞：所有收发都由 CoopSession 在主线程 Update 中调用 Poll 驱动。
    internal sealed class UdpPeer : IDisposable
    {
        private const byte PacketReliable = 1;
        private const byte PacketAck = 2;
        private const byte PacketFast = 3;
        private const byte PacketSnapChunk = 4;
        private const int ChunkPayload = 1000;

        private sealed class PendingReliable
        {
            public byte[] Packet;
            public long LastSendMs;
        }

        private sealed class SnapAssembly
        {
            public uint FrameId;
            public byte[][] Chunks;
            public int Received;
            public long CreatedMs;
            public int TotalBytes;
        }

        private Socket _socket;
        private bool _disposed;
        private readonly byte[] _recvBuffer = new byte[65535];
        private IPEndPoint _remote;
        private uint _nextReliableId = 1;
        // 可靠接收入口：按发送方递增 ID 严格去重并按序交付（ack 丢失导致的重发不会重复执行 XP/开火等消息）。
        private uint _recvNextReliableId = 1;
        private readonly Dictionary<uint, NetEvent> _recvReliableBuffer = new Dictionary<uint, NetEvent>();
        private readonly Dictionary<uint, PendingReliable> _pending = new Dictionary<uint, PendingReliable>();
        private readonly Dictionary<uint, SnapAssembly> _assemblies = new Dictionary<uint, SnapAssembly>();
        private uint _lastDeliveredSnapshot;
        private long _lastReceiveMs;

        public bool AllowRemoteAdopt;
        // 仅测试模拟断网：为 true 时直接丢弃所有收发流量，模拟真实网络中断。
        public bool BlockTraffic;
        public bool IsBound => _socket != null;
        public bool HasRemote => _remote != null;
        public IPEndPoint Remote => _remote;
        public long LastReceiveMs => _lastReceiveMs;

        public void BindAny(int port)
        {
            Bind(IPAddress.Any, port);
        }

        public void Bind(IPAddress address, int port)
        {
            if (_socket != null) return;
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.EnableBroadcast = true;
            _socket.Blocking = false;
            _socket.Bind(new IPEndPoint(address, port));
        }

        public void SetRemote(string ip, int port)
        {
            _remote = new IPEndPoint(IPAddress.Parse(ip), port);
        }

        public void SetRemote(IPEndPoint ep)
        {
            _remote = new IPEndPoint(ep.Address, ep.Port);
        }

        private static long NowMs()
        {
            return Environment.TickCount;
        }

        private static byte[] Frame(byte type, byte[] payload, int offset, int count, int extraHeader)
        {
            byte[] packet = new byte[1 + extraHeader + count];
            packet[0] = type;
            if (count > 0 && payload != null)
            {
                Buffer.BlockCopy(payload, offset, packet, 1 + extraHeader, count);
            }
            return packet;
        }

        public void SendReliable(MsgType type, byte[] payload)
        {
            if (_socket == null || _remote == null) return;
            payload = payload ?? Array.Empty<byte>();
            uint id = _nextReliableId++;
            byte[] packet = new byte[1 + 4 + 1 + payload.Length];
            packet[0] = PacketReliable;
            WriteUInt(packet, 1, id);
            packet[5] = (byte)type;
            if (payload.Length > 0) Buffer.BlockCopy(payload, 0, packet, 6, payload.Length);
            _pending[id] = new PendingReliable { Packet = packet, LastSendMs = NowMs() };
            RawSend(packet);
        }

        public void SendFast(MsgType type, byte[] payload)
        {
            if (_socket == null || _remote == null) return;
            payload = payload ?? Array.Empty<byte>();
            byte[] packet = new byte[1 + 1 + payload.Length];
            packet[0] = PacketFast;
            packet[1] = (byte)type;
            if (payload.Length > 0) Buffer.BlockCopy(payload, 0, packet, 2, payload.Length);
            RawSend(packet);
        }

        public void SendSnapshot(uint frameId, byte[] payload)
        {
            if (_socket == null || _remote == null || payload == null) return;
            int chunkCount = Math.Max(1, (payload.Length + ChunkPayload - 1) / ChunkPayload);
            if (chunkCount > ushort.MaxValue) return;
            for (int i = 0; i < chunkCount; i++)
            {
                int offset = i * ChunkPayload;
                int count = Math.Min(ChunkPayload, payload.Length - offset);
                byte[] packet = new byte[1 + 4 + 2 + 2 + count];
                packet[0] = PacketSnapChunk;
                WriteUInt(packet, 1, frameId);
                packet[5] = (byte)(i & 0xFF);
                packet[6] = (byte)((i >> 8) & 0xFF);
                packet[7] = (byte)(chunkCount & 0xFF);
                packet[8] = (byte)((chunkCount >> 8) & 0xFF);
                if (count > 0) Buffer.BlockCopy(payload, offset, packet, 9, count);
                RawSend(packet);
            }
        }

        private void RawSend(byte[] packet)
        {
            if (_socket == null || _remote == null) return;
            if (BlockTraffic) return;
            try { _socket.SendTo(packet, _remote); }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
        }

        public void Poll(List<NetEvent> events)
        {
            if (_socket == null || _disposed || BlockTraffic) return;
            long now = NowMs();
            while (true)
            {
                EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                int len;
                try
                {
                    if (_socket.Available <= 0) break;
                    len = _socket.ReceiveFrom(_recvBuffer, ref from);
                }
                catch (SocketException ex)
                {
                    if (ex.SocketErrorCode == SocketError.WouldBlock) break;
                    break;
                }
                catch (ObjectDisposedException) { break; }
                if (len <= 0) continue;
                IPEndPoint fromEp = (IPEndPoint)from;
                if (_remote == null)
                {
                    if (!AllowRemoteAdopt) continue;
                    _remote = new IPEndPoint(fromEp.Address, fromEp.Port);
                }
                else if (!_remote.Equals(fromEp))
                {
                    continue; // 2 人 MVP 只接受已绑定的对端
                }
                _lastReceiveMs = now;
                HandlePacket(_recvBuffer, len, events, now);
            }
            ResendPending(now);
            CleanupAssemblies(now);
        }

        private void HandlePacket(byte[] buffer, int len, List<NetEvent> events, long now)
        {
            byte kind = buffer[0];
            if (kind == PacketReliable)
            {
                if (len < 6) return;
                uint id = ReadUInt(buffer, 1);
                byte inner = buffer[5];
                int payloadLen = len - 6;
                byte[] payload = payloadLen > 0 ? new byte[payloadLen] : Array.Empty<byte>();
                if (payloadLen > 0) Buffer.BlockCopy(buffer, 6, payload, 0, payloadLen);
                byte[] ack = new byte[5];
                ack[0] = PacketAck;
                WriteUInt(ack, 1, id);
                RawSend(ack);

                // 握手包会开启一个新会话：重建接收序，容忍上一次会话遗留的发送序号。
                MsgType msgType = (MsgType)inner;
                if (msgType == MsgType.Hello || msgType == MsgType.Welcome)
                {
                    _recvReliableBuffer.Clear();
                    _recvNextReliableId = id + 1;
                    events.Add(new NetEvent { Type = msgType, Payload = payload });
                    return;
                }
                if (id < _recvNextReliableId) return; // 已交付过的重发包：只补 ack，不重复交付
                if (id == _recvNextReliableId)
                {
                    events.Add(new NetEvent { Type = msgType, Payload = payload });
                    _recvNextReliableId++;
                    // 如果乱序先到的后续包已经在缓存里，按序连续交付
                    while (_recvReliableBuffer.TryGetValue(_recvNextReliableId, out NetEvent buffered))
                    {
                        _recvReliableBuffer.Remove(_recvNextReliableId);
                        events.Add(buffered);
                        _recvNextReliableId++;
                    }
                }
                else
                {
                    // 后续包先到：先缓存（上限防滥用），等缺口包重发补齐后一起按序交付
                    if (_recvReliableBuffer.Count < 1024 && !_recvReliableBuffer.ContainsKey(id))
                    {
                        _recvReliableBuffer[id] = new NetEvent { Type = msgType, Payload = payload };
                    }
                }
            }
            else if (kind == PacketAck)
            {
                if (len < 5) return;
                uint id = ReadUInt(buffer, 1);
                _pending.Remove(id);
            }
            else if (kind == PacketFast)
            {
                if (len < 2) return;
                byte inner = buffer[1];
                int payloadLen = len - 2;
                byte[] payload = payloadLen > 0 ? new byte[payloadLen] : Array.Empty<byte>();
                if (payloadLen > 0) Buffer.BlockCopy(buffer, 2, payload, 0, payloadLen);
                events.Add(new NetEvent { Type = (MsgType)inner, Payload = payload });
            }
            else if (kind == PacketSnapChunk)
            {
                if (len < 9) return;
                uint frameId = ReadUInt(buffer, 1);
                int idx = buffer[5] | (buffer[6] << 8);
                int count = buffer[7] | (buffer[8] << 8);
                if (count <= 0 || idx < 0 || idx >= count) return;
                if (!_assemblies.TryGetValue(frameId, out SnapAssembly asm))
                {
                    asm = new SnapAssembly { FrameId = frameId, Chunks = new byte[count][], CreatedMs = now };
                    _assemblies[frameId] = asm;
                }
                if (asm.Chunks.Length != count) return;
                if (asm.Chunks[idx] != null) return;
                int payloadLen = len - 9;
                byte[] chunk = new byte[payloadLen];
                if (payloadLen > 0) Buffer.BlockCopy(buffer, 9, chunk, 0, payloadLen);
                asm.Chunks[idx] = chunk;
                asm.Received++;
                asm.TotalBytes += payloadLen;
                if (asm.Received == count)
                {
                    byte[] full = new byte[asm.TotalBytes];
                    int offset = 0;
                    for (int i = 0; i < count; i++)
                    {
                        Buffer.BlockCopy(asm.Chunks[i], 0, full, offset, asm.Chunks[i].Length);
                        offset += asm.Chunks[i].Length;
                    }
                    _assemblies.Remove(frameId);
                    if (frameId > _lastDeliveredSnapshot)
                    {
                        _lastDeliveredSnapshot = frameId;
                        events.Add(new NetEvent { Type = 0, SnapshotFrame = frameId, Payload = full });
                    }
                }
            }
        }

        private void ResendPending(long now)
        {
            if (_pending.Count == 0 || _remote == null) return;
            List<uint> resend = null;
            foreach (var kv in _pending)
            {
                if (now - kv.Value.LastSendMs >= 120)
                {
                    if (resend == null) resend = new List<uint>();
                    resend.Add(kv.Key);
                }
            }
            if (resend == null) return;
            for (int i = 0; i < resend.Count; i++)
            {
                PendingReliable p = _pending[resend[i]];
                p.LastSendMs = now;
                RawSend(p.Packet);
            }
        }

        private void CleanupAssemblies(long now)
        {
            if (_assemblies.Count == 0) return;
            List<uint> stale = null;
            foreach (var kv in _assemblies)
            {
                if (now - kv.Value.CreatedMs > 1000)
                {
                    if (stale == null) stale = new List<uint>();
                    stale.Add(kv.Key);
                }
            }
            if (stale != null)
            {
                for (int i = 0; i < stale.Count; i++) _assemblies.Remove(stale[i]);
            }
        }

        private static void WriteUInt(byte[] buf, int offset, uint value)
        {
            buf[offset] = (byte)(value & 0xFF);
            buf[offset + 1] = (byte)((value >> 8) & 0xFF);
            buf[offset + 2] = (byte)((value >> 16) & 0xFF);
            buf[offset + 3] = (byte)((value >> 24) & 0xFF);
        }

        private static uint ReadUInt(byte[] buf, int offset)
        {
            return (uint)(buf[offset] | (buf[offset + 1] << 8) | (buf[offset + 2] << 16) | (buf[offset + 3] << 24));
        }

        // 只重置可靠层/快照分片层状态，保留已绑定的 Socket 与对端地址：
        // 客户端断线重连时继续复用同一本地 UDP 端口，避免 Windows 下反复 Bind 失败。
        public void ResetProtocolState()
        {
            _pending.Clear();
            _assemblies.Clear();
            _lastDeliveredSnapshot = 0;
            _nextReliableId = 1;
            _recvNextReliableId = 1;
            _recvReliableBuffer.Clear();
            _lastReceiveMs = 0;
        }

        // 主机客户端掉线后保留 UDP 监听端口，但清空对端绑定和协议状态，允许下一个 Hello 重新 adopt。
        public void ClearRemoteKeepSocket()
        {
            _remote = null;
            ResetProtocolState();
        }

        // 重置为可再次 Bind 的干净状态（会话重启/重新建房时复用同一个 UdpPeer 实例）。
        public void Reset()
        {
            try { _socket?.Close(); } catch { }
            _socket = null;
            _disposed = false;
            _remote = null;
            ResetProtocolState();
            AllowRemoteAdopt = false;
            BlockTraffic = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            Reset();
            _disposed = true;
        }
    }
}
