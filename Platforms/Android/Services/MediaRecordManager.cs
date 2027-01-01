using Android;
using Android.Bluetooth;
using Android.Content;
using Android.Content.PM;
using Android.Graphics;
using Android.Hardware.Camera2;
using Android.Media;
using Android.Media.Audiofx;
using Android.OS;
using Android.Util;
using Android.Views;
using AndroidX.Camera.Core;
using AndroidX.Camera.Lifecycle;
using AndroidX.Camera.Video;
using AndroidX.Camera.View;
using AndroidX.Core.Content;
using AndroidX.Core.Util;
using AndroidX.Lifecycle;
using EzzayEl7aL.Models;
using EzzayEl7aL.Services;
using Java.Lang;
using Java.Nio;
using Java.Nio.Channels;
using Java.Security;
using Java.Util.Concurrent;
using Microsoft.Maui.Controls.Platform;
using Microsoft.VisualBasic;
using OpenCvSharp;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;
using Application = Android.App.Application;
using audio = EzzayEl7aL.Models.MediaHw;
using AudioFormat = Android.Media.AudioFormat;
using Bitmap = Android.Graphics.Bitmap;
using Buffer = System.Buffer;
using Debug = System.Diagnostics.Debug;
using Encoding = Android.Media.Encoding;
using EncodingA = Android.Media.Encoding;
using EncodingS = System.Text.Encoding;
using Exception = System.Exception;
using FileSystem = Microsoft.Maui.Storage.FileSystem;
using Math = System.Math;
using OperationCanceledException = Android.OS.OperationCanceledException;
using Path = System.IO.Path;
using Process = Android.OS.Process;
using Rect = Android.Graphics.Rect;
using Size = Android.Util.Size;
using Stream = Android.Media.Stream;
using Thread = System.Threading.Thread;
using ThreadPriority = Android.OS.ThreadPriority;

namespace EzzayEl7aL.Platforms.Android.Services
{
    public class MediaRecordManager
    {
        static bool isFrontCam = true;

        // Stopwatch ticks at which the first collected audio chunk STARTED.
        // Video.StopRecording uses it to drop frames captured before the audio began,
        // so picture and sound start at the same real-world moment.
        private static long s_audioStartTicks = 0;
        public class Video : IVideoRecord
        {
            #region Feilds
            StatusR currentStatus = StatusR.ready;
            public event Action<byte[]>? OnFrameRecordReady;
            public event Action<byte[]>? OnFramePlayReady;
            private bool isDisposed = false;

            // UNIFIED: Match Windows frame management
            private ConcurrentQueue<byte[]> ImgBuffer { get; set; } = new ConcurrentQueue<byte[]>();
            private volatile bool isRecording = false;
            private readonly object bufferLock = new object();

            // Camera components
            private Context? context;
            private ProcessCameraProvider? provider;
            private AndroidX.Camera.Core.Preview? preview;
            private ImageAnalysis? analysis;
            private CameraSelector? selector = CameraSelector.DefaultFrontCamera;
            private Java.Util.Concurrent.IExecutorService? backgroundExecutor;
            private AndroidX.Camera.View.PreviewView? localPreviewView;
            private readonly object previewLock = new object();
            private bool isPreviewSet = false;

