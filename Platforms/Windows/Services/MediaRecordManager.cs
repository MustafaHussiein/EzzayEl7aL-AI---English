using AForge.Video.DirectShow;
using EzzayEl7aL.Models;
using EzzayEl7aL.Services;
//using GroovyCodecs.G729;
using MediaToolkit;
using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls.PlatformConfiguration;
using Microsoft.VisualBasic;
using NAudio.Wave;
using OpenCvSharp;
using OpenCvSharp.Flann;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Windows.Storage.Streams;
using audio = EzzayEl7aL.Models.MediaHw;
using Buffer = System.Buffer;
using EncodingS = System.Text.Encoding;
using FileSystem = Microsoft.Maui.Storage.FileSystem;
using Rect = Microsoft.Maui.Graphics.Rect;

namespace EzzayEl7aL.Platforms.Windows.Services
{
    public class MediaRecordManager
    {
        // Length of the audio that was just started; the video loop spreads its frames over it.
        private static double _playbackAudioMs;

        public class Video : IVideoRecord
        {
            public int _currentFrameIndex = 0;
            private List<Mat> currentBuffer = new List<Mat>();
            private StatusR currentStatus = StatusR.ready;
            private int videoW = 640, videoH = 480, CamIdx = 0;
            private VideoWriter? videoWriter;
            private VideoCapture? videoCapture;
            private FilterInfoCollection? videoDevices = new FilterInfoCollection(FilterCategory.VideoInputDevice);
            private List<byte[]> ImgBuffer = new List<byte[]>();
            private const int TARGET_FPS = 15;
            private const int FRAME_INTERVAL_MS = 1000 / TARGET_FPS; // 40ms per frame

