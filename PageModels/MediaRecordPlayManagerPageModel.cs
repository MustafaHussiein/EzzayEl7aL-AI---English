using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EzzayEl7aL.Services;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Collections.Concurrent;
using System.Diagnostics;
using EzzayEl7aL.Models;
using audio = EzzayEl7aL.Models.MediaHw;
namespace EzzayEl7aL.PageModels
{
    public partial class MediaRecordPlayManagerPageModel : ObservableObject, INotifyPropertyChanged
    {
        #region Fields
        public IVideoRecord VideoRecordInstance;
        IAudioRecord AudioRecordInstance;
        #endregion

        #region Properties

        [ObservableProperty]
        private bool isPlaying = false, isPaused = false;

        private CancellationTokenSource? playbackCts;

        private int _currentByteIndex = 0; // Track current playback position
        private byte[] _currentAudioBuffer; // Store current audio being played
        [ObservableProperty]
        private List<byte[]>? videoFrames;

        [ObservableProperty]
        private List<byte[]>? audBuffer;

        [ObservableProperty]
        private Dictionary<int, (List<byte[]>, List<byte>)>? recordedData = new();

        [ObservableProperty]
        private ImageSource? receivedVideoPlayFrameW;
        [ObservableProperty]
        private byte[]? receivedVideoPlayFrameM, audioToPlay;
        private ImageSource _lastPlaybackFrame; // Add field to cache last frame
        private readonly object _frameLock = new object(); // Add lock
        private bool _isUpdatingFrame = false;
        private MemoryStream? _currentStream; // Keep stream alive

        #endregion

        #region Constructor
        public MediaRecordPlayManagerPageModel()
        {
            VideoRecordInstance = ServiceHelper.GetService<IVideoRecord>();
            AudioRecordInstance = ServiceHelper.GetService<IAudioRecord>();

            // Unsubscribe first to avoid duplicates
            VideoRecordInstance.OnFramePlayReady -= OnPlaybackFrameReady;
            VideoRecordInstance.OnFramePlayReady += OnPlaybackFrameReady;
        }

        private void OnPlaybackFrameReady(byte[] jpegBytes)
        {
            if (jpegBytes == null || jpegBytes.Length == 0)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    // Dispose old stream before clearing
                    CleanupCurrentStream();
                    ReceivedVideoPlayFrameM = null;
                    ReceivedVideoPlayFrameW = null;
                });
                return;
            }

            lock (_frameLock)
            {
                if (_isUpdatingFrame)
                    return;
                _isUpdatingFrame = true;
            }

            // ✅ CRITICAL for Android: Copy bytes to prevent disposal issues
            byte[] frameCopy = new byte[jpegBytes.Length];
            Buffer.BlockCopy(jpegBytes, 0, frameCopy, 0, jpegBytes.Length);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    // ✅ Dispose previous stream BEFORE creating new one
                    CleanupCurrentStream();

                    // ✅ Keep stream reference alive for Android
                    _currentStream = new MemoryStream(frameCopy);

#if ANDROID
                    // Android-specific: Use StreamImageSource to keep stream open
                    ReceivedVideoPlayFrameM = frameCopy;
#else
                    // Windows can use the direct stream
                    ReceivedVideoPlayFrameW = ImageSource.FromStream(() => _currentStream);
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
                Debug.WriteLine($"⚠️ Stream cleanup warning: {ex.Message}");
            }
        }
        #endregion

        #region Enhanced Playback Methods
        public async Task<bool> PlayRecording(List<byte[]> videoFrames, List<byte> audioBytes, bool isAlignedBuffer = false)
        {
            try
            {
                await StopPlayback();
                await Task.Delay(50); // Short reset delay

                IsPlaying = true;
                playbackCts = new CancellationTokenSource();

                bool hasVideo = videoFrames?.Count > 0;
                bool hasAudio = audioBytes?.Count > 0;

                if (!hasAudio) return hasVideo;

                byte[] audioData;

                if (isAlignedBuffer)
                {
                    // The buffer was already sliced and aligned in Chat.xaml.cs
                    audioData = audioBytes.ToArray();
                }
                else
                {
                    // Standard playback: skip the 1-byte control flag
                    audioData = audioBytes.Skip(1).ToArray();
                    byte flag = audioBytes[0];

                    // Apply delay logic only on initial start (not on seeks)
                    if (flag == 0x0F)
                    {
                        if (AudioRecordInstance != null) AudioRecordInstance.StartPlayback(audioData);
                        // Video and audio now share one start moment (audio gate + frame trimming at record time).
                        // The old 700 ms (Android) / 400 ms wait made the picture trail the sound.
                        // Tune this small value if the picture is still a bit early (+) or late (-).
                        const int VIDEO_START_OFFSET_MS = 0;
                        if (VIDEO_START_OFFSET_MS > 0) await Task.Delay(VIDEO_START_OFFSET_MS);
                        if (hasVideo) VideoRecordInstance.StartPlayback(videoFrames);
                        return true;
                    }
                }

                // Direct playback for aligned buffers or 0x0E flag
                if (hasAudio) AudioRecordInstance.StartPlayback(audioData);
                if (hasVideo) VideoRecordInstance.StartPlayback(videoFrames);

                return true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Playback Error: {ex.Message}");
                return false;
            }
        }
        [RelayCommand]
        public async Task StopPlayback()
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("🛑 Stopping playback...");
                IsPlaying = false;

                // Cancel any ongoing operations
                playbackCts?.Cancel();

                // OPTIMIZATION: Stop components concurrently
                await Task.Run(async () =>
                {
                    try
                    {
                        var stopTasks = new List<Task>();

                        // Stop video task
                        if (VideoRecordInstance != null)
                        {
                            stopTasks.Add(Task.Run(() =>
                            {
                                System.Diagnostics.Debug.WriteLine("📹 Stopping video...");
                                VideoRecordInstance.StopPlayback();
                                OnPlaybackFrameReady(null);
                            }));
                        }

                        // Stop audio task
                        if (AudioRecordInstance != null)
                        {
                            stopTasks.Add(Task.Run(async () =>
                            {
                                System.Diagnostics.Debug.WriteLine("🎵 Stopping audio...");
                                AudioRecordInstance.StopPlayback();

                                // Quick verification that audio stopped
                                for (int i = 0; i < 3; i++)
                                {
                                    await Task.Delay(50);
                                }
                            }));
                        }

                        // Wait for both with timeout
                        await Task.WhenAll(stopTasks).WaitAsync(TimeSpan.FromSeconds(1));
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠️ Cleanup warning: {ex.Message}");
                    }
                });

                // Clean up cancellation token
                try
                {
                    playbackCts?.Dispose();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"⚠️ CancellationToken dispose warning: {ex.Message}");
                }
                finally
                {
                    playbackCts = null;
                }
                System.Diagnostics.Debug.WriteLine("✅ Playback stopped and cleaned up");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error stopping playback: {ex.Message}");
            }
        }
        #endregion
    }
}