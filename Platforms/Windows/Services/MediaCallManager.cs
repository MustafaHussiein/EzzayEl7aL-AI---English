using AForge.Video.DirectShow;
using EzzayEl7aL.Models;
using EzzayEl7aL.Services;
using NAudio.Wave;
using OpenCvSharp;
using System.Collections.Concurrent;
using System.Diagnostics;
using audio = EzzayEl7aL.Models.MediaHw;
using Buffer = System.Buffer;
using Exception = System.Exception;
using Point = OpenCvSharp.Point;
using Rect = OpenCvSharp.Rect;
using Size = OpenCvSharp.Size;

namespace EzzayEl7aL.Platforms.Windows.Services
{
    public class MediaCallManager
    {
        public class Video : IVideoCall
        {
            #region Feilds
            private Mat senderFrame = new Mat();
            private Mat receiverFrame = new Mat();
            private Mat lastReceiverFrame = new Mat(); // ✅ NEW: cache of latest decoded remote frame, used by ComposeAndEmit
            private readonly object frameLock = new object();
            private int counter = 1;
            private StatusC currentStatus;
            private int CamIdx;
            private volatile int fps = 15;                 // driven by NetworkProfile
            private volatile int jpegQuality = 60;          // driven by NetworkProfile
            // The camera always runs at the original 320x240 mode (known to work, cheap to process); the profile
            // resolution is applied by a software DOWNscale before encoding (240x180 / 160x120 are not real webcam modes).
            private const int CaptureW = 320, CaptureH = 240;
            private volatile int sendW = 320, sendH = 240;
            private NetworkProfile appliedProfile = NetworkProfile.Default;
            private bool adaptationActive;
            private string TIp = "";
            private Task? _callingTask;
            private VideoCapture? videoCapture;
            private FilterInfoCollection videoDevices = new FilterInfoCollection(FilterCategory.VideoInputDevice);
            public event Action<byte[]>? OnCombinedFrameReady;

            // ✅ Processing queue to prevent blocking
            private readonly BlockingCollection<byte[]> processingQueue = new BlockingCollection<byte[]>(2);
            private Task? processingTask;
            private int MIN_FRAME_INTERVAL_MS = 40; // receiver cap (~25 fps) // 200ms between frames
            private DateTime lastFrameProcessed = DateTime.MinValue;
            #endregion
            #region Calling
            private CancellationTokenSource _processingCts = new CancellationTokenSource();
            public async void Startcalling(int index = 0, string TargetIp = "")
            {
                try
                {
                    // ✅ Fully await teardown of any previous session before starting a new one
                    await Stopcalling();

                    // Measure the link once, then follow profile changes for the rest of the call
                    adaptationActive = true;
                    MediaManager.NetworkProfileChanged -= OnNetworkProfileChanged;
                    MediaManager.NetworkProfileChanged += OnNetworkProfileChanged;
                    ApplyProfileSettings(await MediaManager.BeginNetworkAdaptationAsync(TargetIp), live: false);

                    videoCapture = new VideoCapture(index);
                    // ✅ Start fresh processing loop with new token
                    processingTask = Task.Run(() => ProcessFramesAsync(_processingCts.Token));
                    Debug.WriteLine($"📹 Starting video call to {TargetIp}...");

                    await Task.Delay(500);
                    int retries = 0;
                    while (!videoCapture.IsOpened() && retries < 3)
                    {
                        Debug.WriteLine($"⚠️ Camera not opened, retry {retries + 1}/3");
                        videoCapture?.Dispose();
                        await Task.Delay(500);
                        videoCapture = new VideoCapture(index);
                        retries++;
                    }

                    if (!videoCapture.IsOpened())
                    {
                        Debug.WriteLine("❌ Failed to open video capture device after retries");
                        return;
                    }

                    videoCapture.Set(VideoCaptureProperties.FrameWidth, CaptureW);
                    videoCapture.Set(VideoCaptureProperties.FrameHeight, CaptureH);
                    videoCapture.Set(VideoCaptureProperties.Fps, 25);

                    Debug.WriteLine($"📐 Camera resolution: {videoCapture.Get(VideoCaptureProperties.FrameWidth)}x{videoCapture.Get(VideoCaptureProperties.FrameHeight)}");

                    TIp = TargetIp;
                    currentStatus = StatusC.onCall;
                    _callingTask = Task.Run(() => StartFrameCapture(TIp));
                    Debug.WriteLine($"✅ Video calling started to {TargetIp}");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Error starting video call: {ex.Message}");
                    currentStatus = StatusC.callStopped;
                    await Stopcalling();
                }
            }