            // UNIFIED: Match Windows performance settings
            public Size recordingResolution = new Size(240, 180); // Match Windows resolution
            private const int TARGET_FPS = 15; // Same as Windows
            private const int FRAME_INTERVAL_MS = 1000 / TARGET_FPS; // Same calculation as Windows
            private long lastUIUpdateTime = 0;
            private readonly object displayFrameLock = new object();
            // ✅ A/V SYNC FIX: Fired once when the first real frame arrives from the camera
            public event Action? OnFirstFrameRecorded;
            private volatile bool _firstFrameFired = false;
            // UNIFIED: Match Windows playback variables
            private CancellationTokenSource? playbackCancellation;
            private volatile bool isPlaybackActive = false;
            public int totalFrames, _currentFrameIndex; // Like Windows
            private readonly object playbackLock = new object(); // Like Windows
            ILifecycleOwner? lifecycleOwner;
            #endregion
            // Modify the OnFrameRecorded method to notify audio on first frame:
            //private volatile bool hasNotifiedAudioStart = false;
            public async Task PreWarmCameraSystem()
            {
                currentStatus = StatusR.ready;
                try
                {
                    System.Diagnostics.Debug.WriteLine("Starting video recording...");

                    isDisposed = false;
                    context = GetProperContext();

                    if (context == null)
                    {
                        System.Diagnostics.Debug.WriteLine("No context available");
                        return;
                    }

                    await Task.Run(async () =>
                    {
                        try
                        {
                            System.Diagnostics.Debug.WriteLine("Initializing camera...");

                            var cameraProviderFuture = ProcessCameraProvider.GetInstance(context);
                            provider = await AwaitListenableFuture<ProcessCameraProvider>(cameraProviderFuture);

                            lifecycleOwner = GetLifecycleOwner();
                            if (lifecycleOwner == null)
                            {
                                System.Diagnostics.Debug.WriteLine("No LifecycleOwner available");
                                return;
                            }

                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Camera initialization error: {ex.Message}");
                            throw;
                        }
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"StartRecording error: {ex.Message}");
                }
            }
            #region Recording
            public async void StartRecording(int index = 0)
            {
                ImgBuffer.Clear();
                ImgBuffer = new ConcurrentQueue<byte[]>();
                _firstFrameFired = false; // ✅ A/V SYNC FIX: Reset for new recording session
                if (lifecycleOwner != null) await SetupCameraAsync(lifecycleOwner);
            }

            private async Task SetupCameraAsync(ILifecycleOwner lifecycleOwner)
            {
                try
                {
                    System.Diagnostics.Debug.WriteLine("Setting up camera...");

                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        provider?.UnbindAll();
                        backgroundExecutor?.Shutdown();
                        backgroundExecutor = Executors.NewSingleThreadExecutor();

                        // UNIFIED: Match Windows resolution settings
                        preview = new AndroidX.Camera.Core.Preview.Builder()
                            .SetTargetResolution(new Size(180, 180)) // Match Windows preview
                            .Build();

                        analysis = new ImageAnalysis.Builder()
                            .SetTargetResolution(recordingResolution)
                            .SetBackpressureStrategy(ImageAnalysis.StrategyKeepOnlyLatest)
                            .SetOutputImageFormat(ImageAnalysis.OutputImageFormatRgba8888)   // was Yuv420888
                            .Build();

                        if (analysis == null || preview == null)
                        {
                            System.Diagnostics.Debug.WriteLine("Failed to create camera use cases");
                            return;
                        }

                        isRecording = true;
                        var analyzer = new OptimizedFrameAnalyzer(OnFrameRecorded, isFrontCam);
                        if (backgroundExecutor != null) analysis.SetAnalyzer(backgroundExecutor, analyzer);
                        try
                        {
                            System.Diagnostics.Debug.WriteLine("Binding camera on main thread...");

                            if (localPreviewView != null && isPreviewSet)
                            {
                                var mainExecutor = ContextCompat.GetMainExecutor(context);
                                if (mainExecutor != null) preview.SetSurfaceProvider(mainExecutor, localPreviewView.SurfaceProvider);
                                System.Diagnostics.Debug.WriteLine("Preview surface provider set");
                            }
                            else
                            {
                                System.Diagnostics.Debug.WriteLine("PreviewView not available for surface provider");
                            }

                            if (selector != null)
                            {
                                var camera = (localPreviewView != null && isPreviewSet)
                                    ? provider?.BindToLifecycle(lifecycleOwner, selector, preview, analysis)
                                    : provider?.BindToLifecycle(lifecycleOwner, selector, analysis);

                                if (camera != null)
                                {
                                    currentStatus = StatusR.onRecord;
                                    System.Diagnostics.Debug.WriteLine("Camera bound successfully");
                                }
                                else
                                {
                                    System.Diagnostics.Debug.WriteLine("Camera binding returned null");
                                }
                            }
                        }
                        catch (Exception bindEx)
                        {
                            System.Diagnostics.Debug.WriteLine($"Camera binding error: {bindEx.Message}");
                            throw;
                        }
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Camera setup error: {ex.Message}");
                    isRecording = false;
                    currentStatus = StatusR.ready;
                    throw;
                }
            }

            public List<byte[]> StopRecording()
            {
                try
                {
                    System.Diagnostics.Debug.WriteLine("Stopping video recording...");

                    // ✅ Stop recording flag immediately
                    isDisposed = true;
                    isRecording = false;
                    currentStatus = StatusR.RecordStopped;

                    // ✅ CRITICAL: Unbind camera on MAIN thread
                    MainThread.BeginInvokeOnMainThread(() =>
                    {
                        try
                        {
                            provider?.UnbindAll();
                            analysis?.ClearAnalyzer();
                            analysis = null;
                            preview = null;

                            backgroundExecutor?.Shutdown();
                            backgroundExecutor = null;

                            isPreviewSet = false;
                            localPreviewView = null;

                            System.Diagnostics.Debug.WriteLine("✅ Camera resources released on main thread");
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"⚠️ Camera cleanup warning: {ex.Message}");
                        }
                    });

                    // ✅ Get frame count BEFORE clearing
                    var frameList = ImgBuffer.ToList();

                    // Drop frames captured BEFORE the audio started (camera warm-up etc.)
                    long audioStart = s_audioStartTicks;
                    if (audioStart != 0 && frameList.Count > 1)
                    {
                        int firstKeep = 0;
                        while (firstKeep < frameList.Count - 1 &&
                               frameList[firstKeep].Length >= 8 &&
                               BitConverter.ToInt64(frameList[firstKeep], 0) < audioStart)
                            firstKeep++;
                        if (firstKeep > 0)
                        {
                            Debug.WriteLine($"🎯 A/V align: trimmed {firstKeep} frame(s) captured before audio started");
                            frameList = frameList.GetRange(firstKeep, frameList.Count - firstKeep);
                        }
                    }
                    System.Diagnostics.Debug.WriteLine($"Video recording stopped - {frameList.Count} frames");

                    // ✅ Pre-warm in background (don't await)
                    Task.Run(async () => { await PreWarmCameraSystem(); });

                    return frameList;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Stop recording error: {ex.Message}");
                    return new List<byte[]>();
                }
            }
            #endregion
            // Complete analyzer implementation with required properties
            private class OptimizedFrameAnalyzer : Java.Lang.Object, ImageAnalysis.IAnalyzer
            {
                private const int JPEG_QUALITY = 75;
                private const int FRAME_INTERVAL_MS = 1000 / TARGET_FPS;
                private const long MIN_GAP_NS = (FRAME_INTERVAL_MS - 5) * 1_000_000L;

