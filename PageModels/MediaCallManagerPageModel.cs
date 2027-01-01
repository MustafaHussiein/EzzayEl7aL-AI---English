#if ANDROID
using Android.OS;
#endif
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EzzayEl7aL.Models;
using EzzayEl7aL.Services;
using Microsoft.Maui.Graphics.Platform;
using Plugin.Maui.Audio;
using SQLitePCL;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using static System.Collections.Specialized.BitVector32;
using audio = EzzayEl7aL.Models.MediaHw;
using Encoding = System.Text.Encoding;
using Debug = System.Diagnostics.Debug;

namespace EzzayEl7aL.PageModels
{
    public partial class MediaCallManagerPageModel : ObservableObject
    {
        IVideoCall VideoCallInstance;
        IAudioCall AudioCallInstance;
        StatusC currentStatus;

        // True while an incoming call is ringing / waiting for the user's answer.
        private volatile bool _isHandlingIncoming;

        // Keep the voice agent listening while a call is running, so "انهاء المكالمة" can end it.
        // If the call microphone ever misbehaves while the agent is on, set this to false.
        private const bool KeepVoiceAgentDuringCall = true;

        // Outgoing call: true from the moment the request is sent until it is answered / cancelled / timed out.
        // An "accepted" reply that arrives while this is false is stale (we already cancelled) and is ignored.
        private volatile bool _awaitingAnswer;
        private volatile bool _cancelledLocally;
        private int _placingCall;

        // Serialize invitation/cancellation signals so cancellation cannot overtake an invitation send.
        private readonly SemaphoreSlim _callSignalGate = new(1, 1);
        private bool _outgoingInviteSent;

        // A UDP cancellation may arrive before the matching invitation handler is registered.
        private readonly object _earlyCancelLock = new();
        private string? _earlyCancelledFromIp;
        private DateTime _earlyCancelAtUtc;

        private void RememberEarlyCancel(string ip)
        {
            lock (_earlyCancelLock)
            {
                _earlyCancelledFromIp = ip;
                _earlyCancelAtUtc = DateTime.UtcNow;
            }
        }

        private bool ConsumeEarlyCancel(string ip)
        {
            lock (_earlyCancelLock)
            {
                if (!string.Equals(_earlyCancelledFromIp, ip, StringComparison.Ordinal))
                    return false;

                // short window: a repeated cancel packet must not block a quick redial
                bool isRecent = (DateTime.UtcNow - _earlyCancelAtUtc).TotalSeconds <= 2;
                _earlyCancelledFromIp = null;
                return isRecent;
            }
        }

        // Incoming call
        private TaskCompletionSource<bool>? _incomingTcs;
        private IncomingCallPage? _incomingPage;
        private string _incomingFromIp = "";
        private volatile bool _incomingCancelled;

        [ObservableProperty]
        private bool isIncomingCallDialogVisible;

        // Single source of truth for "is this device busy with a call?".
        // Do NOT rely on currentStatus alone: it can go stale and make the device
        // auto-reject (busy) every later incoming call.
        private bool IsBusyWithCall() =>
            IsAudioCalling || IsVideoCalling || IsInitiatingCall ||
            IsOutgoingCallPending || _isHandlingIncoming || _placingCall != 0;

        [ObservableProperty]
        private string targetIp = "";

        [ObservableProperty]
        private bool isVideoCalling = false;

        [ObservableProperty]
        private bool isAudioCalling = false;

        [ObservableProperty]
        private bool isSpeakerOn = false;

        [ObservableProperty]
        private bool isMuted = false;

        [ObservableProperty]
        private bool _isInitiatingCall = false;

        [ObservableProperty]
        private bool _isOutgoingCallPending = false;

        [ObservableProperty]
        private string _callingContactName = "";

        [ObservableProperty]
        int cameraDevices = new();

        [ObservableProperty]
        int selectedCameraIndex;

        private CancellationTokenSource _callStartupCts = new CancellationTokenSource();
        private CancellationTokenSource? _ringtoneCts;

        private ImageSource? _receivedVideoPlayFrameW;
        private byte[]? _receivedVideoPlayFrameM;

        private DateTime _lastFrameUpdate = DateTime.MinValue;
        private const int MIN_UI_UPDATE_INTERVAL_MS = 100;
        private readonly object _frameLock = new object();
        private volatile bool _isUpdatingFrame = false;
        private MemoryStream? _currentStream;
        private byte[]? _pendingFrame;
        public event Action? CallEnded;

        public ImageSource? ReceivedVideoPlayFrameW
        {
            get => _receivedVideoPlayFrameW;
            private set
            {
                if (_receivedVideoPlayFrameW != value)
                {
                    _receivedVideoPlayFrameW = value;
                    OnPropertyChanged();
                }
            }
        }

        private long _lastUpdate = 0;
        private const int MIN_INTERVAL_MS = 100;

        public byte[]? ReceivedVideoPlayFrameM
        {
            get => _receivedVideoPlayFrameM;
            set
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (now - _lastUpdate < MIN_INTERVAL_MS) return;

                if (SetProperty(ref _receivedVideoPlayFrameM, value))
                {
                    _lastUpdate = now;
                }
            }
        }

        private ContactManagerPageModel? _contact;
        public void setContact(ContactManagerPageModel c) => _contact = c;

