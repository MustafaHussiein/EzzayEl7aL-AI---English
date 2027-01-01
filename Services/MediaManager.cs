using EzzayEl7aL.Models;
using System.Collections.ObjectModel;
using System.Diagnostics;
using MessageModel = EzzayEl7aL.Models.Message;

namespace EzzayEl7aL.Services;

public static class MediaManager
{
    private static readonly object _lock = new();
    public static bool IsInitialized { get; private set; } = false;
    // UNIFIED EVENTS
    public static event Action<MessageModel>? MessageReceived;
    public static event Action<MessageModel>? RecordingReceived;
    public static event Action<MessageModel>? FileReceived;
    public static event Action<MessageModel>? CallEventOccurred;
    public static event Action<string, string>? NotificationRequested;
    public static event Action<string, string, DateTime>? ContactActivityUpdated;
    public static event Action<ContactManagerPageModel>? ContactLocationUpdated;

    private static bool _eventsInitialized = false;

    // TCP SERVERS (for Text, Files, Recordings)
    public static TcpServer? _messageServer;

    // UDP SERVERS (for Audio/Video Calls and Geo)
    public static UdpServer? _audioCallServer;
    public static UdpServer? _videoCallServer;
    public static UdpServer? _geoMessageServer;
    public static UdpServer? _probeServer;   // answers/sends network quality probes

    public static ObservableCollection<ContactManagerPageModel> Contacts = new ObservableCollection<ContactManagerPageModel>();

    public static void setContacts(ObservableCollection<ContactManagerPageModel> c) => Contacts = c;

    // Updated Ports Dictionary
    public static Dictionary<string, int> Ports = new()
    {
        { "AudioCall", 8000 },      // UDP
        { "VideoCall", 8001 },      // UDP
        { "Message", 8002 },    // TCP
        { "GeoMessage", 8005 },     // UDP
        { "NetProbe", 8010 }        // UDP - bandwidth/latency probe (8006 is used by Discovery)
    };
    private static INotificationService? _notificationService;
    public static void SetNotificationService(INotificationService svc)
        => _notificationService = svc;
    private static MediaCallManagerPageModel? _mediaCallManagerPageModel;
    public static void setmediaCallManager(MediaCallManagerPageModel m) => _mediaCallManagerPageModel = m;

    private static MediaRecordManagerPageModel? _mediaRecordManagerPageModel;
    public static void setmediaRecordManager(MediaRecordManagerPageModel m) => _mediaRecordManagerPageModel = m;

    private static MessageStorageService? _storage;

