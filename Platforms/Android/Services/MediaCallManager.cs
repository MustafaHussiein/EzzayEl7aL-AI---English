using Android;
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
using AndroidX.Camera.View;
using AndroidX.ConstraintLayout.Core.Widgets;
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
using Application = Android.App.Application;
using audio = EzzayEl7aL.Models.MediaHw;
using Bitmap = Android.Graphics.Bitmap;
using Buffer = System.Buffer;
using Debug = System.Diagnostics.Debug;
using EncodingA = Android.Media.Encoding;
using Exception = System.Exception;
using Permissions = Microsoft.Maui.ApplicationModel.Permissions;
using Process = Android.OS.Process;
using Rect = Microsoft.Maui.Graphics.Rect;
using Size = Android.Util.Size;
using Thread = System.Threading.Thread;
using ThreadPriority = Android.OS.ThreadPriority;

namespace EzzayEl7aL.Platforms.Android.Services
{
    public class MediaCallManager
    {
        static bool isFrontCam = true;
        public class Video : IVideoCall
        {
            #region Fields
            public event Action<byte[]>? OnCombinedFrameReady;
            private bool isDisposed = false;
            private string TIp = "";

            private Context? context;
            private ProcessCameraProvider? provider;
            private ImageAnalysis? analysis;
            private CameraSelector selector = CameraSelector.DefaultFrontCamera;
            private Java.Util.Concurrent.IExecutorService? backgroundExecutor;

            private Size CallingResolution = new Size(180, 180);
            private volatile int sendFrameIntervalMs = 100;          // driven by NetworkProfile
            private const int MIN_FRAME_INTERVAL_MS = 40;            // receiver cap (~25 fps) so higher sender fps is not dropped
            private NetworkProfile appliedProfile = NetworkProfile.Default;
            private OptimizedFrameAnalyzer? currentAnalyzer;
            private bool adaptationActive;

            ILifecycleOwner? lifecycleOwner;

            // PiP local frame store
            private byte[]? lastLocalFrameJpeg;
            private bool lastLocalFrameIsFront = true;   // which camera produced lastLocalFrameJpeg
            private readonly object localFrameLock = new object();

            // Send throttle
            private volatile bool isSendingFrame = false;
            private long lastSentFrameTime = 0;

            // Playback throttle
            private volatile bool isProcessingReceivedFrame = false;
            private long lastReceivedFrameTime = 0;
            private readonly object playbackLock = new object();

            // ✅ Single source of truth — no outer-class shadow
            private bool isFrontCamera = true;

            // Robustness against a bad network / a camera that does not open
            private int _setupGeneration;                                   // bumped by Startcalling / Stopcalling; stale async work checks it
            private readonly SemaphoreSlim _cameraGate = new(1, 1);         // only one camera (re)build at a time
            private long _lastFrameTicks;                                   // != 0 once the camera delivered a frame
            private int _builtW, _builtH;                                   // resolution the running camera was built with
            private CancellationTokenSource? _profileDebounce;
            #endregion

            #region Calling

            // ✅ BUG 1 FIX: Restore full PreWarmCameraSystem body so context + lifecycleOwner are assigned
            public async Task PreWarmCameraSystem()
            {
                try
                {
                    isDisposed = false;
                    context = GetProperContext();

                    if (context == null)
                    {
                        Debug.WriteLine("❌ No context available");
                        return;
                    }

                    await Task.Run(async () =>
                    {
                        try
                        {
                            var cameraProviderFuture = ProcessCameraProvider.GetInstance(context);
                            provider = await AwaitListenableFuture<ProcessCameraProvider>(cameraProviderFuture)
                                .WaitAsync(TimeSpan.FromSeconds(5));   // never wait forever for CameraX

                            lifecycleOwner = GetLifecycleOwner();
                            if (lifecycleOwner == null)
                                Debug.WriteLine("❌ No LifecycleOwner available");
                            else
                                Debug.WriteLine("✅ Camera system pre-warmed");
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"❌ Camera pre-warm error: {ex.Message}");
                            throw;
                        }
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ PreWarmCameraSystem error: {ex.Message}");
                }
            }

            // No-op — display is handled via OnCombinedFrameReady PiP
            public void SetPreviewView(AndroidX.Camera.View.PreviewView previewView) { }

            [Obsolete]
            public async void Startcalling(int index = 0, string TargetIp = "")
            {
                try
                {
                    TIp = TargetIp;
                    isDisposed = false;
                    int gen = Interlocked.Increment(ref _setupGeneration);

                    // Without the permission CameraX binds "successfully" but never delivers a frame
                    if (!await RequestPermission<Permissions.Camera>())
                    {
                        Debug.WriteLine("❌ Camera permission not granted — aborting");
                        return;
                    }

                    // If the camera system is not ready yet, pre-warm it now (bounded wait)
                    if (lifecycleOwner == null || provider == null)
                    {
                        Debug.WriteLine("⚠️ Camera not pre-warmed, attempting now...");
                        await PreWarmCameraSystem();

                        int waited = 0;
                        while ((lifecycleOwner == null || provider == null) && waited < 3000)
                        {
                            await Task.Delay(200);
                            waited += 200;
                        }
                    }

                    if (lifecycleOwner == null || provider == null)
                    {
                        Debug.WriteLine("❌ Camera system unavailable after retry — aborting");
                        return;
                    }

                    // 1) Open the camera FIRST with the current settings. The network probe used to run before this,
                    //    so on a weak link the camera simply started late (or never, if the call ended meanwhile).
                    await SetupCameraWithRetryAsync(lifecycleOwner, gen);

                    // 2) Measure the link in the background (max 3 s) and adapt afterwards
                    if (!adaptationActive && gen == _setupGeneration)
                    {
                        adaptationActive = true;
                        MediaManager.NetworkProfileChanged -= OnNetworkProfileChanged;
                        MediaManager.NetworkProfileChanged += OnNetworkProfileChanged;

                        var probe = MediaManager.BeginNetworkAdaptationAsync(TargetIp);
                        var finished = await Task.WhenAny(probe, Task.Delay(3000));
                        if (gen != _setupGeneration) return;            // call ended meanwhile (Stopcalling released the adaptation)
                        if (finished == probe) OnNetworkProfileChanged(await probe);
                        else Debug.WriteLine("⚠️ Network probe timed out — keeping default video profile");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Startcalling error: {ex.Message}");
                }
            }

            /// <summary>
            /// Re-reads the current Activity and its lifecycle owner. The ones captured at pre-warm time can be stale
            /// (Activity recreated, app went to background and back): CameraX then binds "successfully" but never opens the camera.
            /// </summary>
            private bool RefreshCameraContext()
            {
                try
                {
                    var ctx = GetProperContext();
                    if (ctx == null) return false;
                    if (ctx is global::Android.App.Activity act && (act.IsFinishing || act.IsDestroyed)) return false;

                    context = ctx;
                    var owner = GetLifecycleOwner();
                    if (owner == null) return false;
                    lifecycleOwner = owner;
                    return true;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"⚠️ RefreshCameraContext: {ex.Message}");
                    return false;
                }
            }

            /// <summary>Builds the camera, checks that frames really arrive and rebinds (up to 5 tries) if they do not.</summary>
            [Obsolete]
            private async Task SetupCameraWithRetryAsync(ILifecycleOwner owner, int gen)
            {
                await _cameraGate.WaitAsync();
                try
                {
                    for (int attempt = 1; attempt <= 5; attempt++)
                    {
                        if (isDisposed || gen != _setupGeneration) return;
                        try
                        {
                            // fresh Activity / owner on every attempt (waits up to 5 s for a usable one, e.g. while the app is coming to the foreground)
                            for (int w = 0; w < 25 && !RefreshCameraContext(); w++)
                            {
                                await Task.Delay(200);
                                if (isDisposed || gen != _setupGeneration) return;
                            }
                            if (provider == null) await PreWarmCameraSystem();
                            var ownerNow = lifecycleOwner ?? owner;

                            Volatile.Write(ref _lastFrameTicks, 0);
                            await SetupCameraAsync(ownerNow);

                            // watchdog: the first frame must show up within ~4 s
                            for (int i = 0; i < 20; i++)
                            {
                                await Task.Delay(200);
                                if (isDisposed || gen != _setupGeneration) return;
                                if (Volatile.Read(ref _lastFrameTicks) != 0) return;   // camera is alive
                            }
                            Debug.WriteLine($"⚠️ No camera frame after attempt {attempt} — rebinding");
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"⚠️ Camera setup attempt {attempt} failed: {ex.Message}");
                            await Task.Delay(500);
                        }
                    }
                    Debug.WriteLine("❌ Camera did not start after 5 attempts");
                }
                finally { _cameraGate.Release(); }
            }