                private readonly Action<byte[], long> _onFrame;
                private readonly bool _mirror;
                private readonly Size _targetSize = new Size(180, 180);

                private Bitmap? _scratch;                       // reused every frame
                private long _lastSensorNs = -1, _baseSensorNs = -1, _baseTicks;

                // diagnostics
                private int _diagCount; private double _diagMs;
                private long _diagStart = Stopwatch.GetTimestamp();

                public OptimizedFrameAnalyzer(Action<byte[], long> onFrame, bool mirror)
                {
                    _onFrame = onFrame;
                    _mirror = mirror;
                }

                public Size DefaultTargetResolution => _targetSize;
                public int TargetCoordinateSystem => ImageAnalysis.CoordinateSystemOriginal;

                public void Analyze(IImageProxy image)
                {
                    long arrival = Stopwatch.GetTimestamp();
                    try
                    {
                        // Sensor timestamp (ns) = real capture time, independent of how busy we are
                        long sensorNs = image.ImageInfo.Timestamp;

                        // Frame-rate cap based on sensor time (no jitter-induced drops)
                        if (_lastSensorNs >= 0 && sensorNs - _lastSensorNs < MIN_GAP_NS) return;
                        _lastSensorNs = sensorNs;

                        // How old is this frame? (sensor clock == SystemClock.ElapsedRealtimeNanos on most devices)
                        // Stamp the frame with the moment it was REALLY captured, not when we got it.
                        long ageNs = SystemClock.ElapsedRealtimeNanos() - sensorNs;
                        long captureTicks = (ageNs >= 0 && ageNs < 1_000_000_000L)
                            ? arrival - (long)(ageNs * (Stopwatch.Frequency / 1e9))
                            : arrival;   // sensor clock not comparable on this device -> fall back

                        int w = image.Width, h = image.Height;
                        int rotation = image.ImageInfo.RotationDegrees;

                        // RGBA plane -> Bitmap (honours row stride)
                        var plane = image.GetPlanes()[0];
                        var buf = plane.Buffer;
                        int bmpW = plane.RowStride / plane.PixelStride;

                        if (_scratch == null || _scratch.Width != bmpW || _scratch.Height != h)
                        {
                            _scratch?.Recycle();
                            _scratch = Bitmap.CreateBitmap(bmpW, h, Bitmap.Config.Argb8888);
                        }

                        buf.Rewind();
                        int needed = bmpW * h * 4;
                        if (buf.Remaining() < needed)   // some devices don't pad the last row
                        {
                            var tmp = new byte[needed];
                            buf.Get(tmp, 0, buf.Remaining());
                            _scratch.CopyPixelsFromBuffer(Java.Nio.ByteBuffer.Wrap(tmp));
                        }
                        else
                        {
                            _scratch.CopyPixelsFromBuffer(buf);
                        }

                        // ONE transform: crop padding + rotate upright + mirror (front cam)
                        using var m = new Matrix();
                        if (rotation != 0) m.PostRotate(rotation);
                        if (_mirror) m.PostScale(-1f, 1f);

                        Bitmap final = Bitmap.CreateBitmap(_scratch, 0, 0, w, h, m, false);   // no filtering needed for 90° turns / flips
                        try
                        {
                            using var ms = new MemoryStream(16 * 1024);
                            final.Compress(Bitmap.CompressFormat.Jpeg, JPEG_QUALITY, ms);
                            _onFrame(ms.ToArray(), captureTicks);
                        }
                        finally
                        {
                            if (final.Handle != _scratch.Handle) final.Dispose();
                        }

                        // diagnostics: real fps + cost per frame
                        _diagMs += (Stopwatch.GetTimestamp() - arrival) * 1000.0 / Stopwatch.Frequency;
                        if (++_diagCount == 60)
                        {
                            double secs = (Stopwatch.GetTimestamp() - _diagStart) / (double)Stopwatch.Frequency;
                            Debug.WriteLine($"📷 {w}x{h} rot={rotation} | {_diagCount / secs:F1} fps | {_diagMs / _diagCount:F1} ms/frame");
                            _diagCount = 0; _diagMs = 0; _diagStart = Stopwatch.GetTimestamp();
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"Analyze error: {ex.Message}");
                    }
                    finally
                    {
                        image?.Close();
                    }
                }

