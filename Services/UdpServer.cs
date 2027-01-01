using EzzayEl7aL.Models;
using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EzzayEl7aL.Services
{
    public class UdpServer
    {
        #region Properties
        private UdpClient udpServer;
        private readonly object serverLock = new object();
        private static Dictionary<int, byte[]> receivedAPackets = new();

        private int port;
        public bool isRunning;

        // Events
        public Action<byte[], IPEndPoint> CallPacketReceived;
        public Action<byte[], IPEndPoint> LocationPacketReceived;
        public Action<string, double, double, DateTime> OnLocationReceived;

        public Action<byte[]> AudioPlay;
        public Action<byte[]> VideoPlay;

        public enum ServerMode { AudioCall, VideoCall, Geo, Probe }
        public ServerMode currentMode;
        public event Action EndReceivedCall;
        #endregion

        public UdpServer(int port, ServerMode mode)
        {
            this.port = port;
            this.currentMode = mode;
            InitializeUdpServer();
        }

        private void InitializeUdpServer()
        {
            try
            {
                lock (serverLock)
                {
                    if (udpServer != null)
                    {
                        try
                        {
                            udpServer.Close();
                            udpServer.Dispose();
                        }
                        catch { }
                    }

                    var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                    try
                    {
                        // bigger queues: avoids WSAENOBUFS (10055) / dropped datagrams when many small packets burst out
                        socket.SendBufferSize = 512 * 1024;
                        socket.ReceiveBufferSize = 512 * 1024;
                    }
                    catch { }
                    socket.Bind(new IPEndPoint(IPAddress.Any, port));

                    udpServer = new UdpClient { Client = socket };
                    System.Diagnostics.Debug.WriteLine($"✅ UDP Server ({currentMode}) initialized on port {port}");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Failed to initialize UDP server: {ex.Message}");
                throw;
            }
        }

        public void Start()
        {
            lock (serverLock)
            {
                if (isRunning)
                {
                    System.Diagnostics.Debug.WriteLine("⚠️ UDP Server is already running");
                    return;
                }

                if (udpServer == null)
                {
                    InitializeUdpServer();
                }

                isRunning = true;
                _ = Task.Run(RunServer);
                System.Diagnostics.Debug.WriteLine($"✅ UDP Server ({currentMode}) started");
            }
        }

        private void RunServer()
        {
            System.Diagnostics.Debug.WriteLine($"🚀 UDP RunServer ({currentMode}) started");

            while (isRunning)
            {
                try
                {
                    if (udpServer?.Client == null)
                    {
                        System.Diagnostics.Debug.WriteLine("⚠️ UDP server or client is null, breaking loop");
                        break;
                    }

                    IPEndPoint remoteEP = new IPEndPoint(IPAddress.Any, port);
                    byte[] receivedData = udpServer.Receive(ref remoteEP);

                    if (receivedData.Length == 0)
                    {
                        System.Diagnostics.Debug.WriteLine("⚠️ Received empty packet, ignoring.");
                        continue;
                    }

                    // Handle packet based on current mode
                    switch (currentMode)
                    {
                        case ServerMode.AudioCall:
                            HandleAudioPacket(receivedData, remoteEP);
                            break;
                        case ServerMode.VideoCall:
                            HandleVideoPacket(receivedData, remoteEP);
                            break;
                        case ServerMode.Geo:
                            HandleLocationPacket(receivedData, remoteEP);
                            break;
                        case ServerMode.Probe:
                            HandleProbePacket(receivedData, remoteEP);
                            break;
                    }
                    CallPacketReceived?.Invoke(receivedData, remoteEP);
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // ICMP port-unreachable from a peer that is not listening (Windows reports it on the next Receive) - not fatal
                    continue;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.Interrupted)
                {
                    System.Diagnostics.Debug.WriteLine("🛑 UDP Server socket interrupted (normal shutdown)");
                    EndReceivedCall?.Invoke();
                    break;
                }
                catch (ObjectDisposedException)
                {
                    System.Diagnostics.Debug.WriteLine("🛑 UDP Server socket disposed (normal shutdown)");
                    EndReceivedCall?.Invoke();
                    break;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ UDP Server Error: {ex.Message}");
                    EndReceivedCall?.Invoke();
                }
            }

            System.Diagnostics.Debug.WriteLine($"🛑 UDP RunServer ({currentMode}) ended");
        }

        #region Video Call Methods
        // ── Video fragmentation protocol v1 (all of it travels inside SecureVideo.Encrypt) ──
        //  byte 0     : 0xA5 magic
        //  byte 1     : high nibble = protocol version (1), low nibble = sender NetworkTier
        //  bytes 2-3  : frame id   (ushort, big-endian, wraps)
        //  bytes 4-5  : fragment index (ushort)
        //  bytes 6-7  : fragment count (ushort)
        //  bytes 8..  : payload slice
        // Frame id lets the receiver tell frames apart (the old index/total pair could mix
        // fragments of two frames) and the fragment size now follows the active NetworkProfile.
        private const byte VideoMagic = 0xA5;
        private const byte VideoVersion = 1;
        private const int VideoHeaderSize = 8;
        private const long StaleFrameMs = 700;
        private const int MaxPendingFrames = 4;

        private sealed class FrameAssembly
        {
            public readonly byte[][] Parts;
            public readonly long FirstTick = Environment.TickCount64;
            public int Received;
            public FrameAssembly(int total) { Parts = new byte[total][]; }
        }

        private readonly object videoLock = new();
        private readonly Dictionary<ushort, FrameAssembly> videoAssemblies = new();
        private ushort lastCompletedFrameId;
        private bool hasCompletedFrame;
        private int sendFrameCounter;

        /// <summary>Profile used when fragmenting outgoing video. Updated by MediaManager.</summary>
        public NetworkProfile CurrentProfile { get; set; } = NetworkProfile.Default;
        /// <summary>Tier announced by the remote side in the last complete frame.</summary>
        public NetworkTier LastReceivedTier { get; private set; } = NetworkTier.Fair;

        private static bool IsNewer(ushort a, ushort b) => (short)(a - b) > 0;

        public void SendVData(byte[] data, string targetIp, int targetPort)
        {
            try
            {
                var socket = udpServer;
                if (socket == null)
                {
                    System.Diagnostics.Debug.WriteLine("⚠️ Cannot send data: UDP server is null");
                    return;
                }

                var profile = CurrentProfile;
                int fragSize = Math.Max(200, profile.FragmentSize);
                int total = (data.Length + fragSize - 1) / fragSize;
                if (total == 0 || total > ushort.MaxValue) return;

                ushort frameId = unchecked((ushort)Interlocked.Increment(ref sendFrameCounter));
                var endpoint = new IPEndPoint(IPAddress.Parse(targetIp), targetPort);

                for (int i = 0; i < total; i++)
                {
                    int offset = i * fragSize;
                    int size = Math.Min(fragSize, data.Length - offset);
                    byte[] packet = new byte[VideoHeaderSize + size];
                    packet[0] = VideoMagic;
                    packet[1] = (byte)((VideoVersion << 4) | ((byte)profile.Tier & 0x0F));
                    packet[2] = (byte)(frameId >> 8);
                    packet[3] = (byte)frameId;
                    packet[4] = (byte)(i >> 8);
                    packet[5] = (byte)i;
                    packet[6] = (byte)(total >> 8);
                    packet[7] = (byte)total;
                    Buffer.BlockCopy(data, offset, packet, VideoHeaderSize, size);

                    var encrypted = SecureChannel.Seal(targetIp, packet, SecureChannel.Udp);
                    TrySend(socket, encrypted, endpoint);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Send Video Data Error: {ex.Message}");
                EndReceivedCall?.Invoke();
            }
        }

        public void HandleVideoPacket(byte[] packet, IPEndPoint sender)
        {
            byte[]? completed = null;
            try
            {
                var d = SecureChannel.Open(sender.Address.ToString(), packet);
                if (d == null || d.Length <= VideoHeaderSize || d[0] != VideoMagic || (d[1] >> 4) != VideoVersion)
                    return; // not a v1 video fragment -> ignore instead of tearing the call down

                var tier = (NetworkTier)(d[1] & 0x0F);
                ushort frameId = (ushort)((d[2] << 8) | d[3]);
                int index = (d[4] << 8) | d[5];
                int total = (d[6] << 8) | d[7];
                if (total == 0 || index >= total) return;

                lock (videoLock)
                {
                    // Already shown (or older than) the last completed frame -> also makes the
                    // duplicate delivery from RunServer + CallPacketReceived harmless.
                    if (hasCompletedFrame && !IsNewer(frameId, lastCompletedFrameId)) return;

                    long now = Environment.TickCount64;
                    List<ushort>? stale = null;
                    foreach (var kv in videoAssemblies)
                        if (now - kv.Value.FirstTick > StaleFrameMs)
                            (stale ??= new()).Add(kv.Key);
                    if (stale != null) foreach (var k in stale) videoAssemblies.Remove(k);

                    if (!videoAssemblies.TryGetValue(frameId, out var asm))
                    {
                        if (videoAssemblies.Count >= MaxPendingFrames)
                        {
                            ushort oldest = 0; long oldestTick = long.MaxValue;
                            foreach (var kv in videoAssemblies)
                                if (kv.Value.FirstTick < oldestTick) { oldestTick = kv.Value.FirstTick; oldest = kv.Key; }
                            videoAssemblies.Remove(oldest);
                        }
                        asm = new FrameAssembly(total);
                        videoAssemblies[frameId] = asm;
                    }

                    if (asm.Parts.Length != total) return;

                    if (asm.Parts[index] == null)
                    {
                        var payload = new byte[d.Length - VideoHeaderSize];
                        Buffer.BlockCopy(d, VideoHeaderSize, payload, 0, payload.Length);
                        asm.Parts[index] = payload;
                        asm.Received++;
                    }

                    if (asm.Received != asm.Parts.Length) return;

                    int len = 0;
                    foreach (var part in asm.Parts) len += part.Length;
                    completed = new byte[len];
                    int pos = 0;
                    foreach (var part in asm.Parts)
                    {
                        Buffer.BlockCopy(part, 0, completed, pos, part.Length);
                        pos += part.Length;
                    }

                    lastCompletedFrameId = frameId;
                    hasCompletedFrame = true;
                    LastReceivedTier = tier;

                    // drop this frame and every older incomplete one
                    var done = new List<ushort>();
                    foreach (var k in videoAssemblies.Keys)
                        if (!IsNewer(k, frameId)) done.Add(k);
                    foreach (var k in done) videoAssemblies.Remove(k);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"⚠️ Video packet error: {ex.Message}");
                return;
            }

            if (completed != null) VideoPlay?.Invoke(completed);
        }
        #endregion

        #region Network Quality Probe
        // Dedicated probe socket (ServerMode.Probe, port "NetProbe") so media packets are never confused
        // with measurement packets. All probe packets are plain and share a 10-byte header:
        //  [0] 0x51 magic | [1] type | [2-5] session id | [6-7] seq | [8-9] total
        //  PING/PONG : [10-17] sender Stopwatch timestamp, echoed back untouched
        //  TRAIN     : padded to 1000 bytes, sent back-to-back
        //  REPORT    : [10-11] packets received, [12-19] first->last arrival in µs, [20-23] bytes after the first packet
        private const byte ProbeMagic = 0x51;
        private const byte ProbePing = 1, ProbePong = 2, ProbeTrain = 3, ProbeReport = 4;
        private const int ProbeHeaderSize = 10;
        private const int TrainPacketSize = 1000;
        private const int TrainLength = 20;

        private sealed class TrainReport { public int Count; public long ElapsedUs; public int Bytes; }

        private sealed class ProbeSession
        {
            public readonly double[] RttMs;   // -1 until the matching PONG arrives
            public readonly TaskCompletionSource<TrainReport> Report = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public ProbeSession(int pings) { RttMs = new double[pings]; Array.Fill(RttMs, -1.0); }
        }

        private sealed class TrainState
        {
            public int Total, Count, Bytes;
            public long FirstTs, LastTs;
            public bool Reported;
        }

        private readonly ConcurrentDictionary<uint, ProbeSession> probeSessions = new();
        private readonly ConcurrentDictionary<uint, TrainState> trainStates = new();
        private double lastUpKbps = -1;

        public event Action<NetworkQuality>? QualityMeasured;

        private static byte[] BuildProbe(byte type, uint session, ushort seq, ushort total, int size)
        {
            var buf = new byte[Math.Max(size, ProbeHeaderSize)];
            buf[0] = ProbeMagic;
            buf[1] = type;
            BinaryPrimitives.WriteUInt32BigEndian(buf.AsSpan(2), session);
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(6), seq);
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(8), total);
            return buf;
        }

        private void SendRaw(byte[] data, IPEndPoint endpoint)
        {
            try { udpServer?.Send(data, data.Length, endpoint); }
            catch { /* socket closed / unreachable: the measurement just sees a loss */ }
        }

        /// <summary>
        /// Measures RTT, jitter, loss (ping series) and - unless <paramref name="quick"/> - upstream
        /// throughput (packet-train dispersion) towards the peer's probe port.
        /// Quick mode is ping-only and reuses the last throughput figure; it is cheap enough to run
        /// every few seconds during a call.
        /// </summary>
        public async Task<NetworkQuality> MeasureLinkAsync(string targetIp, int targetPort, bool quick = false, CancellationToken ct = default)
        {
            if (currentMode != ServerMode.Probe)
                throw new InvalidOperationException("MeasureLinkAsync requires a ServerMode.Probe server.");

            var endpoint = new IPEndPoint(IPAddress.Parse(targetIp), targetPort);
            int pings = quick ? 6 : 10;
            uint id = (uint)Random.Shared.Next(1, int.MaxValue);
            var session = new ProbeSession(pings);
            probeSessions[id] = session;

            try
            {
                for (int i = 0; i < pings; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var ping = BuildProbe(ProbePing, id, (ushort)i, (ushort)pings, 18);
                    BinaryPrimitives.WriteInt64BigEndian(ping.AsSpan(10), System.Diagnostics.Stopwatch.GetTimestamp());
                    SendRaw(ping, endpoint);
                    await Task.Delay(25, ct);
                }

                // give stragglers up to 400 ms
                for (int w = 0; w < 16 && session.RttMs.Any(r => r < 0); w++)
                    await Task.Delay(25, ct);

                var rtts = session.RttMs.Where(r => r >= 0).ToList();
                if (rtts.Count == 0)
                {
                    var unknown = new NetworkQuality { Unknown = true, LossPercent = 100, UpKbps = lastUpKbps, Tier = NetworkTier.Fair };
                    System.Diagnostics.Debug.WriteLine("📶 Probe: peer did not answer, keeping default profile");
                    QualityMeasured?.Invoke(unknown);
                    return unknown;
                }

                double loss = (pings - rtts.Count) * 100.0 / pings;
                double jitter = 0;
                for (int i = 1; i < rtts.Count; i++) jitter += Math.Abs(rtts[i] - rtts[i - 1]);
                jitter /= Math.Max(1, rtts.Count - 1);
                var sorted = rtts.OrderBy(r => r).ToList();
                double rtt = sorted[sorted.Count / 2];

                double up = lastUpKbps;
                if (!quick)
                {
                    for (int i = 0; i < TrainLength; i++)
                        SendRaw(BuildProbe(ProbeTrain, id, (ushort)i, TrainLength, TrainPacketSize), endpoint);

                    var finished = await Task.WhenAny(session.Report.Task, Task.Delay(1200, ct));
                    if (finished == session.Report.Task)
                    {
                        var r = session.Report.Task.Result;
                        if (r.Count >= 3 && r.ElapsedUs > 0)
                        {
                            up = Math.Min(100_000, r.Bytes * 8000.0 / r.ElapsedUs); // kbit/s
                            lastUpKbps = up;
                        }
                    }
                }

                var q = new NetworkQuality { RttMs = rtt, JitterMs = jitter, LossPercent = loss, UpKbps = up };
                q.Tier = NetworkQuality.Classify(q.RttMs, q.JitterMs, q.LossPercent, q.UpKbps);
                System.Diagnostics.Debug.WriteLine($"📶 Probe ({(quick ? "quick" : "full")}): {q}");
                QualityMeasured?.Invoke(q);
                return q;
            }
            finally
            {
                probeSessions.TryRemove(id, out _);
            }
        }

        public void HandleProbePacket(byte[] packet, IPEndPoint sender)
        {
            try
            {
                if (packet.Length < ProbeHeaderSize || packet[0] != ProbeMagic) return;

                byte type = packet[1];
                uint session = BinaryPrimitives.ReadUInt32BigEndian(packet.AsSpan(2));
                ushort seq = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(6));
                ushort total = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(8));

                switch (type)
                {
                    case ProbePing:
                        {
                            var pong = (byte[])packet.Clone();
                            pong[1] = ProbePong;
                            SendRaw(pong, sender);
                            break;
                        }
                    case ProbePong:
                        if (packet.Length >= 18 && probeSessions.TryGetValue(session, out var ps) && seq < ps.RttMs.Length)
                        {
                            long sentTs = BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(10));
                            ps.RttMs[seq] = (System.Diagnostics.Stopwatch.GetTimestamp() - sentTs) * 1000.0
                                            / System.Diagnostics.Stopwatch.Frequency;
                        }
                        break;
                    case ProbeTrain:
                        OnTrainPacket(session, seq, total, packet.Length, sender);
                        break;
                    case ProbeReport:
                        if (packet.Length >= 24 && probeSessions.TryGetValue(session, out var rs))
                        {
                            rs.Report.TrySetResult(new TrainReport
                            {
                                Count = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(10)),
                                ElapsedUs = BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(12)),
                                Bytes = BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(20))
                            });
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Handle probe packet error: {ex.Message}");
            }
        }

        private void OnTrainPacket(uint session, ushort seq, ushort total, int size, IPEndPoint sender)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            bool created = false;
            var st = trainStates.GetOrAdd(session, _ => { created = true; return new TrainState { Total = total }; });

            bool reportNow = false;
            lock (st)
            {
                if (st.Count == 0) st.FirstTs = now;
                else st.Bytes += size;           // the first packet only starts the clock
                st.Count++;
                st.LastTs = now;
                if (!st.Reported && (seq == total - 1 || st.Count >= total))
                {
                    st.Reported = true;
                    reportNow = true;
                }
            }
            if (reportNow) SendTrainReport(session, st, sender);

            if (created)
            {
                // if the tail of the train was lost, report what arrived and clean up
                _ = Task.Run(async () =>
                {
                    await Task.Delay(500);
                    bool late = false;
                    lock (st) { if (!st.Reported) { st.Reported = true; late = true; } }
                    if (late) SendTrainReport(session, st, sender);
                    trainStates.TryRemove(session, out _);
                });
            }
        }

        private void SendTrainReport(uint session, TrainState st, IPEndPoint sender)
        {
            int count, bytes; long us;
            lock (st)
            {
                count = st.Count;
                bytes = st.Bytes;
                us = (st.LastTs - st.FirstTs) * 1_000_000 / System.Diagnostics.Stopwatch.Frequency;
            }
            var buf = BuildProbe(ProbeReport, session, 0, (ushort)st.Total, 24);
            BinaryPrimitives.WriteUInt16BigEndian(buf.AsSpan(10), (ushort)count);
            BinaryPrimitives.WriteInt64BigEndian(buf.AsSpan(12), us);
            BinaryPrimitives.WriteInt32BigEndian(buf.AsSpan(20), bytes);
            SendRaw(buf, sender);
        }
        #endregion

        #region Audio Call Methods
        // ── Audio fragmentation (raw PCM, no codec) ─────────────────────────────────────────
        //  Every packet (before AES-CTR, which keeps the length) is:
        //  byte 0 : 0xA7 magic | bytes 1-2 : chunk sequence (ushort, big-endian, wraps)
        //  byte 3 : fragment index | byte 4 : fragment count | bytes 5.. : PCM slice
        //  A 640-byte chunk (40 ms @ 8 kHz mono 16-bit) is cut into AudioFragmentSize-byte slices.
        //  Packets shorter than 5 bytes are still plain control signals.
        // 640 = the whole 40 ms chunk in ONE datagram (no fragmentation). Smaller values (e.g. 100) split each
        // chunk into several packets: that multiplies the packet rate and a single lost slice kills the whole chunk.
        public const int AudioFragmentSize = 640;
        private const byte AudioMagic = 0xA7;
        private const int AudioHeaderSize = 5;
        private const long StaleAudioMs = 200;
        private const int MaxPendingAudio = 6;

        private sealed class AudioAssembly
        {
            public readonly byte[][] Parts;
            public readonly long FirstTick = Environment.TickCount64;
            public int Received;
            public AudioAssembly(int total) { Parts = new byte[total][]; }
        }

        private readonly object audioLock = new();
        private readonly Dictionary<ushort, AudioAssembly> audioAssemblies = new();
        private ushort lastAudioSeq;
        private bool hasAudioSeq;
        private long lastAudioTick;
        private int audioSendCounter;

        public void SendAData(byte[] data, string targetIp, int targetPort)
        {
            try
            {
                if (!isRunning || udpServer == null)
                {
                    System.Diagnostics.Debug.WriteLine("⚠️ Cannot send data: UDP server is not running or null");
                    return;
                }

                var endpoint = new IPEndPoint(IPAddress.Parse(targetIp), targetPort);

                lock (serverLock)
                {
                    if (udpServer == null) return;

                    // tiny control signals stay plain (must match HandleAudioPacket)
                    if (data.Length < 5)
                    {
                        TrySend(udpServer, data, endpoint);
                        return;
                    }

                    int total = (data.Length + AudioFragmentSize - 1) / AudioFragmentSize;
                    if (total > 255) return;
                    ushort seq = unchecked((ushort)Interlocked.Increment(ref audioSendCounter));

                    for (int i = 0; i < total; i++)
                    {
                        int offset = i * AudioFragmentSize;
                        int size = Math.Min(AudioFragmentSize, data.Length - offset);
                        byte[] packet = new byte[AudioHeaderSize + size];
                        packet[0] = AudioMagic;
                        packet[1] = (byte)(seq >> 8);
                        packet[2] = (byte)seq;
                        packet[3] = (byte)i;
                        packet[4] = (byte)total;
                        Buffer.BlockCopy(data, offset, packet, AudioHeaderSize, size);

                        var encrypted = SecureChannel.Seal(targetIp, packet, SecureChannel.Udp);
                        TrySend(udpServer, encrypted, endpoint);
                    }
                }
            }
            catch (ObjectDisposedException)
            {
                System.Diagnostics.Debug.WriteLine("⚠️ UDP server was disposed during send");
                EndReceivedCall?.Invoke();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Send Audio Data Error: {ex.Message}");
                EndReceivedCall?.Invoke();
            }
        }

        public void HandleAudioPacket(byte[] packet, IPEndPoint sender)
        {
            if (packet.Length < 5) return; // control signal

            byte[]? completed = null;
            try
            {
                var d = SecureChannel.Open(sender.Address.ToString(), packet);
                if (d.Length <= AudioHeaderSize || d[0] != AudioMagic) return; // not an audio fragment

                ushort seq = (ushort)((d[1] << 8) | d[2]);
                int index = d[3], total = d[4];
                if (total == 0 || index >= total) return;

                lock (audioLock)
                {
                    long now = Environment.TickCount64;
                    // sender restarted (new call) -> forget the old sequence so its packets are not treated as "old"
                    if (hasAudioSeq && now - lastAudioTick > 1000) hasAudioSeq = false;

                    // older than (or equal to) the last chunk we already played -> drop (also drops duplicates)
                    if (hasAudioSeq && (short)(seq - lastAudioSeq) <= 0) return;

                    List<ushort>? stale = null;
                    foreach (var kv in audioAssemblies)
                        if (now - kv.Value.FirstTick > StaleAudioMs) (stale ??= new()).Add(kv.Key);
                    if (stale != null) foreach (var k in stale) audioAssemblies.Remove(k);

                    if (!audioAssemblies.TryGetValue(seq, out var asm))
                    {
                        if (audioAssemblies.Count >= MaxPendingAudio)
                        {
                            ushort oldest = 0; long oldestTick = long.MaxValue;
                            foreach (var kv in audioAssemblies)
                                if (kv.Value.FirstTick < oldestTick) { oldestTick = kv.Value.FirstTick; oldest = kv.Key; }
                            audioAssemblies.Remove(oldest);
                        }
                        asm = new AudioAssembly(total);
                        audioAssemblies[seq] = asm;
                    }

                    if (asm.Parts.Length != total) return;

                    if (asm.Parts[index] == null)
                    {
                        var payload = new byte[d.Length - AudioHeaderSize];
                        Buffer.BlockCopy(d, AudioHeaderSize, payload, 0, payload.Length);
                        asm.Parts[index] = payload;
                        asm.Received++;
                    }

                    if (asm.Received != asm.Parts.Length) return;

                    int len = 0;
                    foreach (var part in asm.Parts) len += part.Length;
                    completed = new byte[len];
                    int pos = 0;
                    foreach (var part in asm.Parts)
                    {
                        Buffer.BlockCopy(part, 0, completed, pos, part.Length);
                        pos += part.Length;
                    }

                    lastAudioSeq = seq;
                    lastAudioTick = now;
                    hasAudioSeq = true;

                    // drop this chunk and every older incomplete one
                    var done = new List<ushort>();
                    foreach (var k in audioAssemblies.Keys)
                        if ((short)(k - seq) <= 0) done.Add(k);
                    foreach (var k in done) audioAssemblies.Remove(k);
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"⚠️ Audio packet error: {ex.Message}");
                return;
            }

#if WINDOWS || ANDROID || IOS
            if (completed != null) AudioPlay?.Invoke(completed);
#endif
        }
        #endregion

        #region Location (Geo) Methods
        /// <summary>
        /// UDP send that survives a momentarily full send queue (SocketError.NoBufferSpaceAvailable / WSAENOBUFS).
        /// Retries a few times, then DROPS the datagram - for UDP media that is correct, and it must never
        /// end the call or crash the caller.
        /// </summary>
        private static bool TrySend(UdpClient client, byte[] data, IPEndPoint endpoint)
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    client.Send(data, data.Length, endpoint);
                    return true;
                }
                catch (SocketException ex) when (ex.SocketErrorCode == SocketError.NoBufferSpaceAvailable)
                {
                    Thread.Sleep(2);
                }
            }
            return false;
        }

        public async Task<bool> BroadcastLocationAsync(double latitude, double longitude, string targetIP, int targetPort)
        {
            if (!SecureChannel.HasSession(targetIP)) return false;   // not discovered yet: skip quietly
            try
            {
                return await Task.Run(() =>
                {
                    string locationData = $"LOCATION:{latitude}|{longitude}|{DateTime.Now:O}";
                    byte[] encryptedLocation = SecureChannel.Seal(targetIP, Encoding.UTF8.GetBytes(locationData), SecureChannel.Udp);

                    lock (serverLock)
                    {
                        if (udpServer == null) return false;

                        bool sent = TrySend(udpServer, encryptedLocation,
                            new IPEndPoint(IPAddress.Parse(targetIP), targetPort));

                        System.Diagnostics.Debug.WriteLine(sent
                            ? $"📍 Location sent to {targetIP}: {latitude}, {longitude}"
                            : $"⚠️ Location to {targetIP} dropped (send queue full)");
                        return sent;
                    }
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Send location error: {ex.Message}");
                return false;
            }
        }

        public void HandleLocationPacket(byte[] packet, IPEndPoint sender)
        {
            try
            {
                string decryptedMessage = Encoding.UTF8.GetString(SecureChannel.Open(sender.Address.ToString(), packet));

                if (decryptedMessage.StartsWith("LOCATION:"))
                {
                    string locationInfo = decryptedMessage.Substring(9);
                    string[] parts = locationInfo.Split('|');

                    if (parts.Length >= 3)
                    {
                        if (double.TryParse(parts[0], out double latitude) &&
                            double.TryParse(parts[1], out double longitude) &&
                            DateTime.TryParse(parts[2], out DateTime timestamp))
                        {
                            string senderIP = sender.Address.ToString();
                            OnLocationReceived?.Invoke(senderIP, latitude, longitude, timestamp);
                            System.Diagnostics.Debug.WriteLine($"📍 Location received from {senderIP}: {latitude}, {longitude}");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Handle location packet error: {ex.Message}");
            }
        }
        #endregion

        public void Stop()
        {
            System.Diagnostics.Debug.WriteLine($"🛑 Stopping UDP server ({currentMode})...");

            lock (serverLock)
            {
                isRunning = false;

                if (udpServer != null)
                {
                    try
                    {
                        udpServer.Close();
                        udpServer.Dispose();
                        udpServer = null;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠️ Error during UDP server cleanup: {ex.Message}");
                    }
                    finally
                    {
                        udpServer = null;
                    }
                }
            }
            System.Diagnostics.Debug.WriteLine($"✅ UDP Server ({currentMode}) stopped");
        }
    }
}