            [Obsolete]
            private async Task SetupCameraAsync(ILifecycleOwner owner)
            {
                try
                {
                    // ✅ FIX: Everything camera-related runs on main thread
                    // CameraX requires it — Task.Run here is wrong
                    await MainThread.InvokeOnMainThreadAsync(async () =>
                    {
                        try
                        {
                            provider?.UnbindAll();
                            backgroundExecutor?.Shutdown();
                            backgroundExecutor = Java.Util.Concurrent.Executors.NewSingleThreadExecutor();

                            analysis = new ImageAnalysis.Builder()
                                .SetTargetResolution(CallingResolution)
                                .SetBackpressureStrategy(ImageAnalysis.StrategyKeepOnlyLatest)
                                .SetOutputImageFormat(ImageAnalysis.OutputImageFormatYuv420888)
                                .SetImageQueueDepth(2)
                                .Build();

                            _builtW = CallingResolution.Width;
                            _builtH = CallingResolution.Height;
                            isFrontCamera = (selector == CameraSelector.DefaultFrontCamera);
                            var analyzer = OptimizedFrameAnalyzer.ForCall(OnFrameAnalyzed, isFrontCamera);
                            analyzer.FrameIntervalMs = sendFrameIntervalMs;
                            analyzer.JpegQuality = appliedProfile.JpegQuality;
                            currentAnalyzer = analyzer;
                            analysis.SetAnalyzer(backgroundExecutor!, analyzer);

                            var camera = provider?.BindToLifecycle(owner, selector, analysis);
                            Debug.WriteLine(camera != null
                                ? "✅ Camera bound successfully"
                                : "❌ Camera binding returned null");
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"❌ SetupCameraAsync inner error: {ex.Message}");
                            throw;
                        }
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ SetupCameraAsync error: {ex.Message}");
                    throw;
                }
            }

            private void OnFrameAnalyzed(byte[] jpegData)
            {
                if (jpegData == null || jpegData.Length == 0) return;

                Volatile.Write(ref _lastFrameTicks, System.Environment.TickCount64 | 1);   // camera is delivering frames

                // ✅ Always store for PiP — take a snapshot so the lock is brief
                byte[] frameCopy = jpegData;
                lock (localFrameLock)
                {
                    lastLocalFrameJpeg = frameCopy;
                    lastLocalFrameIsFront = isFrontCamera;
                }

                // Rate-limit sends
                long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (now - lastSentFrameTime < sendFrameIntervalMs) return;
                if (isSendingFrame) return;

                isSendingFrame = true;
                lastSentFrameTime = now;

                if (MediaManager._videoCallServer == null || string.IsNullOrEmpty(TIp))
                {
                    isSendingFrame = false;
                    return;
                }

                // Capture locals before entering Task.Run to avoid closure race
                byte[] sendData = jpegData;
                bool front = isFrontCamera;
                string targetIp = TIp;

                Task.Run(() =>
                {
                    try
                    {
                        byte[] packet = new byte[sendData.Length + 2];
                        packet[0] = 0xFF;
                        packet[1] = front ? (byte)0x0F : (byte)0x1F;
                        Buffer.BlockCopy(sendData, 0, packet, 2, sendData.Length);
                        MediaManager._videoCallServer.SendVData(packet, targetIp, MediaManager.Ports["VideoCall"]);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"❌ Network send error: {ex.Message}");
                    }
                    finally
                    {
                        // ✅ BUG 3 FIX: Always reset — was missing on exception paths
                        isSendingFrame = false;
                    }
                });
            }

