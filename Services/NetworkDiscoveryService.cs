using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace EzzayEl7aL.Services
{
    /// <summary>A device found on the local network.</summary>
    public record DiscoveredDevice(string IPAddress, string Name, string? DeviceId, bool IsAppPeer);

    /// <summary>
    /// LAN discovery. Hardened build: nothing in here can take the app down.
    /// Every network call is guarded and failures are logged ("[Discovery] ..." in Debug output / logcat tag "Discovery").
    /// </summary>
    public sealed class NetworkDiscoveryService : IDisposable
    {
        public const int DiscoveryPort = 8006;
        public const int AppTcpPort = 8002;
        private const string PrefDeviceId = "LocalDeviceId";
        private const string PrefScanAll = "DiscoverAllDevices";
        private const string PrefAddUnnamed = "AddUnnamedDevices";

        private sealed class Packet
        {
            public string T { get; set; } = "hello";
            public string Id { get; set; } = "";
            public string Name { get; set; } = "";
            public string K { get; set; } = "";   // identity key
            public string E { get; set; } = "";   // session key
            public long S { get; set; }           // time
            public string G { get; set; } = "";   // signature
        }

        private sealed record LocalNet(IPAddress Ip, IPAddress? Mask, IPAddress? Gateway);

        public event Action<DiscoveredDevice>? DeviceDiscovered;

        /// <summary>Also add devices that don't run the app (found by ping/TCP/ARP/SSDP).</summary>
        public bool ScanAllDevices
        {
            get => Preferences.Default.Get(PrefScanAll, true);
            set => Preferences.Default.Set(PrefScanAll, value);
        }

        /// <summary>If true (default), live devices whose name can't be resolved are added as "Device (ip)".</summary>
        public bool AddUnnamedDevices
        {
            get => Preferences.Default.Get(PrefAddUnnamed, true);
            set => Preferences.Default.Set(PrefAddUnnamed, value);
        }

        private readonly string _deviceId;
        private readonly string _deviceName;
        private UdpClient? _listener;
        private CancellationTokenSource? _cts;
        private readonly SemaphoreSlim _sweepLock = new(1, 1);
        private readonly ConcurrentDictionary<string, string> _nameCache = new();
        // Names reported by app peers themselves (the real device name). They always win over DHCP/DNS/NetBIOS/mDNS/SSDP names.
        private readonly ConcurrentDictionary<string, (string Name, string Id)> _peers = new();
        private volatile bool _heardAnyPeer;
        private volatile string[] _liveHosts = Array.Empty<string>();

#if ANDROID
        private Android.Net.Wifi.WifiManager.MulticastLock? _multicastLock;
#endif

        private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(2) };
        private static readonly Regex FriendlyNameRx =
            new(@"<friendlyName>\s*(.*?)\s*</friendlyName>", RegexOptions.IgnoreCase | RegexOptions.Singleline);

        public NetworkDiscoveryService()
        {
            var id = Preferences.Default.Get(PrefDeviceId, "");
            if (string.IsNullOrEmpty(id))
            {
                id = Guid.NewGuid().ToString("N");
                Preferences.Default.Set(PrefDeviceId, id);
            }
            _deviceId = id;

            string name;
            try { name = DeviceInfo.Current.Name; }
            catch { name = ""; }
            _deviceName = string.IsNullOrWhiteSpace(name) ? Environment.MachineName : name;
        }

        // ── Public helpers ───────────────────────────────────────────────────

        public HashSet<string> GetGatewayIps() =>
            GetLocalNets().Where(n => n.Gateway != null).Select(n => n.Gateway!.ToString()).ToHashSet();

        /// <summary>Custom name set by the user. Key = DeviceId for app peers, otherwise the IP.</summary>
        public void SetAlias(string key, string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) Preferences.Default.Remove("Alias:" + key);
            else Preferences.Default.Set("Alias:" + key, name.Trim());
        }

        private static string? GetAlias(string ip, string? id)
        {
            var a = id != null ? Preferences.Default.Get("Alias:" + id, "") : "";
            if (string.IsNullOrEmpty(a)) a = Preferences.Default.Get("Alias:" + ip, "");
            return string.IsNullOrEmpty(a) ? null : a;
        }

        // ── Lifecycle ────────────────────────────────────────────────────────

        public void Start()
        {
            if (_cts != null) return;
            try
            {
                _cts = new CancellationTokenSource();
                var ct = _cts.Token;

                _listener = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
                DisableUdpConnReset(_listener);
                _listener.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
                AcquireMulticastLock();
                Log($"Listening on UDP {DiscoveryPort} as '{_deviceName}' (id {_deviceId[..8]}…)");

                foreach (var n in GetLocalNets())
                    Log($"Using network: ip={n.Ip} mask={n.Mask} gateway={n.Gateway}");
                Log($"Own addresses: {string.Join(", ", GetSelfIps())}");

                Fire("ReceiveLoop", () => ReceiveLoopAsync(ct));
                Fire("AnnounceLoop", () => AnnounceLoopAsync(ct));
                Fire("SweepLoop", () => SweepLoopAsync(ct));
                Fire("PeerWatchdog", async () =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(45), ct);
                    if (!_heardAnyPeer)
                        Log("No app peers heard in 45 s. Only our own packets arrived -> inbound UDP 8006 is probably blocked " +
                            "(Windows Firewall / Android multicast lock) or the other devices aren't running the app.");
                });
            }
            catch (Exception ex)
            {
                // Never let a startup failure kill the app
                Log($"❌ Start failed: {ex}");
                Stop();
            }
        }

        public void Stop()
        {
            try { _cts?.Cancel(); } catch { }
            try { _listener?.Close(); } catch { }
            ReleaseMulticastLock();
            _listener = null;
            _cts = null;
        }

        public void Dispose() => Stop();

        public async Task RescanAsync()
        {
            try
            {
                await SendAnnounceAsync("hello");
                await SweepAsync(CancellationToken.None);
            }
            catch (Exception ex) { Log($"❌ Rescan failed: {ex}"); }
        }

        private static void Fire(string name, Func<Task> work) =>
            Task.Run(work).ContinueWith(t =>
            {
                var ex = t.Exception?.GetBaseException();
                if (ex is OperationCanceledException or ObjectDisposedException) return;
                Log($"❌ {name} crashed: {ex}");
            }, TaskContinuationOptions.OnlyOnFaulted);

        /// <summary>Windows: sending to a closed UDP port makes the next receive throw "connection reset". Turn that off.</summary>
        private static void DisableUdpConnReset(UdpClient udp)
        {
#if WINDOWS
            udp.Client.IOControl(unchecked((int)0x9800000C), new byte[] { 0, 0, 0, 0 }, null);
#endif
        }

        /// <summary>Android's Wi-Fi chip drops broadcast/multicast packets unless a MulticastLock is held.</summary>
        private void AcquireMulticastLock()
        {
#if ANDROID
            try
            {
                var wifi = Android.App.Application.Context.GetSystemService(Android.Content.Context.WifiService)
                           as Android.Net.Wifi.WifiManager;
                _multicastLock = wifi?.CreateMulticastLock("EzzayEl7aL-discovery");
                _multicastLock?.SetReferenceCounted(false);
                _multicastLock?.Acquire();
                Log("Multicast lock acquired");
            }
            catch (Exception ex)
            {
                Log($"   MulticastLock failed (is CHANGE_WIFI_MULTICAST_STATE in the manifest?): {ex.GetType().Name}: {ex.Message}");
            }
#endif
        }

        private void ReleaseMulticastLock()
        {
#if ANDROID
            try { if (_multicastLock?.IsHeld == true) _multicastLock.Release(); } catch { }
            _multicastLock = null;
#endif
        }

        /// <summary>Single exit point for found devices: never reports ourselves, applies aliases, never lets a handler crash us.</summary>
        private void Emit(DiscoveredDevice d)
        {
            if (d.DeviceId == _deviceId || GetSelfIps().Contains(d.IPAddress))
            {
                Log($"   skipped self: {d.IPAddress}");
                return;
            }

            var named = d with { Name = GetAlias(d.IPAddress, d.DeviceId) ?? d.Name };
            try { DeviceDiscovered?.Invoke(named); }
            catch (Exception ex) { Log($"❌ DeviceDiscovered handler threw for {d.IPAddress}: {ex}"); }
        }

        // ── App-peer discovery ───────────────────────────────────────────────

        private async Task AnnounceLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await SendAnnounceAsync("hello");

                    foreach (var h in _liveHosts)
                    {
                        if (ct.IsCancellationRequested) break;
                        await SendAnnounceAsync("hello", IPAddress.Parse(h));
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log($"   announce round failed: {ex.GetType().Name}: {ex.Message}");
                }

                await Task.Delay(TimeSpan.FromSeconds(15), ct);
            }
        }

        private async Task SendAnnounceAsync(string type, IPAddress? unicastTo = null)
        {
            var keys = SecureChannel.CreateHello();
            var data = JsonSerializer.SerializeToUtf8Bytes(new Packet
            {
                T = type, Id = _deviceId, Name = _deviceName, K = keys.K, E = keys.E, S = keys.S, G = keys.G
            });

            if (unicastTo != null)
            {
                var l = _listener;
                if (l == null) return;
                try
                {
                    await l.SendAsync(data, data.Length, new IPEndPoint(unicastTo, DiscoveryPort));
                    Log($"TX {type} unicast -> {unicastTo}:{DiscoveryPort} (from :{DiscoveryPort})");
                }
                catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
                {
                    Log($"   TX {type} unicast -> {unicastTo} failed: {ex.Message}");
                }
                return;
            }

            foreach (var net in GetLocalNets())
            {
                try
                {
                    using var sender = new UdpClient(new IPEndPoint(net.Ip, 0)) { EnableBroadcast = true };
                    await sender.SendAsync(data, data.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
                    Log($"TX {type} broadcast from {net.Ip} -> 255.255.255.255:{DiscoveryPort}");
                    if (TryGetBroadcast(net, out var directed))
                    {
                        await sender.SendAsync(data, data.Length, new IPEndPoint(directed, DiscoveryPort));
                        Log($"TX {type} broadcast from {net.Ip} -> {directed}:{DiscoveryPort}");
                    }
                }
                catch (SocketException ex)
                {
                    Log($"   TX {type} broadcast from {net.Ip} failed: {ex.SocketErrorCode} {ex.Message}");
                }
            }
        }

        private async Task ReceiveLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var l = _listener;
                if (l == null) return;

                UdpReceiveResult r;
                try { r = await l.ReceiveAsync(ct); }
                catch (OperationCanceledException) { return; }
                catch (ObjectDisposedException) { return; }
                catch (SocketException ex)
                {
                    Log($"   receive error: {ex.SocketErrorCode} {ex.Message}");
                    await Task.Delay(1000, ct);
                    continue;
                }

                try { await HandlePacketAsync(r); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // A garbage packet (or any bug while handling one) must not stop discovery
                    Log($"   bad packet from {r.RemoteEndPoint}: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }

        private async Task HandlePacketAsync(UdpReceiveResult r)
        {
            Log($"RX {r.Buffer.Length} bytes from {r.RemoteEndPoint}");

            var p = JsonSerializer.Deserialize<Packet>(r.Buffer);
            if (p == null || string.IsNullOrEmpty(p.Id)) { Log("   ignored: empty packet/id"); return; }
            if (p.Id == _deviceId) { Log("   ignored: our own packet"); return; }

            var ip = r.RemoteEndPoint.Address.MapToIPv4();
            if (GetSelfIps().Contains(ip.ToString())) { Log("   ignored: from one of our own addresses"); return; }

            if (!SecureChannel.Register(ip.ToString(), p.Id, p.K, p.E, p.S, p.G))
            {
                Log($"   rejected: {ip} failed the security check (old app version, changed key or replay)");
                return;
            }

            _heardAnyPeer = true;

            var peerName = string.IsNullOrWhiteSpace(p.Name) ? $"Device ({ip})" : p.Name;
            _peers[ip.ToString()] = (peerName, p.Id);
            _nameCache[ip.ToString()] = peerName;   // replaces any DHCP/DNS name cached earlier

            Log($"Peer '{peerName}' at {ip} ({p.T})");
            Emit(new DiscoveredDevice(ip.ToString(), peerName, p.Id, true));

            if (p.T == "hello") await SendAnnounceAsync("reply", ip);
        }

        // ── Sweep ────────────────────────────────────────────────────────────

        private async Task SweepLoopAsync(CancellationToken ct)
        {
#if ANDROID
            await Task.Delay(TimeSpan.FromSeconds(20), ct);   // let the UI and call servers settle first
#else
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
#endif
            while (!ct.IsCancellationRequested)
            {
                try
                {
#if ANDROID
                    // App peers find each other by UDP broadcast; the sweep only adds non-app devices, so skip it while debugging
                    if (ScanAllDevices && !System.Diagnostics.Debugger.IsAttached) await SweepAsync(ct);
#else
                    if (ScanAllDevices) await SweepAsync(ct);
#endif
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log($"❌ Sweep failed: {ex}");
                }
                await Task.Delay(TimeSpan.FromMinutes(2), ct);
            }
        }

        private async Task SweepAsync(CancellationToken ct)
        {
            if (!await _sweepLock.WaitAsync(0)) return;
            try
            {
                var nets = GetLocalNets();
                var selfIps = GetSelfIps();
                var gateways = nets.Where(n => n.Gateway != null).Select(n => n.Gateway!.ToString()).ToHashSet();

                var targets = nets.SelectMany(GetHostRange).Select(i => i.ToString())
                                  .Where(i => !selfIps.Contains(i) && !gateways.Contains(i)).Distinct().ToList();
                var targetSet = targets.ToHashSet();
                var alive = new ConcurrentDictionary<string, bool>();

                // SSDP runs in the background while we ping (takes ~3 s)
                var ssdpTask = DiscoverSsdpAsync(nets, ct);

                // Phase 1: ping
#if ANDROID
                var throttle = new SemaphoreSlim(16);
#else
                var throttle = new SemaphoreSlim(40);
#endif
                await Task.WhenAll(targets.Select(async t =>
                {
                    await throttle.WaitAsync(ct);
                    try { if (await IsAliveAsync(IPAddress.Parse(t))) alive[t] = true; }
                    finally { throttle.Release(); }
                }));

                // Phase 2: ARP table (lists hosts that block ICMP) + SSDP responders
                foreach (var ip in ReadArpTable())
                    if (targetSet.Contains(ip)) alive[ip] = true;

                var ssdp = await ssdpTask;
                foreach (var ip in ssdp.Keys)
                    if (targetSet.Contains(ip)) alive[ip] = true;

                Log($"Sweep: {alive.Count} live hosts: {string.Join(", ", alive.Keys.OrderBy(k => k))} (gateways skipped: {string.Join(",", gateways)})");

                _liveHosts = alive.Keys.ToArray();
                foreach (var h in _liveHosts)
                    await SendAnnounceAsync("hello", IPAddress.Parse(h));

                // Diagnostic: which live hosts have the app's TCP port open?
                var appHosts = new ConcurrentBag<string>();
                await Task.WhenAll(alive.Keys.Select(async ip =>
                {
                    await throttle.WaitAsync(ct);
                    try { if (await IsTcpOpenAsync(IPAddress.Parse(ip), AppTcpPort, 700)) appHosts.Add(ip); }
                    finally { throttle.Release(); }
                }));
                Log($"Sweep: app port {AppTcpPort} open on: {(appHosts.IsEmpty ? "(none)" : string.Join(", ", appHosts.OrderBy(x => x)))}");

                // Phase 3: names
                await Task.WhenAll(alive.Keys.Select(async ip =>
                {
                    await throttle.WaitAsync(ct);
                    try
                    {
                        // An app peer already told us its real name; the DHCP/DNS name must not replace it
                        if (_peers.TryGetValue(ip, out var peer))
                        {
                            Emit(new DiscoveredDevice(ip, peer.Name, peer.Id, true));
                            return;
                        }

                        var name = await ResolveNameAsync(IPAddress.Parse(ip), gateways, ssdp);

                        // A peer may have announced itself while we were resolving
                        if (_peers.TryGetValue(ip, out peer))
                        {
                            Emit(new DiscoveredDevice(ip, peer.Name, peer.Id, true));
                            return;
                        }

                        if (name == null && !AddUnnamedDevices) return;
                        Emit(new DiscoveredDevice(ip, name ?? $"Device ({ip})", null, false));
                    }
                    finally { throttle.Release(); }
                }));
            }
            finally { _sweepLock.Release(); }
        }

        private static async Task<bool> IsAliveAsync(IPAddress ip)
        {
#if !ANDROID
            // NOTE: never use System.Net.NetworkInformation.Ping on Android: it forks a `ping` child process
            // per call, and 40 of them at once crashes the Mono runtime (SIGABRT, esp. under the debugger).
            try
            {
                using var ping = new Ping();
                if ((await ping.SendPingAsync(ip, 600)).Status == IPStatus.Success) return true;
            }
            catch (Exception ex) when (ex is PingException or SocketException or InvalidOperationException or PlatformNotSupportedException)
            {
                // ICMP may be forbidden – fall through to the TCP probes below
            }
#endif

#if WINDOWS
    return false;   // ping-blockers are found through the ARP table in phase 2
#else
            int[] ports = { 445, 139, 135, 80, 443, 22, 8002, 62078 };
            using var cts = new CancellationTokenSource(500);

            var tasks = ports.Select(async p =>
            {
                try
                {
                    using var c = new TcpClient();
                    await c.ConnectAsync(ip, p, cts.Token);
                    return true;
                }
                catch (SocketException se) when (se.SocketErrorCode == SocketError.ConnectionRefused) { return true; }
                catch { return false; }
            }).ToList();

            var pending = new List<Task<bool>>(tasks);
            bool found = false;
            while (pending.Count > 0)
            {
                var done = await Task.WhenAny(pending);
                pending.Remove(done);
                if (done.Result) { found = true; break; }
            }

            cts.Cancel();                       // stop the remaining probes now
            try { await Task.WhenAll(tasks); }  // let them finish disposing their sockets
            catch { }
            return found;
#endif
        }

        private static async Task<bool> IsTcpOpenAsync(IPAddress ip, int port, int timeoutMs)
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            try
            {
                using var c = new TcpClient();
                await c.ConnectAsync(ip, port, cts.Token);
                return true;
            }
            catch { return false; }   // timeout / refused / unreachable = not open
        }

        // ── Name resolution: DNS + router PTR + NetBIOS + mDNS (parallel), then SSDP ─────

        private async Task<string?> ResolveNameAsync(IPAddress ip, HashSet<string> gateways, Dictionary<string, string> ssdp)
        {
            var key = ip.ToString();
            if (_peers.TryGetValue(key, out var peer)) return peer.Name;
            if (_nameCache.TryGetValue(key, out var cached)) return cached;

            var dnsT = TryDnsAsync(ip);
            var rtrT = TryRouterPtrAsync(ip, gateways);
            var nbT = TryNetBiosAsync(ip);
            var mdT = TryMdnsAsync(ip);
            await Task.WhenAll(dnsT, rtrT, nbT, mdT);

            var dns = dnsT.Result; var rtr = rtrT.Result; var nb = nbT.Result; var md = mdT.Result;
            var ss = ssdp.TryGetValue(key, out var s) && !string.IsNullOrWhiteSpace(s) ? s : null;

            var name = dns ?? rtr ?? nb ?? md ?? ss;
            Log($"Resolve {ip}: dns={dns ?? "-"}  router={rtr ?? "-"}  netbios={nb ?? "-"}  mdns={md ?? "-"}  ssdp={ss ?? "-"}");
            if (name != null) _nameCache[key] = name;
            return name;
        }

        private static string FirstLabel(string host) => host.Contains('.') ? host[..host.IndexOf('.')] : host;

        private static async Task<string?> TryDnsAsync(IPAddress ip)
        {
            try
            {
                var entry = await Dns.GetHostEntryAsync(ip).WaitAsync(TimeSpan.FromSeconds(3));
                var host = entry.HostName;
                if (string.IsNullOrWhiteSpace(host) || IPAddress.TryParse(host, out _)) return null;   // Android returns the IP itself on failure
                return FirstLabel(host);
            }
            catch (TimeoutException) { return null; }
            catch (Exception ex) { Log($"   DNS {ip}: {ex.GetType().Name}: {ex.Message}"); return null; }
        }

        /// <summary>Asks the router's DNS (port 53) for the PTR record – routers know DHCP host names.</summary>
        private static async Task<string?> TryRouterPtrAsync(IPAddress ip, IEnumerable<string> gateways)
        {
            try
            {
                var q = BuildPtrQuery(ip, 0x5254, recursion: true);
                foreach (var g in gateways)
                {
                    var b = await UdpQueryAsync(IPAddress.Parse(g), 53, q, 800);
                    var n = b == null ? null : ParsePtr(b);
                    if (n != null) return n;
                }
                return null;
            }
            catch (Exception ex) { Log($"   RouterPTR {ip}: {ex.GetType().Name}: {ex.Message}"); return null; }
        }

        private static async Task<string?> TryNetBiosAsync(IPAddress ip)
        {
            try
            {
                var q = new List<byte> { 0x13, 0x37, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0x20 };
                q.Add((byte)('A' + (0x2A >> 4))); q.Add((byte)('A' + (0x2A & 0xF)));
                for (int i = 0; i < 15; i++) { q.Add((byte)'A'); q.Add((byte)'A'); }
                q.AddRange(new byte[] { 0, 0x00, 0x21, 0x00, 0x01 });

                var b = await UdpQueryAsync(ip, 137, q.ToArray(), 800);
                if (b == null) return null;

                int pos = 12;
                if ((b[pos] & 0xC0) == 0xC0) pos += 2;
                else { while (b[pos] != 0) pos += b[pos] + 1; pos++; }
                pos += 10;
                int count = b[pos++];
                for (int i = 0; i < count; i++, pos += 18)
                {
                    int suffix = b[pos + 15];
                    bool group = (b[pos + 16] & 0x80) != 0;
                    if (suffix == 0x00 && !group)
                    {
                        var n = Encoding.ASCII.GetString(b, pos, 15).Trim();
                        if (n.Length > 0) return n;
                    }
                }
                return null;
            }
            catch (Exception ex) { Log($"   NetBIOS {ip}: {ex.GetType().Name}: {ex.Message}"); return null; }
        }

        private static async Task<string?> TryMdnsAsync(IPAddress ip)
        {
            try
            {
                var b = await UdpQueryAsync(ip, 5353, BuildPtrQuery(ip, 0x4D44, recursion: false), 800);
                return b == null ? null : ParsePtr(b);
            }
            catch (Exception ex) { Log($"   mDNS {ip}: {ex.GetType().Name}: {ex.Message}"); return null; }
        }

        // ── DNS / UDP helpers ────────────────────────────────────────────────

        private static async Task<byte[]?> UdpQueryAsync(IPAddress host, int port, byte[] query, int timeoutMs)
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            DisableUdpConnReset(udp);
            using var cts = new CancellationTokenSource(timeoutMs);
            await udp.SendAsync(query, query.Length, new IPEndPoint(host, port));
            try { return (await udp.ReceiveAsync(cts.Token)).Buffer; }
            catch (OperationCanceledException) { return null; }
        }

        private static byte[] BuildPtrQuery(IPAddress ip, ushort id, bool recursion)
        {
            var o = ip.GetAddressBytes();
            var q = new List<byte> { (byte)(id >> 8), (byte)id, (byte)(recursion ? 1 : 0), 0, 0, 1, 0, 0, 0, 0, 0, 0 };
            foreach (var label in new[] { o[3].ToString(), o[2].ToString(), o[1].ToString(), o[0].ToString(), "in-addr", "arpa" })
            { q.Add((byte)label.Length); q.AddRange(Encoding.ASCII.GetBytes(label)); }
            q.AddRange(new byte[] { 0, 0x00, 0x0C, 0x00, 0x01 });   // PTR, IN
            return q.ToArray();
        }

        /// <summary>Returns the first PTR answer's host name (first label only), or null.</summary>
        private static string? ParsePtr(byte[] b)
        {
            if (b.Length < 12 || (b[3] & 0x0F) != 0) return null;   // error / NXDOMAIN
            int qd = (b[4] << 8) | b[5], an = (b[6] << 8) | b[7], pos = 12;
            for (int i = 0; i < qd; i++) { ReadDnsName(b, pos, out pos); pos += 4; }
            for (int i = 0; i < an; i++)
            {
                ReadDnsName(b, pos, out pos);
                int type = (b[pos] << 8) | b[pos + 1];
                int rdlen = (b[pos + 8] << 8) | b[pos + 9];
                pos += 10;
                if (type == 12)
                {
                    var n = FirstLabel(ReadDnsName(b, pos, out _));
                    if (n.Length > 0 && !IPAddress.TryParse(n, out _)) return n;
                }
                pos += rdlen;
            }
            return null;
        }

        private static string ReadDnsName(byte[] b, int pos, out int next)
        {
            var sb = new StringBuilder();
            next = -1;
            int jumps = 0;
            while (pos < b.Length)
            {
                int len = b[pos];
                if (len == 0) { pos++; break; }
                if ((len & 0xC0) == 0xC0)
                {
                    if (next < 0) next = pos + 2;
                    pos = ((len & 0x3F) << 8) | b[pos + 1];
                    if (++jumps > 10) break;
                    continue;
                }
                pos++;
                sb.Append(Encoding.UTF8.GetString(b, pos, len)).Append('.');
                pos += len;
            }
            if (next < 0) next = pos;
            return sb.ToString().TrimEnd('.');
        }

        // ── SSDP / UPnP (TVs, printers, consoles, NAS…) ──────────────────────

        /// <summary>Returns ip -> friendlyName ("" when the device answered but has no readable name).</summary>
        private static async Task<Dictionary<string, string>> DiscoverSsdpAsync(List<LocalNet> nets, CancellationToken ct)
        {
            var locations = new ConcurrentDictionary<string, string>();
            var msearch = Encoding.ASCII.GetBytes(
                "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: ssdp:all\r\n\r\n");

            await Task.WhenAll(nets.Select(async n =>
            {
                try
                {
                    using var udp = new UdpClient(new IPEndPoint(n.Ip, 0));
                    DisableUdpConnReset(udp);
                    await udp.SendAsync(msearch, msearch.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(2500);
                    try
                    {
                        while (true)
                        {
                            var r = await udp.ReceiveAsync(cts.Token);
                            var ip = r.RemoteEndPoint.Address.ToString();
                            var loc = Encoding.UTF8.GetString(r.Buffer).Split("\r\n")
                                .FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase))?[9..].Trim() ?? "";
                            locations.AddOrUpdate(ip, loc, (_, old) => old.Length > 0 ? old : loc);
                        }
                    }
                    catch (OperationCanceledException) { }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log($"   SSDP on {n.Ip}: {ex.GetType().Name}: {ex.Message}");
                }
            }));

            var names = new ConcurrentDictionary<string, string>();
            await Task.WhenAll(locations.Select(async kv =>
            {
                names[kv.Key] = "";
                // only fetch descriptions hosted by the responding device itself
                if (!Uri.TryCreate(kv.Value, UriKind.Absolute, out var uri) || uri.Scheme != "http" || uri.Host != kv.Key) return;
                try
                {
                    var xml = await Http.GetStringAsync(uri, ct);
                    var m = FriendlyNameRx.Match(xml);
                    if (m.Success) names[kv.Key] = WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    // On Android, cleartext HTTP is blocked unless android:usesCleartextTraffic="true" is set
                    Log($"   SSDP {kv.Key}: {ex.GetType().Name}: {ex.Message}");
                }
            }));

            Log($"SSDP: {names.Count} responders: {string.Join(", ", names.Select(x => $"{x.Key}={(x.Value.Length > 0 ? x.Value : "-")}"))}");
            return new Dictionary<string, string>(names);
        }

        // ── ARP table ────────────────────────────────────────────────────────

        private static IEnumerable<string> ReadArpTable()
        {
            var result = new List<string>();
#if WINDOWS
            int size = 0;
            GetIpNetTable(IntPtr.Zero, ref size, false);
            if (size <= 0) return result;
            IntPtr buf = Marshal.AllocHGlobal(size);
            try
            {
                int rc = GetIpNetTable(buf, ref size, false);
                if (rc != 0) { Log($"GetIpNetTable returned error {rc}"); return result; }

                int n = Marshal.ReadInt32(buf);
                for (int i = 0; i < n; i++)
                {
                    IntPtr row = buf + 4 + i * 24;
                    int type = Marshal.ReadInt32(row, 20);
                    if (type != 3 && type != 4) continue;
                    var ip = new IPAddress(BitConverter.GetBytes(Marshal.ReadInt32(row, 16)));
                    var first = ip.GetAddressBytes()[0];
                    if (first >= 224 || ip.GetAddressBytes()[3] == 255) continue;
                    result.Add(ip.ToString());
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
#elif ANDROID
            // /proc/net/arp is readable on Android 9 and below, blocked (access denied) on 10+
            try
            {
                if (File.Exists("/proc/net/arp"))
                {
                    foreach (var line in File.ReadLines("/proc/net/arp").Skip(1))
                    {
                        var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                        if (p.Length >= 4 && p[3] != "00:00:00:00:00:00") result.Add(p[0]);
                    }
                }
            }
            catch (Exception ex) { Log($"   ARP table unavailable: {ex.GetType().Name}: {ex.Message}"); }
#endif
            return result;
        }

#if WINDOWS
        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern int GetIpNetTable(IntPtr pIpNetTable, ref int pdwSize, bool bOrder);
#endif

        // ── Local network info ───────────────────────────────────────────────

        private static readonly object _netLock = new();
        private static List<LocalNet>? _netCache;
        private static DateTime _netCacheTime;
        private static bool _loggedNics;
        private static HashSet<string> _selfIps = new();

        private static List<LocalNet> GetLocalNets()
        {
            lock (_netLock)
            {
                if (_netCache != null && DateTime.UtcNow - _netCacheTime < TimeSpan.FromSeconds(10))
                    return _netCache;

                var fresh = ComputeLocalNets();
                if (fresh.Count > 0 || _netCache == null) _netCache = fresh;
                _netCacheTime = DateTime.UtcNow;
                return _netCache;
            }
        }

        /// <summary>Every IPv4 address that belongs to THIS device (all adapters, incl. virtual ones).</summary>
        private static HashSet<string> GetSelfIps()
        {
            GetLocalNets();
            lock (_netLock) return _selfIps;
        }

        private static List<LocalNet> ComputeLocalNets()
        {
            var list = new List<LocalNet>();
            var virtualNets = new List<LocalNet>();
            var self = new HashSet<string>();

            NetworkInterface[] nics;
            try { nics = NetworkInterface.GetAllNetworkInterfaces(); }
            catch (Exception ex)
            {
                // Android 11+ can deny this (netlink permission)
                Log($"GetAllNetworkInterfaces failed: {ex.GetType().Name}: {ex.Message}");
                nics = Array.Empty<NetworkInterface>();
            }

            foreach (var nic in nics)
            {
                try
                {
                    if (!_loggedNics && nic.OperationalStatus == OperationalStatus.Up)
                        Log($"NIC: '{nic.Name}' | {nic.Description} | {nic.NetworkInterfaceType}");

                    if (nic.OperationalStatus != OperationalStatus.Up) continue;
                    if (nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;

                    var d = (nic.Description + " " + nic.Name).ToLowerInvariant();

                    // Capture/filter layers are not real networks and throw when queried
                    if (d.Contains("npcap") || d.Contains("packet driver") || d.Contains("filter") ||
                        d.Contains("scheduler") || d.Contains("loopback"))
                        continue;

                    bool isVirtual = d.Contains("virtual") || d.Contains("vmware") || d.Contains("hyper-v") || d.Contains("vethernet") ||
                                     d.Contains("wsl") || d.Contains("bluetooth") || d.Contains("tap-") || d.Contains("vpn") || d.Contains("docker");

                    var props = nic.GetIPProperties();
                    IPAddress? gw = null;
                    try
                    {
                        gw = props.GatewayAddresses.FirstOrDefault(g => g.Address.AddressFamily == AddressFamily.InterNetwork
                                                                      && !g.Address.Equals(IPAddress.Any))?.Address;
                    }
                    catch (Exception) { /* gateway list not supported on this platform */ }

                    foreach (var ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        self.Add(ua.Address.ToString());
                        if (ua.Address.GetAddressBytes() is [169, 254, ..]) continue;   // APIPA
                        IPAddress? mask = null;
                        try { mask = ua.IPv4Mask; } catch (Exception) { }
                        (isVirtual ? virtualNets : list).Add(new LocalNet(ua.Address, mask, gw));
                    }
                }
                catch (Exception ex)
                {
                    Log($"   NIC '{nic.Name}' skipped: {ex.GetType().Name}: {ex.Message}");
                }
            }
            _loggedNics = true;

            if (list.Count == 0) list = virtualNets;

#if ANDROID
#pragma warning disable CA1422
            try
            {
                // Android often hides gateway/mask from .NET – ask WifiManager directly (needs ACCESS_WIFI_STATE)
                var wifi = Android.App.Application.Context.GetSystemService(Android.Content.Context.WifiService)
                           as Android.Net.Wifi.WifiManager;
                var dhcp = wifi?.DhcpInfo;
                if (dhcp != null && dhcp.IpAddress != 0)
                {
                    var ip = new IPAddress(BitConverter.GetBytes(dhcp.IpAddress));
                    var gw = dhcp.Gateway != 0 ? new IPAddress(BitConverter.GetBytes(dhcp.Gateway)) : null;
                    var mask = dhcp.Netmask != 0 ? new IPAddress(BitConverter.GetBytes(dhcp.Netmask)) : null;
                    self.Add(ip.ToString());

                    int i = list.FindIndex(n => n.Ip.Equals(ip));
                    if (i >= 0) list[i] = new LocalNet(ip, list[i].Mask ?? mask, list[i].Gateway ?? gw);
                    else list.Add(new LocalNet(ip, mask, gw));
                }
            }
            catch (Exception ex)
            {
                Log($"   WifiManager.DhcpInfo failed (is ACCESS_WIFI_STATE in the manifest?): {ex.GetType().Name}: {ex.Message}");
            }
#pragma warning restore CA1422
#endif

            // Last resort / extra self-detection: ask the OS which local address it would use to reach the LAN.
            // (UDP connect sends nothing; it only picks a route.)
            try
            {
                using var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                s.Connect(IPAddress.Parse("192.0.2.1"), 9);
                if (s.LocalEndPoint is IPEndPoint lep && !IPAddress.IsLoopback(lep.Address))
                {
                    self.Add(lep.Address.ToString());
                    if (list.Count == 0) list.Add(new LocalNet(lep.Address, null, null));
                }
            }
            catch (Exception ex) { Log($"   outbound-address probe failed: {ex.GetType().Name}: {ex.Message}"); }

            if (self.Count > 0) _selfIps = self;
            return list;
        }

        private static bool TryGetBroadcast(LocalNet n, out IPAddress bcast)
        {
            bcast = IPAddress.Broadcast;
            if (n.Mask == null) return false;
            var ip = n.Ip.GetAddressBytes(); var m = n.Mask.GetAddressBytes();
            var b = new byte[4];
            for (int i = 0; i < 4; i++) b[i] = (byte)(ip[i] | ~m[i]);
            bcast = new IPAddress(b);
            return true;
        }

        /// <summary>Usable host addresses of the adapter's subnet, never larger than a /24.</summary>
        private static IEnumerable<IPAddress> GetHostRange(LocalNet n)
        {
            uint ip = ToUInt(n.Ip);
            uint mask = n.Mask != null ? ToUInt(n.Mask) : 0xFFFFFF00;
            if (mask < 0xFFFFFF00) mask = 0xFFFFFF00;
            uint network = ip & mask, broadcast = network | ~mask;
            for (uint a = network + 1; a < broadcast; a++)
                yield return FromUInt(a);
        }

        private static uint ToUInt(IPAddress a) { var b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
        private static IPAddress FromUInt(uint v) => new(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });

        private static void Log(string m)
        {
            System.Diagnostics.Debug.WriteLine($"[Discovery] {m}");
#if ANDROID
            Android.Util.Log.Info("Discovery", m);
#endif
        }
    }
}