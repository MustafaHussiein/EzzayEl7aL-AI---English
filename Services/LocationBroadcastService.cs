using System.Collections.ObjectModel;
using EzzayEl7aL.PageModels;
using System.Collections.ObjectModel;
using System.Diagnostics;

namespace EzzayEl7aL.Services
{
    public class LocationBroadcastService
    {
        private bool _isRunning;
        private CancellationTokenSource? _cancellationTokenSource;
        private Task? _broadcastTask;

        // Optional: a USB GNSS dongle (Windows) or Bluetooth GNSS puck (Android).
        // Null/not connected just means "use the platform's own built-in location
        // API" — everything below already handles that as the normal case.
        private readonly IExternalGnssSource? _externalGnss;
        private bool _externalGnssConnected;

        public LocationBroadcastService(IExternalGnssSource? externalGnss = null)
        {
            _externalGnss = externalGnss;
        }

        public async Task StartBroadcastingAsync(
            TimeSpan interval,
            ObservableCollection<ContactManagerPageModel> contacts)
        {
            if (_isRunning) return;

            // ── Permission check ─────────────────────────────────────────
            // On Windows, MAUI Permissions API always returns Unknown and
            // never shows a prompt — the OS handles this silently via the
            // app manifest (Package.appxmanifest must have Location capability).
            // We skip the MAUI permission API on Windows entirely and just
            // attempt to get location; if the OS denies it we get an exception.
            bool permissionOk = false;

#if WINDOWS
            permissionOk = true; // Manifest-gated on Windows; attempt directly
            Debug.WriteLine("🪟 Windows: skipping MAUI permission API, using manifest gate");
#else
            var status = await MediaManager.CheckAndRequestPermissionAsync<Permissions.LocationWhenInUse>();
            permissionOk = status == PermissionStatus.Granted;
            if (!permissionOk)
            {
                await MediaManager.ShowAlert(
<<<<<<< HEAD
                    "Permission Request",
                    "Location permission is required to use this feature.",
                    "OK");
=======
                    "طلب سماحية",
                    "مطلوب السماح للتطبيق باستخدام الموقع",
                    "موافق");
>>>>>>> 802f9e5386b0ad7a7b73fa69e2fcd3440a4ced04
                return;
            }
#endif

            if (!permissionOk) return;

            // Try the external GNSS device once at startup. If it's not plugged
            // in / not paired, this just quietly fails and we fall through to
            // the platform's own built-in location API for every fix — nothing
            // else below needs to know which one is actually supplying data.
            if (_externalGnss != null)
            {
                _externalGnssConnected = await _externalGnss.ConnectAsync();
                Debug.WriteLine(_externalGnssConnected
                    ? "🛰️ External GNSS device connected — using it instead of built-in location."
                    : "🛰️ No external GNSS device found — using built-in location.");
            }

            _isRunning = true;
            _cancellationTokenSource = new CancellationTokenSource();
            // Run loop on background thread
            _broadcastTask = Task.Run(() =>
                BroadcastLoop(interval, contacts, _cancellationTokenSource.Token));

            Debug.WriteLine("📍 Location broadcasting started");
        }

        public void StopBroadcasting()
        {
            if (!_isRunning) return;
            _isRunning = false;
            _cancellationTokenSource?.Cancel();
            try { _broadcastTask?.Wait(TimeSpan.FromSeconds(2)); }
            catch (Exception ex) { Debug.WriteLine($"⚠️ Stop: {ex.Message}"); }
            finally
            {
                _cancellationTokenSource?.Dispose();
                _cancellationTokenSource = null;
            }
            Debug.WriteLine("📍 Location broadcasting stopped");
        }

        // ── Broadcast loop ────────────────────────────────────────────────

        private async Task BroadcastLoop(
            TimeSpan interval,
            ObservableCollection<ContactManagerPageModel> contacts,
            CancellationToken ct)
        {
            while (_isRunning && !ct.IsCancellationRequested)
            {
                try
                {
                    var loc = await GetCurrentLocationAsync();
                    if (loc.HasValue)
                    {
                        await MediaManager.BroadcastLocationToAllContactsAsync(
                            loc.Value.latitude, loc.Value.longitude, contacts);
                        Debug.WriteLine($"📍 Broadcast: {loc.Value.latitude:F5}, {loc.Value.longitude:F5}");

                        // Fire-and-forget: cache the map tiles around where we are RIGHT NOW,
                        // while we (presumably) have a connection, so the offline map already
                        // has this area even if nobody opened the map screen for it.
                        _ = OfflineMapTiles.PrewarmAroundAsync(loc.Value.latitude, loc.Value.longitude);
                    }
                    else
                    {
                        Debug.WriteLine("⚠️ No location available for broadcast");
                    }

                    await Task.Delay(interval, ct);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Broadcast error: {ex.GetType().Name} – {ex.Message}");
                    try { await Task.Delay(5_000, ct); } catch { break; }
                }
            }
            Debug.WriteLine("📍 Broadcast loop ended");
        }

        // ── Location acquisition ──────────────────────────────────────────