    public static void InitializeSingletonServices()
    {
        if (IsInitialized) return; // ✅ Idempotent
        IsInitialized = true;
        // Initialize UDP server for Geo Location
        if (_geoMessageServer == null)
        {
            _geoMessageServer = new UdpServer(Ports["GeoMessage"], UdpServer.ServerMode.Geo);
            _geoMessageServer.LocationPacketReceived += _geoMessageServer.HandleLocationPacket;
            _geoMessageServer.Start();
            Debug.WriteLine("✅ Geo UDP Server initialized");
        }

        // Initialize UDP probe server (always listening so the peer can measure the link to us)
        if (_probeServer == null)
        {
            try
            {
                _probeServer = new UdpServer(Ports["NetProbe"], UdpServer.ServerMode.Probe);
                _probeServer.Start();
                Debug.WriteLine("✅ Network probe UDP Server initialized");
            }
            catch (Exception ex)
            {
                // The probe is optional: without it calls simply run on the default profile
                _probeServer = null;
                Debug.WriteLine($"⚠️ Probe server unavailable, using default profile: {ex.Message}");
            }
        }

        // Initialize TCP server for Text Messages
        if (_messageServer == null)
        {
            _messageServer = new TcpServer(Ports["Message"]);
            _messageServer.OnFileReceived += HandleFileReceived;
            _messageServer.OnVideoComplete += HandleRecordedPacket;
            _messageServer.OnAudioComplete += HandleRecordedPacket;
            _messageServer.OnCallRequestReceived += _mediaCallManagerPageModel.OnCallReceived;
            _messageServer.Start();
            Debug.WriteLine("✅ Messaging TCP Server initialized");
        }
        // Initialize unified event handling ONCE
        if (!_eventsInitialized)
        {
            SetupUnifiedEventHandling();
            _eventsInitialized = true;
        }

        _storage = new MessageStorageService();
        InitializeLocationTracking();
        _mediaRecordManagerPageModel.setContacts(Contacts);
        Debug.WriteLine("✅ All services initialized (TCP: Text/Files/Recordings | UDP: Calls/Geo)");
    }
    public static void InitializeVideoCallServices()
    {
        // Initialize UDP servers for Video Calls


        if (_videoCallServer != null) _videoCallServer.Stop();
        _videoCallServer = new UdpServer(Ports["VideoCall"], UdpServer.ServerMode.VideoCall);
        _videoCallServer.CurrentProfile = CurrentProfile;
        _videoCallServer.CallPacketReceived -= _videoCallServer.HandleVideoPacket;
        _videoCallServer.VideoPlay -= _mediaCallManagerPageModel._playVid;
        _videoCallServer.CallPacketReceived += _videoCallServer.HandleVideoPacket;
        _videoCallServer.VideoPlay += _mediaCallManagerPageModel._playVid;
        _videoCallServer.Start();
        Debug.WriteLine("✅ Video Call UDP Server initialized");
    }
    public static void InitializeAudioCallServices()
    {
        // Initialize UDP servers for Audio Calls
        if (_audioCallServer != null) _audioCallServer.Stop();
        _audioCallServer = new UdpServer(Ports["AudioCall"], UdpServer.ServerMode.AudioCall);
        _audioCallServer.CurrentProfile = CurrentProfile;
        // UdpServer.RunServer already calls HandleAudioPacket for ServerMode.AudioCall; subscribing it to
        // CallPacketReceived too made every packet get handled twice.
        _audioCallServer.AudioPlay -= _mediaCallManagerPageModel._playAud;
        _messageServer.EndReceivedCall -= _mediaCallManagerPageModel.StopCallByAnotherSide;
        _audioCallServer.AudioPlay += _mediaCallManagerPageModel._playAud;
        _messageServer.EndReceivedCall += _mediaCallManagerPageModel.StopCallByAnotherSide;
        _audioCallServer.Start();
        Debug.WriteLine("✅ Audio Call UDP Server initialized");
    }
    // ═══════════════════════════════════════════════════════════════════════
    //  PATCH: Replace CheckAndRequestPermissionAsync in MediaManager.cs
    //
    //  BUG: The original code declares a NEW local 'status' variable inside
    //  the lambda with 'var status = ...', which shadows the outer 'status'.
    //  The outer variable is never assigned, so it always stays at its
    //  default value of PermissionStatus.Unknown.
    //
    //  FIX 1 (recommended): Use InvokeOnMainThreadAsync<T> which returns
    //  the value, so no outer variable shadowing is possible.
    //
    //  FIX 2: On Windows, LocationWhenInUse is not a real permission —
    //  always return Granted so the app doesn't get stuck.
    // ═══════════════════════════════════════════════════════════════════════