            private void StartFrameCapture(string TargetIP)
            {
                try
                {
                    while (currentStatus == StatusC.onCall)
                    {
                        Mat mat = new Mat();
                        if (currentStatus != StatusC.onCall)
                        {
                            mat.Dispose();
                            break;
                        }

                        lock (videoCapture)
                        {
                            if (currentStatus != StatusC.onCall || videoCapture == null || !videoCapture.IsOpened())
                            {
                                mat.Dispose();
                                break;
                            }

                            if (!videoCapture.Read(mat) || mat.Empty())
                            {
                                mat.Dispose();
                                // keep the UI alive (remote frame) even while the camera gives nothing
                                ComposeAndEmit();
                                Thread.Sleep(30);
                                continue;
                            }
                            lock (frameLock)
                            {
                                senderFrame?.Dispose();
                                senderFrame = mat.Clone();
                            }

                            // ✅ Flip back before encoding to send correct orientation
                            using Mat sendMat = new Mat();
                            Cv2.Flip(mat, sendMat, FlipMode.Y);

                            Mat toEncode = sendMat;
                            Mat? resized = null;
                            if (sendW < sendMat.Width && sendH < sendMat.Height)
                            {
                                resized = new Mat();
                                Cv2.Resize(sendMat, resized, new Size(sendW, sendH), 0, 0, InterpolationFlags.Area);
                                toEncode = resized;
                            }
                            var encoded = EncodeFrame(toEncode);
                            resized?.Dispose();
                            byte[] packet = new byte[2 + encoded.Length];

                            // 3. Set Header bytes at indices 8 and 9
                            byte byte1 = 0xEF;
                            byte byte2 = (CamIdx == 0) ? (byte)0x0F : (byte)0x1F;

                            packet[0] = byte1;     // Index 8
                            packet[1] = byte2; // Index 9

                            // 4. CRITICAL FIX: Copy JPEG starting at Index 10
                            // The offset must be (tsBytes.Length + 2)
                            Buffer.BlockCopy(encoded, 0, packet, 2, encoded.Length);

                            if (!string.IsNullOrEmpty(TargetIP) && MediaManager._videoCallServer != null)
                                MediaManager._videoCallServer.SendVData(packet, TIp, MediaManager.Ports["VideoCall"]);
                        }

                        // ✅ NEW: always try to render/emit locally, independent of remote packet arrival.
                        // This guarantees the sender's own camera (PiP) shows up immediately, even before
                        // any frame has been received from the other side.
                        ComposeAndEmit();

                        //mat.Dispose();
                        if (currentStatus != StatusC.onCall) break;
                        Thread.Sleep(System.Math.Max(1, 1000 / fps - 2)); // fps follows NetworkProfile
                    }

                    Debug.WriteLine("✅ Frame capture loop exited cleanly");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Error in frame capture loop: {ex.Message}");
                }
            }

