using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EzzayEl7aL.Models;
using EzzayEl7aL.Services;
using Microsoft.Maui.ApplicationModel.Communication;
using Microsoft.Maui.Controls;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.IO;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics.Arm;
using System.Threading.Tasks;
using System.Windows.Input;
using Permissions = Microsoft.Maui.ApplicationModel.Permissions;
namespace EzzayEl7aL.PageModels
{
    public partial class MediaRecordManagerPageModel : ObservableObject, INotifyPropertyChanged
    {
        #region Fields
        IVideoRecord VideoRecordInstance;
        IAudioRecord AudioRecordInstance;
        #endregion

        #region Properties
        private string? _lastProcessedRecordingId = null;
        [ObservableProperty]
        private bool isRecording = false;

        [ObservableProperty]
        private int currentPlaybackId = -1;

        private string counter = "";

        [ObservableProperty]
        private ContactManagerPageModel? _contact;
        public void setContact(ContactManagerPageModel? c) => Contact = c;
        private ObservableCollection<ContactManagerPageModel>? Contacts;
        public void setContacts(ObservableCollection<ContactManagerPageModel>? contacts) => Contacts = contacts;

        [ObservableProperty]
        private List<byte[]>? videoFrames;

        [ObservableProperty]
        private ImageSource? currentRecordFrame;

        [ObservableProperty]
        private List<byte[]>? audBuffer;

        [ObservableProperty]
        private Dictionary<string, (List<byte[]>, List<byte>)> recordedData = new();

        private readonly ObservableCollection<Message>? _messages;
        public ObservableCollection<Message>? Messages => _messages;
        MessageStorageService? _storage = new MessageStorageService();
        public event Action<RecordingCompletedProperties>? RecordingCompleted;
        public event Action<RecordingCompletedProperties>? RecordingSent;
        private byte[] currentRecordFrameM;
        public byte[] CurrentRecordFrameM
        {
            get => currentRecordFrameM;
            set => SetProperty(ref currentRecordFrameM, value);
        }

        private ImageSource currentRecordFrameW;
        public ImageSource CurrentRecordFrameW
        {
            get => currentRecordFrameW;
            set => SetProperty(ref currentRecordFrameW, value);
        }

        #endregion

        #region Constructor
        public MediaRecordManagerPageModel()
        {
            VideoRecordInstance = ServiceHelper.GetService<IVideoRecord>();
            AudioRecordInstance = ServiceHelper.GetService<IAudioRecord>();
            // Unsubscribe first to avoid duplicates
            VideoRecordInstance.OnFrameRecordReady -= OnVideoFrameReady;
            VideoRecordInstance.OnFrameRecordReady += OnVideoFrameReady;
            Debug.WriteLine("✅ Subscribed to OnFrameReady for recording");
            _messages = new ObservableCollection<Message>();
        }

        // Constructor for playback mode
        public MediaRecordManagerPageModel(bool playbackMode, int recordingId) : this()
        {
            CurrentPlaybackId = recordingId;
        }

#if ANDROID
        private AndroidX.Camera.View.PreviewView? localPreviewView;
        public void SetLocalPreviewView(AndroidX.Camera.View.PreviewView previewView)
        {
            try
            {
                localPreviewView = previewView;

                // .Ensure video call instance exists before setting preview
                if (VideoRecordInstance != null)
                {
                    VideoRecordInstance.SetPreviewView(previewView);
                    System.Diagnostics.Debug.WriteLine("✅ PreviewView set in PageModel and VideoCall");
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine("⚠️ VideoCall instance is null when setting PreviewView");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error setting PreviewView: {ex.Message}");
            }
        }
        public async Task PrepareHardware()
        {
            await Permissions.RequestAsync<Permissions.Microphone>();
            await Permissions.RequestAsync<Permissions.Camera>();
        }

#endif
        #endregion

        #region Recording Methods
        private readonly object _recordFrameLock = new();
        private bool _isUpdatingRecordFrame = false;
        private DateTime _lastRecordFrameUpdate = DateTime.MinValue;
        private const int MIN_RECORD_UI_INTERVAL_MS = 50;

        private MemoryStream? _currentRecordStream;
        private bool _suppressRecordPropertyChanged = false;
        private void OnVideoFrameReady(byte[] jpegBytes)
        {
            if (jpegBytes == null || jpegBytes.Length == 0)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
#if ANDROID
                    CurrentRecordFrameM = null;
#else
                    CleanupCurrentRecordStream();
                    CurrentRecordFrameW = null;
#endif
                });