            public async Task Stopcalling()
            {
                try
                {
                    isDisposed = true;
                    Interlocked.Increment(ref _setupGeneration);      // cancels a Startcalling / rebuild that is still in flight
                    _profileDebounce?.Cancel();
                    ReleaseNetworkAdaptation();

                    // ✅ FIX: UnbindAll on main thread FIRST, then clean up on background
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        try { provider?.UnbindAll(); }
                        catch (Exception ex) { Debug.WriteLine($"⚠️ UnbindAll: {ex.Message}"); }
                    });

                    // Now safe to clear on any thread
                    analysis?.ClearAnalyzer();
                    analysis = null;
                    backgroundExecutor?.Shutdown();
                    backgroundExecutor = null;

                    lock (localFrameLock) { lastLocalFrameJpeg = null; }
                    Debug.WriteLine("✅ Video call stopped");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Stop error: {ex.Message}");
                }
            }
            #endregion

            #region Playback
            public void StartPlayback(byte[] receivedJpeg)
            {
                try
                {
                    if (receivedJpeg == null || receivedJpeg.Length == 0) return;

                    long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                    if (now - lastReceivedFrameTime < MIN_FRAME_INTERVAL_MS) return;

                    lock (playbackLock)
                    {
                        if (isProcessingReceivedFrame) return;
                        isProcessingReceivedFrame = true;
                        lastReceivedFrameTime = now;
                    }

                    Task.Run(() =>
                    {
                        Bitmap? workingBitmap = null;
                        try
                        {
                            // Parse header
                            bool hasRotation = false;
                            float rotateDegrees = 0f;

                            if (receivedJpeg.Length > 2 && receivedJpeg[0] == 0xFF)
                            {
                                if (receivedJpeg[1] == 0x0F) { hasRotation = true; rotateDegrees = 270f; }
                                else if (receivedJpeg[1] == 0x1F) { hasRotation = true; rotateDegrees = 90f; }
                            }

                            int imageSize = receivedJpeg.Length - 2;
                            if (imageSize <= 0) return;

                            byte[] jpegData = new byte[imageSize];
                            Buffer.BlockCopy(receivedJpeg, 2, jpegData, 0, imageSize);

                            // Decode remote frame
                            using var decodeOpts = new BitmapFactory.Options { InMutable = true };
                            using Bitmap? remoteBitmap = BitmapFactory.DecodeByteArray(jpegData, 0, jpegData.Length, decodeOpts);
                            if (remoteBitmap == null)
                            {
                                Debug.WriteLine("⚠️ Failed to decode remote frame");
                                return;
                            }

                            // Rotate into a mutable working bitmap
                            if (hasRotation)
                            {
                                using Matrix matrix = new Matrix();
                                matrix.PostRotate(rotateDegrees);
                                // CreateBitmap from rotation is already mutable
                                workingBitmap = Bitmap.CreateBitmap(
                                    remoteBitmap, 0, 0, remoteBitmap.Width, remoteBitmap.Height, matrix, true);
                            }
                            else
                            {
                                // Must be mutable for Canvas to draw on it
                                workingBitmap = remoteBitmap.IsMutable
                                    ? remoteBitmap
                                    : remoteBitmap.Copy(Bitmap.Config.Argb8888, true);
                            }

                            if (workingBitmap == null) return;

                            // Composite local PiP
                            byte[]? localSnapshot;
                            bool localIsFront;
                            lock (localFrameLock) { localSnapshot = lastLocalFrameJpeg; localIsFront = lastLocalFrameIsFront; }

                            if (localSnapshot != null)
                            {
                                try
                                {
                                    using Bitmap? localBitmap = BitmapFactory.DecodeByteArray(localSnapshot, 0, localSnapshot.Length);

                                    if (localBitmap != null)
                                    {
                                        // Front camera: rotate 270 + mirror (selfie view).
                                        // Back camera : rotate 90, NO mirror (otherwise the picture is upside down).
                                        using Matrix matrix = new Matrix();
                                        if (localIsFront)
                                        {
                                            matrix.PostRotate(-90);
                                            matrix.PostScale(-1, 1);
                                        }
                                        else
                                        {
                                            matrix.PostRotate(90);
                                        }
                                        using Bitmap rotatedBitmap = Bitmap.CreateBitmap(
                                            localBitmap,
                                            0,
                                            0,
                                            localBitmap.Width,
                                            localBitmap.Height,
                                            matrix,
                                            true
                                        );

                                        int pipW = workingBitmap.Width / 4;
                                        int pipH = workingBitmap.Height / 3;
                                        int pipX = workingBitmap.Width - pipW - 10;
                                        int pipY = 5;

                                        using Bitmap scaled = Bitmap.CreateScaledBitmap(rotatedBitmap, pipW, pipH, true)!;
                                        using Canvas canvas = new Canvas(workingBitmap);

                                        canvas.DrawBitmap(scaled, pipX, pipY, null);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    Debug.WriteLine($"⚠️ PiP overlay error: {ex.Message}");
                                }
                            }

                            // Encode and fire
                            using MemoryStream ms = new MemoryStream();
                            workingBitmap.Compress(Bitmap.CompressFormat.Jpeg, 70, ms);
                            OnCombinedFrameReady?.Invoke(ms.ToArray());
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"❌ Frame processing error: {ex.Message}");
                        }
                        finally
                        {
                            workingBitmap?.Dispose();
                            lock (playbackLock) { isProcessingReceivedFrame = false; }
                        }
                    });
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ StartPlayback exception: {ex.Message}");
                    lock (playbackLock) { isProcessingReceivedFrame = false; }
                }
            }
            #endregion


            // ✅ OPTIMIZED: Reduced delay with faster frame processing
            private class OptimizedFrameAnalyzer : Java.Lang.Object, ImageAnalysis.IAnalyzer
            {
                private readonly Action<byte[]> _onFrameProcessed;
                private long lastFrameTime = 0;
                private volatile bool isProcessing = false;
                private readonly Size _targetSize;
                public volatile int FrameIntervalMs = 100; // set from NetworkProfile
                public volatile int JpegQuality = 50;      // set from NetworkProfile
                private int rotationDegrees = 0;
                private long _statMs; private int _statFrames;
                private readonly bool _isFrontCamera;

                public OptimizedFrameAnalyzer(Action<byte[]> onFrameCalled, bool isFrontCamera = false)
                    : this(onFrameCalled, new Size(180, 180), isFrontCamera)
                {
                }