                protected override void Dispose(bool disposing)
                {
                    if (disposing) { _scratch?.Recycle(); _scratch = null; }
                    base.Dispose(disposing);
                }
            }
            private void OnFrameRecorded(byte[] jpegData, long captureTicks)
            {
                if (jpegData == null || jpegData.Length == 0) return;

                if (!_firstFrameFired && isRecording)
                {
                    _firstFrameFired = true;
                    Task.Run(() => OnFirstFrameRecorded?.Invoke());
                }

                if (isRecording)
                {
                    byte[] tsBytes = BitConverter.GetBytes(captureTicks);   // was Stopwatch.GetTimestamp()

                    byte[] frameWithHeader = new byte[tsBytes.Length + 2 + jpegData.Length];
                    Buffer.BlockCopy(tsBytes, 0, frameWithHeader, 0, tsBytes.Length);
                    frameWithHeader[tsBytes.Length] = 0xFF;
                    frameWithHeader[tsBytes.Length + 1] = isFrontCam ? (byte)0x0F : (byte)0x1F;
                    Buffer.BlockCopy(jpegData, 0, frameWithHeader, tsBytes.Length + 2, jpegData.Length);

                    ImgBuffer.Enqueue(frameWithHeader);
                }

                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (now - lastUIUpdateTime < FRAME_INTERVAL_MS) return;
                lastUIUpdateTime = now;

                MainThread.BeginInvokeOnMainThread(() =>
                {
                    if (!isRecording && currentStatus != StatusR.onRecord) return;
                    OnFrameRecordReady?.Invoke(jpegData);
                });
            }
            #region Playback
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

                // Start synchronized playback
                Task.Run(() => SynchronizedPlaybackLoop(imgbuffer, playbackCancellation.Token));
            }

            // ─────────────────────────────────────────────────────────────────────
            // Presentation time of every frame (ms from the first frame).
            // Uses the high-precision timestamp stored in the first 8 bytes of each
            // recorded frame, so playback speed no longer depends on the fps constant.
            // ─────────────────────────────────────────────────────────────────────
            private static double[] BuildFrameSchedule(List<byte[]> frames)
            {
                int n = frames.Count;
                var due = new double[n];
                bool ok = n > 1;
                var ts = new long[n];

                for (int i = 0; ok && i < n; i++)
                {
                    var f = frames[i];
                    if (f == null || f.Length < 10) { ok = false; break; }
                    ts[i] = BitConverter.ToInt64(f, 0);
                    if (i > 0 && ts[i] < ts[i - 1]) ok = false;
                }

                if (ok)
                {
                    long span = ts[n - 1] - ts[0];
                    double? freq = null;
                    if (span > 0)
                    {
                        // Frames recorded on Windows use a different tick rate than Android,
                        // so pick the rate that gives a plausible frame interval (8..400 ms).
                        double[] candidates = { Stopwatch.Frequency, 1_000_000_000d, 10_000_000d, 1_000_000d };
                        foreach (var fq in candidates)
                        {
                            double avgMs = span / fq * 1000.0 / (n - 1);
                            if (avgMs >= 8 && avgMs <= 400) { freq = fq; break; }
                        }
                    }

                    if (freq != null)
                    {
                        for (int i = 0; i < n; i++)
                            due[i] = (ts[i] - ts[0]) / freq.Value * 1000.0;
                        return due;
                    }
                }

                // Fallback: fixed spacing
                for (int i = 0; i < n; i++) due[i] = i * (double)FRAME_INTERVAL_MS;
                return due;
            }

            // Clock-driven playback: video follows the wall clock (like the audio does).
            // If decoding/rotating a frame is slow, late frames are DROPPED instead of
            // making the whole video run slower than the audio.
            private async Task SynchronizedPlaybackLoop(List<byte[]> tempBuffer, CancellationToken cancellationToken)
            {
                if (tempBuffer == null || tempBuffer.Count == 0) return;

                int count = tempBuffer.Count;
                double[] dueMs = BuildFrameSchedule(tempBuffer);
                int startIndex = Math.Min(Math.Max(_currentFrameIndex, 0), count - 1);
                double startOffset = dueMs[startIndex];

                var clock = Stopwatch.StartNew();
                double pausedMs = 0;
                int shown = 0, dropped = 0;

                try
                {
                    Debug.WriteLine($"🎬 Starting playback: {count} frames, span {dueMs[count - 1]:F0} ms");

                    for (int i = startIndex; i < count; i++)
                    {
                        if (cancellationToken.IsCancellationRequested) break;
                        if (!isPlaybackActive && currentStatus != StatusR.isPaused) break;

                        // ── Pause: stop the clock while paused ──
                        if (currentStatus == StatusR.isPaused)
                        {
                            var pauseWatch = Stopwatch.StartNew();
                            while (currentStatus == StatusR.isPaused && !cancellationToken.IsCancellationRequested)
                                await Task.Delay(50, cancellationToken);
                            pausedMs += pauseWatch.Elapsed.TotalMilliseconds;
                            if (cancellationToken.IsCancellationRequested || !isPlaybackActive) break;
                        }

                        double now = clock.Elapsed.TotalMilliseconds - pausedMs;

                        // ── Behind schedule? skip to the newest frame that is already due ──
                        while (i + 1 < count && dueMs[i + 1] - startOffset <= now)
                        {
                            i++;
                            dropped++;
                        }

                        // ── Ahead of schedule? wait until this frame is due ──
                        double wait = (dueMs[i] - startOffset) - now;
                        if (wait > 1) await Task.Delay((int)wait, cancellationToken);
                        if (cancellationToken.IsCancellationRequested) break;

                        _currentFrameIndex = i;
                        byte[] frameData = tempBuffer[i];
                        try
                        {
                            const int HEADER = 10; // 8 bytes timestamp + 2 marker bytes
                            int imageSize = frameData.Length - HEADER;
                            if (imageSize <= 0) continue;

                            // Frames are already upright (rotated + mirrored at capture time).
                            // The marker bytes [8],[9] are kept in the stream for compatibility but NOT used to rotate.
                            byte[] jpegData = new byte[imageSize];
                            Buffer.BlockCopy(frameData, HEADER, jpegData, 0, imageSize);
                            OnFramePlayReady?.Invoke(jpegData);
                            shown++;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"❌ Frame {i} error: {ex.Message}");
                            continue;
                        }
                    }

                    Debug.WriteLine($"🏁 Playback completed (shown {shown}, dropped {dropped})");
                }
                catch (OperationCanceledException)
                {
                    Debug.WriteLine("🛑 Playback cancelled");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Playback loop error: {ex.Message}");
                }
                finally
                {
                    isPlaybackActive = false;
                    currentStatus = StatusR.playingStopped;
                }
            }