                return;
            }

            var now = DateTime.UtcNow;

            if ((now - _lastRecordFrameUpdate).TotalMilliseconds
                < MIN_RECORD_UI_INTERVAL_MS)
            {
                return;
            }

            if (_isUpdatingRecordFrame)
                return;

            lock (_recordFrameLock)
            {
                if (_isUpdatingRecordFrame)
                    return;

                _isUpdatingRecordFrame = true;
                _lastRecordFrameUpdate = now;
            }

            byte[] frameCopy = new byte[jpegBytes.Length];

            Buffer.BlockCopy(
                jpegBytes,
                0,
                frameCopy,
                0,
                jpegBytes.Length);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    _suppressRecordPropertyChanged = true;

#if ANDROID
                    CurrentRecordFrameM = frameCopy;
#else
                    CleanupCurrentRecordStream();

                    _currentRecordStream =
                        new MemoryStream(frameCopy);

                    CurrentRecordFrameW =
                        ImageSource.FromStream(() => _currentRecordStream);
#endif
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Record frame UI error: {ex.Message}");
                }
                finally
                {
                    _suppressRecordPropertyChanged = false;

                    OnPropertyChanged(nameof(CurrentRecordFrameM));
                    OnPropertyChanged(nameof(CurrentRecordFrameW));

                    lock (_recordFrameLock)
                    {
                        _isUpdatingRecordFrame = false;
                    }
                }
            });
        }
        private void CleanupCurrentRecordStream()
        {
            try
            {
                _currentRecordStream?.Dispose();
            }
            catch { }

            _currentRecordStream = null;
        }
        [RelayCommand]
        private async void StartVideoRecord()
        {
            if (videoFrames != null) videoFrames.Clear();
            if (audBuffer != null) audBuffer.Clear();
            if (MediaManager._messageServer.RV != null) MediaManager._messageServer.RV.Clear();
            if (MediaManager._messageServer.RA != null) MediaManager._messageServer.RA.Clear();

            var cameraStatus = await MediaManager.CheckAndRequestPermissionAsync<Permissions.Camera>();
            var micStatus = await MediaManager.CheckAndRequestPermissionAsync<Permissions.Microphone>();

            if (cameraStatus != PermissionStatus.Granted || micStatus != PermissionStatus.Granted)
            {
                await MediaManager.ShowAlert("طلب سماحية", "مطلوب السماح بالكاميرا والمايكروفون لبدء تسجيل فيديو.", "موافق");
                isRecording = false;
                return;
            }

            VideoFrames?.Clear();
            AudBuffer?.Clear();

#if ANDROID
            // ✅ A/V SYNC FIX:
            // 1. Cast to access Android-specific ReleaseStartGate and OnFirstFrameRecorded
            var androidAudio = AudioRecordInstance as EzzayEl7aL.Platforms.Android.Services.MediaRecordManager.Audio;
            var androidVideo = VideoRecordInstance as EzzayEl7aL.Platforms.Android.Services.MediaRecordManager.Video;

            // 2. When first frame arrives, release the audio gate
            if (androidVideo != null && androidAudio != null)
            {
                androidVideo.OnFirstFrameRecorded += OnVideoFirstFrameReady;
            }

            // 3. Start audio in gate-wait mode (hardware prewarms but discards until gate opens)
            AudioRecordInstance?.StartRecording(waitForGate: true);

            // 4. Start video (camera init takes 500ms–2s; audio waits for it)
            VideoRecordInstance?.StartRecording();
#else
            VideoRecordInstance?.StartRecording();
            AudioRecordInstance?.StartRecording(true);
#endif

            IsRecording = true;
        }