            // Synchronized playback fields (like Android)
            private CancellationTokenSource? playbackCancellation;
            private volatile bool isPlaybackActive = false;
            public event Action<byte[]>? OnFrameRecordReady;
            public event Action<byte[]>? OnFramePlayReady;
            #region Recording
            private ImageSource? MatToImageSource(Mat mat)
            {
                try
                {
                    if (mat == null || mat.Empty()) return null;

                    byte[] imageData;
                    if (Cv2.ImEncode(".jpg", mat, out imageData))
                    {
                        return ImageSource.FromStream(() => new MemoryStream(imageData));
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Error converting Mat to ImageSource: {ex.Message}");
                }
                return null;
            }
            public async void StartRecording(int index = 0)
            {
                StopRecording();
                await RecordLoopAsync();
            }
            private async Task RecordLoopAsync()
            {
                try
                {
                    // Initialize Video Capture First
                    videoCapture = new VideoCapture(CamIdx);
                    int retries = 0;
                    while (!videoCapture.IsOpened() && retries < 3)
                    {
                        Debug.WriteLine($"⚠️ Camera not opened, retry {retries + 1}/3");
                        videoCapture?.Dispose();
                        Thread.Sleep(500);
                        videoCapture = new VideoCapture(CamIdx);
                        retries++;
                    }

                    if (!videoCapture.IsOpened())
                    {
                        Debug.WriteLine("❌ Failed to open video capture device after retries");
                        return;
                    }
                    if (!videoCapture.IsOpened()) return;

                    if (currentStatus != StatusR.changingCam)
                    {
                        currentStatus = StatusR.onRecord;
                        ImgBuffer.Clear();
                        ImgBuffer = new List<byte[]>();
                    }

                    await StartFrameCaptureAsync();
                    System.Diagnostics.Debug.WriteLine("Video recording started!");
                }
                catch (OperationCanceledException)
                {
                    System.Diagnostics.Debug.WriteLine("Recording cancelled");
                }
                catch (Exception ex)
                {
                    currentStatus = StatusR.RecordStopped;
                    System.Diagnostics.Debug.WriteLine("Recording error: " + ex.Message);
                }
                finally
                {
                    // Ensure cleanup happens
                    CleanupResources();
                }
            }
            private async Task StartFrameCaptureAsync()
            {
                var sw = new Stopwatch();
                try
                {
                    while (currentStatus == StatusR.onRecord)
                    {
                        sw.Restart();
                        using Mat mat = new Mat();
                        if (videoCapture != null)
                        {
                            lock (videoCapture)
                            {
                                if (videoCapture == null || !videoCapture.IsOpened() || !videoCapture.Read(mat) || mat.Empty())
                                    continue;

                                Cv2.Flip(mat, mat, FlipMode.Y);
                            }
                        }
                        // 1. Encode ONCE
                        if (Cv2.ImEncode(".jpg", mat, out byte[] jpegData))
                        {
                            // 2. Display to UI (Reuse the encoded data)
                            OnFrameRecordReady?.Invoke(jpegData);
                            // 3. Store for Recording
                            long timestamp = Stopwatch.GetTimestamp();
                            byte[] tsBytes = BitConverter.GetBytes(timestamp); // 8 bytes (Indices 0-7)

                            // 1. Calculate correct total length: 8 (TS) + 2 (Header) + Jpeg
                            byte[] frameWithHeader = new byte[tsBytes.Length + 2 + jpegData.Length];

                            // 2. Copy Timestamp to indices 0-7
                            Buffer.BlockCopy(tsBytes, 0, frameWithHeader, 0, tsBytes.Length);

                            // 3. Set Header bytes at indices 8 and 9
                            byte byte1 = 0xEF;
                            byte byte2 = (CamIdx == 0) ? (byte)0x0F : (byte)0x1F;

                            frameWithHeader[tsBytes.Length] = byte1;     // Index 8
                            frameWithHeader[tsBytes.Length + 1] = byte2; // Index 9

                            // 4. CRITICAL FIX: Copy JPEG starting at Index 10
                            // The offset must be (tsBytes.Length + 2)
                            Buffer.BlockCopy(jpegData, 0, frameWithHeader, tsBytes.Length + 2, jpegData.Length);
                            ImgBuffer.Add(frameWithHeader);
                        }

                        // 4. Precision Timing
                        int elapsed = (int)sw.ElapsedMilliseconds;
                        int sleepTime = FRAME_INTERVAL_MS - elapsed;
                        if (sleepTime > 0)
                        {
                            await Task.Delay(sleepTime + 5);
                        }
                    }
                }
                catch (Exception ex) { Debug.WriteLine(ex.Message); }
            }
            private byte[] EncodeFrame(Mat frame)
            {
                try
                {
                    if (Cv2.ImEncode(".jpg", frame, out byte[] encoded))
                    {
                        return encoded;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error encoding frame: {ex.Message}");
                }
                return new byte[0];
            }
            public List<byte[]> StopRecording()
            {
                if (currentStatus == StatusR.onRecord)
                {
                    currentStatus = StatusR.RecordStopped;
                }

                // Ensure cleanup
                CleanupResources();

                return ImgBuffer ?? new List<byte[]>();
            }
            private void CleanupResources()
            {
                try
                {
                    // Destroy OpenCV windows first

                    // Clean up video capture
                    if (videoCapture != null)
                    {
                        if (videoCapture.IsOpened())
                        {
                            videoCapture.Dispose();
                        }
                        videoCapture = null;
                    }

                    // Clean up video writer
                    //if (videoWriter != null)
                    //{
                    //    videoWriter.Release();
                    //    videoWriter.Dispose();
                    //    videoWriter = null;
                    //}

                    System.Diagnostics.Debug.WriteLine("Resources cleaned up successfully!");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error during cleanup: {ex.Message}");
                }
            }
            #endregion

            #region Synchronized Playback
            private volatile bool isProcessingFrame = false;
            private readonly object playbackFrameLock = new object();

            public void StartPlayback(List<byte[]> imgbuffer)
            {
                StopPlayback(); // Always stop first

                if (imgbuffer == null || imgbuffer.Count == 0)
                {
                    System.Diagnostics.Debug.WriteLine("Empty video buffer provided");
                    return;
                }

                _currentFrameIndex = 0;
                currentStatus = StatusR.isPlaying;
                isPlaybackActive = true;
                playbackCancellation = new CancellationTokenSource();

                Debug.WriteLine($"🎬 Starting playback: {imgbuffer.Count} frames");

                // Start synchronized playback
                Task.Run(() => SynchronizedPlaybackLoop(imgbuffer, playbackCancellation.Token));
            }

            private async Task SynchronizedPlaybackLoop(List<byte[]> tempBuffer, CancellationToken cancellationToken)
            {
                try
                {
                    Debug.WriteLine($"🎬 Playback started: {tempBuffer.Count} frames");

                    // Time per frame = audio length / frame count (15 FPS only if there is no audio).
                    double frameTimeMs = _playbackAudioMs > 0 ? _playbackAudioMs / tempBuffer.Count : 1000.0 / TARGET_FPS;
                    _playbackAudioMs = 0;
                    Stopwatch overallTimer = Stopwatch.StartNew();
                    int framesDisplayed = 0;

                    for (int i = 0; i < tempBuffer.Count; i++)
                    {
                        // ✅ Check cancellation FIRST
                        if (cancellationToken.IsCancellationRequested || !isPlaybackActive)
                        {
                            Debug.WriteLine($"🛑 Playback stopped at frame {i}/{tempBuffer.Count}");
                            break;
                        }

                        if (cancellationToken.IsCancellationRequested) break;
                        if (currentStatus == StatusR.isPaused) overallTimer.Stop();   // pause is not lateness
                        while (currentStatus == StatusR.isPaused)
                        {
                            await Task.Delay(100, cancellationToken);
                            if (cancellationToken.IsCancellationRequested || !isPlaybackActive)
                                break;
                        }

                        overallTimer.Start();

                        byte[] frameData = tempBuffer[i];

                        if (frameData == null || frameData.Length <= 8)
                        {
                            Debug.WriteLine($"⚠️ Frame {i} invalid, skipping");
                            continue;
                        }
                        _currentFrameIndex = i;
                        // ✅ CRITICAL: Process frame SYNCHRONOUSLY to prevent race conditions
                        byte[]? displayData = null;

                        lock (playbackFrameLock)
                        {
                            if (isProcessingFrame)
                            {
                                Debug.WriteLine($"⚠️ Frame {i} skipped - previous frame still processing");
                                continue;
                            }

                            isProcessingFrame = true;

                            try
                            {
                                displayData = ProcessFrameForDisplay(frameData);
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"❌ Frame {i} processing error: {ex.Message}");
                                displayData = null;
                            }
                            finally
                            {
                                isProcessingFrame = false;
                            }
                        }

                        // ✅ Display frame if processing succeeded
                        if (displayData != null && displayData.Length > 0)
                        {
                            if (isPlaybackActive && !cancellationToken.IsCancellationRequested)
                            {
                                // Update UI
                                bool uiUpdated = false;
                                MainThread.BeginInvokeOnMainThread(() =>
                                {
                                    try
                                    {
                                        if (isPlaybackActive)
                                        {
                                            OnFramePlayReady?.Invoke(displayData);
                                            uiUpdated = true;
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        Debug.WriteLine($"❌ UI update error frame {i}: {ex.Message}");
                                    }
                                });

                                framesDisplayed++;

                                // Log progress
                                if (framesDisplayed % 30 == 0)
                                {
                                    Debug.WriteLine($"✅ Displayed {framesDisplayed}/{tempBuffer.Count} frames");
                                }
                            }
                            else
                            {
                                Debug.WriteLine($"🚫 Frame {i} blocked - playback inactive");
                                break;
                            }
                        }
                        else
                        {
                            Debug.WriteLine($"⚠️ Frame {i} - no display data");
                        }

                        // ✅ Frame timing - calculate time for THIS specific frame
                        long targetTimeMs = (long)((i + 1) * frameTimeMs);
                        long elapsedMs = overallTimer.ElapsedMilliseconds;
                        int delayNeeded = (int)(targetTimeMs - elapsedMs);

                        if (delayNeeded > 0)
                        {
                            try
                            {
                                await Task.Delay(delayNeeded, cancellationToken);
                            }
                            catch (OperationCanceledException)
                            {
                                Debug.WriteLine($"🛑 Delay cancelled at frame {i}");
                                break;
                            }
                        }
                        else if (delayNeeded < -100)
                        {
                            // More than 100ms behind - we're falling behind
                            Debug.WriteLine($"⚠️ Playback lagging: {-delayNeeded}ms behind at frame {i}");
                            await Task.Yield(); // Let other tasks run
                        }
                    }

                    Debug.WriteLine($"🏁 Playback completed: {framesDisplayed}/{tempBuffer.Count} frames displayed");
                }
                catch (OperationCanceledException)
                {
                    Debug.WriteLine("🛑 Playback cancelled");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Playback loop error: {ex.Message}\n{ex.StackTrace}");
                }
                finally
                {
                    isPlaybackActive = false;
                    currentStatus = StatusR.playingStopped;
                    isProcessingFrame = false;
                    Debug.WriteLine("🔚 Playback loop finished");
                }
            }

            // ✅ SIMPLIFIED ProcessFrameForDisplay - reduce complexity
            private byte[]? ProcessFrameForDisplay(byte[] frameData)
            {
                try
                {
                    if (frameData == null || frameData.Length <= 8)
                        return null;

                    int startpoint = 10;

                    int imageSize = frameData.Length - startpoint;
                    if (imageSize <= 0)
                        return null;

                    byte[] jpegData = new byte[imageSize];
                    Buffer.BlockCopy(frameData, startpoint, jpegData, 0, imageSize);

                    // Android already rotated the bitmap physically
                    return jpegData;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ ProcessFrameForDisplay error: {ex.Message}");
                    return null;
                }
            }
            public void StopPlayback()
            {
                try
                {
                    Debug.WriteLine("🛑 StopPlayback called");

                    // ✅ Set flags immediately
                    isPlaybackActive = false;
                    currentStatus = StatusR.playingStopped;

                    // ✅ Cancel playback
                    if (playbackCancellation != null && !playbackCancellation.IsCancellationRequested)
                    {
                        playbackCancellation.Cancel();
                        Debug.WriteLine("✅ Cancellation requested");
                    }

                    // ✅ Wait briefly for loop to stop
                    Thread.Sleep(100);

                    // ✅ Clear UI
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        try
                        {
                            OnFramePlayReady?.Invoke(null);
                            Debug.WriteLine("🧹 UI cleared");
                        }
                        catch { }
                    });

                    // ✅ Cleanup
                    try
                    {
                        playbackCancellation?.Dispose();
                        playbackCancellation = null;
                    }
                    catch { }

                    Debug.WriteLine("✅ Playback stopped");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ StopPlayback error: {ex.Message}");
                }
            }