        public async Task<(double latitude, double longitude)?> GetCurrentLocationAsync()
        {
            // Prefer the external GNSS device if it's connected and its last fix
            // is recent (older than ~10s likely means the puck/dongle lost signal
            // or was unplugged, so we fall back rather than broadcast a stale spot).
            if (_externalGnssConnected && _externalGnss?.LastFix is { } fix
                && _externalGnss.LastFixTimeUtc is { } fixTime
                && DateTime.UtcNow - fixTime < TimeSpan.FromSeconds(10))
            {
                return fix;
            }

            try
            {
#if WINDOWS
                return await GetWindowsLocationAsync();
#else
                return await GetMobileLocationAsync();
#endif
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ GetCurrentLocation: {ex.GetType().Name} – {ex.Message}");
                return null;
            }
        }

#if WINDOWS
        private async Task<(double, double)?> GetWindowsLocationAsync()
        {
            // ── Step 1: try last known (fast, no GPS warm-up) ─────────────
            try
            {
                var last = await Geolocation.Default.GetLastKnownLocationAsync();
                if (last != null && DateTime.UtcNow - last.Timestamp < TimeSpan.FromMinutes(5))
                {
                    Debug.WriteLine($"✅ Last known: {last.Latitude}, {last.Longitude}");
                    return (last.Latitude, last.Longitude);
                }
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ Last-known: {ex.Message}"); }

            // ── Step 2: fresh GPS fix ─────────────────────────────────────
            try
            {
                Debug.WriteLine("📍 Windows: requesting fresh location...");
                var req = new GeolocationRequest(GeolocationAccuracy.Medium,
                                                 TimeSpan.FromSeconds(15));
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                var loc = await Geolocation.Default.GetLocationAsync(req, cts.Token);
                if (loc != null)
                {
                    Debug.WriteLine($"✅ Fresh: {loc.Latitude}, {loc.Longitude}");
                    return (loc.Latitude, loc.Longitude);
                }
            }
            catch (FeatureNotSupportedException)
            {
                await ShowAlertOnce("Location Not Supported",
                    "هذا الجهاز لا يدعم خدمات الموقع.");
                return null;
            }
            catch (FeatureNotEnabledException)
            {
                // ── KEY FIX: show actionable Windows-specific instructions ──
<<<<<<< HEAD
                await ShowAlertOnce("Location Service Not Enabled",
=======
                await ShowAlertOnce("خدمة الموقع غير مفعلة",
>>>>>>> 802f9e5386b0ad7a7b73fa69e2fcd3440a4ced04
                    "EzzayEl7aL needs Location access.\n\n" +
                    "Enable it in Windows Settings:\n" +
                    "  Settings → Privacy & Security → Location\n" +
                    "  1. Turn ON \"Location services\"\n" +
                    "  2. Turn ON \"Let apps access your location\"\n" +
                    "  3. Scroll down and allow this app\n\n" +
                    "Then restart the app.");
                return null;
            }
            catch (PermissionException)
            {
<<<<<<< HEAD
                await ShowAlertOnce("Location Permission Denied",
                    "Location access has been denied.\n\n" +
                    "Please enable location access for this app in Windows Settings.");
=======
                await ShowAlertOnce("السماح بالمكان مرفوض",
                    "تم رفض الوصول إلى الموقع.\n\n" +
                    "انتقل إلى إعدادات Windows → الخصوصية والأمان → الموقع\n" +
                    "وقم بتمكين الوصول لهذا التطبيق.");
>>>>>>> 802f9e5386b0ad7a7b73fa69e2fcd3440a4ced04
                return null;
            }
            catch (TaskCanceledException)
            {
                Debug.WriteLine("⏰ Windows location timed out");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Windows location error: {ex.GetType().Name} – {ex.Message}");
            }

            // ── Step 3: stale last-known better than nothing ──────────────
            try
            {
                var last = await Geolocation.Default.GetLastKnownLocationAsync();
                if (last != null)
                {
                    Debug.WriteLine($"⚠️ Using stale last-known: {last.Latitude}, {last.Longitude}");
                    return (last.Latitude, last.Longitude);
                }
            }
            catch { /* ignore */ }

            return null;
        }
#endif

        private async Task<(double, double)?> GetMobileLocationAsync()
        {
            try
            {
                var req = new GeolocationRequest(GeolocationAccuracy.Medium,
                                                 TimeSpan.FromSeconds(30));
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
                var loc = await Geolocation.GetLocationAsync(req, cts.Token);
                if (loc != null)
                {
                    Debug.WriteLine($"✅ Mobile fresh: {loc.Latitude}, {loc.Longitude}");
                    return (loc.Latitude, loc.Longitude);
                }
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ Mobile fresh failed: {ex.Message}"); }

            // fallback
            try
            {
                var last = await Geolocation.GetLastKnownLocationAsync();
                if (last != null) return (last.Latitude, last.Longitude);
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ Mobile last-known: {ex.Message}"); }

            return null;
        }

        // ── Alert throttle (once per minute) ─────────────────────────────

        private static DateTime _lastAlert = DateTime.MinValue;

        private static async Task ShowAlertOnce(string title, string message)
        {
            if (DateTime.Now - _lastAlert < TimeSpan.FromMinutes(1)) return;
            _lastAlert = DateTime.Now;
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                try { await Shell.Current.DisplayAlert(title, message, "موافق"); }
                catch (Exception ex) { Debug.WriteLine($"Alert failed: {ex.Message}"); }
            });
        }
    }
}