            // ✅ NEW: Single source of truth for producing the frame the UI actually displays.
            // Runs off the LOCAL capture cadence (StartFrameCapture), not off remote packet
            // arrival, so the sender's own camera (PiP) is visible even if the remote side
            // hasn't sent any video yet. If a remote frame has been received, it's used as
            // the background; otherwise a black placeholder is used.
            private void ComposeAndEmit()
            {
                try
                {
                    Mat baseFrame;
                    Mat localSender;

                    lock (frameLock)
                    {
                        baseFrame = !lastReceiverFrame.Empty()
                            ? lastReceiverFrame.Clone()
                            : new Mat(240, 320, MatType.CV_8UC3, Scalar.Black); // placeholder until remote video arrives

                        localSender = !senderFrame.Empty() ? senderFrame.Clone() : new Mat();
                    }

                    try
                    {
                        if (!localSender.Empty())
                        {
                            int primaryWidth = baseFrame.Width;
                            int primaryHeight = baseFrame.Height;

                            int overlayWidth = primaryWidth / 3;
                            int overlayHeight = primaryHeight / 3;

                            // Create flipped sender preview only
                            using Mat flippedSender = new Mat();
                            Cv2.Flip(localSender, flippedSender, FlipMode.Y); // horizontal mirror

                            using Mat resizedSender = new Mat();
                            Cv2.Resize(flippedSender, resizedSender,
                                new Size(overlayWidth / 2, overlayHeight / 2));

                            int roiX = primaryWidth - overlayWidth - 10;
                            int roiY = overlayHeight;

                            if (roiX >= 0 && roiY >= 0 &&
                                roiX + overlayWidth <= primaryWidth &&
                                roiY + overlayHeight <= primaryHeight)
                            {
                                Rect roi = new Rect(0, roiY, overlayWidth / 2, overlayHeight / 2);
                                using var roiMat = new Mat(baseFrame, roi);

                                Debug.WriteLine($"ROI      : {roiMat.Width}x{roiMat.Height}");
                                Debug.WriteLine($"Resized  : {resizedSender.Width}x{resizedSender.Height}");
                                Debug.WriteLine($"BaseFrame: {baseFrame.Width}x{baseFrame.Height}");
                                Debug.WriteLine($"ROI Rect : {roi.X},{roi.Y},{roi.Width},{roi.Height}");
                                resizedSender.CopyTo(roiMat);
                            }
                        }

                        var jpegBytes = baseFrame.ToBytes(".jpg");
                        Cv2.Rectangle(
                            baseFrame,
                            new Rect(0, 0, 40, 40),
                            Scalar.Red,
                            -1);

                        Cv2.PutText(
                            baseFrame,
                            DateTime.Now.ToString("ss.fff"),
                            new Point(5, 20),
                            HersheyFonts.HersheySimplex,
                            0.4,
                            Scalar.White);
                        OnCombinedFrameReady?.Invoke(jpegBytes);
                    }
                    finally
                    {
                        baseFrame.Dispose();
                        localSender.Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"⚠️ ComposeAndEmit error: {ex.Message}");
                }
            }
            private void setMobileResolution()
            {
                videoCapture?.Set(VideoCaptureProperties.FrameWidth, 180);
                videoCapture?.Set(VideoCaptureProperties.FrameHeight, 180);
                videoCapture?.Set(VideoCaptureProperties.Fps, fps);
            }

            private byte[] EncodeFrame(Mat frame)
            {
                try
                {
                    byte[] temparr;
                    if (Cv2.ImEncode(".jpg", frame, out temparr, new[] { (int)ImwriteFlags.JpegQuality, (int)jpegQuality }))
                        return temparr;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Error encoding frame: {ex.Message}");
                }
                return new byte[0];
            }

            // In Video.cs — change async void to async Task
            public async Task Stopcalling()
            {
                try
                {
                    Debug.WriteLine("🛑 Stopping video call...");
                    currentStatus = StatusC.callStopped;

                    ReleaseNetworkAdaptation();
                    _processingCts.Cancel();
                    _processingCts = new CancellationTokenSource();

                    // Wait for processing task to actually finish
                    if (processingTask != null)
                    {
                        try { await processingTask.WaitAsync(TimeSpan.FromSeconds(2)); }
                        catch { /* timeout is fine */ }
                    }

                    while (processingQueue.TryTake(out _)) { }

                    // ✅ Dispose camera on main thread
                    await MainThread.InvokeOnMainThreadAsync(() =>
                    {
                        lock (frameLock)
                        {
                            senderFrame?.Dispose();
                            receiverFrame?.Dispose();
                            lastReceiverFrame?.Dispose();
                            senderFrame = new Mat();
                            receiverFrame = new Mat();
                            lastReceiverFrame = new Mat();
                        }
                        if (videoCapture != null)
                        {
                            videoCapture.Dispose();
                            videoCapture = null;
                            Debug.WriteLine("✅ VideoCapture disposed");
                        }
                    });

                    Debug.WriteLine("✅ Video call stopped successfully");
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Error in Stopcalling: {ex.Message}");
                }
            }
            #endregion