        private async Task StartRinging(bool isOutgoing = false)
        {
            StopRinging();      // never leave an older ring loop running (it kept buzzing / beeping forever)
            _ringtoneCts = new CancellationTokenSource();
            var token = _ringtoneCts.Token;
#if ANDROID
            StartAndroidRingtone(isOutgoing);
#endif

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!token.IsCancellationRequested)
                    {
#if ANDROID
                        // keep the system ringtone going on Android versions without Looping
                        try { if (!isOutgoing && _androidRingtone != null && !_androidRingtone.IsPlaying) _androidRingtone.Play(); } catch { }
                        await MainThread.InvokeOnMainThreadAsync(() =>
                        {
                            try
                            {
                                var vibrator = Android.App.Application.Context
                                    .GetSystemService(Android.Content.Context.VibratorService)
                                    as Android.OS.Vibrator;
                                if (vibrator?.HasVibrator == true)
                                {
                                    if (Build.VERSION.SdkInt >= BuildVersionCodes.O)
                                        vibrator.Vibrate(Android.OS.VibrationEffect
                                            .CreateOneShot(isOutgoing ? 200 : 500,
                                                Android.OS.VibrationEffect.DefaultAmplitude));
                                    else
                                        vibrator.Vibrate(isOutgoing ? 200 : 500);
                                }
                            }
                            catch { }
                        });
                        // ✅ Outgoing: short pulse. Incoming: long buzz
                        await Task.Delay(isOutgoing ? 1800 : 1100, token);
#elif WINDOWS
                if (isOutgoing)
                {
                    // ✅ Classic ringback: two short beeps then silence
                    Console.Beep(440, 400);
                    await Task.Delay(200, token);
                    Console.Beep(440, 400);
                    await Task.Delay(2000, token); // long silence between rings
                }
                else
                {
                    // Incoming: urgent two-tone
                    Console.Beep(880, 200);
                    await Task.Delay(100, token);
                    Console.Beep(660, 200);
                    await Task.Delay(600, token);
                }
#endif
                    }
                }
                catch (System.OperationCanceledException) { }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"⚠️ Ringtone error: {ex.Message}");
                }
            });
        }

#if ANDROID
        private Android.Media.Ringtone? _androidRingtone;
        private Android.Media.ToneGenerator? _ringbackTone;

        private void StartAndroidRingtone(bool isOutgoing)
        {
            try
            {
                StopAndroidRingtone();
                if (isOutgoing)
                {
                    // Caller hears ringback, not the receiver's incoming ringtone.
                    // Use Android's CDMA ringback tone constant (there is no SupRingback member).
                    _ringbackTone = new Android.Media.ToneGenerator(Android.Media.Stream.Ring, 80);
                    _ringbackTone.StartTone(Android.Media.Tone.CdmaEmergencyRingback);
                    return;
                }

                // Receiver: the phone's own ringtone (respects silent/vibrate mode like a normal call)
                var uri = Android.Media.RingtoneManager.GetDefaultUri(Android.Media.RingtoneType.Ringtone);
                _androidRingtone = Android.Media.RingtoneManager.GetRingtone(Android.App.Application.Context, uri);
                if (_androidRingtone == null) return;
                if (OperatingSystem.IsAndroidVersionAtLeast(28)) _androidRingtone.Looping = true;
                _androidRingtone.Play();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ Android ringtone error: {ex.Message}");
            }
        }

        private void StopAndroidRingtone()
        {
            try { _androidRingtone?.Stop(); } catch { }
            _androidRingtone = null;
            try { _ringbackTone?.StopTone(); _ringbackTone?.Release(); } catch { }
            _ringbackTone = null;
        }
#endif

        private void StopRinging()
        {
            try
            {
                _ringtoneCts?.Cancel();
                _ringtoneCts = null;
#if ANDROID
                StopAndroidRingtone();
#endif
#if ANDROID || IOS
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    try { Vibration.Default.Cancel(); } catch { }
                });
#endif
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ StopRinging error: {ex.Message}");
            }
        }

        public MediaCallManagerPageModel()
        {
            VideoCallInstance = ServiceHelper.GetService<IVideoCall>();
            AudioCallInstance = ServiceHelper.GetService<IAudioCall>();
            if (VideoCallInstance != null)
            {
                VideoCallInstance.OnCombinedFrameReady -= OnPlaybackFrameReady;
                VideoCallInstance.OnCombinedFrameReady += OnPlaybackFrameReady;
            }
            Debug.WriteLine("✅ MediaCallManagerPageModel initialization completed");
        }

        private void OnPlaybackFrameReady(byte[] jpegBytes)
        {
            if (jpegBytes == null || jpegBytes.Length == 0)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    ReceivedVideoPlayFrameM = null;
                    ReceivedVideoPlayFrameW = null;
                });
                return;
            }

            // Throttle at event level
            var now = DateTime.UtcNow;
            if ((now - _lastFrameUpdate).TotalMilliseconds < MIN_UI_UPDATE_INTERVAL_MS)
                return;

            if (_isUpdatingFrame) return;

            lock (_frameLock)
            {
                if (_isUpdatingFrame) return;
                _isUpdatingFrame = true;
                _lastFrameUpdate = now;
            }

            // Copy bytes OUTSIDE UI thread
            byte[] frameCopy = new byte[jpegBytes.Length];
            Buffer.BlockCopy(jpegBytes, 0, frameCopy, 0, jpegBytes.Length);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
#if ANDROID
                    // Android: byte array binding works fine
                    ReceivedVideoPlayFrameM = frameCopy;
                    OnPropertyChanged(nameof(ReceivedVideoPlayFrameM));