    public static async Task<PermissionStatus> CheckAndRequestPermissionAsync<T>()
        where T : Permissions.BasePermission, new()
    {
#if WINDOWS
    // Windows does not enforce runtime location/mic permissions the same way.
    // Permissions.CheckStatusAsync always returns Unknown on WinUI.
    // Return Granted so the call path continues normally.
    var permType = typeof(T);
    if (permType == typeof(Permissions.LocationWhenInUse) ||
        permType == typeof(Permissions.LocationAlways)    ||
        permType == typeof(Permissions.Microphone)        ||
        permType == typeof(Permissions.Camera))
    {
        return PermissionStatus.Granted;
    }
#endif

        // FIX: Use the return value of InvokeOnMainThreadAsync instead of
        // a captured variable — no lambda shadowing possible.
        return await MainThread.InvokeOnMainThreadAsync(async () =>
        {
            var status = await Permissions.CheckStatusAsync<T>();
            if (status != PermissionStatus.Granted)
                status = await Permissions.RequestAsync<T>();
            return status;
        });
    }
    public static async Task ShowAlert(string title, string message, string cancel)
    {
        try
        {
            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                await Shell.Current.DisplayAlert(title, message, cancel);
            });
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error showing alert: {ex.Message}");
        }
    }
    // Event setup with proper message storage
    private static void SetupUnifiedEventHandling()
    {
        // ✅ FIX 1: Subscribe _notificationService ONCE here at setup time,
        // NOT inside the message handler where it accumulates on every message
        NotificationRequested += (title, msg) => _notificationService?.Show(title, msg);

        if (_messageServer != null)
        {
            _messageServer.OnMessageReceived += async (message) =>
            {
                try
                {
                    if (!message.IsFromSender)
                    {
                        var contact = Contacts.FirstOrDefault(c => c.IPAddress == message.FromIP);
                        string contactIdentifier = contact?.Id.ToString() ?? message.FromIP;

                        await _storage.SaveMessageAsync(contactIdentifier, message);
                        MessageReceived?.Invoke(message);
                        TriggerContactActivityUpdated(message.FromIP, message.Text, message.Timestamp);

                        // ✅ FIX 2: Show contact name, not raw IP
                        string senderName = contact?.Name ?? message.FromIP;
                        NotificationRequested?.Invoke(
                            "💬 New Message",
                            $"{senderName}: {message.Text}");

                        Debug.WriteLine($"✅ Received text message saved and forwarded: {message.Text}");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Error in message handling: {ex.Message}");
                }
            };
        }

        // ✅ FIX 3: Listen to call events and show notification for them too
        CallEventOccurred += (callMessage) =>
        {
            try
            {
                // Only notify for incoming calls (not ones we initiated)
                if (!callMessage.IsFromSender)
                {
                    var contact = Contacts.FirstOrDefault(c => c.IPAddress == callMessage.FromIP);
                    string senderName = contact?.Name ?? callMessage.FromIP;

                    // Determine icon from call text
                    string icon = callMessage.Text.Contains("📹") ? "📹" : "🎵";

                    NotificationRequested?.Invoke(
                        $"{icon} Incoming Call",
                        $"{senderName} is calling you");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Call notification error: {ex.Message}");
            }
        };

        // ✅ Also notify for received recordings
        RecordingReceived += (recordingMessage) =>
        {
            try
            {
                if (!recordingMessage.IsFromSender)
                {
                    var contact = Contacts.FirstOrDefault(c => c.IPAddress == recordingMessage.FromIP);
                    string senderName = contact?.Name ?? recordingMessage.FromIP;
                    bool isVideo = recordingMessage.Text?.Contains("video") == true;
                    string icon = isVideo ? "🎬" : "🎵";

                    NotificationRequested?.Invoke(
                        $"{icon} New Recording",
                        $"{senderName} sent you a {(isVideo ? "video" : "audio")} recording");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Recording notification error: {ex.Message}");
            }
        };
    }
    public static void TriggerContactActivityUpdated(string ipAddress, string activity, DateTime timestamp)
    {
        ContactActivityUpdated?.Invoke(ipAddress, activity, timestamp);
    }
    public static void TriggerCallEvent(string fromIP, string callText, bool isFromSender)
    {
        var msg = new MessageModel
        {
            Type = MessageType.Call, // add this enum value — see below
            Text = callText,
            IsFromSender = isFromSender,
            FromIP = fromIP,
            Timestamp = DateTime.Now,
            DeliveryStatus = MessageDeliveryStatus.Delivered
        };
        CallEventOccurred?.Invoke(msg);
    }
    public static void TriggerNotificationRequested(string title, string message)
    {
        NotificationRequested?.Invoke(title, message);
    }

    public static void HandleRecordedPacket(Message message)
    {
        try
        {
            if (_messageServer?.RV == null || _messageServer?.RA == null)
            {
                Debug.WriteLine("⚠️ Null RV or RA collections, skipping packet handling");
                return;
            }
            //var id = Contacts.FirstOrDefault(c => c.IPAddress == message.FromIP).Id;
            lock (_lock)
            {
                if (_messageServer.videoComplete && _messageServer.audioComplete)
                {
                    _mediaRecordManagerPageModel.ResetRecordingSession();
                    var msg = _mediaRecordManagerPageModel.ProcessCompleteRecording(RecordingType.VideoWithAudio, true, true, message);
                    if (msg != null)
                    {
                        RecordingReceived.Invoke(msg);
                        TriggerContactActivityUpdated(msg.FromIP, $"received a video record: {msg.FileName}", msg.Timestamp);

                        Debug.WriteLine("✅ Video+Audio recording processed");
                    }

                }
                else if (_messageServer.audioComplete && _messageServer.RV.Count == 0)
                {
                    _mediaRecordManagerPageModel.ResetRecordingSession();
                    var msg = _mediaRecordManagerPageModel.ProcessCompleteRecording(RecordingType.AudioOnly, true, true, message);
                    if (msg != null)
                    {
                        RecordingReceived.Invoke(msg);
                        TriggerContactActivityUpdated(msg.FromIP, $"received an audio record: {msg.FileName}", msg.Timestamp);

                        Debug.WriteLine("✅ Audio recording processed");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error in HandleRecordedPacket: {ex}");
        }
    }

    //  Send text message via TCP - Save only once and trigger event for sender
    public static async Task<bool> SendTextMessageAsync(string message, string targetIP)
    {
        try
        {
            if (_messageServer != null)
            {
                var messageObj = new Message
                {
                    Type = MessageType.Text,
                    Text = message,
                    IsFromSender = true,
                    Timestamp = DateTime.Now,
                    DeliveryStatus = MessageDeliveryStatus.Sending
                };

                bool success = await _messageServer.SendTextMessageAsync(message, targetIP);

                if (success)
                {
                    messageObj.DeliveryStatus = MessageDeliveryStatus.Sent;

                    // Trigger event so sender's UI updates
                    MessageReceived?.Invoke(messageObj);

                    Debug.WriteLine($"✅ Text message sent via TCP to {targetIP}");
                }
                else
                {
                    messageObj.DeliveryStatus = MessageDeliveryStatus.Failed;
                }

                return success;
            }
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error sending text message: {ex.Message}");
            return false;
        }
    }

    private static async void HandleFileReceived(MessageModel fileMessage)
    {
        try
        {
            var contact = Contacts.FirstOrDefault(c => c.IPAddress == fileMessage.FromIP);
            string contactIdentifier = contact?.Id.ToString() ?? fileMessage.FromIP;
            await _storage.SaveMessageAsync(contactIdentifier, fileMessage);
            FileReceived?.Invoke(fileMessage);
            NotificationRequested?.Invoke("New File", $"File received: {fileMessage.FileName}");
            TriggerContactActivityUpdated(fileMessage.FromIP, $"received a file: {fileMessage.FileName}", fileMessage.Timestamp);
            Debug.WriteLine($"✅ File received via TCP and forwarded: {fileMessage.FileName}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error in file handling: {ex.Message}");
        }
    }

    // Send file via TCP
    public static async Task<bool> SendFileAsync(string filePath, FileInfo? fileInfo, byte[] fileData, string targetIP, Message fileMessage)
    {
        try
        {
            if (_messageServer != null && File.Exists(filePath))
            {
                bool success = await _messageServer.SendFileAsync(fileMessage.FileName, fileData, targetIP);

                if (success)
                {
                    Debug.WriteLine($"✅ File sent via TCP: {fileMessage.FileName}");
                }

                return success;
            }
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error sending file: {ex.Message}");
            return false;
        }
    }

    // Broadcast location to all contacts via UDP
    public static async Task BroadcastLocationToAllContactsAsync(double latitude, double longitude,
        ObservableCollection<ContactManagerPageModel> contacts)
    {
        try
        {
            foreach (var contact in contacts)
            {
                await _geoMessageServer.BroadcastLocationAsync(
                    latitude,
                    longitude,
                    contact.IPAddress,
                    Ports["GeoMessage"]);
            }

            Debug.WriteLine($"📍 Location broadcast via UDP to {contacts.Count} contacts");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Location broadcast error: {ex.Message}");
        }
    }
    // Initialize location tracking via UDP
    public static void InitializeLocationTracking()
    {
        if (_geoMessageServer != null)
        {
            _geoMessageServer.OnLocationReceived += OnContactLocationUpdated;
            Debug.WriteLine("✅ Location tracking initialized (UDP)");
        }
    }

    private static void OnContactLocationUpdated(string contactIP, double latitude, double longitude, DateTime timestamp)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            try
            {
                var contact = Contacts.FirstOrDefault(c => c.IPAddress == contactIP);
                if (contact != null)
                {
                    contact.Latitude = latitude;
                    contact.Longitude = longitude;
                    contact.LastLocationUpdate = timestamp;

                    ContactLocationUpdated?.Invoke(contact);
                    Debug.WriteLine($"📍 Updated location for {contact.Name} via UDP");
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error updating contact location: {ex.Message}");
            }
        });
    }
    // Stop all services
    public static void StopSingletonServices()
    {
        IsInitialized = false;
        Debug.WriteLine("🛑 Stopping all services...");

        // Stop TCP servers
        _messageServer?.Stop();
        _geoMessageServer?.Stop();
        _probeServer?.Stop();
        _probeServer = null;

        Debug.WriteLine("✅ All services stopped");
    }
    public static void StopScopedServices()
    {
        Debug.WriteLine("🛑 Stopping call services...");
        if (_messageServer != null)
        {
            // Unsubscribe safely regardless of other servers
            _messageServer.EndReceivedCall -= _mediaCallManagerPageModel.StopCallByAnotherSide;
        }

        _audioCallServer?.Stop();
        _audioCallServer = null;

        _videoCallServer?.Stop();
        _videoCallServer = null;
        if (_videoCallServer != null && _audioCallServer != null && _messageServer != null)
        {
            _messageServer.EndReceivedCall -= _mediaCallManagerPageModel.StopCallByAnotherSide;
            _audioCallServer?.Stop();
            _audioCallServer = null;
            _videoCallServer?.Stop();
            _videoCallServer = null;
        }
    }
    // ═══════════════════════════════════════════════════════════════════════
    //  Network adaptation (bandwidth / latency probe -> NetworkProfile)
    // ═══════════════════════════════════════════════════════════════════════
    public static NetworkProfile CurrentProfile { get; private set; } = NetworkProfile.Default;
    public static event Action<NetworkProfile>? NetworkProfileChanged;

    private static readonly object _netLock = new();
    private static int _netUsers;                 // audio + video calls share one probe loop
    private static CancellationTokenSource? _netCts;
    private static int _upgradeVotes;
    private const int AdaptationIntervalMs = 8000;

    private static void ApplyProfile(NetworkProfile p)
    {
        bool changed = p.Tier != CurrentProfile.Tier;
        CurrentProfile = p;
        if (_videoCallServer != null) _videoCallServer.CurrentProfile = p;
        if (_audioCallServer != null) _audioCallServer.CurrentProfile = p;
        if (changed)
        {
            Debug.WriteLine($"📶 Network profile -> {p.Tier} ({p.VideoWidth}x{p.VideoHeight} @ {p.VideoFps}fps, q{p.JpegQuality})");
            NetworkProfileChanged?.Invoke(p);
        }
    }

    /// <summary>
    /// Called by Audio/Video Startcalling. Returns the current profile IMMEDIATELY so the call (and its
    /// audio) starts without waiting for the measurement. The first caller kicks off a background full
    /// probe plus the periodic re-check; results arrive through NetworkProfileChanged.
    /// Every call must be paired with EndNetworkAdaptation().
    /// </summary>
    public static Task<NetworkProfile> BeginNetworkAdaptationAsync(string targetIp)
    {
        bool first;
        CancellationToken ct;
        lock (_netLock)
        {
            first = _netUsers++ == 0;
            if (first) { _netCts?.Cancel(); _netCts = new CancellationTokenSource(); _upgradeVotes = 0; }
            ct = _netCts!.Token;
        }

        if (first && _probeServer != null && !string.IsNullOrEmpty(targetIp))
            _ = Task.Run(() => RunAdaptationAsync(targetIp, ct));

        return Task.FromResult(CurrentProfile);
    }

    private static async Task RunAdaptationAsync(string targetIp, CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(3000);
            var q = await _probeServer!.MeasureLinkAsync(targetIp, Ports["NetProbe"], quick: false, timeout.Token);
            if (!q.Unknown && !ct.IsCancellationRequested) ApplyProfile(NetworkProfile.FromTier(q.Tier));
        }
        catch (OperationCanceledException) { if (ct.IsCancellationRequested) return; }
        catch (Exception ex) { Debug.WriteLine($"⚠️ Initial network probe failed: {ex.Message}"); }

        await AdaptationLoopAsync(targetIp, ct);
    }

    public static void EndNetworkAdaptation()
    {
        lock (_netLock)
        {
            if (_netUsers == 0) return;
            if (--_netUsers > 0) return;
            _netCts?.Cancel();
        }
    }

    // Downgrade immediately, upgrade one tier only after 2 consecutive better readings (avoids flapping).
    private static async Task AdaptationLoopAsync(string targetIp, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(AdaptationIntervalMs, ct);
                var q = await _probeServer!.MeasureLinkAsync(targetIp, Ports["NetProbe"], quick: true, ct);
                if (q.Unknown) continue;

                var cur = CurrentProfile.Tier;
                if (q.Tier < cur)
                {
                    _upgradeVotes = 0;
                    ApplyProfile(NetworkProfile.FromTier(q.Tier));
                }
                else if (q.Tier > cur)
                {
                    if (++_upgradeVotes >= 2)
                    {
                        _upgradeVotes = 0;
                        ApplyProfile(NetworkProfile.FromTier((NetworkTier)((int)cur + 1)));
                    }
                }
                else _upgradeVotes = 0;
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Debug.WriteLine($"⚠️ Adaptation loop: {ex.Message}"); }
        }
    }

    public static void PrewarmAudioSubsystem()
    {
        try
        {
            // Calls send raw PCM now (no G.729), so there is no codec to pre-load.
            Debug.WriteLine("✅ Audio hardware pre-warmed successfully");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"⚠️ Audio prewarm warning: {ex.Message}");
        }
    }
}