            #region Playback
            // ✅ Just queue the frame - NO processing here
            public void StartPlayback(byte[] imgbuffer)
            {
                try
                {
                    if (imgbuffer == null || imgbuffer.Length == 0)
                        return;

                    // ✅ CRITICAL: Only keep the latest frame, drop everything else
                    while (processingQueue.Count > 0)
                    {
                        processingQueue.TryTake(out _); // Clear old frames
                    }

                    // Add new frame
                    if (!processingQueue.TryAdd(imgbuffer, 0))
                    {
                        Debug.WriteLine("⚠️ Queue full, dropping frame");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"Error queueing frame: {ex.Message}");
                }
            }
            // ✅ Background thread that processes frames at 5 FPS max
            private async Task ProcessFramesAsync(CancellationToken ct = default)
            {
                int startpoint = 2;

                while (!ct.IsCancellationRequested) // ✅ exits cleanly on cancel
                {
                    try
                    {
                        // ✅ Use TryTake with timeout instead of blocking Take(),
                        //    so the cancellation token is checked regularly
                        if (!processingQueue.TryTake(out byte[] imgbuffer, 50))
                            continue;

                        if (ct.IsCancellationRequested) break;

                        var now = DateTime.UtcNow;
                        if ((now - lastFrameProcessed).TotalMilliseconds < MIN_FRAME_INTERVAL_MS)
                            continue;

                        if (currentStatus != StatusC.onCall)
                        {
                            await Task.Delay(100, ct).ConfigureAwait(false);
                            continue;
                        }

                        lastFrameProcessed = now;
                        // ✅ Process frame
                        bool hasRotation = false;
                        RotateFlags rotateFlag = RotateFlags.Rotate90Clockwise;

                        // Check rotation flag
                        if (imgbuffer.Length > 2 && imgbuffer[0] == 0xFF)
                        {
                            hasRotation = true;
                            if (imgbuffer[1] == 0x0F)
                                rotateFlag = RotateFlags.Rotate90Counterclockwise;
                            else if (imgbuffer[1] == 0x1F)
                                rotateFlag = RotateFlags.Rotate90Clockwise;
                            else
                                hasRotation = false;
                        }

                        int imageSize = imgbuffer.Length - startpoint;
                        if (imageSize <= 0)
                        {
                            Debug.WriteLine($"⚠️ Invalid image size: {imageSize}");
                            continue;
                        }

                        byte[] jpegData = new byte[imageSize];
                        Buffer.BlockCopy(imgbuffer, startpoint, jpegData, 0, imageSize);

                        // Decode image
                        using Mat decodedMat = Cv2.ImDecode(jpegData, ImreadModes.Color);
                        if (decodedMat.Empty())
                        {
                            Debug.WriteLine("⚠️ Failed to decode frame");
                            continue;
                        }

                        // Rotate if needed
                        if (hasRotation)
                        {
                            Cv2.Rotate(decodedMat, decodedMat, rotateFlag);
                        }
                        if (imgbuffer.Length > 1 && (imgbuffer[1] == 0x0F || imgbuffer[1] == 0x1F))
                        {
                            Cv2.Flip(decodedMat, decodedMat, FlipMode.Y); // horizontal mirror correction
                        }

                        // ✅ NEW: just cache the latest remote frame — compositing and emitting
                        // is now handled centrally by ComposeAndEmit(), driven by local capture cadence.
                        lock (frameLock)
                        {
                            lastReceiverFrame?.Dispose();
                            lastReceiverFrame = decodedMat.Clone();
                        }
                    }
                    catch (InvalidOperationException)
                    {
                        // Queue was marked as complete
                        Debug.WriteLine("Processing queue completed");
                        break;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"❌ Frame processing error: {ex.Message}");
                        await Task.Delay(50); // Small delay on error to avoid tight loop
                    }
                }
            }
            #endregion

