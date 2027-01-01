using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;

namespace EzzayEl7aL.Services
{
    /// <summary>What a device adds to its discovery "hello".</summary>
    public record HelloKeys(string K, string E, long S, string G);

    /// <summary>
    /// Standard end-to-end encryption between app peers.
    /// Identity: ECDSA P-256 (kept in SecureStorage). Session: new ECDH P-256 key every app start, signed by the identity.
    /// Data: AES-256-GCM, one key per direction, counter nonce, replay protection.
    /// </summary>
    public static class SecureChannel
    {
        public const int Overhead = 25;          // 1 channel + 8 counter + 16 tag
        public const byte Tcp = 0, Udp = 1;
        private const int Window = 4096;

        private sealed class Session
        {
            public string DeviceId = "", PeerEph = "";
            public byte[] Identity = Array.Empty<byte>();
            public AesGcm Send = null!, Receive = null!;
            public readonly long[] SendCounter = new long[2];
            public readonly long[] Highest = new long[2];
            public readonly long[][] Seen = { new long[Window], new long[Window] };
            public long LastHello;
        }

        private static readonly object Gate = new();
        private static readonly Dictionary<string, Session> Sessions = new();     // by IP
        private static readonly ECDsa Identity = LoadIdentity();
        private static readonly ECDiffieHellman Ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        private static readonly byte[] IdentityPublic = Identity.ExportSubjectPublicKeyInfo();
        private static readonly byte[] EphemeralPublic = Ephemeral.PublicKey.ExportSubjectPublicKeyInfo();

        private static ECDsa LoadIdentity()
        {
            var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var saved = Task.Run(() => SecureStorage.Default.GetAsync("identity_key")).GetAwaiter().GetResult();
            if (saved != null) key.ImportPkcs8PrivateKey(Convert.FromBase64String(saved), out _);
            else Task.Run(() => SecureStorage.Default.SetAsync("identity_key",
                     Convert.ToBase64String(key.ExportPkcs8PrivateKey()))).GetAwaiter().GetResult();
            return key;
        }

        // ── Handshake (carried by discovery) ─────────────────────────────

        public static HelloKeys CreateHello()
        {
            long time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            lock (Gate)
                return new HelloKeys(Convert.ToBase64String(IdentityPublic), Convert.ToBase64String(EphemeralPublic), time,
                    Convert.ToBase64String(Identity.SignData(SignedPart(EphemeralPublic, time), HashAlgorithmName.SHA256)));
        }

        /// <summary>Checks a peer's hello and creates the session keys. False = do not trust this packet.</summary>
        public static bool Register(string ip, string deviceId, string k, string e, long time, string g)
        {
            try
            {
                byte[] identity = Convert.FromBase64String(k), eph = Convert.FromBase64String(e);
                using var verifier = ECDsa.Create();
                verifier.ImportSubjectPublicKeyInfo(identity, out _);
                if (!verifier.VerifyData(SignedPart(eph, time), Convert.FromBase64String(g), HashAlgorithmName.SHA256))
                    return false;

                lock (Gate)
                {
                    // Trust on first use: a device can never silently change its identity key.
                    string pin = Preferences.Default.Get("pin:" + deviceId, "");
                    if (pin.Length > 0 && pin != k) return false;

                    ip = Normalize(ip);
                    long now = Environment.TickCount64;
                    Sessions.TryGetValue(ip, out var old);
                    if (old != null && old.DeviceId != deviceId && now - old.LastHello < 60_000) return false;

                    long lastTime = Preferences.Default.Get("time:" + deviceId, 0L);
                    bool same = old != null && old.PeerEph == e;
                    if (same) { if (time >= lastTime) old!.LastHello = now; }
                    else
                    {
                        if (time <= lastTime) return false;        // an old hello being replayed
                        using var peer = ECDiffieHellman.Create();
                        peer.ImportSubjectPublicKeyInfo(eph, out _);
                        Sessions[ip] = new Session
                        {
                            DeviceId = deviceId, PeerEph = e, Identity = identity, LastHello = now,
                            Send = NewAes(peer.PublicKey, EphemeralPublic),   // each direction has its own key
                            Receive = NewAes(peer.PublicKey, eph),
                        };
                    }
                    Preferences.Default.Set("pin:" + deviceId, k);
                    Preferences.Default.Set("time:" + deviceId, Math.Max(time, lastTime));
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>Both people should see the same code. Compare it once, in person.</summary>
        public static string? SafetyCode(string ip)
        {
            lock (Gate)
            {
                if (!Sessions.TryGetValue(Normalize(ip), out var s)) return null;
                var (a, b) = IdentityPublic.AsSpan().SequenceCompareTo(s.Identity) < 0
                    ? (IdentityPublic, s.Identity) : (s.Identity, IdentityPublic);
                return Convert.ToHexString(SHA256.HashData(a.Concat(b).ToArray()))[..16];
            }
        }

        // ── Data ─────────────────────────────────────────────────────────

        /// <summary>True once discovery has exchanged keys with this address.</summary>
        public static bool HasSession(string ip)
        {
            lock (Gate) return Sessions.ContainsKey(Normalize(ip));
        }

        public static byte[] Seal(string ip, byte[] data, byte channel)
        {
            lock (Gate)
            {
                var s = Find(ip);
                var packet = new byte[data.Length + Overhead];
                packet[0] = channel;
                BinaryPrimitives.WriteInt64BigEndian(packet.AsSpan(1), ++s.SendCounter[channel]);
                Span<byte> nonce = stackalloc byte[12];
                packet.AsSpan(0, 9).CopyTo(nonce);
                s.Send.Encrypt(nonce, data, packet.AsSpan(9, data.Length), packet.AsSpan(9 + data.Length, 16));
                return packet;
            }
        }

        /// <summary>Throws if the packet is from someone else, was changed, or is a replay.</summary>
        public static byte[] Open(string ip, byte[] packet)
        {
            if (packet.Length < Overhead || packet[0] > Udp) throw new CryptographicException("Bad packet");
            lock (Gate)
            {
                var s = Find(ip);
                int c = packet[0], length = packet.Length - Overhead;
                long n = BinaryPrimitives.ReadInt64BigEndian(packet.AsSpan(1));
                if (n <= 0 || n <= s.Highest[c] - Window || s.Seen[c][n % Window] == n)
                    throw new CryptographicException("Replayed or too old");

                Span<byte> nonce = stackalloc byte[12];
                packet.AsSpan(0, 9).CopyTo(nonce);
                var data = new byte[length];
                s.Receive.Decrypt(nonce, packet.AsSpan(9, length), packet.AsSpan(9 + length, 16), data);

                s.Seen[c][n % Window] = n;               // remember only after the tag was verified
                s.Highest[c] = Math.Max(s.Highest[c], n);
                return data;
            }
        }

        // ── Helpers ──────────────────────────────────────────────────────

        private static Session Find(string ip) =>
            Sessions.TryGetValue(Normalize(ip), out var s) ? s
                : throw new CryptographicException($"No secure session with {ip} yet (wait for discovery).");

        private static AesGcm NewAes(ECDiffieHellmanPublicKey peer, byte[] senderEph) =>
            new(Ephemeral.DeriveKeyFromHash(peer, HashAlgorithmName.SHA256, null, senderEph), 16);

        private static byte[] SignedPart(byte[] eph, long time) => eph.Concat(BitConverter.GetBytes(time)).ToArray();

        private static string Normalize(string ip) =>
            IPAddress.TryParse(ip, out var a) && a.IsIPv4MappedToIPv6 ? a.MapToIPv4().ToString() : ip;
    }
}