            private bool AreSameBytes(byte[] a, byte[] b)
            {
                if (a.Length != b.Length) return false;
                // Quick check: first, middle, last bytes
                return a[0] == b[0] &&
                       a[a.Length / 2] == b[b.Length / 2] &&
                       a[a.Length - 1] == b[a.Length - 1];
            }
            // ✅ SYNCHRONOUS StopPlayback - no async weirdness
            public void StopPlayback()
            {
                try
                {
                    Debug.WriteLine("🛑 StopPlayback ENTRY");

                    var wasActive = isPlaybackActive;
                    isPlaybackActive = false;
                    currentStatus = StatusR.playingStopped;

                    if (!wasActive)
                    {
                        Debug.WriteLine("⚠️ Playback was already stopped");
                        return;
                    }

                    // ✅ Cancel the token
                    if (playbackCancellation != null && !playbackCancellation.IsCancellationRequested)
                    {
                        playbackCancellation.Cancel();
                        Debug.WriteLine("✅ Cancellation token triggered");
                    }

                    // ✅ Wait for loop to stop
                    var sw = Stopwatch.StartNew();
                    while (isPlaybackActive && sw.ElapsedMilliseconds < 500)
                    {
                        Thread.Sleep(10);
                    }

                    // ✅ CRITICAL: Send null to clear UI BEFORE disposing
                    var handler = OnFramePlayReady;
                    if (handler != null)
                    {
                        MainThread.BeginInvokeOnMainThread(() =>
                        {
                            try
                            {
                                handler?.Invoke(null); // Clear with null
                                Debug.WriteLine("🧹 Null frame sent to UI");
                            }
                            catch (Exception ex)
                            {
                                Debug.WriteLine($"⚠️ Clear frame warning: {ex.Message}");
                            }
                        });

                        // ✅ Wait for UI to process null frame
                        Thread.Sleep(100);
                    }

                    // ✅ Dispose cancellation token
                    try
                    {
                        playbackCancellation?.Dispose();
                    }
                    catch { }
                    finally
                    {
                        playbackCancellation = null;
                    }

                    Debug.WriteLine("✅ StopPlayback EXIT");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ StopPlayback error: {ex.Message}");
                    isPlaybackActive = false;
                    currentStatus = StatusR.playingStopped;
                }
            }
            public void PausePlay()
            {
                if (currentStatus == StatusR.isPlaying)
                {
                    currentStatus = StatusR.isPaused;
                    isPlaybackActive = false;
                }
                else if (currentStatus == StatusR.isPaused)
                {
                    currentStatus = StatusR.isPlaying;
                    isPlaybackActive = true;
                }
            }