            #region Network adaptation
            private void ApplyProfileSettings(NetworkProfile p, bool live = true)
            {
                appliedProfile = p;
                fps = p.VideoFps;
                jpegQuality = p.JpegQuality;
                sendW = p.VideoWidth;
                sendH = p.VideoHeight;
                Debug.WriteLine($"📶 Video profile {p.Tier}: {sendW}x{sendH} @ {fps}fps q{jpegQuality}");
            }

            private void OnNetworkProfileChanged(NetworkProfile p)
            {
                if (currentStatus == StatusC.onCall) ApplyProfileSettings(p);
            }

            private void ReleaseNetworkAdaptation()
            {
                if (!adaptationActive) return;
                adaptationActive = false;
                MediaManager.NetworkProfileChanged -= OnNetworkProfileChanged;
                MediaManager.EndNetworkAdaptation();
            }
            #endregion

            #region Cam
            public async Task SwitchCameraAsync(int newIndex, bool sending = false)
            {
                try
                {
                    await Task.Run(() =>
                    {
                        if (currentStatus == StatusC.onCall)
                        {
                            Stopcalling();
                        }
                        Startcalling(newIndex, TIp);
                    });
                }
                catch (Exception ex)
                {
                    var msg = $"Error switching camera: {ex.Message}";
                }
            }

            public (string, FilterInfoCollection) DetectCameras()
            {
                if (videoDevices.Count == 0)
                {
                    return ("No video devices found.", videoDevices);
                }
                return ("true", videoDevices);
            }

            private void OnMouseClick(MouseEventTypes @event, int x, int y, MouseEventFlags flags, IntPtr userdata)
            {
                if (@event == MouseEventTypes.LButtonDown)
                {
                    counter++;
                }
            }

            #endregion
        }
        public class Audio : IAudioCall
        {
            public StatusC currentStatus = StatusC.ready;
            public string TIp = "";

            private int deviceno = 0;
            public event Action OnDevicesChanged = delegate { };

            // Raw 16-bit PCM @ 8 kHz: no codec. UdpServer.SendAData fragments each 640-byte chunk and
            // HandleAudioPacket reassembles it, so StartPlayback always receives a full chunk.
            private BufferedWaveProvider? bufferedWaveProvider;

            private BlockingCollection<byte[]> audioJitterBuffer = new BlockingCollection<byte[]>(MAX_JITTER_BUFFER);
            private const int MAX_JITTER_BUFFER = 16;
            private volatile int jitterCapacity = 3;
            private bool adaptationActive;
            private volatile int minBufferBeforePlay = 1;
            private Thread? playbackThread;
            private volatile bool isPlaybackActive = false;
            private volatile bool isRecordingActive = false;

            private int packetsReceived = 0;
            private int packetsSent = 0;
            private int packetsPlayed = 0;
            private int packetsDropped = 0;
            private DateTime lastLogTime = DateTime.MinValue;

            private const int BUFFER_MILLISECONDS = 40, EXPECTED_PCM_FRAME_SIZE = 640, samplingRate = 8000, channels = 1, depth = 16;

            #region Calling
            public async Task<string> Startcalling(string TargetIp = "", bool isVideoCalling = false)
            {
                if (audio.waveIn == null) return "";
                if (currentStatus == StatusC.onCall) return "⚠️ Calling is already active.";

                bool began = false;
                if (!adaptationActive)
                {
                    adaptationActive = true;
                    began = true;
                    MediaManager.NetworkProfileChanged -= OnNetworkProfileChanged;
                    MediaManager.NetworkProfileChanged += OnNetworkProfileChanged;
                    ApplyAudioProfile(await MediaManager.BeginNetworkAdaptationAsync(TargetIp));
                }

                var result = await StartcallingCore(TargetIp, isVideoCalling);
                if (result != "true" && began) ReleaseNetworkAdaptation();
                return result;
            }