                public static OptimizedFrameAnalyzer ForCall(Action<byte[]> onFrameAnalyzed, bool isFrontCamera = false)
                {
                    return new OptimizedFrameAnalyzer(onFrameAnalyzed, new Size(180, 180), isFrontCamera);
                }

                private OptimizedFrameAnalyzer(Action<byte[]> onFrameProcessed, Size targetSize, bool isFrontCamera)
                {
                    _onFrameProcessed = onFrameProcessed;
                    _targetSize = targetSize;
                    _isFrontCamera = isFrontCamera;
                }

                public Size DefaultTargetResolution => _targetSize;
                public int TargetCoordinateSystem => ImageAnalysis.CoordinateSystemOriginal;

                // ✅ CRITICAL FIX: Outer finally block to ALWAYS close image
                public void Analyze(IImageProxy image)
                {
                    try
                    {
                        if (image == null)
                            return;

                        rotationDegrees = image.ImageInfo.RotationDegrees;

                        long currentTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                        // Skip if processing OR if frame too soon
                        if (isProcessing || currentTime - lastFrameTime < FrameIntervalMs)
                        {
                            return; // Will be closed in finally
                        }

                        lastFrameTime = currentTime;
                        isProcessing = true;

                        try
                        {
                            var sw = System.Diagnostics.Stopwatch.StartNew();
                            byte[]? jpegData = ConvertToJpeg(image);
                            sw.Stop();
                            _statMs += sw.ElapsedMilliseconds;
                            if (++_statFrames >= 30)
                            {
                                Debug.WriteLine($"📹 {image.Width}x{image.Height} avg convert+jpeg {_statMs / _statFrames}ms, last {(jpegData?.Length ?? 0) / 1024}KB, q{JpegQuality}");
                                _statFrames = 0; _statMs = 0;
                            }
                            if (jpegData != null && jpegData.Length > 0)
                            {
                                _onFrameProcessed?.Invoke(jpegData);
                            }
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Frame processing error: {ex.Message}");
                        }
                        finally
                        {
                            isProcessing = false;
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"Analyze outer error: {ex.Message}");
                        isProcessing = false;
                    }
                    finally
                    {
                        // ✅ CRITICAL: This MUST be in outer finally to guarantee execution
                        try
                        {
                            image?.Close();
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"Image close error: {ex.Message}");
                        }
                    }
                }

                // Scratch buffers are reused: the analyzer handles one frame at a time (isProcessing guard).
                private byte[]? _nv21, _yScratch, _uScratch, _vScratch;

                private static byte[] ReadPlane(Java.Nio.ByteBuffer buffer, ref byte[]? scratch, out int length)
                {
                    buffer.Rewind();
                    length = buffer.Remaining();
                    if (scratch == null || scratch.Length < length) scratch = new byte[length];
                    buffer.Get(scratch, 0, length);
                    return scratch;
                }