            public void PausePlay()
            {
                if (currentStatus == StatusR.isPlaying)
                {
                    currentStatus = StatusR.isPaused;
                    Debug.WriteLine("⏸️ Paused");
                }
                else if (currentStatus == StatusR.isPaused)
                {
                    currentStatus = StatusR.isPlaying;
                    Debug.WriteLine("▶️ Resumed");
                }
            }
            #endregion
            #region Cam
            public void SetResolution(int Width, int Height)
            {
                videoW = Width;
                videoH = Height;
                if (videoCapture != null)
                {
                    videoCapture.Set(VideoCaptureProperties.FrameWidth, Width);
                    videoCapture.Set(VideoCaptureProperties.FrameHeight, Height);
                }
            }

            public (string, FilterInfoCollection?) DetectCameras()
            {
                if (videoDevices?.Count == 0)
                {
                    return ("No video devices found.", videoDevices);
                }
                return ("true", videoDevices);
            }

            public (string, List<(int, int)>) GetCameraResolutions(FilterInfo device)
            {
                var common_resolutios = new List<(int, int)>();
                try
                {
                    VideoCaptureDevice videoSource = new VideoCaptureDevice(device.MonikerString);
                    foreach (VideoCapabilities capability in videoSource.VideoCapabilities)
                    {
                        if (capability.FrameSize.Width < 800)
                            common_resolutios.Add((capability.FrameSize.Width, capability.FrameSize.Height));
                    }
                }
                catch (Exception ex)
                {
                    return ("Failed to open cam: " + ex.Message, new List<(int, int)>());
                }
                return ("true", common_resolutios);
            }