            private async Task<string> StartcallingCore(string TargetIp = "", bool isVideoCalling = false)
            {
                if (audio.waveIn == null) return "";

                if (currentStatus == StatusC.onCall)
                {
                    Debug.WriteLine("⚠️ Calling is already active.");
                    return "⚠️ Calling is already active.";
                }

                try
                {
                    TIp = TargetIp;
                    currentStatus = StatusC.onCall;
                    isRecordingActive = true;
                    isPlaybackActive = true;

                    // ✅ FIX: Only ONE thread creation — the duplicate block is deleted
                    playbackThread = new Thread(PlaybackThreadProc)
                    {
                        IsBackground = true,
                        Priority = ThreadPriority.Highest,
                        Name = "AudioPlayback"
                    };
                    playbackThread.Start(); // ✅ Must Start() here, not after re-assigning

                    audio.waveIn.DataAvailable += DataHandler;
                    audio.waveIn.StartRecording();

                    Debug.WriteLine($"🎤 Windows audio calling started");
                    return "true";
                }
                catch (Exception ex)
                {
                    await Task.Run(() => Stopcalling());
                    Debug.WriteLine($"❌ Start calling error: {ex.Message}");
                    return $"Error: {ex.Message}";
                }
            }
            public async Task Stopcalling()
            {
                try
                {
                    Debug.WriteLine("🛑 Stopping audio call...");

                    ReleaseNetworkAdaptation();

                    // 1. Set flags FIRST
                    currentStatus = StatusC.callStopped;
                    isRecordingActive = false;
                    isPlaybackActive = false;
                    // 2. Stop recording FIRST (before waiting for thread)
                    try
                    {
                        audio.waveIn.StopRecording();
                        Thread.Sleep(250); // Wait for DataHandler to exit
                        audio.waveIn.DataAvailable -= DataHandler;
                        audio.PrewarmAudioRecord();
                        Thread.Sleep(50);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"⚠️ WaveIn disposal error: {ex.Message}");
                    }

                    // 3. Wait for playback thread BEFORE disposing WaveOut
                    if (playbackThread != null && playbackThread.IsAlive)
                    {
                        if (!playbackThread.Join(3000))
                        {
                            Debug.WriteLine("⚠️ Playback thread timeout");
                        }
                        playbackThread = null;
                    }
                    try
                    {
                        audio.PrewarmAudioPlayback();
                        Thread.Sleep(100);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"⚠️ WaveOut disposal error: {ex.Message}");
                    }

                    // Clear buffers
                    bufferedWaveProvider = null;
                    while (audioJitterBuffer.TryTake(out _)) { }

