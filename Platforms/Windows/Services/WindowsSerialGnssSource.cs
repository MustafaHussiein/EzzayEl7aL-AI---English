using System.IO.Ports;
using EzzayEl7aL.Services;

namespace EzzayEl7aL.Platforms.Windows.Services
{
    /// <summary>
    /// Reads a USB GNSS dongle on Windows. Almost every such dongle enumerates
    /// as a virtual serial (COM) port and streams plain-text NMEA sentences —
    /// this does not need a special driver beyond whatever the dongle ships
    /// its USB-to-serial chip with (commonly CP210x, CH340, or FTDI).
    ///
    /// Configure the port via Preferences the same way the app already does
    /// for VoiceAgentServerIP (see MainPage.OnChangeServerIpClicked for the
    /// existing pattern this mirrors).
    /// </summary>
    public class WindowsSerialGnssSource : IExternalGnssSource, IDisposable
    {
        private SerialPort? _port;
        private CancellationTokenSource? _cts;

        public bool HasFix { get; private set; }
        public (double latitude, double longitude)? LastFix { get; private set; }
        public DateTime? LastFixTimeUtc { get; private set; }
        public event Action<double, double>? FixReceived;

        public Task<bool> ConnectAsync()
        {
            var portName = Microsoft.Maui.Storage.Preferences.Default.Get("GnssComPort", "");
            var baudRate = Microsoft.Maui.Storage.Preferences.Default.Get("GnssBaudRate", 9600);

            if (string.IsNullOrWhiteSpace(portName))
            {
                System.Diagnostics.Debug.WriteLine("🛰️ No GNSS COM port configured (GnssComPort preference is empty).");
                return Task.FromResult(false);
            }

            try
            {
                _port = new SerialPort(portName, baudRate)
                {
                    NewLine = "\n",
                    ReadTimeout = 5000,
                };
                _port.Open();

                _cts = new CancellationTokenSource();
                _ = Task.Run(() => ReadLoop(_cts.Token));

                System.Diagnostics.Debug.WriteLine($"🛰️ GNSS dongle connected on {portName} @ {baudRate} baud.");
                return Task.FromResult(true);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ GNSS serial open failed on {portName}: {ex.Message}");
                _port = null;
                return Task.FromResult(false);
            }
        }

        private void ReadLoop(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested && _port is { IsOpen: true })
            {
                string? line;
                try
                {
                    line = _port.ReadLine();
                }
                catch (TimeoutException)
                {
                    continue; // no data this cycle — dongle may not have a fix yet
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ GNSS serial read error: {ex.Message}");
                    break;
                }

                if (NmeaParser.TryParseFix(line, out var lat, out var lon))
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
            try { _port?.Close(); } catch { /* ignore */ }
            _port = null;
        }

        public void Dispose() => Disconnect();
    }
}
