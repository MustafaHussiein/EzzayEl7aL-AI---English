using Android.Bluetooth;
using EzzayEl7aL.Services;
using Java.Util;

namespace EzzayEl7aL.Platforms.Android.Services
{
    /// <summary>
    /// Reads a Bluetooth GNSS puck on Android over classic Bluetooth SPP
    /// (Serial Port Profile) — this is what almost every dedicated GNSS puck
    /// (Bad Elf, Garmin GLO, Dual, generic "BT-GPS" units, etc.) speaks.
    ///
    /// Requires the puck already paired in Android's Bluetooth settings —
    /// this class connects to an already-bonded device, it does not do
    /// discovery/pairing itself.
    ///
    /// Manifest requirements (add to Platforms/Android/AndroidManifest.xml):
    ///   &lt;uses-permission android:name="android.permission.BLUETOOTH" android:maxSdkVersion="30" /&gt;
    ///   &lt;uses-permission android:name="android.permission.BLUETOOTH_ADMIN" android:maxSdkVersion="30" /&gt;
    ///   &lt;uses-permission android:name="android.permission.BLUETOOTH_CONNECT" /&gt;
    /// On Android 12+ (API 31+), BLUETOOTH_CONNECT is a runtime "dangerous"
    /// permission and must be requested at runtime — MAUI's Permissions API
    /// has no built-in type for it, so use a custom permission class:
    ///
    ///   public class BluetoothConnectPermission : Permissions.BasePlatformPermission
    ///   {
    ///       public override (string androidPermission, bool isRuntime)[] RequiredPermissions =>
    ///           new[] { ("android.permission.BLUETOOTH_CONNECT", true) };
    ///   }
    ///
    /// and call Permissions.RequestAsync&lt;BluetoothConnectPermission&gt;() before ConnectAsync().
    /// </summary>
    public class AndroidBluetoothGnssSource : IExternalGnssSource, IDisposable
    {
        // Standard Serial Port Profile UUID — used by essentially all
        // classic-Bluetooth NMEA/GNSS devices.
        private static readonly UUID SppUuid = UUID.FromString("00001101-0000-1000-8000-00805F9B34FB");

        private BluetoothSocket? _socket;
        private CancellationTokenSource? _cts;

        public bool HasFix { get; private set; }
        public (double latitude, double longitude)? LastFix { get; private set; }
        public DateTime? LastFixTimeUtc { get; private set; }
        public event Action<double, double>? FixReceived;

        public async Task<bool> ConnectAsync()
        {
            var deviceAddress = Microsoft.Maui.Storage.Preferences.Default.Get("GnssBluetoothAddress", "");
            if (string.IsNullOrWhiteSpace(deviceAddress))
            {
                System.Diagnostics.Debug.WriteLine("🛰️ No GNSS Bluetooth device configured (GnssBluetoothAddress preference is empty).");
                return false;
            }

            var adapter = BluetoothAdapter.DefaultAdapter;
            if (adapter == null)
            {
                System.Diagnostics.Debug.WriteLine("❌ No Bluetooth adapter on this device.");
                return false;
            }

            var device = adapter.BondedDevices?.FirstOrDefault(d => d.Address == deviceAddress);
            if (device == null)
            {
                System.Diagnostics.Debug.WriteLine($"❌ GNSS device {deviceAddress} is not paired. Pair it in Android Bluetooth settings first.");
                return false;
            }

            try
            {
                _socket = device.CreateRfcommSocketToServiceRecord(SppUuid);
                adapter.CancelDiscovery(); // discovery in progress slows/breaks new connections
                await _socket.ConnectAsync();

                _cts = new CancellationTokenSource();
                _ = Task.Run(() => ReadLoop(_cts.Token));

                System.Diagnostics.Debug.WriteLine($"🛰️ GNSS puck connected: {device.Name} ({deviceAddress})");
                return true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ GNSS Bluetooth connect failed: {ex.Message}");
                _socket = null;
                return false;
            }
        }

        private void ReadLoop(CancellationToken ct)
        {
            if (_socket?.InputStream == null) return;
            using var reader = new StreamReader(_socket.InputStream);

            while (!ct.IsCancellationRequested)
            {
                string? line;
                try
                {
                    line = reader.ReadLine();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ GNSS Bluetooth read error: {ex.Message}");
                    break;
                }

                if (line != null && NmeaParser.TryParseFix(line, out var lat, out var lon))
                {
                    HasFix = true;
                    LastFix = (lat, lon);
                    LastFixTimeUtc = DateTime.UtcNow;
                    FixReceived?.Invoke(lat, lon);
                }
            }
        }

        public void Disconnect()
        {
            _cts?.Cancel();
            try { _socket?.Close(); } catch { /* ignore */ }
            _socket = null;
        }

        public void Dispose() => Disconnect();
    }
}