            public async Task SwitchCameraAsync(int index = 0)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (videoDevices?.Count <= 1) return;
                        if (CamIdx < videoDevices?.Count - 1) CamIdx++;
                        else if (CamIdx == videoDevices?.Count - 1) CamIdx--;

                        // Stop the current calling if it's active
                        if (currentStatus == StatusR.onRecord)
                        {
                            currentStatus = StatusR.changingCam;
                            StopRecording();
                        }

                        // Start with the new camera index
                        StartRecording();
                    });
                }
                catch (Exception ex)
                {
                    var msg = $"Error switching camera: {ex.Message}";
                }
            }
            #endregion

            #region FileSaving
            public string SaveToFile(string filename, List<Mat> buffer, int fps)
            {
                StartWritingToFile(filename, buffer, fps);
                return "";
            }

            // Save timestamped frames to file (like Android)
            public async Task<bool> SaveRecordingToFile(string filePath)
            {
                try
                {
                    if (ImgBuffer.Count == 0)
                    {
                        System.Diagnostics.Debug.WriteLine("No frames to save");
                        return false;
                    }
                    await Task.Run(() =>
                    {
                        System.Diagnostics.Debug.WriteLine($"Saving {ImgBuffer.Count} frames to {filePath}");

                        using var fileStream = new FileStream(filePath, FileMode.Create);
                        using var writer = new BinaryWriter(fileStream);

                        writer.Write(ImgBuffer.Count);

                        foreach (var frame in ImgBuffer)
                        {
                            writer.Write(frame.Length);
                            writer.Write(frame);
                        }

                        System.Diagnostics.Debug.WriteLine("Recording saved successfully");
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"SaveRecordingToFile error: {ex.Message}");
                    return false;
                }
            }
            public async Task<bool> LoadRecordingFromFile(string filePath)
            {
                try
                {
                    if (!File.Exists(filePath))
                    {
                        System.Diagnostics.Debug.WriteLine($"File not found: {filePath}");
                        return false;
                    }
                    ImgBuffer.Clear();
                    await Task.Run(() =>
                    {
                        using var fileStream = new FileStream(filePath, FileMode.Open);
                        using var reader = new BinaryReader(fileStream);

                        int frameCount = reader.ReadInt32();
                        System.Diagnostics.Debug.WriteLine($"Loading {frameCount} frames from {filePath}");

                        for (int i = 0; i < frameCount; i++)
                        {
                            int frameLength = reader.ReadInt32();
                            byte[] frameData = reader.ReadBytes(frameLength);
                            ImgBuffer.Add(frameData);
                        }

                        System.Diagnostics.Debug.WriteLine($"{ImgBuffer.Count} frames loaded successfully");
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"LoadRecordingFromFile error: {ex.Message}");
                    return false;
                }
            }
            // Starts video recording with audio
            private void StartWritingToFile(string Path, List<Mat> buffer, int fps)
            {
                try
                {
                    currentStatus = StatusR.RecordStopped;
                    videoWriter = new VideoWriter(Path, FourCC.XVID, fps, new OpenCvSharp.Size(videoW, videoH));
                    videoWriter.Open(Path, FourCC.XVID, fps, new OpenCvSharp.Size(videoW, videoH));
                    foreach (var f in buffer)
                    {
                        videoWriter.Write(f);
                        f.Dispose();
                    }
                }
                catch (Exception)
                {
                    System.Diagnostics.Debug.WriteLine("Error in start writing!");
                }
            }
            #endregion
        }
        public class Audio : IAudioRecord
        {
            public byte[]? newBuffer, flattenedBuffer;
            public StatusR currentStatus;
            public Task? _callingTask;
            public BufferedWaveProvider? bufferedWaveProvider;
            public BufferedWaveProvider? bufferedWaveProvider_temp;
            public AudioFileReader? audioFileReader;
            public ConcurrentQueue<byte[]>? audioBuffer;
            private static readonly int fps = 25;
            public readonly int bufferMilliS = 1000 / fps;
            public event Action OnDevicesChanged = delegate { };
            private int lastWaveInDeviceCount, lastWaveOutDeviceCount, deviceno = 0;

            public bool IsPlaying;
            //G729Decoder decoder = new G729Decoder();
            //G729Encoder encoder = new G729Encoder();
            private void InitializeBuffers()
            {
                audioBuffer = new();
                // Clean up existing buffers
                bufferedWaveProvider?.ClearBuffer();
                bufferedWaveProvider_temp?.ClearBuffer();

                bufferedWaveProvider = new BufferedWaveProvider(audio.waveFormat)
                {
                    BufferLength = audio.waveFormat.AverageBytesPerSecond * 300, // 300 sec buffer
                    DiscardOnBufferOverflow = true, // Changed to true to prevent overflow
                    ReadFully = false,
                };

                bufferedWaveProvider_temp = new BufferedWaveProvider(audio.waveFormat)
                {
                    BufferLength = audio.waveFormat.AverageBytesPerSecond * 300,
                    DiscardOnBufferOverflow = true,
                    ReadFully = false,
                };
            }
            #region Recording
            public void StartRecording(bool _ = false)
            {
                InitializeBuffers();
                currentStatus = StatusR.onRecord;
                try
                {
                    if (audio.waveIn == null) return;

                    audio.waveIn.DataAvailable += (sender, args) =>
                    {
                        if (args.BytesRecorded > 0)
                        {
                            byte[] bufferCopy = new byte[args.BytesRecorded];
                            Buffer.BlockCopy(args.Buffer, 0, bufferCopy, 0, args.BytesRecorded);
                            audioBuffer.Enqueue(bufferCopy);
                            //var encoded = encoder.Process(bufferCopy);
                            //audioBuffer.Enqueue(encoded);
                        }
                    };

                    audio.waveIn.RecordingStopped += (sender, args) =>
                    {
                        audio.PrewarmAudioRecord();
                        IsPlaying = false;
                        System.Diagnostics.Debug.WriteLine("🔴 Audio recording stopped.");
                    };
                    audio.waveIn?.StartRecording();
                    System.Diagnostics.Debug.WriteLine("🎤 Audio recording started successfully!");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Failed to start audio recording: {ex.Message}");
                }
            }

            public List<byte[]> StopRecording()
            {
                audio.waveIn?.StopRecording();
                audio.waveIn.DataAvailable -= (sender, args) =>
                {
                    if (args.BytesRecorded > 0)
                    {
                        byte[] bufferCopy = new byte[args.BytesRecorded];
                        Buffer.BlockCopy(args.Buffer, 0, bufferCopy, 0, args.BytesRecorded);
                        audioBuffer.Enqueue(bufferCopy);
                        //var encoded = encoder.Process(bufferCopy);
                        //audioBuffer.Enqueue(encoded);
                    }
                };
                audio.PrewarmAudioRecord();
                currentStatus = StatusR.RecordStopped;
                if (audioBuffer != null) return audioBuffer.ToList(); else return new List<byte[]>();
            }
            #endregion
            #region Playback
            private TaskCompletionSource<bool>? playbackCompletionSource;

            private readonly object waveOutLock = new();
            private BufferedWaveProvider currentPlaybackProvider; // Keep reference

            public void StartPlayback(byte[] buffer)
            {
                lock (waveOutLock)
                {
                    try
                    {
                        // Clean stop first
                        StopPlayback();
                        InitializeBuffers();
                        if (buffer == null || buffer.Length == 0)
                        {
                            Debug.WriteLine("❌ Empty audio buffer provided");
                            return;
                        }

                        Debug.WriteLine($"🎵 Starting playback - Encoded buffer: {buffer.Length} bytes");

                        // ✅ DECODE FRAME-BY-FRAME (G.729 = 10 bytes per frame)
                        const int FRAME_SIZE = 100;
                        List<byte> decodedData = new List<byte>();
                        int totalFrames = buffer.Length / FRAME_SIZE;
                        int processedFrames = 0;

                        System.Diagnostics.Debug.WriteLine($"📊 Processing {totalFrames} G.729 frames");

                        for (int i = 0; i < totalFrames; i++)
                        {
                            byte[] frame = new byte[FRAME_SIZE];
                            Array.Copy(buffer, i * FRAME_SIZE, frame, 0, FRAME_SIZE);
                            decodedData.AddRange(frame);
                            processedFrames++;
                            //byte[] decodedFrame = decoder.Process(frame);

                            //if (decodedFrame != null && decodedFrame.Length > 0)
                            //{
                            //    decodedData.AddRange(decodedFrame);
                            //    processedFrames++;
                            //}
                        }

                        byte[] decoded = decodedData.ToArray();


                        if (decoded == null || decoded.Length == 0)
                        {
                            Debug.WriteLine("❌ Decoding failed - no output data");
                            return;
                        }
                        // ✅ CREATE AND STORE PROVIDER REFERENCE
                        playbackCompletionSource = new TaskCompletionSource<bool>();

                        currentPlaybackProvider = new BufferedWaveProvider(audio.waveFormat)
                        {
                            BufferLength = Math.Max(decoded.Length * 2, audio.waveFormat.AverageBytesPerSecond * 5),
                            ReadFully = false,
                            DiscardOnBufferOverflow = false
                        };

                        // ✅ VERIFY PROVIDER BEFORE USING
                        if (currentPlaybackProvider == null)
                        {
                            Debug.WriteLine("❌ Failed to create BufferedWaveProvider");
                            return;
                        }

                        // Add decoded PCM data
                        currentPlaybackProvider.AddSamples(decoded, 0, decoded.Length);
                        _playbackAudioMs = decoded.Length * 1000.0 / audio.waveFormat.AverageBytesPerSecond;
                        Debug.WriteLine($"🎵 Added {decoded.Length} bytes to buffer. Buffer has {currentPlaybackProvider.BufferedBytes} bytes");

                        if (audio.waveOut == null)
                        {
                            Debug.WriteLine("❌ Failed to create WaveOutEvent");
                            currentPlaybackProvider = null;
                            return;
                        }

                        audio.waveOut.PlaybackStopped += WaveOut_PlaybackStopped;

                        // ✅ DOUBLE-CHECK PROVIDER BEFORE INIT
                        if (currentPlaybackProvider == null)
                        {
                            Debug.WriteLine("❌ Provider became null before Init");
                            return;
                        }

                        audio.waveOut.Init(currentPlaybackProvider);
                        audio.waveOut.Play();

                        IsPlaying = true;
                        Debug.WriteLine("🎵 WaveOut playback started");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"❌ Audio playback error: {ex}");
                        playbackCompletionSource?.TrySetException(ex);
                        StopPlayback();
                    }
                }
            }

            private void WaveOut_PlaybackStopped(object sender, StoppedEventArgs e)
            {
                lock (waveOutLock)
                {
                    audio.PrewarmAudioPlayback();
                    IsPlaying = false;
                    Debug.WriteLine("🔇 Audio playback stopped");

                    if (e.Exception != null)
                    {
                        Debug.WriteLine($"❌ Audio stopped with error: {e.Exception.Message}");
                        playbackCompletionSource?.TrySetException(e.Exception);
                    }
                    else
                    {
                        Debug.WriteLine("✅ Audio playback completed successfully");
                        playbackCompletionSource?.TrySetResult(true);
                    }
                }
            }

            public void StopPlayback()
            {
                lock (waveOutLock)
                {
                    try
                    {
                        IsPlaying = false;
                        currentStatus = StatusR.playingStopped;

                        // Complete any waiting tasks
                        playbackCompletionSource?.TrySetResult(false);
                        playbackCompletionSource = null;
                        if (audio.waveOut != null)
                        {
                            try
                            {
                                audio.waveOut.Stop();
                                audio.waveOut.PlaybackStopped -= WaveOut_PlaybackStopped;
                                audio.PrewarmAudioPlayback();
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"⚠️ Error stopping WaveOut: {ex.Message}");
                            }
                        }

                        // Clear provider reference
                        if (currentPlaybackProvider != null)
                        {
                            try
                            {
                                currentPlaybackProvider.ClearBuffer();
                            }
                            catch { }
                            currentPlaybackProvider = null;
                        }

                        // Also clear the old reference if it exists
                        if (bufferedWaveProvider != null)
                        {
                            try
                            {
                                bufferedWaveProvider.ClearBuffer();
                            }
                            catch { }
                            bufferedWaveProvider = null;
                        }

                        Debug.WriteLine("🧹 Audio playback cleaned up");
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"❌ Error in StopPlayback: {ex.Message}");
                    }
                }
            }

            public void PausePlay()
            {
                lock (waveOutLock)
                {
                    if (audio.waveOut == null) return;

                    if (audio.waveOut.PlaybackState == PlaybackState.Playing)
                    {
                        audio.waveOut.Pause();
                        IsPlaying = false;
                        Debug.WriteLine("⏸️ Audio paused");
                    }
                    else if (audio.waveOut.PlaybackState == PlaybackState.Paused)
                    {
                        audio.waveOut.Play();
                        IsPlaying = true;
                        Debug.WriteLine("▶️ Audio resumed");
                    }
                }
            }
            #endregion
            #region Devices
            public async Task StartDeviceChangeListenerAsync()
            {
                while (true)
                {
                    if (WaveIn.DeviceCount != lastWaveInDeviceCount || WaveOut.DeviceCount != lastWaveOutDeviceCount)
                    {
                        lastWaveInDeviceCount = WaveIn.DeviceCount;
                        lastWaveOutDeviceCount = WaveOut.DeviceCount;
                        // Trigger the event
                        OnDevicesChanged?.Invoke();
                        if (audio.waveIn != null) SetInputDevice(0);
                        if (audio.waveOut != null) SetOutputDevice(0);
                    }
                    await Task.Delay(1000); // Async wait to prevent thread blocking
                }
            }
            // List available input devices
            public List<string> GetInputDevices()
            {
                var devices = new List<string>();
                for (int i = 0; i < WaveIn.DeviceCount; i++)
                {
                    var capabilities = WaveIn.GetCapabilities(i);
                    devices.Add($"{i}: {capabilities.ProductName}");
                }
                return devices;
            }
            // List available output devices
            public List<string> GetOutputDevices()
            {
                var devices = new List<string>();
                for (int i = 0; i < WaveOut.DeviceCount; i++)
                {
                    devices.Add($"{i}: {WaveOut.GetCapabilities(i).ProductName}");
                }
                return devices;
            }
            // Change input device
            public void SetInputDevice(int deviceNumber)
            {
                if (deviceNumber >= 0 && deviceNumber < WaveIn.DeviceCount)
                {
                    deviceno = deviceNumber;
                    if (audio.waveIn != null) audio.waveIn.DeviceNumber = deviceno;
                }
                else
                {
                    throw new ArgumentOutOfRangeException(nameof(deviceNumber), "Invalid input device number.");
                }
            }
            // Change output device
            public void SetOutputDevice(int deviceNumber)
            {
                if (audio.waveOut != null) audio.waveOut.Stop();

                if (deviceNumber >= 0 && deviceNumber < WaveOut.DeviceCount)
                {
                    if (audio.waveOut != null) audio.waveOut.DeviceNumber = deviceNumber;
                }
                else
                {
                    throw new ArgumentOutOfRangeException(nameof(deviceNumber), "Invalid output device number.");
                }
            }
            #endregion
        }
    }
}