            // UNIFIED: Match Windows SaveToFile signature
            public string SaveToFile(string filename, List<byte[]> buffer, int fps)
            {
                try
                {
                    // Save frames to file (simplified version matching Windows interface)
                    var filePath = Path.Combine(FileSystem.CacheDirectory, filename);

                    using (var fileStream = new FileStream(filePath, FileMode.Create))
                    using (var writer = new BinaryWriter(fileStream))
                    {
                        writer.Write(buffer.Count);
                        foreach (var frame in buffer)
                        {
                            writer.Write(frame.Length);
                            writer.Write(frame);
                        }
                    }

                    System.Diagnostics.Debug.WriteLine($"Video saved to: {filePath}");
                    return "Success";
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"SaveToFile error: {ex.Message}");
                    return $"Error: {ex.Message}";
                }
            }

            public void SetPreviewView(AndroidX.Camera.View.PreviewView previewView)
            {
                lock (previewLock)
                {
                    localPreviewView = previewView;
                    isPreviewSet = previewView != null;
                    System.Diagnostics.Debug.WriteLine($"PreviewView set: {isPreviewSet}");

                    if (isPreviewSet && preview != null && context != null)
                    {
                        try
                        {
                            var mainExecutor = ContextCompat.GetMainExecutor(context);
                            if (mainExecutor != null) preview?.SetSurfaceProvider(mainExecutor, localPreviewView.SurfaceProvider);
                            System.Diagnostics.Debug.WriteLine("Preview surface provider reconnected");
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Preview reconnection error: {ex.Message}");
                        }
                    }
                }
            }
            #endregion

            #region Cam
            public async Task SwitchCameraAsync(int index = 0)
            {
                try
                {
                    if (selector != null && provider != null)
                    {
                        if (selector == CameraSelector.DefaultFrontCamera)
                        {
                            isFrontCam = false;
                            selector = CameraSelector.DefaultBackCamera;
                        }
                        else
                        {
                            isFrontCam = true;
                            selector = CameraSelector.DefaultFrontCamera;
                        }

                        var lifecycleOwner = GetLifecycleOwner();
                        if (lifecycleOwner != null)
                        {
                            await SetupCameraAsync(lifecycleOwner);
                            System.Diagnostics.Debug.WriteLine("Camera switched");
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"SwitchCameraAsync error: {ex.Message}");
                }
            }
            // HELPER METHODS
            private Context? GetProperContext()
            {
                try
                {
                    var currentActivity = Platform.CurrentActivity;
                    if (currentActivity != null)
                    {
                        return currentActivity;
                    }

                    var appContext = Application.Context;
                    if (appContext != null)
                    {
                        return appContext;
                    }

                    return null;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Context error: {ex.Message}");
                    return null;
                }
            }
            private async Task<T> AwaitListenableFuture<T>(Google.Common.Util.Concurrent.IListenableFuture future) where T : Java.Lang.Object
            {
                var tcs = new TaskCompletionSource<T>();

                future.AddListener(new Java.Lang.Runnable(() =>
                {
                    try
                    {
                        var result = (T?)future.Get();
                        if (result != null) tcs.TrySetResult(result);
                    }
                    catch (Exception ex)
                    {
                        tcs.TrySetException(ex);
                    }
                }), ContextCompat.GetMainExecutor(context));

                return await tcs.Task;
            }
            private ILifecycleOwner? GetLifecycleOwner()
            {
                if (context is AndroidX.Fragment.App.FragmentActivity fragmentActivity)
                {
                    return fragmentActivity;
                }
                else if (context is AndroidX.AppCompat.App.AppCompatActivity appCompatActivity)
                {
                    return appCompatActivity;
                }
                else if (context is ILifecycleOwner owner)
                {
                    return owner;
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Context is not a LifecycleOwner: {context?.GetType().Name}");
                    return null;
                }
            }
            #endregion
            #region Filing
            // File operations for recordings
            public async Task<bool> SaveRecordingToFile(string filePath)
            {
                try
                {
                    if (ImgBuffer.Count == 0)
                    {
                        System.Diagnostics.Debug.WriteLine("❌ No frames to save");
                        return false;
                    }

                    System.Diagnostics.Debug.WriteLine($"💾 Saving {ImgBuffer.Count} frames to {filePath}");
                    await Task.Run(() =>
                    {
                        using var fileStream = new FileStream(filePath, FileMode.Create);
                        using var writer = new BinaryWriter(fileStream);

                        writer.Write(ImgBuffer.Count);

                        foreach (var frame in ImgBuffer)
                        {
                            writer.Write(frame.Length);
                            writer.Write(frame);
                        }

                        System.Diagnostics.Debug.WriteLine("✅ Recording saved successfully");
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ SaveRecordingToFile error: {ex.Message}");
                    return false;
                }
            }
            public async Task<bool> LoadRecordingFromFile(string filePath)
            {
                try
                {
                    if (!File.Exists(filePath))
                    {
                        System.Diagnostics.Debug.WriteLine($"❌ File not found: {filePath}");
                        return false;
                    }
                    ImgBuffer.Clear();
                    await Task.Run(() =>
                    {
                        using var fileStream = new FileStream(filePath, FileMode.Open);
                        using var reader = new BinaryReader(fileStream);

                        int frameCount = reader.ReadInt32();
                        System.Diagnostics.Debug.WriteLine($"📁 Loading {frameCount} frames from {filePath}");

                        for (int i = 0; i < frameCount; i++)
                        {
                            int frameLength = reader.ReadInt32();
                            byte[] frameData = reader.ReadBytes(frameLength);
                            ImgBuffer.Enqueue(frameData);
                        }

                        System.Diagnostics.Debug.WriteLine($"✅ {ImgBuffer.Count} frames loaded successfully");
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ LoadRecordingFromFile error: {ex.Message}");
                    return false;
                }
            }
            #endregion Region
        }
        public class Audio : IAudioRecord
        {
            StatusR currentStatus = StatusR.ready;

            // Match Windows threading pattern
            private volatile bool isRecordingActive = false;
            private volatile bool isPlaybackActive = false;
            private System.Threading.Thread? recordingThread;
            public ConcurrentQueue<byte[]> audioBufferQueue = new ConcurrentQueue<byte[]>();
            private readonly object bufferLock = new object();

            //private volatile bool isWaitingForVideoSync = false;
            private readonly object recordingSyncLock = new object();
            // ✅ A/V SYNC FIX: Gate that blocks audio buffer collection until video is ready
            private ManualResetEventSlim _startGate = new ManualResetEventSlim(false);
            //public GroovyCodecs.G729.G729Encoder encoder = new GroovyCodecs.G729.G729Encoder();
            //public GroovyCodecs.G729.G729Decoder decoder = new GroovyCodecs.G729.G729Decoder();

            // Match Windows buffer timing
            private static readonly int fps = 25;
            private int recordBufferSize = 640, samplingRate = 8000, playbackBufferSize = 0;

            // Match Windows timing exactly
            private int FRAME_INTERVAL_MS = 1000 / fps; // Same as Windows (1000/25fps)

            // Windows-style properties
            public bool IsPlaying => isPlaybackActive && audio.audioTrack != null && audio.audioTrack.PlayState == PlayState.Playing;
            public bool flagPlayback = false;
            #region Synchronized Recording
            /// <param name="waitForGate">
            /// Pass TRUE when recording video+audio together.
            /// Audio hardware prewarms immediately but buffer collection is blocked
            /// until ReleaseStartGate() is called (triggered by first video frame).
            /// Pass FALSE for audio-only recording — starts collecting immediately.
            /// </param>
            public async void StartRecording(bool waitForGate = false)
            {
                if (currentStatus == StatusR.onRecord)
                {
                    System.Diagnostics.Debug.WriteLine("⚠️ Already recording");
                    return;
                }

                try
                {
                    audioBufferQueue.Clear();
                    _startGate.Reset(); // Always reset gate before new recording
                    s_audioStartTicks = 0;

                    await Task.Run(() =>
                    {
                        Process.SetThreadPriority(ThreadPriority.UrgentAudio);
                        byte[] audioBuffer = new byte[recordBufferSize];

                        // ✅ Start hardware immediately (prewarms mic, reduces latency)
                        audio.audioRecord?.StartRecording();
                        isRecordingActive = true;
                        currentStatus = StatusR.onRecord;

                        System.Diagnostics.Debug.WriteLine($"🎙️ Audio hardware started - waitForGate={waitForGate}");

                        if (waitForGate)
                        {
                            // ✅ DRAIN mic noise while waiting for video to be truly ready.
                            // We read and DISCARD until the gate opens (first video frame arrives).
                            System.Diagnostics.Debug.WriteLine("⏳ Audio waiting for first video frame gate...");
                            while (isRecordingActive && !_startGate.IsSet)
                            {
                                lock (audio.audioRecord)
                                {
                                    if (audio.audioRecord != null)
                                        audio.audioRecord.Read(audioBuffer, 0, 640); // read & discard
                                }
                            }
                            System.Diagnostics.Debug.WriteLine("✅ Gate released — audio now collecting into buffer");
                        }

                        // ✅ Gate is open (or was never needed): start collecting for real
                        while (isRecordingActive)
                        {
                            lock (audio.audioRecord)
                            {
                                if (audio.audioRecord != null)
                                {
                                    int readResult = audio.audioRecord.Read(audioBuffer, 0, 640);
                                    if (readResult == 640)
                                    {
                                        if (s_audioStartTicks == 0)   // 640 bytes = 40 ms of 8 kHz/16-bit audio
                                            s_audioStartTicks = Stopwatch.GetTimestamp() - (long)(0.040 * Stopwatch.Frequency);
                                        ProcessAudioChunk(audioBuffer, readResult);
                                    }
                                    else if (readResult > 0)
                                    {
                                        System.Diagnostics.Debug.WriteLine($"⚠️ Incomplete audio chunk: {readResult} bytes");
                                    }
                                }
                            }
                        }
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ StartRecording error: {ex.Message}");
                    StopRecording();
                }
            }

            /// <summary>
            /// Called by the Video class when the first real frame is captured.
            /// Releases the audio gate so buffer collection begins in sync with video.
            /// </summary>
            public void ReleaseStartGate()
            {
                System.Diagnostics.Debug.WriteLine("🚀 Audio gate released by first video frame");
                _startGate.Set();
            }
            private void ProcessAudioChunk(byte[] buffer, int length)
            {
                try
                {
                    // ✅ Strict validation: MUST be exactly 640 bytes for G.729
                    if (length != 640)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠️ Invalid chunk size: {length} (expected 640)");
                        return;
                    }

                    // Create fresh copy to avoid buffer reuse issues
                    byte[] safeCopy = new byte[recordBufferSize];
                    Buffer.BlockCopy(buffer, 0, safeCopy, 0, 640);
                    audioBufferQueue.Enqueue(safeCopy);
                    // Encode immediately (640 bytes PCM → 10 bytes G.729)
                    //byte[] encodedFrame = encoder.Process(safeCopy);

                    //if (encodedFrame != null && encodedFrame.Length == 40)
                    //{
                    //    audioBufferQueue.Enqueue(encodedFrame);
                    //}
                    //else
                    //{
                    //    System.Diagnostics.Debug.WriteLine($"⚠️ Encoding failed or invalid output size");
                    //}
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Audio chunk processing error: {ex.Message}");
                }
            }
            public List<byte[]> StopRecording()
            {
                try
                {
                    System.Diagnostics.Debug.WriteLine("🛑 Stopping audio recording...");

                    // ✅ A/V SYNC FIX: Release gate so the wait-loop can exit cleanly
                    _startGate.Set();

                    // ✅ Stop recording flag FIRST
                    isRecordingActive = false;
                    currentStatus = StatusR.RecordStopped;

                    // ✅ Wait for recording thread to finish naturally
                    Thread.Sleep(100);

                    try
                    {
                        audio.PrewarmAudioRecord();
                        System.Diagnostics.Debug.WriteLine("✅ AudioRecord stopped");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠️ AudioRecord stop warning: {ex.Message}");
                    }

                    if (recordingThread != null && recordingThread.IsAlive)
                    {
                        if (!recordingThread.Join(500))
                            System.Diagnostics.Debug.WriteLine("⚠️ Recording thread didn't finish in time");
                        recordingThread = null;
                    }

                    var finalBuffer = audioBufferQueue.ToList();
                    System.Diagnostics.Debug.WriteLine($"✅ Returning {finalBuffer.Count} encoded audio frames");

                    audioBufferQueue = new ConcurrentQueue<byte[]>();
                    return finalBuffer;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ StopRecording error: {ex.Message}");
                    return new List<byte[]>();
                }
            }
            #endregion


            #region Playback
            public void StartPlayback(byte[] buffer)
            {
                StopPlayback(); // Clears old track

                // ✅ DECODE FRAME-BY-FRAME (G.729 = 10 bytes per frame)
                const int FRAME_SIZE = 10;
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

                flagPlayback = true;

                isPlaybackActive = true;
                currentStatus = StatusR.isPlaying;
                if (audio.audioTrack?.State != AudioTrackState.Initialized)
                    throw new Exception("AudioTrack failed to initialize");
                // 2. NOW start the background task
                Task.Run(() => StartImmediatePlayback(decoded));
            }
            // ✅ NEW: Immediate playback method (no threading delays)
            private void StartImmediatePlayback(byte[] dedcodedBuffer)
            {
                try
                {
                    audio.audioTrack?.Play();
                    audio.audioTrack?.Write(dedcodedBuffer, 0, dedcodedBuffer.Length);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Playback error: {ex.Message}");
                }
                finally
                {
                    isPlaybackActive = false;
                    currentStatus = StatusR.playingStopped;
                }
            }

            public void StopPlayback()
            {
                try
                {
                    isPlaybackActive = false;
                    currentStatus = StatusR.playingStopped;
                    audio.PrewarmAudioPlayback();
                    flagPlayback = false;

                    System.Diagnostics.Debug.WriteLine("🔇 Audio playback cleaned up");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error stopping audio playback: {ex.Message}");
                }
            }

            public void PausePlay()
            {
                if (audio.audioTrack == null) return;

                if (currentStatus == StatusR.isPlaying)
                {
                    currentStatus = StatusR.isPaused;
                    System.Diagnostics.Debug.WriteLine("⏸️ Audio paused");
                }
                else if (currentStatus == StatusR.isPaused)
                {
                    currentStatus = StatusR.isPlaying;
                    System.Diagnostics.Debug.WriteLine("▶️ Audio resumed");
                }
            }
            #endregion

            public async Task SaveToFile(string filename, byte[] buffer, int sampleRate, int channels, bool audioOnly)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        var audioPath = Path.Combine(FileSystem.CacheDirectory, filename);

                        using (var fileStream = new FileStream(audioPath, FileMode.Create))
                        using (var writer = new BinaryWriter(fileStream))
                        {
                            // WAV header
                            writer.Write(EncodingS.ASCII.GetBytes("RIFF"));
                            writer.Write(36 + buffer.Length);
                            writer.Write(EncodingS.ASCII.GetBytes("WAVE"));
                            writer.Write(EncodingS.ASCII.GetBytes("fmt "));
                            writer.Write(16);
                            writer.Write((short)1); // PCM
                            writer.Write((short)channels);
                            writer.Write(sampleRate);
                            writer.Write(sampleRate * channels * 2);
                            writer.Write((short)(channels * 2));
                            writer.Write((short)16);
                            writer.Write(EncodingS.ASCII.GetBytes("data"));
                            writer.Write(buffer.Length);
                            writer.Write(buffer);
                        }

                        System.Diagnostics.Debug.WriteLine($"💾 Audio saved to: {audioPath}");
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"SaveToFile error: {ex.Message}");
                }
            }
        }

    }
}