#else
            // ✅ FIX: Create ImageSource from a self-contained byte array copy.
            // Each call to the factory lambda creates a FRESH MemoryStream
            // from the captured byte array — no shared stream, no disposal race.
            // The lambda captures 'frameCopy' which is a local — safe in Release.
            var capturedBytes = frameCopy; // explicit capture for lambda closure
            var newSource = ImageSource.FromStream(() => new MemoryStream(capturedBytes));

            // ✅ Dispose previous stream only AFTER new source is fully constructed
            var oldStream = _currentStream;
            _currentStream = new MemoryStream(capturedBytes); // keep ref for cleanup on stop

            // ✅ Set property and fire notification in one step — no suppress needed
            if (_receivedVideoPlayFrameW != newSource)
            {
                _receivedVideoPlayFrameW = newSource;
                OnPropertyChanged(nameof(ReceivedVideoPlayFrameW));
            }

            // Now safe to dispose old stream
            try { oldStream?.Dispose(); } catch { }
#endif
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Frame update error: {ex.Message}");
                }
                finally
                {
                    lock (_frameLock)
                    {
                        _isUpdatingFrame = false;
                    }
                }
            });
        }
        private void CleanupCurrentStream()
        {
            try
            {
                if (_currentStream != null)
                {
                    _currentStream.Dispose();
                    _currentStream = null;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ Stream cleanup: {ex.Message}");
            }
        }

        private bool _suppressPropertyChanged = false;

        protected override void OnPropertyChanged(PropertyChangedEventArgs e)
        {
            if (_suppressPropertyChanged &&
                e.PropertyName != nameof(IsAudioCalling) &&
                e.PropertyName != nameof(IsVideoCalling) &&
                e.PropertyName != nameof(IsInitiatingCall) &&
                e.PropertyName != nameof(IsMuted))
            {
                return;
            }
            base.OnPropertyChanged(e);
        }

#if ANDROID
        private long lastFrameUpdateTime = 0;
        private const int MIN_FRAME_INTERVAL_MS = 100;
        private AndroidX.Camera.View.PreviewView? localPreviewView;
        public void SetLocalPreviewView(AndroidX.Camera.View.PreviewView previewView)
        {
            try
            {
                localPreviewView = previewView;
                if (VideoCallInstance != null)
                {
                    VideoCallInstance.SetPreviewView(previewView);
                    System.Diagnostics.Debug.WriteLine("✅ PreviewView set in PageModel and VideoCall");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error setting PreviewView: {ex.Message}");
            }
        }

        [RelayCommand]
        public void ToggleSpeaker()
        {
            try
            {
                AudioCallInstance?.ToggleSpeaker();
                IsSpeakerOn = !IsSpeakerOn;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error toggling speaker: {ex.Message}");
            }
        }
#elif WINDOWS
        private void LoadAvailableCameras()
        {
            try
            {
                var (status, devices) = VideoCallInstance.DetectCameras();
                if (status == "true")
                {
                    CameraDevices = devices.Count;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error loading cameras: {ex.Message}");
            }
        }
#endif

        // ───────────── Call page navigation: never more than one call page, always return to the previous page ─────────────
        private readonly SemaphoreSlim _navGate = new(1, 1);

        private bool IsCallPage(Page? p) =>
            p != null && (ReferenceEquals(p.BindingContext, this) || p.GetType().Name == "MediaCall");

        private static bool LocationHasCallPage()
        {
            try { return Shell.Current?.CurrentState?.Location?.ToString()?.Contains("mediacall") == true; }
            catch { return false; }
        }

        /// <summary>Opens the call page, unless one is already open (or opening).</summary>
        private async Task EnsureCallPageAsync()
        {
            await _navGate.WaitAsync();
            try
            {
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    var nav = Shell.Current?.Navigation;
                    if (nav == null) return;
                    if (nav.NavigationStack.Any(IsCallPage) || LocationHasCallPage()) return;
                    await Shell.Current!.GoToAsync("mediacall", new Dictionary<string, object> { { "ViewModel", this } });
                });
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ EnsureCallPage: {ex.Message}"); }
            finally { _navGate.Release(); }
        }

        /// <summary>Closes every call page (also duplicates) and lands on the page that was below it (chat / main).</summary>
        private async Task CloseCallPagesAsync()
        {
            await _navGate.WaitAsync();
            try
            {
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    var nav = Shell.Current?.Navigation;
                    if (nav == null) return;

                    var pages = nav.NavigationStack.Where(IsCallPage).ToList();
                    if (pages.Count == 0)
                    {
                        if (LocationHasCallPage()) await Shell.Current!.GoToAsync("..");
                        return;
                    }

                    var top = nav.NavigationStack.LastOrDefault();
                    foreach (var p in pages.Where(p => !ReferenceEquals(p, top)))
                    {
                        try { nav.RemovePage(p); } catch (Exception ex) { Debug.WriteLine($"⚠️ RemovePage: {ex.Message}"); }
                    }
                    if (top != null && pages.Contains(top))
                    {
                        try { await nav.PopAsync(); } catch (Exception ex) { Debug.WriteLine($"⚠️ Pop call page: {ex.Message}"); }
                    }
                });
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ CloseCallPages: {ex.Message}"); }
            finally { _navGate.Release(); }
        }

        private static async Task SendSignalAsync(byte signal, string? ip)
        {
            try
            {
                if (MediaManager._messageServer != null && !string.IsNullOrWhiteSpace(ip))
                    await MediaManager._messageServer.SendAData(signal, ip, MediaManager.Ports["Message"]);
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ signal 0x{signal:X2} send error: {ex.Message}"); }
        }

        // UDP can drop a packet, so the cancel is sent three times.
        private static async Task SendCancelAsync(string? ip)
        {
            await SendSignalAsync(0x0A, ip);
            _ = Task.Run(async () =>
            {
                for (int i = 0; i < 2; i++)
                {
                    await Task.Delay(150);
                    await SendSignalAsync(0x0A, ip);
                }
            });
        }

        // ───────────── Outgoing call ─────────────
        [RelayCommand]
        public Task InitiateVideoCall() => PlaceCallAsync(isVideo: true);

        [RelayCommand]
        public Task InitiateAudioCall() => PlaceCallAsync(isVideo: false);

        private async Task PlaceCallAsync(bool isVideo)
        {
            // one call attempt at a time (double tap, voice command + tap ...)
            if (Interlocked.CompareExchange(ref _placingCall, 1, 0) != 0) return;
            if (IsAudioCalling || IsVideoCalling || IsInitiatingCall || IsOutgoingCallPending || _isHandlingIncoming)
            {
                Interlocked.Exchange(ref _placingCall, 0);
                Debug.WriteLine("⚠️ A call is already running / ringing - ignoring the new call request");
                return;
            }

            try
            {
                if (string.IsNullOrWhiteSpace(_contact?.IPAddress))
                {
                    await AppDialog.ShowAsync("خطأ", "عنوان IP للطرف الآخر غير محدد.", "موافق");
                    return;
                }

                // Check permissions BEFORE ringing the other side for a call we cannot run
                var micPerm = await MainThread.InvokeOnMainThreadAsync(() =>
                    MediaManager.CheckAndRequestPermissionAsync<Permissions.Microphone>());
                var camPerm = isVideo
                    ? await MainThread.InvokeOnMainThreadAsync(() => MediaManager.CheckAndRequestPermissionAsync<Permissions.Camera>())
                    : PermissionStatus.Granted;
                if (micPerm != PermissionStatus.Granted || camPerm != PermissionStatus.Granted)
                {
                    await AppDialog.ShowAsync("الأذونات مطلوبة",
                        isVideo ? "إذنا الكاميرا والميكروفون مطلوبان لإجراء مكالمة فيديو."
                                : "إذن الميكروفون مطلوب لإجراء مكالمة صوتية.", "موافق");
                    return;
                }

                string targetIp = _contact!.IPAddress;

                _callStartupCts = new CancellationTokenSource();
                _cancelledLocally = false;
                _outgoingInviteSent = false;
                _awaitingAnswer = true;
                IsInitiatingCall = true;
                IsOutgoingCallPending = true;

                var knownContact = MediaManager.Contacts.FirstOrDefault(c => c.IPAddress == targetIp);
                CallingContactName = knownContact?.Name ?? _contact.Name ?? targetIp;
                TargetIp = targetIp;

                CallState.IsCallAccepted = false;
                CallState.IsCallRejected = false;
                CallState.CallResponseEvent.Reset();

                await EnsureCallPageAsync();
                if (_cancelledLocally) return;

                await StartRinging(isOutgoing: true);
                if (_cancelledLocally) { StopRinging(); return; }

                await _callSignalGate.WaitAsync();
                try
                {
                    if (_cancelledLocally)
                        return;

                    await SendSignalAsync(isVideo ? (byte)0x06 : (byte)0x05, targetIp);
                    _outgoingInviteSent = true;
                }
                finally
                {
                    _callSignalGate.Release();
                }

                bool responseReceived = await WaitForCallResponseAsync(TimeSpan.FromSeconds(30));

                StopRinging();
                IsOutgoingCallPending = false;

                // The user pressed Cancel: CancelOutgoingCall already closed the page and told the other side
                if (_cancelledLocally)
                {
                    IsInitiatingCall = false;
                    currentStatus = StatusC.callStopped;
                    return;
                }

                if (!responseReceived)
                {
                    _awaitingAnswer = false;
                    IsInitiatingCall = false;
                    currentStatus = StatusC.callStopped;
                    await SendCancelAsync(targetIp);          // stop the other side's ringing too
                    await AppDialog.ShowAsync("فشلت المكالمة", "لا يوجد رد من الطرف الآخر.", "موافق");
                    await CloseCallPagesAsync();
                    return;
                }

                if (CallState.IsCallRejected)
                {
                    _awaitingAnswer = false;
                    IsInitiatingCall = false;
                    currentStatus = StatusC.callStopped;
                    await AppDialog.ShowAsync("تم رفض المكالمة", "رفض الطرف الآخر مكالمتك.", "موافق");
                    await CloseCallPagesAsync();
                    return;
                }

                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    IsAudioCalling = true;
                    if (isVideo) IsVideoCalling = true;
                    IsInitiatingCall = false;
                });
            }
            catch (System.OperationCanceledException)
            {
                StopRinging();
                IsOutgoingCallPending = false;
                IsInitiatingCall = false;
                currentStatus = StatusC.callStopped;
                Debug.WriteLine("📵 Outgoing call cancelled");
            }
            catch (Exception ex)
            {
                StopRinging();
                _awaitingAnswer = false;
                IsOutgoingCallPending = false;
                IsInitiatingCall = false;
                IsAudioCalling = false;
                IsVideoCalling = false;
                currentStatus = StatusC.callStopped;
                Debug.WriteLine($"❌ Error placing call: {ex.Message}");
                await AppDialog.ShowAsync("خطأ", $"فشلت المكالمة: {ex.Message}", "موافق");
                await CloseCallPagesAsync();
            }
            finally
            {
                Interlocked.Exchange(ref _placingCall, 0);
            }
        }

        // Cancel an outgoing call and notify the receiver if its invitation was sent.
        [RelayCommand]
        public async Task CancelOutgoingCall()
        {
            if (_cancelledLocally)
                return;

            Debug.WriteLine("📵 User cancelled outgoing call");

            _cancelledLocally = true;
            _awaitingAnswer = false;

            StopRinging();
            IsOutgoingCallPending = false;
            IsInitiatingCall = false;
            currentStatus = StatusC.callStopped;

            string? ip = !string.IsNullOrWhiteSpace(TargetIp)
                ? TargetIp
                : _contact?.IPAddress;

            // Wait for an in-progress invitation send, then send cancellation after it.
            await _callSignalGate.WaitAsync();
            try
            {
                if (_outgoingInviteSent)
                {
                    await SendCancelAsync(ip);
                    _outgoingInviteSent = false;
                }
            }
            finally
            {
                _callSignalGate.Release();
            }

            CallState.IsCallRejected = true;
            CallState.CallResponseEvent.Set();

            await CloseCallPagesAsync();
        }

        private async Task<bool> WaitForCallResponseAsync(TimeSpan timeout)
        {
            var tcs = new TaskCompletionSource<bool>();
            ThreadPool.RegisterWaitForSingleObject(
                CallState.CallResponseEvent,
                (state, timedOut) => tcs.TrySetResult(!timedOut),
                null,
                timeout,
                true
            );
            return await tcs.Task;
        }

        public async Task StartActualAudioCall(bool isVideoCall = false, CancellationToken ct = default)
        {
            var micStatus = await MediaManager.CheckAndRequestPermissionAsync<Permissions.Microphone>();
            if (micStatus != PermissionStatus.Granted)
            {
                await AppDialog.ShowAsync("الأذونات مطلوبة", "إذن الميكروفون مطلوب لإجراء مكالمة صوتية.", "موافق");
                IsAudioCalling = false;
                currentStatus = StatusC.callStopped;
                return;
            }
            await Task.Run(() => { MediaManager.InitializeAudioCallServices(); });
            if (ct.IsCancellationRequested) return;
            try
            {
                if (_contact != null) await AudioCallInstance.Startcalling(_contact.IPAddress, isVideoCall);
                if (ct.IsCancellationRequested) { AudioCallInstance.Stopcalling(); return; }
                IsAudioCalling = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error in StartActualAudioCall: {ex.Message}");
                IsInitiatingCall = false;
                await AppDialog.ShowAsync("خطأ", $"خطأ في المكالمة الصوتية: {ex.Message}", "موافق");
            }
        }

        public async Task StartActualVideoCall(CancellationToken ct = default)
        {
            var camPerm = await MainThread.InvokeOnMainThreadAsync(() =>
                MediaManager.CheckAndRequestPermissionAsync<Permissions.Camera>());
            var micPerm = await MainThread.InvokeOnMainThreadAsync(() =>
                MediaManager.CheckAndRequestPermissionAsync<Permissions.Microphone>());

            if (camPerm != PermissionStatus.Granted || micPerm != PermissionStatus.Granted)
            {
                await AppDialog.ShowAsync("الأذونات مطلوبة", "إذنا الكاميرا والميكروفون مطلوبان.", "موافق");
                await StopCallInternal();
                return;
            }

            _ = Task.Run(async () =>
            {
                await Task.Run(() => { MediaManager.InitializeVideoCallServices(); });
                await Task.Run(() => { MediaManager.InitializeAudioCallServices(); });
            });

            try
            {
                await Task.Delay(500, ct);
                ct.ThrowIfCancellationRequested();

                await AudioCallInstance.Startcalling(_contact.IPAddress, true);
                ct.ThrowIfCancellationRequested();

#if ANDROID
                if (localPreviewView != null) VideoCallInstance.SetPreviewView(localPreviewView);
#endif
                if (_contact != null) VideoCallInstance.Startcalling(index: SelectedCameraIndex, TargetIp: _contact.IPAddress);
                IsAudioCalling = true;
                IsVideoCalling = true;
            }
            catch (System.OperationCanceledException)
            {
                // hung up while starting: release the audio and stay silent
                AudioCallInstance?.Stopcalling();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error in StartActualVideoCall: {ex.Message}");
                IsInitiatingCall = false;
                await AppDialog.ShowAsync("خطأ", $"خطأ في مكالمة الفيديو: {ex.Message}", "موافق");
            }
        }

        public void _playVid(byte[] FullPacket) => VideoCallInstance.StartPlayback(FullPacket);
        public void _playAud(byte[] decrypted) => AudioCallInstance.StartPlayback(decrypted);

        // ========== INCOMING CALL SCREEN ==========
        /// <summary>Accept button (also used by voice "رد" / "اقبل").</summary>
        public void AcceptIncomingCall() => _incomingTcs?.TrySetResult(true);

        /// <summary>Decline button (also used by voice "ارفض" / "انهاء المكالمة" while ringing).</summary>
        public Task DeclineIncomingCall()
        {
            _incomingTcs?.TrySetResult(false);
            return Task.CompletedTask;
        }

        /// <summary>Shows the incoming-call page and waits for accept / decline / caller cancel / timeout.</summary>
        private async Task<bool> ShowIncomingPromptAsync(string callerName, bool isVideo)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _incomingTcs = tcs;

            // the caller may have cancelled before _incomingTcs existed
            if (_incomingCancelled) tcs.TrySetResult(false);

            try
            {
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    var page = new IncomingCallPage(callerName, isVideo,
                        accept: () => AcceptIncomingCall(),
                        decline: () => _ = DeclineIncomingCall());
                    _incomingPage = page;
                    IsIncomingCallDialogVisible = true;

                    // A normal page (not a native alert): it stays on the stack while the app is in the background,
                    // so opening the app later still shows it.
                    var nav = Shell.Current?.Navigation;
                    if (nav != null) await nav.PushAsync(page);
                });
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ Incoming page: {ex.Message}"); }

            // the caller gives up after 30 s, so stop waiting just before that
            var winner = await Task.WhenAny(tcs.Task, Task.Delay(TimeSpan.FromSeconds(28)));
            bool accepted = winner == tcs.Task && tcs.Task.Result;

            await CloseIncomingPageAsync();
            return accepted;
        }

        private async Task CloseIncomingPageAsync()
        {
            try
            {
                await MainThread.InvokeOnMainThreadAsync(async () =>
                {
                    IsIncomingCallDialogVisible = false;
                    var page = _incomingPage;
                    _incomingPage = null;
                    var nav = Shell.Current?.Navigation;
                    if (page == null || nav == null) return;

                    if (ReferenceEquals(nav.NavigationStack.LastOrDefault(), page)) await nav.PopAsync();
                    else if (nav.NavigationStack.Contains(page)) nav.RemovePage(page);
                });
            }
            catch (Exception ex) { Debug.WriteLine($"⚠️ Close incoming page: {ex.Message}"); }
        }

        // ========== CALL RECEPTION HANDLER ==========
        public async void OnCallReceived(byte[] packet, IPEndPoint sender)
        {
            if (packet.Length == 0) return;

            byte signalType = packet[0];
            string senderIp = sender.Address.ToString();
            if (sender.Address.IsIPv4MappedToIPv6) senderIp = sender.Address.MapToIPv4().ToString();
            Debug.WriteLine($"📥 SIGNAL 0x{signalType:X2} from {senderIp} (handlingIncoming={_isHandlingIncoming}, from={_incomingFromIp})");

            if (signalType == 0x05 || signalType == 0x06)
            {
                if (ConsumeEarlyCancel(senderIp))
                {
                    Debug.WriteLine("📵 Ignoring an already-cancelled incoming request");
                    return;
                }

                if (IsBusyWithCall())
                {
                    Debug.WriteLine("⚠️ Already in call or initiating, rejecting incoming request");
                    await SendSignalAsync(0x09, senderIp);
                    return;
                }
            }

            Debug.WriteLine($"📨 Received signal: {signalType:X2} from {senderIp}");

            if (_contact == null || _contact.IPAddress != senderIp)
            {
                var knownContact = MediaManager.Contacts.FirstOrDefault(c => c.IPAddress == senderIp);

                if (knownContact != null)
                    setContact(knownContact); // ✅ Use the real named contact
                else
                {
                    var contact = new ContactManagerPageModel();
                    contact.IPAddress = senderIp;
                    setContact(contact);
                }
            }

            // Handle packet responses and teardowns
            switch (signalType)
            {
                case 0x07: // Audio call accepted
                    if (!_awaitingAnswer)
                    {
                        // We already cancelled / timed out: do not let the other side start a call we no longer want
                        Debug.WriteLine("⚠️ Stale 'accepted' reply ignored - telling the other side to hang up");
                        await SendSignalAsync(0x11, senderIp);
                        return;
                    }
                    _awaitingAnswer = false;
                    CallState.IsCallAccepted = true;
                    CallState.IsCallRejected = false;
                    CallState.CallResponseEvent.Set();
                    currentStatus = StatusC.onCall;
                    _ = Task.Run(async () =>
                    {
                        await MainThread.InvokeOnMainThreadAsync(() => { IsAudioCalling = true; });
                        await EnsureCallPageAsync();        // no-op when the call page is already open
                        await StartActualAudioCall();
                    });
                    return;

                case 0x08: // Video call accepted
                    if (!_awaitingAnswer)
                    {
                        Debug.WriteLine("⚠️ Stale 'accepted' reply ignored - telling the other side to hang up");
                        await SendSignalAsync(0x11, senderIp);
                        return;
                    }
                    _awaitingAnswer = false;
                    CallState.IsCallAccepted = true;
                    CallState.IsCallRejected = false;
                    CallState.CallResponseEvent.Set();
                    currentStatus = StatusC.onCall;
                    _callStartupCts = new CancellationTokenSource();
                    _ = Task.Run(async () =>
                    {
                        try
                        {
                            await MainThread.InvokeOnMainThreadAsync(() => { IsVideoCalling = true; IsAudioCalling = true; });
                            await EnsureCallPageAsync();
                            await StartActualVideoCall(_callStartupCts.Token);
                        }
                        catch (System.OperationCanceledException)
                        {
                            await MainThread.InvokeOnMainThreadAsync(() => { IsVideoCalling = false; IsAudioCalling = false; });
                        }
                    });
                    return;

                case 0x09: // Call rejected
                    if (_awaitingAnswer)
                    {
                        _awaitingAnswer = false;
                        CallState.IsCallRejected = true;
                        CallState.IsCallAccepted = false;
                        CallState.CallResponseEvent.Set();
                        currentStatus = StatusC.callStopped;
                    }
                    else if (_isHandlingIncoming && !IsAudioCalling && !IsVideoCalling)
                    {
                        // older builds send "reject" when the caller cancels: treat it as a cancel
                        _incomingCancelled = true;
                        _incomingTcs?.TrySetResult(false);
                    }
                    return;

                case 0x0A: // The caller cancelled before we answered
                    if (_isHandlingIncoming)
                    {
                        // no IP check: the packet can leave the caller from another network adapter
                        Debug.WriteLine("📵 Caller cancelled the call");
                        _incomingCancelled = true;
                        _incomingTcs?.TrySetResult(false);
                    }
                    else
                    {
                        // Cancellation arrived before incoming-call registration.
                        RememberEarlyCancel(senderIp);
                    }
                    return;

                // ✅ Call Ended byte (0x11) from the remote side
                case 0x11:
                    if (_isHandlingIncoming && !IsAudioCalling && !IsVideoCalling)
                    {
                        _incomingCancelled = true;
                        _incomingTcs?.TrySetResult(false);
                        return;
                    }
                    Debug.WriteLine("📴 Remote side sent hang-up signal (0x11). Tearing down.");
                    StopCallByAnotherSide();
                    return;
            }

            // Handle incoming call requests (Receiver UI workflow)
            if (signalType == 0x05 || signalType == 0x06)
            {
                bool isVideo = signalType == 0x06;
                _isHandlingIncoming = true;
                _incomingFromIp = senderIp;
                _incomingCancelled = false;

                try
                {
                    // inside the try, so that "finally" always clears _isHandlingIncoming
                    if (ConsumeEarlyCancel(senderIp))
                    {
                        _incomingCancelled = true;
                        return;
                    }

                    await StartRinging(false);

                    string callerName = MediaManager.Contacts.FirstOrDefault(c => c.IPAddress == senderIp)?.Name ?? senderIp;
                    bool userAccepted = await ShowIncomingPromptAsync(callerName, isVideo);

                    StopRinging();

                    if (_incomingCancelled)
                    {
                        // the caller gave up: no reply, no call
                        currentStatus = StatusC.callStopped;
                        Debug.WriteLine("📵 Incoming call was cancelled by the caller");
                        return;
                    }

                    // ✅ Never send "accepted" unless we have the permissions to run the call
                    if (userAccepted)
                    {
                        var micStatus = await MainThread.InvokeOnMainThreadAsync(() =>
                            MediaManager.CheckAndRequestPermissionAsync<Permissions.Microphone>());
                        var camStatus = PermissionStatus.Granted;
                        if (isVideo)
                        {
                            camStatus = await MainThread.InvokeOnMainThreadAsync(() =>
                                MediaManager.CheckAndRequestPermissionAsync<Permissions.Camera>());
                        }

                        if (micStatus != PermissionStatus.Granted || camStatus != PermissionStatus.Granted)
                        {
                            userAccepted = false;
                            await AppDialog.ShowAsync("الأذونات مطلوبة",
                                isVideo ? "إذنا الكاميرا والميكروفون مطلوبان لقبول مكالمة فيديو."
                                        : "إذن الميكروفون مطلوب لقبول مكالمة صوتية.", "موافق");
                        }
                    }

                    if (_incomingCancelled) return;   // cancelled during the permission check

                    byte reply = isVideo
                        ? (byte)(userAccepted ? 0x08 : 0x09)
                        : (byte)(userAccepted ? 0x07 : 0x09);

                    await SendSignalAsync(reply, senderIp);
                    await Task.Delay(200);

                    // the caller answers a late "accepted" with 0x11, which sets _incomingCancelled
                    await Task.Delay(400);
                    if (!userAccepted || _incomingCancelled)
                    {
                        currentStatus = StatusC.callStopped;
                        Debug.WriteLine("📞 Call rejected, timed out or cancelled by the caller.");
                        return;
                    }

                    _callStartupCts = new CancellationTokenSource();
                    var startup = _callStartupCts.Token;
                    currentStatus = StatusC.onCall;

                    // flags first, so the device is "busy" from now on
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        IsAudioCalling = true;
                        if (isVideo) IsVideoCalling = true;
                    });
                    _incomingFromIp = "";   // from now on 0x11 means "hang up", not "cancel"

                    await EnsureCallPageAsync();

                    if (startup.IsCancellationRequested)   // hung up while the page was opening
                    {
                        await CloseCallPagesAsync();
                        return;
                    }

                    _ = Task.Run(async () =>
                    {
                        if (isVideo) await StartActualVideoCall(startup);
                        else await StartActualAudioCall(ct: startup);
                    });
                }
                catch (Exception ex)
                {
                    currentStatus = StatusC.callStopped;
                    Debug.WriteLine($"❌ Failed to handle incoming call: {ex.Message}");
                }
                finally
                {
                    StopRinging();
                    await CloseIncomingPageAsync();
                    _incomingTcs = null;
                    _isHandlingIncoming = false;
                }
            }
        }

        [RelayCommand]
        public async Task SwitchCamera()
        {
            try
            {
                SelectedCameraIndex = (SelectedCameraIndex + 1) % Math.Max(1, CameraDevices);
                await VideoCallInstance.SwitchCameraAsync(SelectedCameraIndex);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error switching camera: {ex.Message}");
            }
        }

        [RelayCommand]
        public async Task StartVideoCall() { await InitiateVideoCall(); }
        public async Task<string> StartAudioCall() { await InitiateAudioCall(); return IsAudioCalling ? "true" : "false"; }

        [RelayCommand]
        public async Task StopVideoCall() => await StopCallInternal();

        [RelayCommand]
        public async Task StopAudioCall() => await StopCallInternal();

        private async Task StopCallInternal(bool notifyRemote = true)
        {
            // Still ringing out: "hang up" means "cancel"
            if (notifyRemote && IsOutgoingCallPending)
            {
                await MainThread.InvokeOnMainThreadAsync(() => CancelOutgoingCall());
                return;
            }

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (currentStatus == StatusC.callStopped && !IsVideoCalling && !IsAudioCalling
        && !IsOutgoingCallPending && !IsInitiatingCall) return;
                // ✅ Always clear overlay
                IsOutgoingCallPending = false;
                if (currentStatus == StatusC.callStopped && !IsVideoCalling && !IsAudioCalling && !IsInitiatingCall) return;
                currentStatus = StatusC.callStopped;
                _awaitingAnswer = false;
                _callStartupCts.Cancel();

                bool wasVideo = IsVideoCalling;
                bool wasAudio = IsAudioCalling;
                string callType = wasVideo ? "📹 Video call" : (wasAudio ? "🎵 Audio call" : "📞 Call");
                IsVideoCalling = false;
                IsAudioCalling = false;
                IsInitiatingCall = false;
                if (_contact != null && (wasVideo || wasAudio))
                    MediaManager.TriggerCallEvent(_contact.IPAddress, $"{callType} ended", isFromSender: wasVideo || wasAudio);

                IsMuted = false;
            });

            MainThread.BeginInvokeOnMainThread(() =>
            {
                CallEnded?.Invoke();
            });
            if (notifyRemote) await SendEndCallSinalAsync();

            try
            {
                if (VideoCallInstance != null)
                    await Task.Run(() => VideoCallInstance.Stopcalling());

                if (AudioCallInstance != null)
                    await Task.Run(() => AudioCallInstance.Stopcalling());

                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    CleanupCurrentStream();
                    ReceivedVideoPlayFrameM = null;
                    ReceivedVideoPlayFrameW = null;
                });

                // Close the call page(s) and land on the page that was below them (the chat / main page).
                await CloseCallPagesAsync();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error stopping call: {ex.Message}");
            }
            finally
            {
                IsInitiatingCall = false;
                IsAudioCalling = false;
                IsVideoCalling = false;
                CallState.IsCallAccepted = false;
                CallState.IsCallRejected = false;
                CallState.CallResponseEvent.Reset();
                currentStatus = StatusC.callStopped;   // never leave a stale 'onCall' behind
                _awaitingAnswer = false;
                MediaManager.StopScopedServices();
            }
        }

        private async Task SendEndCallSinalAsync()
        {
            try
            {
                if (MediaManager._messageServer != null && _contact != null)
                {
                    await MediaManager._messageServer.SendAData(0x11, _contact.IPAddress, MediaManager.Ports["Message"]);
                    await Task.Delay(200);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ End call signal error: {ex.Message}");
            }
        }
        //public async Task EndCallFromVoiceAsync()
        //{
        //    if (_isHandlingIncoming && !IsAudioCalling && !IsVideoCalling)
        //    {
        //        await DeclineIncomingCall();
        //        return;
        //    }
        //    await StopCallInternal();   // also cancels a call that's still ringing
        //}
        public void SendEndCallSinal() => _ = SendEndCallSinalAsync();

        public async void StopCallByAnotherSide()
        {
            Debug.WriteLine("📴 Remote side ended the call");

            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                await StopCallInternal(notifyRemote: false);
            });

            MainThread.BeginInvokeOnMainThread(() =>
            {
                CallEnded?.Invoke();
            });
        }

        [RelayCommand]
        public async Task MuteAudioCall()
        {
            try
            {
                bool newMuted = !IsMuted;
#if ANDROID
                // Android: software mute inside the call (no hardware calls from the UI thread)
                if (AudioCallInstance is EzzayEl7aL.Platforms.Android.Services.MediaCallManager.Audio androidAudio)
                    androidAudio.SetMuted(newMuted);
                else
#endif
                    audio.MuteAudioCall(IsMuted);
                IsMuted = newMuted;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Mute error: {ex.Message}");
            }
        }
        partial void OnIsAudioCallingChanged(bool value)
        {
            if (value) // If the audio call has successfully started/connected
            {
                StopVoiceAgentInternal();
            }
        }

        partial void OnIsVideoCallingChanged(bool value)
        {
            if (value) // If the video call has successfully started/connected
            {
                StopVoiceAgentInternal();
            }
        }

        private void StopVoiceAgentInternal()
        {
            if (KeepVoiceAgentDuringCall) return;   // "انهاء المكالمة" needs the agent to keep listening
            try
            {
                // Resolve the VoiceAgentService instance using your global ServiceHelper
                var voiceAgent = Pages.ServiceHelper.GetService<VoiceAgentService>();
                if (voiceAgent != null)
                {
                    Debug.WriteLine("🎙️ Call Active: Automatically stopping Voice Agent to free up audio hardware.");
                    voiceAgent.StopListening();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ Failed to automatically stop voice agent: {ex.Message}");
            }
        }
    }
}