#if ANDROID
        /// <summary>
        /// Called once when the first real camera frame is captured on Android.
        /// Releases the audio gate so audio and video are aligned from the same moment.
        /// </summary>
        private void OnVideoFirstFrameReady()
        {
            try
            {
                var androidAudio = AudioRecordInstance as EzzayEl7aL.Platforms.Android.Services.MediaRecordManager.Audio;
                var androidVideo = VideoRecordInstance as EzzayEl7aL.Platforms.Android.Services.MediaRecordManager.Video;

                // Unsubscribe immediately — only needed once per recording
                if (androidVideo != null)
                    androidVideo.OnFirstFrameRecorded -= OnVideoFirstFrameReady;

                // Release audio gate — audio now starts filling the real buffer
                androidAudio?.ReleaseStartGate();

                System.Diagnostics.Debug.WriteLine("✅ A/V sync gate released from PageModel");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ OnVideoFirstFrameReady error: {ex.Message}");
            }
        }
#endif
        [RelayCommand]
        private async Task StopVideoRecord()
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("🛑 Stopping recording...");

                // ✅ CRITICAL: Stop video FIRST (to stop frame capture)
                VideoFrames = await Task.Run(() => VideoRecordInstance.StopRecording());

                // ✅ Small delay to ensure last video frame is processed
                await Task.Delay(50);

                // ✅ Then stop audio
                AudBuffer = await Task.Run(() => AudioRecordInstance.StopRecording());

                System.Diagnostics.Debug.WriteLine($"🎬 Recorded {VideoFrames?.Count ?? 0} video frames");
                System.Diagnostics.Debug.WriteLine($"🎵 Recorded {AudBuffer?.Count ?? 0} audio chunks");

                IsRecording = false;
                CurrentRecordFrame = null;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Recording stop error: {ex.Message}");
                IsRecording = false;
            }
        }

        [RelayCommand]
        private async Task StartAudioRecord()
        {
            try
            {
                var micStatus = await MediaManager.CheckAndRequestPermissionAsync<Permissions.Microphone>();

                if (micStatus != PermissionStatus.Granted)
                {
                    await MediaManager.ShowAlert("طلب سماحية", "مطلوب السماح بالمايكروفون لبدء تسجيل صوت.", "موافق");
                    isRecording = false;
                    return; // Stop further execution if permissions are denied
                }
                audBuffer = new();
                MediaManager._messageServer.RA = new();
                await Task.Run(() =>
                {
                    IsRecording = true;
                    System.Diagnostics.Debug.WriteLine("Recording audio...");
                    AudBuffer = new List<byte[]>();
                    AudioRecordInstance.StartRecording();
                    System.Diagnostics.Debug.WriteLine("Audio recording in progress...");
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Audio recording failed: {ex.Message}");
                IsRecording = false;
                System.Diagnostics.Debug.WriteLine($"❌ Audio recording start error: {ex.Message}");
            }
        }

        [RelayCommand]
        private void StopAudioRecord()
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("Stopping audio recording...");
                AudBuffer = AudioRecordInstance.StopRecording();
                IsRecording = false;
                System.Diagnostics.Debug.WriteLine($"Audio recording stopped. Audio: {AudBuffer?.Count ?? 0} bytes");
                Task.Run(async () =>
                {
                    await SendRecordedAData();
                });

            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Stop audio recording failed: {ex.Message}");
                IsRecording = false;
                System.Diagnostics.Debug.WriteLine($"❌ Audio recording stop error: {ex.Message}");
            }
        }

        [RelayCommand]
        //SendRecordedVData method
        private async Task SendRecordedVData()
        {
            try
            {
                if (VideoFrames == null || VideoFrames.Count == 0 ||
                    AudBuffer == null || AudBuffer.Count == 0)
                {
                    System.Diagnostics.Debug.WriteLine("No data to send");
                    return;
                }
                if (_storage != null && Contact != null && MediaManager._messageServer != null)
                {
                    counter = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    var flatList = AudBuffer.SelectMany(arr => arr).ToList();
#if ANDROID
                    // Add single byte at beginning
                    flatList.Insert(0, 0x0F);
#elif WINDOWS
                    flatList.Insert(0, 0x0E);
#endif
                    // 1. Store in memory for immediate access
                    RecordedData[counter] = (new List<byte[]>(VideoFrames), flatList);
                    // 2. Save to persistent file storage
                    var fileName = await _storage.SaveRecordingDataAsync(
                        VideoFrames, flatList, counter, "video_with_audio");

                    // Create recording completion args for UI
                    var recordingArgs = new RecordingCompletedProperties
                    {
                        RecordingId = counter,
                        RecordingFileName = fileName,
                        SenderIP = Contact.IPAddress,
                        SenderName = Contact.Name,
                        Type = RecordingType.VideoWithAudio,
                        ReceivedAt = DateTime.Now,
                        HasVideo = true,
                        HasAudio = true,
                        VideoFrameCount = VideoFrames.Count,
                        AudioDataSize = flatList.Count
                    };
                    var recordingMessage = new Message
                    {
                        Type = MessageType.Recording,
                        Text = "Recording received",
                        FromIP = Contact?.IPAddress ?? "Unknown",
                        IsFromSender = false,
                        Timestamp = DateTime.Now,
                        RecordingId = counter,
                        RecordingFileName = fileName,
                        HasVideo = true,
                        HasAudio = true,
                        Duration = EstimateRecordingDuration(flatList.Count),
                        DeliveryStatus = MessageDeliveryStatus.Delivered
                    };

                    // Setup play command
                    recordingMessage.PlayCommand = new Command(() =>
                    {
                        Debug.WriteLine($"Play recording #{recordingMessage.RecordingId}");
                    });
                    // Trigger local recording sent event FIRST
                    if (MainThread.IsMainThread)
                        RecordingSent?.Invoke(recordingArgs);
                    else
                        MainThread.BeginInvokeOnMainThread(() => RecordingSent?.Invoke(recordingArgs));

                    // 3. Send data to recipient
                    MediaManager._messageServer.contact = Contact;
                    if (Contact != null)
                    {
                        await MediaManager._messageServer.SendVideoRecording(VideoFrames, Contact.IPAddress);
                        await MediaManager._messageServer.SendAudioRecording(flatList, Contact.IPAddress);
                    }
                    // Reset and navigate back
                    MediaManager._messageServer.sendingComplete = false;

                    await Shell.Current.GoToAsync("..");
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Send failed: {ex.Message}");
            }
        }

        [RelayCommand]
        private async Task SendRecordedAData()
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("Sending audio...");

                if (AudBuffer == null || AudBuffer.Count == 0)
                {
                    System.Diagnostics.Debug.WriteLine("No audio data to send");
                    return;
                }

                counter = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                var flatList = AudBuffer.SelectMany(arr => arr).ToList();
#if ANDROID
                // Add single byte at beginning
                flatList.Insert(0, 0x0F);
#elif WINDOWS
                flatList.Insert(0, 0x0E);
#endif

                // 1. Store in memory for immediate access  
                RecordedData[counter] = (new List<byte[]>(), flatList);

                // 2. Save to persistent file storage
                if (_storage != null && Contact != null && MediaManager._messageServer != null)
                {
                    var fileName = await _storage.SaveRecordingDataAsync(null, flatList, counter, "audio");

                    // Recording completion args for UI
                    var recordingArgs = new RecordingCompletedProperties
                    {
                        RecordingId = counter,
                        RecordingFileName = fileName,
                        SenderIP = Contact.IPAddress,
                        SenderName = Contact.Name,
                        Type = RecordingType.AudioOnly,
                        ReceivedAt = DateTime.Now,
                        HasVideo = false,
                        HasAudio = true,
                        VideoFrameCount = 0,
                        AudioDataSize = flatList.Count
                    };
                    var recordingMessage = new Message
                    {
                        Type = MessageType.Recording,
                        Text = "Recording received",
                        FromIP = Contact?.IPAddress ?? "Unknown",
                        IsFromSender = false,
                        Timestamp = DateTime.Now,
                        RecordingId = counter,
                        RecordingFileName = fileName,
                        HasVideo = false,
                        HasAudio = true,
                        Duration = EstimateRecordingDuration(flatList.Count),
                        DeliveryStatus = MessageDeliveryStatus.Delivered
                    };

                    // Setup play command
                    recordingMessage.PlayCommand = new Command(() =>
                    {
                        Debug.WriteLine($"Play recording #{recordingMessage.RecordingId}");
                    });
                    // 3. Send data to recipient
                    if (Contact != null)
                    {
                        MediaManager._messageServer.contact = Contact;
                        await MediaManager._messageServer.SendAudioRecording(flatList, Contact.IPAddress);
                    }
                    if (MainThread.IsMainThread)
                        RecordingSent?.Invoke(recordingArgs);
                    else
                        MainThread.BeginInvokeOnMainThread(() => RecordingSent?.Invoke(recordingArgs));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Audio send failed: {ex.Message}");
            }
        }
        public Message ProcessCompleteRecording(RecordingType type, bool hasVideo, bool hasAudio, Message message)
        {
            try
            {
                // Prevent duplicate processing for the same recording session
                string sessionId = $"{type}_{DateTime.Now:yyyyMMddHHmmss}";

                if (_lastProcessedRecordingId == sessionId)
                {
                    Debug.WriteLine($"⚠️ Recording {sessionId} already processed, skipping duplicate");
                    return new Message();
                }

                _lastProcessedRecordingId = sessionId;
                var videoFrames = new List<byte[]>(MediaManager._messageServer?.RV ?? new List<byte[]>());
                var audioBytes = new List<byte>(MediaManager._messageServer?.RA ?? new List<byte>());

                counter = sessionId;
                Debug.WriteLine(
                    $"Processing RECEIVED recording #{counter}: Video {videoFrames.Count}, Audio {audioBytes.Count}");

                // Validate we have the expected data
                bool actualHasVideo = videoFrames.Count > 0;
                bool actualHasAudio = audioBytes.Count > 0;

                if (!actualHasVideo && !actualHasAudio)
                {
                    Debug.WriteLine("❌ No recording data found, skipping");
                    ClearRecordingBuffers();
                    return new Message();
                }

                // Save recording data in memory first
                RecordedData[counter] = (videoFrames, audioBytes);

                // Create the message for the recording
                var recordingMessage = new Message
                {
                    Type = MessageType.Recording,
                    Text = "Recording received",
                    FromIP = message.FromIP,
                    IsFromSender = false,
                    Timestamp = DateTime.Now,
                    RecordingId = counter,
                    HasVideo = actualHasVideo,
                    HasAudio = actualHasAudio,
                    Duration = EstimateRecordingDuration(audioBytes.Count),
                    DeliveryStatus = MessageDeliveryStatus.Delivered
                };

                // Setup play command (can stay async inside, it's executed later)
                recordingMessage.PlayCommand = new Command(() =>
                {
                    Debug.WriteLine($"Play recording #{recordingMessage.RecordingId}");
                });

                // 🔹 Fire-and-forget persistence work
                Task.Run(async () =>
                {
                    try
                    {
                        if (_storage != null)
                        {
                            string? fileName = "";

                            if (videoFrames.Count > 0)
                            {
                                fileName = await _storage.SaveRecordingDataAsync(
                                    videoFrames,
                                    audioBytes,
                                    recordingMessage.RecordingId,
                                    "video_with_audio");
                            }
                            else
                            {
                                fileName = await _storage.SaveRecordingDataAsync(
                                null,
                                audioBytes,
                                recordingMessage.RecordingId,
                                "audio");
                            }

                            recordingMessage.RecordingFileName = fileName ?? "";
                            if (Contact == null) await _storage.SaveMessageAsync(null, recordingMessage);
                            else await _storage.SaveMessageAsync(Contact.Id.ToString(), recordingMessage);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"❌ Error saving recording/message: {ex}");
                    }
                });
                var name = (Contacts ?? MediaManager.Contacts)?.FirstOrDefault(c => c.IPAddress == message.FromIP)?.Name;

                var args = new RecordingCompletedProperties
                {
                    RecordingId = counter,
                    SenderIP = message.FromIP,
                    SenderName = name ?? "Unknown",
                    Type = type,
                    ReceivedAt = DateTime.Now,
                    HasVideo = actualHasVideo,
                    HasAudio = actualHasAudio,
                    VideoFrameCount = videoFrames.Count,
                    AudioDataSize = audioBytes.Count
                };

                MediaManager.TriggerNotificationRequested(
                    "New Recording",
                    $"Recording received from {recordingMessage.FromIP}");

                Debug.WriteLine($"✅ Complete recording processing finished for #{counter}");

                // Trigger the RecordingCompleted event for Chat page on the UI thread
                if (MainThread.IsMainThread)
                    RecordingCompleted?.Invoke(args);
                else
                    MainThread.BeginInvokeOnMainThread(() => RecordingCompleted?.Invoke(args));

                ClearRecordingBuffers();
                return recordingMessage;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error processing complete recording: {ex}");
                ClearRecordingBuffers();
                _lastProcessedRecordingId = "";
                return new Message();
            }
        }
        private TimeSpan EstimateRecordingDuration(int audioDataSize)
        {
            if (audioDataSize > 0)
            {
                // ✅ FIX: G.729 encoding
                // - 10 bytes per frame
                // - Each frame = 20ms (0.02 seconds)
                int frameCount = audioDataSize / 20;
                double durationSeconds = frameCount * 0.02; // 20ms per frame

                return TimeSpan.FromSeconds(durationSeconds);
            }
            return TimeSpan.Zero;
        }
        public void ResetRecordingSession()
        {
            _lastProcessedRecordingId = "";
            Debug.WriteLine("🔄 Recording session reset");
        }
        private void ClearRecordingBuffers()
        {
            try
            {
                Debug.WriteLine("🧹 Clearing recording buffers...");

                MediaManager._messageServer?.RV?.Clear();
                MediaManager._messageServer?.RA?.Clear();

                if (MediaManager._messageServer != null) MediaManager._messageServer.videoComplete = false;
                if (MediaManager._messageServer != null) MediaManager._messageServer.audioComplete = false;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error clearing buffers: {ex}");
            }
        }
        // Get recording info
        public RecordingInfo GetRecordingInfo(string recordingId)
        {
            if (!RecordedData.ContainsKey(recordingId)) return new RecordingInfo();
            var (videoFrames, audioBytes) = RecordedData[recordingId];
            return new RecordingInfo
            {
                Id = recordingId,
                HasVideo = videoFrames.Count > 0,
                HasAudio = audioBytes.Count > 0,
                VideoFrameCount = videoFrames.Count,
                AudioDataSize = audioBytes.Count
            };
        }

        [RelayCommand]
        public void SwitchCamera()  // Fixed: Changed from async void to async Task
        {
            Debug.WriteLine("🔄 SwitchCamera command executed");
            try
            {
                Task.Run(async () =>
                {
                    await VideoRecordInstance.SwitchCameraAsync(0);
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Error switching camera: {ex.Message}");
            }
        }
        #endregion

        #region Disposal
        public void Dispose()
        {
            try
            {
                VideoFrames?.Clear();
                AudBuffer?.Clear();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Disposal error: {ex.Message}");
            }
        }
        private async Task GoBackToChat()
        {
            try
            {
                // Navigate back to chat page
                await Shell.Current.GoToAsync("..");
                System.Diagnostics.Debug.WriteLine("🔙 Returned to chat page");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error navigating back to chat: {ex.Message}");
            }
        }
        #endregion

    }
}