                    Thread.Sleep(200); // Final cleanup delay
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Error in Stopcalling: {ex.Message}");
                }
            }
            private void DataHandler(object? sender, WaveInEventArgs args)
            {
                // FIX 2: Check status first before any processing
                if (currentStatus != StatusC.onCall || !isRecordingActive)
                    return;

                try
                {
                    if (args.Buffer == null || args.BytesRecorded != EXPECTED_PCM_FRAME_SIZE)
                        return;

                    byte[] recordedData = new byte[args.BytesRecorded];
                    Buffer.BlockCopy(args.Buffer, 0, recordedData, 0, args.BytesRecorded);

                    var encoded = recordedData; // raw PCM, fragmented by the UDP layer

                    // FIX 2: Double check status before sending
                    if (encoded != null && encoded.Length > 0 &&
                        currentStatus == StatusC.onCall &&
                        isRecordingActive &&
                        MediaManager._audioCallServer != null)
                    {
                        MediaManager._audioCallServer.SendAData(encoded, TIp, MediaManager.Ports["AudioCall"]);
                        packetsSent++;
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Recording error: {ex.Message}");
                }
            }
            #endregion

            #region Playback
            public void StartPlayback(byte[] buffer)
            {
                if (buffer == null || buffer.Length == 0 || currentStatus != StatusC.onCall)
                    return;

                try
                {
                    packetsReceived++;

                    if (audioJitterBuffer.Count >= jitterCapacity || !audioJitterBuffer.TryAdd(buffer, 0))
                    {
                        packetsDropped++;
                    }

                    if (lastLogTime == DateTime.MinValue)
                        lastLogTime = DateTime.Now;

                    if ((DateTime.Now - lastLogTime).TotalSeconds >= 5)
                    {
                        lastLogTime = DateTime.Now;
                        Debug.WriteLine($"📥 Windows: Received={packetsReceived} | Buffer={audioJitterBuffer.Count} | Dropped={packetsDropped}");
                    }
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"❌ Buffering error: {ex.Message}");
                }
            }

            private void PlaybackThreadProc()
            {
                Debug.WriteLine("🔊 Windows playback thread started");

                bufferedWaveProvider = new BufferedWaveProvider(audio.waveFormat)
                {
                    BufferLength = EXPECTED_PCM_FRAME_SIZE * 10,
                    DiscardOnBufferOverflow = true,
                    ReadFully = false
                };
                audio.waveOut.Init(bufferedWaveProvider); // ✅ Re-init every time, not just when null

                bool hasStartedHardware = false;

                try
                {
                    while (isPlaybackActive && currentStatus == StatusC.onCall)
                    {
                        try
                        {
                            // 2. Buffer check: Don't start playing until we have a small safety margin (jitter buffer)
                            if (!hasStartedHardware && audioJitterBuffer.Count >= minBufferBeforePlay)
                            {
                                audio.waveOut.Play();
                                hasStartedHardware = true;
                                Debug.WriteLine($"▶️ Windows hardware started with {audioJitterBuffer.Count} packets");
                            }

                            // 3. Use a shorter timeout (e.g., 20ms) to match VoIP frame rates
                            if (audioJitterBuffer.TryTake(out byte[] encodedPacket, 20))
                            {
                                var decoded = encodedPacket; // already raw PCM (reassembled by UdpServer)

                                if (decoded != null && decoded.Length == EXPECTED_PCM_FRAME_SIZE)
                                {
                                    bufferedWaveProvider.AddSamples(decoded, 0, decoded.Length);
                                    packetsPlayed++;

                                    // 4. Recovery: If hardware stopped due to underrun, restart it
                                    if (hasStartedHardware && audio.waveOut.PlaybackState != PlaybackState.Playing &&
                                        bufferedWaveProvider.BufferedBytes >= EXPECTED_PCM_FRAME_SIZE * 2)
                                    {
                                        audio.waveOut.Play();
                                    }
                                }
                            }
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"❌ Playback loop error: {ex.Message}");
                            // Avoid tight-looping on errors
                            Thread.Sleep(10);
                        }
                    }
                }
                finally
                {
                    // 5. Proper Cleanup
                    try
                    {
                        audio.waveOut?.Stop();
                        bufferedWaveProvider?.ClearBuffer();
                    }
                    catch { }
                    Debug.WriteLine("🔊 Windows playback thread stopped");
                }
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

            public List<string> GetOutputDevices()
            {
                var devices = new List<string>();
                for (int i = 0; i < WaveOut.DeviceCount; i++)
                {
                    devices.Add($"{i}: {WaveOut.GetCapabilities(i).ProductName}");
                }
                return devices;
            }

            public void SetInputDevice(int deviceNumber)
            {
                if (deviceNumber >= 0 && deviceNumber < WaveIn.DeviceCount)
                {
                    deviceno = deviceNumber;
                    if (audio.waveIn != null) audio.waveIn.DeviceNumber = deviceno;
                }
            }

            public void SetOutputDevice(int deviceNumber)
            {
                if (deviceNumber >= 0 && deviceNumber < WaveOut.DeviceCount)
                {
                    audio.waveOut?.Stop();
                }
            }
            #endregion
        }
    }
}