                // COLOR FIX: YUV_420_888 planes are NOT guaranteed to be tightly packed.
                // Every device reports its own rowStride / pixelStride (and U/V order). The old code just
                // concatenated Y + V + U, which only looked right on phones whose layout happened to match
                // NV21 byte-for-byte (Itel A70). On other phones (Honor) that gives tinted / wrong-color frames.
                // Here we honour the strides and build a real NV21 buffer (Y plane, then interleaved V,U).
                private byte[]? ConvertToJpeg(IImageProxy image)
                {
                    YuvImage? yuvImage = null;
                    MemoryStream? stream = null;

                    try
                    {
                        if (image == null || image.Width == 0 || image.Height == 0)
                            return null;

                        var planes = image.GetPlanes();
                        if (planes == null || planes.Length < 3)
                            return null;

                        var yp = planes[0];
                        var up = planes[1];
                        var vp = planes[2];
                        if (yp.Buffer == null || up.Buffer == null || vp.Buffer == null)
                            return null;

                        int width = image.Width;
                        int height = image.Height;
                        int uvW = width / 2;
                        int uvH = height / 2;
                        int ySize = width * height;
                        int total = ySize + uvW * uvH * 2;

                        byte[] y = ReadPlane(yp.Buffer, ref _yScratch, out int yLen);
                        byte[] u = ReadPlane(up.Buffer, ref _uScratch, out int uLen);
                        byte[] v = ReadPlane(vp.Buffer, ref _vScratch, out int vLen);

                        if (yLen <= 0 || uLen <= 0 || vLen <= 0)
                        {
                            Debug.WriteLine($"⚠️ Invalid buffer sizes: Y={yLen}, U={uLen}, V={vLen}");
                            return null;
                        }

                        if (_nv21 == null || _nv21.Length != total)
                            _nv21 = new byte[total];
                        byte[] nv21 = _nv21;

                        // ── Y plane (drop row padding) ──
                        int yRow = yp.RowStride;
                        int yPix = yp.PixelStride;
                        if (yPix == 1 && yRow == width)
                        {
                            Buffer.BlockCopy(y, 0, nv21, 0, System.Math.Min(ySize, yLen));
                        }
                        else if (yPix == 1)
                        {
                            for (int r = 0; r < height; r++)
                            {
                                int src = r * yRow;
                                if (src + width > yLen) break;
                                Buffer.BlockCopy(y, src, nv21, r * width, width);
                            }
                        }
                        else
                        {
                            for (int r = 0; r < height; r++)
                                for (int c = 0; c < width; c++)
                                {
                                    int src = r * yRow + c * yPix;
                                    if (src >= yLen) break;
                                    nv21[r * width + c] = y[src];
                                }
                        }

                        // ── Chroma: interleave as V,U (NV21) whatever the device's layout is ──
                        int uRow = up.RowStride, uPix = up.PixelStride;
                        int vRow = vp.RowStride, vPix = vp.PixelStride;
                        int o = ySize;

                        // FAST PATH: most phones give interleaved chroma where U sits right after V in memory
                        // (u[i] == v[i+1]). Then the V plane rows already ARE the NV21 "VU VU" rows: plain memcpy.
                        bool nv21Layout = uPix == 2 && vPix == 2 && uRow == vRow && vLen > 64 && uLen > 64;
                        if (nv21Layout)
                        {
                            int span = System.Math.Min(vLen, uLen) - 2;
                            for (int k = 0; k < 16 && nv21Layout; k++)
                            {
                                int i = (int)((long)span * k / 15);
                                if (u[i] != v[i + 1]) nv21Layout = false;
                            }
                        }

                        if (nv21Layout)
                        {
                            int rowBytes = uvW * 2;
                            for (int r = 0; r < uvH; r++)
                            {
                                int src = r * vRow;
                                int dst = o + r * rowBytes;
                                int n = System.Math.Min(rowBytes, vLen - src);
                                if (n <= 0) break;
                                Buffer.BlockCopy(v, src, nv21, dst, n);
                                if (n < rowBytes)   // last V plane byte is missing: it is the final U sample
                                {
                                    int ui = r * uRow + (uvW - 1) * 2;
                                    nv21[dst + rowBytes - 1] = ui < uLen ? u[ui] : (byte)128;
                                }
                            }
                        }
                        else
                            for (int r = 0; r < uvH; r++)
                            {
                                int uBase = r * uRow;
                                int vBase = r * vRow;
                                for (int c = 0; c < uvW; c++)
                                {
                                    int ui = uBase + c * uPix;
                                    int vi = vBase + c * vPix;
                                    nv21[o++] = vi < vLen ? v[vi] : (byte)128;
                                    nv21[o++] = ui < uLen ? u[ui] : (byte)128;
                                }
                            }

                        yuvImage = new YuvImage(nv21, ImageFormatType.Nv21, width, height, null);
                        stream = new MemoryStream();

                        yuvImage.CompressToJpeg(new Rect(0, 0, width, height), JpegQuality, stream);

                        byte[] jpegData = stream.ToArray();

                        if (jpegData.Length < 100)
                        {
                            Debug.WriteLine($"⚠️ JPEG too small: {jpegData.Length} bytes");
                            return null;
                        }

                        return jpegData;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"YUV→JPEG error: {ex.Message}");
                        return null;
                    }
                    finally
                    {
                        try
                        {
                            stream?.Dispose();
                            yuvImage?.Dispose();
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"⚠️ YUV cleanup error: {ex.Message}");
                        }
                    }
                }
            }
            #region Network adaptation
            private void ApplyProfileSettings(NetworkProfile p)
            {
                appliedProfile = p;
                CallingResolution = new Size(p.VideoWidth, p.VideoHeight);
                int interval = System.Math.Max(20, p.FrameIntervalMs - 8); // small tolerance so we actually reach the target fps
                sendFrameIntervalMs = interval;
                var a = currentAnalyzer;
                if (a != null) { a.FrameIntervalMs = interval; a.JpegQuality = p.JpegQuality; }
                Debug.WriteLine($"📶 Video profile {p.Tier}: {p.VideoWidth}x{p.VideoHeight} @ {p.VideoFps}fps q{p.JpegQuality}");
            }

            [Obsolete]
            private async void OnNetworkProfileChanged(NetworkProfile p)
            {
                try
                {
                    if (isDisposed) return;
                    ApplyProfileSettings(p);                     // fps / JPEG quality apply live and are cheap

                    if (p.VideoWidth == _builtW && p.VideoHeight == _builtH) return;

                    // A new resolution needs the camera rebuilt. On a shaky link the tier flips back and forth,
                    // and rebuilding every time makes the camera stutter or stop: only rebuild once the tier is stable for 4 s.
                    _profileDebounce?.Cancel();
                    var cts = _profileDebounce = new CancellationTokenSource();
                    await Task.Delay(4000, cts.Token);

                    if (isDisposed || lifecycleOwner == null || provider == null) return;
                    if (CallingResolution.Width == _builtW && CallingResolution.Height == _builtH) return;
                    await SetupCameraWithRetryAsync(lifecycleOwner, _setupGeneration);
                }
                catch (System.OperationCanceledException) { }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Profile change error: {ex.Message}");
                }
            }

            private void ReleaseNetworkAdaptation()
            {
                if (!adaptationActive) return;
                adaptationActive = false;
                MediaManager.NetworkProfileChanged -= OnNetworkProfileChanged;
                MediaManager.EndNetworkAdaptation();
            }
            #endregion

            #region cam
            // Camera switch - simplified
            [Obsolete]
            public async Task SwitchCameraAsync(int _, bool sending = false)
            {
                try
                {
                    if (selector != null && provider != null)
                    {
                        selector = selector == CameraSelector.DefaultFrontCamera
                            ? CameraSelector.DefaultBackCamera
                            : CameraSelector.DefaultFrontCamera;

                        var lifecycleOwner = GetLifecycleOwner();
                        if (lifecycleOwner != null)
                        {
                            await SetupCameraWithRetryAsync(lifecycleOwner, _setupGeneration);
                            System.Diagnostics.Debug.WriteLine("✅ Camera switched");
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ SwitchCameraAsync error: {ex.Message}");
                }
            }

            // HELPER METHODS - same as Call version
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

            private async Task<bool> RequestPermission<T>() where T : Permissions.BasePermission, new()
            {
                try
                {
                    // Permission requests must run on the main thread (Startcalling is often called from a worker thread)
                    var status = await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<T>());
                    return status == PermissionStatus.Granted;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Permission error: {ex.Message}");
                    return false;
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
                        else tcs.TrySetException(new InvalidOperationException("CameraX returned null"));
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
        }
        public class Audio : IAudioCall
        {
            public StatusC currentStatus = StatusC.ready;
            public string TIp = "";
            public Task? _callingTask;

            private System.Threading.Thread? CallingThread;
            private System.Threading.Thread? playbackThread;
            private volatile bool isCallingActive = false;
            private volatile bool isPlaybackActive = false;
            private int _audioSession;     // bumped by Startcalling / Stopcalling: a stale start must never open the microphone

            // Raw 16-bit PCM @ audio.samplingRate: no codec. UdpServer.SendAData fragments each 640-byte
            // chunk and HandleAudioPacket reassembles it, so StartPlayback always receives a full chunk.

            // Optimized jitter buffer for lower latency
            private BlockingCollection<byte[]> audioJitterBuffer = new BlockingCollection<byte[]>(MAX_JITTER_BUFFER);
            private const int MAX_JITTER_BUFFER = 16; private volatile int jitterCapacity = 3; private bool adaptationActive; // // Reduced from 10 to 6 packets (~120ms)
            private volatile int minBufferBeforePlay = 1; // // Reduced from 3 to 2 packets (~40ms)

            // Playback diagnostics
            private int packetsReceived = 0;
            private int packetsPlayed = 0;
            private int packetsDropped = 0;
            private DateTime firstPacketTime = DateTime.MinValue;
            private DateTime lastLogTime = DateTime.MinValue;
            private int minCallBufferSize = AudioRecord.GetMinBufferSize(audio.samplingRate, ChannelIn.Mono, EncodingA.Pcm16bit), playbackBufferSize = (audio.samplingRate * 2) / 10;

            #region Calling
            public void SetAudioRouting(bool isVideo)
            {
                try
                {
                    if (audio.audioManager != null)
                    {
                        audio.audioManager.Mode = Mode.InCommunication;
                        audio.audioManager.SpeakerphoneOn = isVideo;

                        if (Build.VERSION.SdkInt >= BuildVersionCodes.JellyBean)
                        {
                            audio.audioManager.SetParameters("noise_suppression=on");
                            audio.audioManager.SetParameters("echo_cancellation=on");
                        }

                        System.Diagnostics.Debug.WriteLine($"🔊 Audio routing set - Speaker: {isVideo}");
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Error setting audio routing: {ex.Message}");
                }
            }
            public async Task<string> Startcalling(string TargetIp = "", bool isVideoCall = false)
            {
                int session = Interlocked.Increment(ref _audioSession);
                bool began = false;
                if (!adaptationActive)
                {
                    adaptationActive = true;
                    began = true;
                    MediaManager.NetworkProfileChanged -= OnNetworkProfileChanged;
                    MediaManager.NetworkProfileChanged += OnNetworkProfileChanged;

                    // A weak network must never keep the microphone from starting: wait 2.5 s for the probe at most
                    var probe = MediaManager.BeginNetworkAdaptationAsync(TargetIp);
                    var finished = await Task.WhenAny(probe, Task.Delay(2500));
                    if (finished == probe) ApplyAudioProfile(await probe);
                    else Debug.WriteLine("⚠️ Network probe timed out — starting audio with the default profile");
                }

                // The call was cancelled / ended while the link was being measured: do NOT open the microphone
                // (this used to leave an orphan call holding the mic, so the next call had no sound)
                if (session != _audioSession)
                {
                    Debug.WriteLine("⚠️ Audio start cancelled (call ended while starting)");
                    return "cancelled";
                }

                var result = await StartcallingCore(TargetIp, isVideoCall);
                if (result != "true" && began) ReleaseNetworkAdaptation();
                return result;
            }

            private async Task<string> StartcallingCore(string TargetIp = "", bool isVideoCall = false)
            {
                try
                {

                    TIp = TargetIp;
                    currentStatus = StatusC.onCall;
                    isMuted = false;

                    // The AudioRecord/AudioTrack are pre-warmed at app start. If the microphone permission
                    // was not granted yet at that moment, AudioRecord is left uninitialized for the whole
                    // process lifetime -> rebuild it now that the permission has been granted.
                    try
                    {
                        if (audio.audioRecord == null || audio.audioRecord.State != State.Initialized)
                        {
                            Debug.WriteLine("🔄 AudioRecord not initialized (permission granted late?) - recreating");
                            audio.PrewarmAudioRecord();
                        }
                        if (audio.audioTrack == null || audio.audioTrack.State != AudioTrackState.Initialized)
                        {
                            Debug.WriteLine("🔄 AudioTrack not initialized - recreating");
                            audio.PrewarmAudioPlayback();
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"⚠️ Audio re-prewarm failed: {ex.Message}");
                    }

                    // ✅ CRITICAL: Validate AudioRecord before starting
                    if (audio.audioRecord == null)
                    {
                        System.Diagnostics.Debug.WriteLine("❌ audioRecord is null, cannot start call");
                        return "AudioRecord not initialized";
                    }

                    if (audio.audioRecord.State != State.Initialized)
                    {
                        System.Diagnostics.Debug.WriteLine($"❌ audioRecord state is {audio.audioRecord.State}, not Initialized");
                        return $"AudioRecord in invalid state: {audio.audioRecord.State}";
                    }

                    // ✅ CRITICAL: Validate AudioTrack before starting
                    if (audio.audioTrack == null)
                    {
                        System.Diagnostics.Debug.WriteLine("❌ audioTrack is null, cannot start call");
                        return "AudioTrack not initialized";
                    }

                    if (audio.audioTrack.State != AudioTrackState.Initialized)
                    {
                        System.Diagnostics.Debug.WriteLine($"❌ audioTrack state is {audio.audioTrack.State}, not Initialized");
                        return $"AudioTrack in invalid state: {audio.audioTrack.State}";
                    }

                    // ✅ Set routing
                    SetAudioRouting(isVideoCall);

                    // ✅ Start recording/playback with error checking
                    try
                    {
                        audio.audioRecord.StartRecording();
                        System.Diagnostics.Debug.WriteLine($"✅ AudioRecord started, state: {audio.audioRecord.RecordingState}");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"❌ Failed to start AudioRecord: {ex.Message}");
                        return $"Failed to start recording: {ex.Message}";
                    }

                    try
                    {
                        audio.audioTrack.Play();
                        System.Diagnostics.Debug.WriteLine($"✅ AudioTrack started, state: {audio.audioTrack.PlayState}");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"❌ Failed to start AudioTrack: {ex.Message}");
                        audio.audioRecord.Stop();
                        return $"Failed to start playback: {ex.Message}";
                    }

                    // ✅ Only set flags AFTER successful start
                    isCallingActive = true;
                    isPlaybackActive = true;

                    // ✅ Launch threads
                    CallingThread = new System.Threading.Thread(CallingThreadProc)
                    {
                        IsBackground = true,
                        Name = "VoIP_Capture"
                    };
                    CallingThread.Start();

                    playbackThread = new System.Threading.Thread(PlaybackThreadProc)
                    {
                        IsBackground = true,
                        Name = "VoIP_Render"
                    };
                    playbackThread.Start();

                    System.Diagnostics.Debug.WriteLine("✅ Audio call started successfully");
                    return "true";
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Start call error: {ex.Message}");
                    Stopcalling();
                    return ex.Message;
                }
            }
            // ========== FIX 2: Android Audio — remove lock around blocking Read() ==========

            private void CallingThreadProc()
            {
                Process.SetThreadPriority(ThreadPriority.Display);
                byte[] buffer = new byte[audio.recordBufferSize];
                int readErrors = 0, sendErrors = 0;
                bool restarted = false;
                Debug.WriteLine("🎙️ Calling thread started");

                while (isCallingActive && currentStatus == StatusC.onCall)
                {
                    // The try/catch is INSIDE the loop: a single socket error while sending (Wi-Fi hiccup, route lost)
                    // used to end this thread for good, leaving the rest of the call with a dead microphone.
                    try
                    {
                        // NO lock here — Read() blocks and Stopcalling() must be able to stop recording.
                        var record = audio.audioRecord;
                        if (record == null) break;

                        int readResult = record.Read(buffer, 0, 640);

                        if (!isCallingActive || currentStatus != StatusC.onCall) break;

                        if (readResult < 0)
                        {
                            // dead object / invalid operation: back off (no hot loop), try ONE restart of the recorder
                            Debug.WriteLine($"❌ AudioRecord.Read error {readResult} (#{readErrors + 1})");
                            Thread.Sleep(20);
                            if (++readErrors >= 25)
                            {
                                if (restarted) { Debug.WriteLine("❌ Microphone could not be recovered"); break; }
                                restarted = true;
                                readErrors = 0;
                                try { record.Stop(); record.StartRecording(); }
                                catch (Exception ex) { Debug.WriteLine($"❌ Recorder restart failed: {ex.Message}"); }
                            }
                            continue;
                        }
                        readErrors = 0;
                        restarted = false;

                        if (readResult == 640)
                        {
                            if (isMuted) continue; // muted: keep draining the mic, send nothing
                            var processed = ProcessAudioChunk(buffer, readResult);
                            if (processed != null && processed.Length > 0)
                                MediaManager._audioCallServer?.SendAData(processed, TIp, MediaManager.Ports["AudioCall"]);
                        }
                    }
                    catch (Exception ex)
                    {
                        if (!isCallingActive) break;
                        if (++sendErrors % 50 == 1)
                            Debug.WriteLine($"⚠️ Audio capture/send error (#{sendErrors}): {ex.Message}");
                        Thread.Sleep(20);
                    }
                }
                Debug.WriteLine("🎙️ Calling thread exiting");
            }
            private byte[] ProcessAudioChunk(byte[] buffer, int length)
            {
                try
                {
                    // ✅ Strict validation: MUST be exactly 640 bytes for G.729
                    if (length != 640)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠️ Invalid chunk size: {length} (expected 640)");
                        return null;
                    }

                    // Create fresh copy to avoid buffer reuse issues
                    byte[] safeCopy = new byte[audio.recordBufferSize];
                    Buffer.BlockCopy(buffer, 0, safeCopy, 0, 640);

                    // No codec: the raw PCM chunk is sent as-is (fragmented by the UDP layer)
                    return safeCopy;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Audio chunk processing error: {ex.Message}");
                    return null;
                }
            }
            public async Task Stopcalling()
            {
                try
                {
                    System.Diagnostics.Debug.WriteLine("🛑 Stopping audio call...");

                    // ✅ STEP 1: Signal threads to stop
                    currentStatus = StatusC.callStopped;
                    Interlocked.Increment(ref _audioSession);          // cancels a Startcalling that is still starting
                    ReleaseNetworkAdaptation();
                    isCallingActive = false;
                    isPlaybackActive = false;

                    // Stop the recorder FIRST: the capture thread is blocked inside Read() and only returns once
                    // the recorder stops. Before, Join() simply waited out its 2 s timeout, and the mic was never stopped.
                    try { audio.audioRecord?.Stop(); }
                    catch (Exception ex) { Debug.WriteLine($"⚠️ audioRecord.Stop: {ex.Message}"); }

                    // ✅ STEP 2: Wait for threads to exit (off the UI thread)
                    var callingThread = CallingThread;
                    var renderThread = playbackThread;
                    CallingThread = null;
                    playbackThread = null;
                    await Task.Run(() =>
                    {
                        if (callingThread != null && callingThread.IsAlive && !callingThread.Join(2000))
                            Debug.WriteLine("⚠️ Calling thread didn't stop in time");
                        if (renderThread != null && renderThread.IsAlive && !renderThread.Join(2000))
                            Debug.WriteLine("⚠️ Playback thread didn't stop in time");
                    });

                    // ✅ STEP 3: Stop audio devices AFTER threads have stopped
                    try
                    {
                        audio.PrewarmAudioRecord();
                        audio.PrewarmAudioPlayback();
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠️ Error stopping audioRecord: {ex.Message}");
                    }
                    // ✅ STEP 4: Reset audio manager
                    try
                    {
                        if (audio.audioManager != null)
                        {
                            audio.audioManager.SpeakerphoneOn = false;
                            audio.audioManager.Mode = Mode.Normal;
                            System.Diagnostics.Debug.WriteLine("✅ Audio manager reset");
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠️ Error resetting audio manager: {ex.Message}");
                    }

                    // ✅ STEP 5: Clear jitter buffer
                    try
                    {
                        while (audioJitterBuffer.TryTake(out _)) { }
                        audioJitterBuffer = new BlockingCollection<byte[]>(MAX_JITTER_BUFFER);
                        System.Diagnostics.Debug.WriteLine("✅ Jitter buffer cleared");
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"⚠️ Error clearing buffer: {ex.Message}");
                    }

                    System.Diagnostics.Debug.WriteLine(
                        $"✅ Audio call stopped. Received: {packetsReceived} | Played: {packetsPlayed} | Dropped: {packetsDropped}");

                    // Reset counters
                    packetsReceived = 0;
                    packetsPlayed = 0;
                    packetsDropped = 0;
                    firstPacketTime = DateTime.MinValue;
                    lastLogTime = DateTime.MinValue;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Stop calling error: {ex.Message}");
                }
            }
            #endregion

            #region Playback
            // ========== FIX 2b: Android Playback — remove lock around TryTake ==========
            // The lock(audio.audioTrack) in PlaybackThreadProc holds for the ENTIRE
            // 150ms TryTake timeout every iteration, blocking Stopcalling() from
            // acquiring it. Move the lock to only wrap the Write() call.

            private void PlaybackThreadProc()
            {
                Process.SetThreadPriority(ThreadPriority.Display);
                bool isPlaying = false;
                int underrunCount = 0, consecutiveUnderruns = 0, consecutiveErrors = 0;
                const int MAX_CONSECUTIVE_ERRORS = 10;

                try
                {
                    Debug.WriteLine("🔊 Playback thread started");

                    while (isPlaybackActive && currentStatus == StatusC.onCall)
                    {
                        try
                        {
                            // ✅ FIX: Check track state WITHOUT holding a long lock
                            var track = audio.audioTrack;
                            if (track == null || track.State != AudioTrackState.Initialized)
                                break;

                            if (!isPlaying && audioJitterBuffer.Count >= minBufferBeforePlay)
                            {
                                lock (track)
                                {
                                    if (track.PlayState != PlayState.Playing)
                                        track.Play();
                                }
                                isPlaying = true;
                                consecutiveUnderruns = 0;
                            }

                            // ✅ TryTake is OUTSIDE any lock — only blocks for 50ms max
                            if (audioJitterBuffer.TryTake(out byte[]? encodedPacket, 50))
                            {
                                var decoded = encodedPacket; // already raw PCM (reassembled by UdpServer)
                                if (decoded != null && decoded.Length == audio.recordBufferSize && isPlaying)
                                {
                                    // ✅ Lock only for the actual Write operation
                                    lock (track)
                                    {
                                        if (audio.audioTrack == null) break;
                                        int written = audio.audioTrack.Write(decoded, 0, decoded.Length);

                                        if (written == (int)TrackStatus.ErrorDeadObject ||
                                            written == (int)TrackStatus.ErrorInvalidOperation)
                                        {
                                            Debug.WriteLine($"❌ AudioTrack write error: {written}");
                                            break;
                                        }
                                        if (written > 0)
                                        {
                                            packetsPlayed++;
                                            consecutiveUnderruns = 0;
                                            consecutiveErrors = 0;
                                        }
                                    }
                                }
                            }
                            else if (isPlaying && audioJitterBuffer.Count == 0)
                            {
                                underrunCount++;
                                consecutiveUnderruns++;
                                if (consecutiveUnderruns >= 8)
                                {
                                    lock (track) { track.Pause(); }
                                    isPlaying = false;
                                    consecutiveUnderruns = 0;
                                    Debug.WriteLine($"⚠️ Underrun pause #{underrunCount}");
                                }
                            }

                            if (consecutiveErrors >= MAX_CONSECUTIVE_ERRORS) break;
                        }
                        catch (Java.Lang.IllegalStateException ex)
                        {
                            Debug.WriteLine($"❌ Illegal state: {ex.Message}");
                            break;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"❌ Playback loop: {ex.Message}");
                            if (++consecutiveErrors >= MAX_CONSECUTIVE_ERRORS) break;
                            Thread.Sleep(10);
                        }
                    }
                }
                finally
                {
                    try { if (audio.audioTrack?.PlayState == PlayState.Playing) audio.audioTrack?.Pause(); }
                    catch { }
                    Debug.WriteLine("🔊 Playback thread done");
                }
            }
            // Called when audio packet arrives from network
            public void StartPlayback(byte[] buffer)
            {
                if (buffer == null || buffer.Length == 0)
                    return;

                try
                {
                    packetsReceived++;

                    if (firstPacketTime == DateTime.MinValue)
                    {
                        firstPacketTime = DateTime.Now;
                        lastLogTime = DateTime.Now;
                        System.Diagnostics.Debug.WriteLine("📥 First audio packet received");
                    }

                    // Add to jitter buffer with aggressive drop policy for lower latency
                    if (audioJitterBuffer.Count >= jitterCapacity || !audioJitterBuffer.TryAdd(buffer, 0))
                    {
                        // Buffer full - drop this packet (newest) instead of oldest
                        // This prevents playing old audio and reduces latency
                        packetsDropped++;

                        // Only log occasionally
                        if (packetsDropped % 20 == 1)
                        {
                            System.Diagnostics.Debug.WriteLine($"⚠️ Jitter buffer full, dropped {packetsDropped} packets total");
                        }
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Audio packet buffering error: {ex.Message}");
                }
            }
            #endregion

            #region Mute
            // Software mute: the capture thread keeps reading the microphone but stops sending. This never
            // touches the AudioRecord/AudioManager from the UI thread (that is what crashed the app).
            private volatile bool isMuted;
            public void SetMuted(bool muted)
            {
                isMuted = muted;
                Debug.WriteLine($"🔇 Mic muted = {muted}");
            }
            #endregion

            #region Network adaptation
            // G.729 bitrate is fixed by the codec, so on a weak link we trade latency for smoothness:
            // deeper jitter buffer and a larger pre-roll; on a good link we keep both minimal.
            private void ApplyAudioProfile(NetworkProfile p)
            {
                jitterCapacity = p.AudioJitterCapacity;
                minBufferBeforePlay = p.AudioMinBufferBeforePlay;
                Debug.WriteLine($"📶 Audio profile {p.Tier}: jitter {jitterCapacity}, pre-roll {minBufferBeforePlay}");
            }

            private void OnNetworkProfileChanged(NetworkProfile p) => ApplyAudioProfile(p);

            private void ReleaseNetworkAdaptation()
            {
                if (!adaptationActive) return;
                adaptationActive = false;
                MediaManager.NetworkProfileChanged -= OnNetworkProfileChanged;
                MediaManager.EndNetworkAdaptation();
            }
            #endregion

            #region Devices
            public void ToggleSpeaker()
            {
                try
                {
                    if (audio.audioManager != null)
                    {
                        bool currentSpeaker = audio.audioManager.SpeakerphoneOn;
                        audio.audioManager.SpeakerphoneOn = !currentSpeaker;
                        System.Diagnostics.Debug.WriteLine($"🔊 Speaker toggled to: {!currentSpeaker}");
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Error toggling speaker: {ex.Message}");
                }
            }
            #endregion
        }
    }
}