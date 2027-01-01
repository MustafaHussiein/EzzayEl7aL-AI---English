using AVFoundation;
using CoreFoundation;
using CoreGraphics;
using CoreMedia;
using CoreVideo;
using EzzayEl7aL.Services;
using Foundation;
using Microsoft.Maui.Controls.Platform;
using Microsoft.VisualBasic;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using UIKit;
using Buffer = System.Buffer;
using EncodingS = System.Text.Encoding;
using Exception = System.Exception;
using Math = System.Math;
using Permissions = Microsoft.Maui.ApplicationModel.Permissions;
using Size = Microsoft.Maui.Graphics.Size;
using EzzayEl7aL.Models;

namespace EzzayEl7aL.Platforms.iOS.Services
{
    public class MediaRecordManager
    {
        //public static SynchronizedPlaybackCoordinator SharedCoordinator = new SynchronizedPlaybackCoordinator();
        //public class Video : IVideoRecord
        //{
        //    StatusR currentStatus;
        //    public Action<byte[]>? OnFrameSent;
        //    public Action<byte[]>? OnFrameReceived;
        //    public bool isWriting;
        //    public int videoW, videoH, Fps, CamIdx;
        //    public string rtsp, TIp = "";
        //    public Task? _RecordingTask;

        //    // iOS-specific camera properties
        //    private AVCaptureSession? captureSession;
        //    private AVCaptureDevice? currentCamera;
        //    private AVCaptureDeviceInput? cameraInput;
        //    private AVCaptureVideoDataOutput? videoOutput;
        //    private AVCaptureVideoPreviewLayer? previewLayer;
        //    private UIView? localPreviewView;
        //    private VideoDataOutputDelegate? outputDelegate;

        //    // CRITICAL: Thread safety and performance
        //    private readonly object previewLock = new object();
        //    private bool isPreviewSet = false;
        //    private readonly object frameLock = new object();
        //    private long lastSentFrameId = 0;
        //    private volatile bool isDisposed = false;
        //    private readonly SemaphoreSlim previewSemaphore = new SemaphoreSlim(1, 1);
        //    private byte[] lastSentFrame;
        //    public List<byte[]> ImgBuffer;
        //    private DispatchQueue videoQueue;

        //    // 🔧 ADDED: Playback control matching Android
        //    private CancellationTokenSource playbackCancellation;
        //    private volatile bool isPlaybackActive = false;
        //    private volatile bool isRecording = false;
        //    private readonly object bufferLock = new object();

        //    // 🔧 OPTIMIZED: Performance settings matching Android
        //    private const int TARGET_FPS = 15; // Balanced FPS
        //    private const long FRAME_INTERVAL_MS = 1000 / TARGET_FPS;

        //    public Size defaultTargetResolution => new Size(240, 180); // Match Android resolution
        //    public int TargetCoordinateSystem => 0;

        //    public Video()
        //    {
        //        videoQueue = new DispatchQueue("VideoProcessingQueue", false);
        //        ImgBuffer = new List<byte[]>();
        //    }

        //    // 🔧 ADDED: Debug method matching Android
        //    public void DebugCameraState()
        //    {
        //        System.Diagnostics.Debug.WriteLine("=== iOS CAMERA DEBUG STATE ===");
        //        System.Diagnostics.Debug.WriteLine($"Capture session: {captureSession != null}");
        //        System.Diagnostics.Debug.WriteLine($"Current camera: {currentCamera != null}");
        //        System.Diagnostics.Debug.WriteLine($"Camera input: {cameraInput != null}");
        //        System.Diagnostics.Debug.WriteLine($"Video output: {videoOutput != null}");
        //        System.Diagnostics.Debug.WriteLine($"Preview layer: {previewLayer != null}");
        //        System.Diagnostics.Debug.WriteLine($"PreviewView set: {isPreviewSet}");
        //        System.Diagnostics.Debug.WriteLine($"Local PreviewView: {localPreviewView != null}");
        //        System.Diagnostics.Debug.WriteLine($"Is disposed: {isDisposed}");
        //        System.Diagnostics.Debug.WriteLine($"Is recording: {isRecording}");
        //        System.Diagnostics.Debug.WriteLine($"Current status: {currentStatus}");
        //        System.Diagnostics.Debug.WriteLine($"Video queue: {videoQueue != null}");
        //        System.Diagnostics.Debug.WriteLine("=== END iOS DEBUG STATE ===");
        //    }

        //    public async void SetPreviewView(UIView previewView)
        //    {
        //        if (isDisposed) return;

        //        await previewSemaphore.WaitAsync();
        //        try
        //        {
        //            lock (previewLock)
        //            {
        //                localPreviewView = previewView;
        //                isPreviewSet = previewView != null;
        //                System.Diagnostics.Debug.WriteLine($"📺 iOS PreviewView set: {isPreviewSet}");
        //            }

        //            if (isPreviewSet && previewLayer != null)
        //            {
        //                await ReconnectPreviewAsync();
        //            }
        //        }
        //        finally
        //        {
        //            previewSemaphore.Release();
        //        }
        //    }

        //    private async Task ReconnectPreviewAsync()
        //    {
        //        try
        //        {
        //            await MainThread.InvokeOnMainThreadAsync(() =>
        //            {
        //                if (isDisposed) return;

        //                lock (previewLock)
        //                {
        //                    if (localPreviewView != null && previewLayer != null && isPreviewSet && !isDisposed)
        //                    {
        //                        // Remove from old superlayer
        //                        previewLayer.RemoveFromSuperLayer();

        //                        // Add to new view
        //                        previewLayer.Frame = localPreviewView.Bounds;
        //                        localPreviewView.Layer.AddSublayer(previewLayer);

        //                        System.Diagnostics.Debug.WriteLine("✅ iOS Preview reconnected successfully");
        //                    }
        //                }
        //            });
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Preview reconnection error: {ex.Message}");
        //        }
        //    }

        //    public async void StartRecording(int index = 0)
        //    {
        //        if (isDisposed) return;

        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🚀 Starting iOS video recording...");

        //            lock (bufferLock)
        //            {
        //                ImgBuffer.Clear();
        //            }

        //            isDisposed = false;
        //            isRecording = false; // Will be set to true after camera initialization

        //            // Request camera permission
        //            var cameraPermission = await RequestCameraPermissionAsync();
        //            if (!cameraPermission)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ iOS Camera permission denied");
        //                return;
        //            }

        //            await InitializeCameraAsync(index);
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS StartRecording error: {ex.Message}");
        //        }
        //    }

        //    private async Task<bool> RequestCameraPermissionAsync()
        //    {
        //        try
        //        {
        //            var status = AVCaptureDevice.GetAuthorizationStatus(AVAuthorizationMediaType.Video);
        //            if (status == AVAuthorizationStatus.Authorized)
        //                return true;

        //            if (status == AVAuthorizationStatus.NotDetermined)
        //            {
        //                var tcs = new TaskCompletionSource<bool>();
        //                AVCaptureDevice.RequestAccessForMediaType(AVAuthorizationMediaType.Video, (granted) =>
        //                {
        //                    tcs.SetResult(granted);
        //                });
        //                return await tcs.Task;
        //            }

        //            return false;
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Permission error: {ex.Message}");
        //            return false;
        //        }
        //    }

        //    private async Task InitializeCameraAsync(int cameraIndex = 0)
        //    {
        //        try
        //        {
        //            if (isDisposed) return;

        //            System.Diagnostics.Debug.WriteLine("🔄 Initializing iOS camera...");

        //            // 🔧 ADDED: Wait for preview view like Android
        //            await WaitForPreviewViewAsync();

        //            await MainThread.InvokeOnMainThreadAsync(() =>
        //            {
        //                if (!isDisposed)
        //                {
        //                    SetupCameraSession(cameraIndex);
        //                }
        //            });
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Camera initialization error: {ex.Message}");
        //        }
        //    }

        //    // 🔧 ADDED: Wait for preview view like Android
        //    private async Task WaitForPreviewViewAsync()
        //    {
        //        var timeout = DateTime.UtcNow.AddSeconds(10);
        //        while (!isPreviewSet && DateTime.UtcNow < timeout)
        //        {
        //            System.Diagnostics.Debug.WriteLine("⏳ Waiting for iOS PreviewView...");
        //            await Task.Delay(200);
        //        }

        //        if (!isPreviewSet)
        //        {
        //            System.Diagnostics.Debug.WriteLine("⚠️ iOS PreviewView not ready after timeout - continuing anyway");
        //        }
        //        else
        //        {
        //            System.Diagnostics.Debug.WriteLine("✅ iOS PreviewView is ready");
        //        }
        //    }

        //    private void SetupCameraSession(int cameraIndex)
        //    {
        //        try
        //        {
        //            if (isDisposed) return;

        //            System.Diagnostics.Debug.WriteLine("🔧 Setting up iOS camera session...");

        //            // Cleanup existing session
        //            CleanupCameraSession();

        //            // Create new session
        //            captureSession = new AVCaptureSession();
        //            captureSession.SessionPreset = AVCaptureSession.Preset640x480;

        //            // Get camera device
        //            var devices = AVCaptureDevice.DevicesWithMediaType("video");
        //            if (devices.Length == 0)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ No iOS camera devices found");
        //                return;
        //            }

        //            // Select camera (front by default, back if index > 0)
        //            currentCamera = null;
        //            foreach (var device in devices)
        //            {
        //                if (cameraIndex == 0 && device.Position == AVCaptureDevicePosition.Front)
        //                {
        //                    currentCamera = device;
        //                    break;
        //                }
        //                else if (cameraIndex > 0 && device.Position == AVCaptureDevicePosition.Back)
        //                {
        //                    currentCamera = device;
        //                    break;
        //                }
        //            }

        //            if (currentCamera == null)
        //                currentCamera = devices[0]; // Fallback to first available

        //            System.Diagnostics.Debug.WriteLine($"📷 Selected camera: {currentCamera.Position}");

        //            // Create input
        //            var error = new NSError();
        //            cameraInput = new AVCaptureDeviceInput(currentCamera, out error);
        //            if (error != null)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ iOS Camera input error: {error.LocalizedDescription}");
        //                return;
        //            }

        //            if (captureSession.CanAddInput(cameraInput))
        //            {
        //                captureSession.AddInput(cameraInput);
        //            }

        //            // Create output
        //            videoOutput = new AVCaptureVideoDataOutput();
        //            videoOutput.AlwaysDiscardsLateVideoFrames = true;

        //            // Set video settings
        //            var videoSettings = new NSMutableDictionary();
        //            videoSettings[CVPixelBuffer.PixelFormatTypeKey] = new NSNumber((int)CVPixelFormatType.CV32BGRA);
        //            videoOutput.WeakVideoSettings = videoSettings;

        //            // Create output delegate with frame limiting
        //            outputDelegate = new VideoDataOutputDelegate(OnVideoFrameCaptured, FRAME_INTERVAL_MS);
        //            videoOutput.SetSampleBufferDelegate(outputDelegate, videoQueue);

        //            if (captureSession.CanAddOutput(videoOutput))
        //            {
        //                captureSession.AddOutput(videoOutput);
        //            }

        //            // Create preview layer
        //            previewLayer = new AVCaptureVideoPreviewLayer(captureSession);
        //            previewLayer.VideoGravity = AVLayerVideoGravity.ResizeAspectFill;

        //            // Connect preview if view is available
        //            lock (previewLock)
        //            {
        //                if (localPreviewView != null && isPreviewSet)
        //                {
        //                    previewLayer.Frame = localPreviewView.Bounds;
        //                    localPreviewView.Layer.AddSublayer(previewLayer);
        //                    System.Diagnostics.Debug.WriteLine("✅ iOS Preview layer connected");
        //                }
        //            }

        //            // Start session
        //            captureSession.StartRunning();
        //            isRecording = true;
        //            currentStatus = StatusR.onRecord;

        //            System.Diagnostics.Debug.WriteLine("✅ iOS Camera session started successfully");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Camera setup error: {ex.Message}");
        //            isRecording = false;
        //            currentStatus = StatusR.ready;
        //        }
        //    }

        //    private void OnVideoFrameCaptured(CMSampleBuffer sampleBuffer)
        //    {
        //        if (isDisposed || sampleBuffer == null || !isRecording) return;

        //        try
        //        {
        //            using (var imageBuffer = sampleBuffer.GetImageBuffer())
        //            {
        //                if (imageBuffer is CVPixelBuffer pixelBuffer)
        //                {
        //                    var jpegData = ConvertPixelBufferToJpeg(pixelBuffer);
        //                    if (jpegData != null && jpegData.Length > 0)
        //                    {
        //                        ProcessLocalFrame(jpegData);
        //                    }
        //                }
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Frame capture error: {ex.Message}");
        //        }
        //        finally
        //        {
        //            sampleBuffer?.Dispose();
        //        }
        //    }

        //    private byte[] ConvertPixelBufferToJpeg(CVPixelBuffer pixelBuffer)
        //    {
        //        try
        //        {
        //            pixelBuffer.Lock(CVPixelBufferLock.ReadOnly);

        //            var width = (int)pixelBuffer.Width;
        //            var height = (int)pixelBuffer.Height;

        //            using (var context = new CGBitmapContext(
        //                pixelBuffer.BaseAddress,
        //                width,
        //                height,
        //                8,
        //                pixelBuffer.BytesPerRow,
        //                CGColorSpace.CreateDeviceRGB(),
        //                CGImageAlphaInfo.NoneSkipFirst))
        //            {
        //                if (context?.ToImage() is CGImage cgImage)
        //                {
        //                    var uiImage = new UIImage(cgImage);
        //                    var jpegData = uiImage.AsJPEG(0.75f); // 75% quality for performance
        //                    return jpegData?.ToArray();
        //                }
        //            }

        //            return null;
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS JPEG conversion error: {ex.Message}");
        //            return null;
        //        }
        //        finally
        //        {
        //            pixelBuffer.Unlock(CVPixelBufferLock.ReadOnly);
        //        }
        //    }

        //    private void ProcessLocalFrame(byte[] jpegData)
        //    {
        //        if (isDisposed || jpegData == null || jpegData.Length == 0 || !isRecording) return;

        //        try
        //        {
        //            // 🔧 ADDED: Timestamp embedding like Android
        //            long timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        //            byte[] tsBytes = BitConverter.GetBytes(timestamp);

        //            byte[] frameWithHeader = new byte[tsBytes.Length + jpegData.Length];
        //            Buffer.BlockCopy(tsBytes, 0, frameWithHeader, 0, tsBytes.Length);
        //            Buffer.BlockCopy(jpegData, 0, frameWithHeader, tsBytes.Length, jpegData.Length);

        //            lock (frameLock)
        //            {
        //                lastSentFrame = jpegData;
        //                lastSentFrameId++;
        //            }

        //            // Add to buffer with timestamp
        //            lock (bufferLock)
        //            {
        //                if (isRecording)
        //                {
        //                    ImgBuffer.Add(frameWithHeader);
        //                }
        //            }

        //            // Callback with original JPEG data (without timestamp)
        //            OnFrameSent?.Invoke(jpegData);
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Frame processing error: {ex.Message}");
        //        }
        //    }

        //    public async Task SwitchCameraAsync(int _)
        //    {
        //        if (isDisposed) return;

        //        try
        //        {
        //            await previewSemaphore.WaitAsync();

        //            await MainThread.InvokeOnMainThreadAsync(() =>
        //            {
        //                try
        //                {
        //                    if (currentCamera != null)
        //                    {
        //                        // Determine new camera position
        //                        var newPosition = currentCamera.Position == AVCaptureDevicePosition.Front
        //                            ? AVCaptureDevicePosition.Back
        //                            : AVCaptureDevicePosition.Front;

        //                        // Find new camera
        //                        var devices = AVCaptureDevice.DevicesWithMediaType("video");
        //                        AVCaptureDevice newCamera = null;

        //                        foreach (var device in devices)
        //                        {
        //                            if (device.Position == newPosition)
        //                            {
        //                                newCamera = device;
        //                                break;
        //                            }
        //                        }

        //                        if (newCamera != null && captureSession != null)
        //                        {
        //                            captureSession.BeginConfiguration();

        //                            // Remove old input
        //                            if (cameraInput != null)
        //                            {
        //                                captureSession.RemoveInput(cameraInput);
        //                                cameraInput.Dispose();
        //                            }

        //                            // Add new input
        //                            var error = new NSError();
        //                            cameraInput = new AVCaptureDeviceInput(newCamera, out error);
        //                            if (error == null && captureSession.CanAddInput(cameraInput))
        //                            {
        //                                captureSession.AddInput(cameraInput);
        //                                currentCamera = newCamera;
        //                            }

        //                            captureSession.CommitConfiguration();
        //                            System.Diagnostics.Debug.WriteLine("✅ iOS Camera switched");
        //                        }
        //                    }
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS Camera switch error: {ex.Message}");
        //                }
        //            });
        //        }
        //        finally
        //        {
        //            previewSemaphore.Release();
        //        }
        //    }

        //    // 🔧 UPDATED: Simple playback method like Android
        //    public void StartPlayback(List<byte[]> receivedJpegList)
        //    {
        //        try
        //        {
        //            StopPlayback();

        //            if (receivedJpegList?.Count == 0)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ No frames to play");
        //                return;
        //            }

        //            lock (bufferLock)
        //            {
        //                ImgBuffer = new List<byte[]>(receivedJpegList);
        //                isPlaybackActive = true;
        //            }

        //            playbackCancellation = new CancellationTokenSource();

        //            System.Diagnostics.Debug.WriteLine($"▶️ Starting iOS synchronized playback of {receivedJpegList.Count} frames");

        //            // 🔧 Start master sync coordinator like Android
        //            SharedCoordinator.Start();

        //            // 🔧 Start synchronized playback
        //            _ = Task.Run(() => SynchronizedPlaybackLoop(playbackCancellation.Token));
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS StartPlayback error: {ex.Message}");
        //            isPlaybackActive = false;
        //        }
        //    }

        //    // 🔧 ADDED: Synchronized playback loop matching Android
        //    private async Task SynchronizedPlaybackLoop(CancellationToken cancellationToken)
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🎬 iOS synchronized playback loop started");

        //            int currentFrame = 0;
        //            var tempBuffer = new List<byte[]>(ImgBuffer);
        //            long playbackStartTime = SharedCoordinator.ElapsedMs;

        //            while (isPlaybackActive && currentFrame < tempBuffer.Count && !cancellationToken.IsCancellationRequested)
        //            {
        //                try
        //                {
        //                    byte[] frameData = tempBuffer[currentFrame];
        //                    if (frameData?.Length <= 8) break;

        //                    // Extract timestamp and JPEG data
        //                    long frameTimestamp = BitConverter.ToInt64(frameData, 0);
        //                    byte[] jpegData = new byte[frameData.Length - 8];
        //                    Buffer.BlockCopy(frameData, 8, jpegData, 0, jpegData.Length);

        //                    // 🔧 TIMING: Wait for correct playback time
        //                    long expectedPlaybackTime = frameTimestamp - (tempBuffer.Count > 0 ? BitConverter.ToInt64(tempBuffer[0], 0) : frameTimestamp);
        //                    long actualPlaybackTime = SharedCoordinator.ElapsedMs - playbackStartTime;
        //                    long delay = expectedPlaybackTime - actualPlaybackTime;

        //                    if (delay > 0 && delay < 1000) // Reasonable delay
        //                    {
        //                        await Task.Delay((int)delay, cancellationToken);
        //                    }

        //                    // Display frame
        //                    if (isPlaybackActive && !cancellationToken.IsCancellationRequested)
        //                    {
        //                        if (currentCamera.Position == AVCaptureDevicePosition.Back)
        //                        {
        //                            var flippedData = FlipReceivedFrame(jpegData);
        //                            OnFrameReceived?.Invoke(flippedData);
        //                        }
        //                        else
        //                            OnFrameReceived?.Invoke(jpegData);
        //                    }

        //                    currentFrame++;
        //                }
        //                catch (OperationCanceledException)
        //                {
        //                    break;
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS frame playback error: {ex.Message}");
        //                    break;
        //                }
        //            }

        //            System.Diagnostics.Debug.WriteLine("✅ iOS synchronized playback completed");
        //        }
        //        catch (OperationCanceledException)
        //        {
        //            System.Diagnostics.Debug.WriteLine("⏹️ iOS playback cancelled");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS playback loop error: {ex.Message}");
        //        }
        //        finally
        //        {
        //            isPlaybackActive = false;
        //            SharedCoordinator.Stop();
        //            System.Diagnostics.Debug.WriteLine("🧹 iOS playback cleanup completed");
        //        }
        //    }

        //    private byte[] FlipReceivedFrame(byte[] jpegData)
        //    {
        //        try
        //        {
        //            if (jpegData == null || jpegData.Length == 0)
        //                return null;

        //            // Convert byte array to NSData
        //            using var data = NSData.FromArray(jpegData);

        //            // Create UIImage from JPEG data
        //            using var originalImage = UIImage.LoadFromData(data);
        //            if (originalImage == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("Failed to create UIImage from JPEG data");
        //                return null;
        //            }

        //            // Create flipped image using Core Graphics
        //            using var flippedImage = FlipImageHorizontally(originalImage);
        //            if (flippedImage == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("Failed to flip image");
        //                return null;
        //            }

        //            // Convert back to JPEG data
        //            using var flippedData = flippedImage.AsJPEG(0.75f);
        //            return flippedData?.ToArray();
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"iOS frame flipping error: {ex.Message}");
        //            return null;
        //        }
        //    }

        //    // Core Graphics horizontal flip implementation
        //    private UIImage FlipImageHorizontally(UIImage originalImage)
        //    {
        //        try
        //        {
        //            var size = originalImage.Size;

        //            // Create graphics context
        //            UIGraphics.BeginImageContextWithOptions(size, false, originalImage.CurrentScale);
        //            var context = UIGraphics.GetCurrentContext();

        //            if (context == null)
        //            {
        //                UIGraphics.EndImageContext();
        //                return null;
        //            }

        //            // Apply horizontal flip transformation
        //            context.TranslateCTM(size.Width, 0);
        //            context.ScaleCTM(-1, 1);

        //            // Draw the flipped image
        //            originalImage.Draw(new CoreGraphics.CGRect(0, 0, size.Width, size.Height));

        //            // Get the flipped image
        //            var flippedImage = UIGraphics.GetImageFromCurrentImageContext();
        //            UIGraphics.EndImageContext();

        //            return flippedImage;
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"Image flip error: {ex.Message}");
        //            UIGraphics.EndImageContext(); // Ensure cleanup
        //            return null;
        //        }
        //    }
        //    // 🔧 ADDED: Stop playback method matching Android
        //    public void StopPlayback()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("⏹️ Stopping iOS video playback...");

        //            playbackCancellation?.Cancel();
        //            isPlaybackActive = false;

        //            SharedCoordinator.Stop();

        //            playbackCancellation?.Dispose();
        //            playbackCancellation = null;

        //            System.Diagnostics.Debug.WriteLine("✅ iOS video playback stopped");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS StopPlayback error: {ex.Message}");
        //        }
        //    }

        //    public List<byte[]> StopRecording()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🛑 Stopping iOS video recording...");

        //            isDisposed = true;
        //            isRecording = false;
        //            currentStatus = StatusR.RecordStopped;

        //            Task.Run(async () =>
        //            {
        //                try
        //                {
        //                    await MainThread.InvokeOnMainThreadAsync(() =>
        //                    {
        //                        CleanupCameraSession();
        //                    });

        //                    CleanupResources();
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS Async cleanup error: {ex.Message}");
        //                }
        //            });

        //            lock (previewLock)
        //            {
        //                isPreviewSet = false;
        //                localPreviewView = null;
        //            }

        //            lock (bufferLock)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"✅ iOS video recording stopped - {ImgBuffer.Count} frames");
        //                return new List<byte[]>(ImgBuffer);
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Stop error: {ex.Message}");
        //            return new List<byte[]>();
        //        }
        //    }

        //    private void CleanupCameraSession()
        //    {
        //        try
        //        {
        //            if (captureSession != null)
        //            {
        //                if (captureSession.Running)
        //                    captureSession.StopRunning();

        //                captureSession.Dispose();
        //                captureSession = null;
        //            }

        //            previewLayer?.RemoveFromSuperLayer();
        //            previewLayer?.Dispose();
        //            previewLayer = null;

        //            cameraInput?.Dispose();
        //            cameraInput = null;

        //            videoOutput?.Dispose();
        //            videoOutput = null;

        //            outputDelegate?.Dispose();
        //            outputDelegate = null;

        //            currentCamera = null;
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Camera cleanup error: {ex.Message}");
        //        }
        //    }

        //    private void CleanupResources()
        //    {
        //        try
        //        {
        //            lock (frameLock)
        //            {
        //                lastSentFrame = null;
        //            }

        //            videoQueue?.Dispose();
        //            videoQueue = null;
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Cleanup error: {ex.Message}");
        //        }
        //    }

        //    // 🔧 ADDED: File operations matching Android
        //    public async Task<bool> SaveRecordingToFile(string filePath)
        //    {
        //        try
        //        {
        //            lock (bufferLock)
        //            {
        //                if (ImgBuffer.Count == 0)
        //                {
        //                    System.Diagnostics.Debug.WriteLine("❌ No frames to save");
        //                    return false;
        //                }

        //                System.Diagnostics.Debug.WriteLine($"💾 Saving {ImgBuffer.Count} frames to {filePath}");

        //                using var fileStream = new FileStream(filePath, FileMode.Create);
        //                using var writer = new BinaryWriter(fileStream);

        //                writer.Write(ImgBuffer.Count);

        //                foreach (var frame in ImgBuffer)
        //                {
        //                    writer.Write(frame.Length);
        //                    writer.Write(frame);
        //                }

        //                System.Diagnostics.Debug.WriteLine("✅ iOS recording saved successfully");
        //                return true;
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS SaveRecordingToFile error: {ex.Message}");
        //            return false;
        //        }
        //    }

        //    public async Task<bool> LoadRecordingFromFile(string filePath)
        //    {
        //        try
        //        {
        //            if (!File.Exists(filePath))
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ File not found: {filePath}");
        //                return false;
        //            }

        //            lock (bufferLock)
        //            {
        //                ImgBuffer.Clear();

        //                using var fileStream = new FileStream(filePath, FileMode.Open);
        //                using var reader = new BinaryReader(fileStream);

        //                int frameCount = reader.ReadInt32();
        //                System.Diagnostics.Debug.WriteLine($"📁 Loading {frameCount} frames from {filePath}");

        //                for (int i = 0; i < frameCount; i++)
        //                {
        //                    int frameLength = reader.ReadInt32();
        //                    byte[] frameData = reader.ReadBytes(frameLength);
        //                    ImgBuffer.Add(frameData);
        //                }

        //                System.Diagnostics.Debug.WriteLine($"✅ {ImgBuffer.Count} frames loaded successfully");
        //                return true;
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS LoadRecordingFromFile error: {ex.Message}");
        //            return false;
        //        }
        //    }
        //}

        //// Video data output delegate - Updated with frame limiting
        //internal class VideoDataOutputDelegate : AVCaptureVideoDataOutputSampleBufferDelegate
        //{
        //    private readonly Action<CMSampleBuffer> _onFrameCaptured;
        //    private long lastFrameTime = 0;
        //    private readonly long FRAME_INTERVAL_MS;

        //    public VideoDataOutputDelegate(Action<CMSampleBuffer> onFrameCaptured, long frameIntervalMs = 100)
        //    {
        //        _onFrameCaptured = onFrameCaptured;
        //        FRAME_INTERVAL_MS = frameIntervalMs;
        //    }

        //    public override void DidOutputSampleBuffer(AVCaptureOutput captureOutput, CMSampleBuffer sampleBuffer, AVCaptureConnection connection)
        //    {
        //        long currentTime = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        //        if (currentTime - lastFrameTime < FRAME_INTERVAL_MS)
        //        {
        //            return;
        //        }

        //        lastFrameTime = currentTime;
        //        _onFrameCaptured?.Invoke(sampleBuffer);
        //    }
        //}

        //// iOS Audio Record Implementation - Updated to match Android flow
        //public class Audio : IAudioRecord
        //{
        //    public StatusR currentStatus;
        //    public GroovyCodecs.G729.G729Encoder encoder;
        //    public GroovyCodecs.G729.G729Decoder decoder;
        //    public string TIp = "";
        //    public Task? _RecordingTask;

        //    // 🔧 OPTIMIZED: Better audio parameters matching Android
        //    public int samplingRate = 16000; // Higher quality like Android
        //    public int channels = 1;
        //    public int depth;

        //    public AVAudioEngine? audioEngine;
        //    public AVAudioInputNode? inputNode;
        //    public Plugin.Maui.Audio.IAudioPlayer audioPlayer;
        //    private AVAudioPlayerNode playerNode;
        //    private AVAudioMixerNode mixerNode;

        //    // 🔧 ADDED: Threading control matching Android
        //    private volatile bool isRecordingActive = false;
        //    private volatile bool isPlaybackActive = false;
        //    private volatile bool shouldStopPlayback = false;
        //    private readonly object deviceLock = new object();
        //    private bool isAudioEngineInitialized = false;
        //    private bool isSimulator = false;

        //    // 🔧 ADDED: Buffer management like Android
        //    public List<byte[]> audBuffer;
        //    private readonly object bufferLock = new object();

        //    // 🔧 ADDED: Playback timing like Android
        //    private Stopwatch localPlaybackTimer;
        //    private long totalAudioDurationMs = 0;
        //    private System.Threading.Thread playbackThread;

        //    // 🔧 ADDED: Properties matching Android
        //    public bool IsPlaying => isPlaybackActive && playerNode != null;
        //    public long PlaybackTimeMs => localPlaybackTimer?.ElapsedMilliseconds ?? 0;
        //    public long TotalDurationMs => totalAudioDurationMs;

        //    public Audio()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🏗️ iOS Audio constructor starting...");

        //            // Check if running on simulator first
        //            isSimulator = UIDevice.CurrentDevice.Model.Contains("Simulator");
        //            if (isSimulator)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ Running on iOS Simulator - Audio functionality will be limited");
        //            }

        //            samplingRate = 16000; // Match Android
        //            encoder = new GroovyCodecs.G729.G729Encoder();
        //            decoder = new GroovyCodecs.G729.G729Decoder();
        //            audBuffer = new List<byte[]>();

        //            System.Diagnostics.Debug.WriteLine("✅ iOS Audio properties initialized");

        //            // Don't initialize audio engine in constructor for better stability
        //            System.Diagnostics.Debug.WriteLine("✅ iOS Audio constructor completed successfully");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ CRITICAL: iOS Audio constructor failed: {ex.Message}");
        //            System.Diagnostics.Debug.WriteLine($"❌ Stack trace: {ex.StackTrace}");
        //            // Don't rethrow - let the app continue but mark as not initialized
        //            isAudioEngineInitialized = false;
        //        }
        //    }

        //    private async Task<bool> InitializeAudioEngineAsync()
        //    {
        //        if (isAudioEngineInitialized)
        //        {
        //            System.Diagnostics.Debug.WriteLine("✅ Audio engine already initialized");
        //            return true;
        //        }

        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🔧 Initializing iOS Audio Engine...");

        //            // For simulator, return true but don't actually initialize
        //            if (isSimulator)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ Simulator detected - skipping audio engine initialization");
        //                isAudioEngineInitialized = true;
        //                return true;
        //            }

        //            // Initialize audio session first with better error handling
        //            var audioSession = AVAudioSession.SharedInstance();

        //            // Set category with more specific options
        //            var categoryError = audioSession.SetCategory(
        //                AVAudioSessionCategory.PlayAndRecord,
        //                AVAudioSessionCategoryOptions.AllowBluetooth |
        //                AVAudioSessionCategoryOptions.DefaultToSpeaker |
        //                AVAudioSessionCategoryOptions.MixWithOthers
        //            );

        //            if (categoryError != null)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ Audio session category error: {categoryError.LocalizedDescription}");
        //                return false;
        //            }

        //            // Set preferred sample rate and buffer duration
        //            try
        //            {
        //                audioSession.SetPreferredSampleRate(samplingRate, out var sampleRateError);
        //                if (sampleRateError != null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"⚠️ Sample rate warning: {sampleRateError.LocalizedDescription}");
        //                }

        //                audioSession.SetPreferredIOBufferDuration(0.02, out var bufferError); // 20ms buffer
        //                if (bufferError != null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"⚠️ Buffer duration warning: {bufferError.LocalizedDescription}");
        //                }
        //            }
        //            catch (Exception configEx)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"⚠️ Audio session configuration warning: {configEx.Message}");
        //                // Continue - these are not critical
        //            }

        //            // Create audio engine with error handling
        //            try
        //            {
        //                audioEngine = new AVAudioEngine();
        //                if (audioEngine == null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine("❌ Failed to create AVAudioEngine");
        //                    return false;
        //                }

        //                // Get nodes with null checks
        //                inputNode = audioEngine.InputNode;
        //                mixerNode = audioEngine.MainMixerNode;

        //                if (inputNode == null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine("❌ Failed to get input node");
        //                    return false;
        //                }

        //                if (mixerNode == null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine("❌ Failed to get mixer node");
        //                    return false;
        //                }

        //                // Create player node
        //                playerNode = new AVAudioPlayerNode();
        //                if (playerNode == null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine("❌ Failed to create AVAudioPlayerNode");
        //                    return false;
        //                }

        //                // Attach and connect nodes with error handling
        //                try
        //                {
        //                    audioEngine.AttachNode(playerNode);

        //                    // Get the format for connection - use a safe format
        //                    var outputFormat = mixerNode.GetBusOutputFormat(0);
        //                    if (outputFormat == null)
        //                    {
        //                        // Fallback to a standard format
        //                        outputFormat = new AVAudioFormat(samplingRate, 1); // 16kHz mono like Android
        //                    }

        //                    audioEngine.Connect(playerNode, mixerNode, outputFormat);

        //                    System.Diagnostics.Debug.WriteLine("✅ Audio nodes connected successfully");
        //                }
        //                catch (Exception connectionEx)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ Node connection error: {connectionEx.Message}");
        //                    return false;
        //                }

        //                isAudioEngineInitialized = true;
        //                System.Diagnostics.Debug.WriteLine("✅ iOS Audio Engine initialized successfully");
        //                return true;
        //            }
        //            catch (Exception engineEx)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ Audio engine creation error: {engineEx.Message}");
        //                return false;
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ Audio engine initialization error: {ex.Message}");
        //            System.Diagnostics.Debug.WriteLine($"❌ Stack trace: {ex.StackTrace}");

        //            // Cleanup on failure
        //            await CleanupAudioEngineAsync();
        //            isAudioEngineInitialized = false;
        //            return false;
        //        }
        //    }

        //    private async Task CleanupAudioEngineAsync()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🧹 Cleaning up iOS Audio Engine...");

        //            isRecordingActive = false;
        //            isPlaybackActive = false;

        //            // Run cleanup on background thread to avoid blocking
        //            await Task.Run(() =>
        //            {
        //                try
        //                {
        //                    if (inputNode != null)
        //                    {
        //                        try { inputNode.RemoveTapOnBus(0); } catch { }
        //                        inputNode = null;
        //                    }

        //                    if (playerNode != null)
        //                    {
        //                        try { playerNode.Stop(); } catch { }
        //                        try { audioEngine?.DetachNode(playerNode); } catch { }
        //                        playerNode?.Dispose();
        //                        playerNode = null;
        //                    }

        //                    if (audioEngine != null)
        //                    {
        //                        try { audioEngine.Stop(); } catch { }
        //                        audioEngine?.Dispose();
        //                        audioEngine = null;
        //                    }

        //                    mixerNode = null;
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ Error in cleanup task: {ex.Message}");
        //                }
        //            });

        //            isAudioEngineInitialized = false;

        //            System.Diagnostics.Debug.WriteLine("✅ iOS Audio Engine cleanup completed");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ Error during audio engine cleanup: {ex.Message}");
        //        }
        //    }

        //    public async void StartRecording(bool _ = false)
        //    {
        //        try
        //        {
        //            if (currentStatus == StatusR.onRecord)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ Audio Recording is already active.");
        //                return;
        //            }

        //            // For simulator, return success immediately
        //            if (isSimulator)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ Simulator detected - returning mock success");
        //                currentStatus = StatusR.onRecord;

        //                // Initialize buffer
        //                lock (bufferLock)
        //                {
        //                    audBuffer.Clear();
        //                }

        //                return;
        //            }

        //            // Check microphone permission first
        //            var micStatus = await Permissions.CheckStatusAsync<Permissions.Microphone>();
        //            if (micStatus != PermissionStatus.Granted)
        //            {
        //                System.Diagnostics.Debug.WriteLine("🎤 Requesting microphone permission...");
        //                micStatus = await Permissions.RequestAsync<Permissions.Microphone>();
        //                if (micStatus != PermissionStatus.Granted)
        //                {
        //                    System.Diagnostics.Debug.WriteLine("❌ Microphone permission denied");
        //                    return;
        //                }
        //            }

        //            // Clear buffer
        //            lock (bufferLock)
        //            {
        //                audBuffer.Clear();
        //            }

        //            // Initialize audio engine if not already done
        //            if (!isAudioEngineInitialized)
        //            {
        //                System.Diagnostics.Debug.WriteLine("🔧 Audio engine not initialized, initializing now...");
        //                if (!await InitializeAudioEngineAsync())
        //                {
        //                    System.Diagnostics.Debug.WriteLine("❌ Failed to initialize audio engine");
        //                    return;
        //                }
        //            }

        //            currentStatus = StatusR.onRecord;
        //            isRecordingActive = true;

        //            // Configure and start audio session
        //            try
        //            {
        //                var audioSession = AVAudioSession.SharedInstance();
        //                var activationError = audioSession.SetActive(true);
        //                if (activationError != null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ Audio session activation error: {activationError.LocalizedDescription}");
        //                    return;
        //                }

        //                // Start audio engine
        //                var engineStartError = new Foundation.NSError();
        //                bool started = audioEngine.StartAndReturnError(out engineStartError);

        //                if (!started || engineStartError != null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ Audio engine failed to start: {engineStartError?.LocalizedDescription}");
        //                    return;
        //                }

        //                // Install tap on input node for recording with safer format handling
        //                var inputFormat = inputNode.GetBusOutputFormat(0);
        //                if (inputFormat == null)
        //                {
        //                    System.Diagnostics.Debug.WriteLine("❌ Failed to get input format");
        //                    return;
        //                }

        //                System.Diagnostics.Debug.WriteLine($"🎤 Input format: {inputFormat.SampleRate}Hz, {inputFormat.ChannelCount} channels");

        //                // 🔧 OPTIMIZED: Larger buffer size like Android
        //                uint bufferSize = 8192; // Larger buffer for stability

        //                inputNode.InstallTapOnBus(0, bufferSize, inputFormat, (buffer, time) =>
        //                {
        //                    if (isRecordingActive && currentStatus == StatusR.onRecord)
        //                    {
        //                        try
        //                        {
        //                            ProcessAudioBuffer(buffer);
        //                        }
        //                        catch (Exception bufferEx)
        //                        {
        //                            System.Diagnostics.Debug.WriteLine($"❌ Buffer processing error: {bufferEx.Message}");
        //                        }
        //                    }
        //                });

        //                // Start player node
        //                if (playerNode != null)
        //                {
        //                    playerNode.Play();
        //                }

        //                System.Diagnostics.Debug.WriteLine("🎤 iOS audio recording started successfully.");
        //                return;
        //            }
        //            catch (Exception audioEx)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ Audio setup error: {audioEx.Message}");
        //                currentStatus = StatusR.RecordStopped;
        //                isRecordingActive = false;
        //                return;
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS audio start error: {ex.Message}");
        //            System.Diagnostics.Debug.WriteLine($"❌ Stack trace: {ex.StackTrace}");

        //            currentStatus = StatusR.RecordStopped;
        //            isRecordingActive = false;

        //            return;
        //        }
        //    }

        //    private void ProcessAudioBuffer(AVAudioPcmBuffer buffer)
        //    {
        //        try
        //        {
        //            if (buffer?.FloatChannelData == IntPtr.Zero || buffer.FrameLength == 0)
        //            {
        //                return;
        //            }

        //            // Convert float samples to PCM16 with safer memory handling
        //            var frameLength = (int)buffer.FrameLength;
        //            var pcmData = new byte[frameLength * 2]; // 16-bit = 2 bytes per sample

        //            // Get pointer to float data with bounds checking
        //            unsafe
        //            {
        //                float* samples = (float*)buffer.FloatChannelData.ToPointer();
        //                if (samples == null) return;

        //                for (int i = 0; i < frameLength; i++)
        //                {
        //                    // Clamp the float value to prevent overflow
        //                    float clampedSample = Math.Max(-1.0f, Math.Min(1.0f, samples[i]));
        //                    short pcmValue = (short)(clampedSample * short.MaxValue);

        //                    pcmData[i * 2] = (byte)(pcmValue & 0xFF);
        //                    pcmData[i * 2 + 1] = (byte)((pcmValue >> 8) & 0xFF);
        //                }
        //            }

        //            // Store in buffer like Android
        //            lock (bufferLock)
        //            {
        //                if (currentStatus == StatusR.onRecord && isRecordingActive)
        //                {
        //                    audBuffer.Add(pcmData);
        //                }
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ ProcessAudioBuffer error: {ex.Message}");
        //        }
        //    }

        //    // 🔧 ADDED: Playback with List<byte[]> like Android
        //    public void StartPlayback(List<byte[]> audioBufferList)
        //    {
        //        if (audioBufferList == null || audioBufferList.Count == 0)
        //        {
        //            System.Diagnostics.Debug.WriteLine("⚠️ No audio data for playback");
        //            return;
        //        }

        //        try
        //        {
        //            StopPlayback();

        //            // 🔧 OPTIMIZED: Efficient buffer concatenation like Android
        //            byte[] flattenedBuffer = ConcatenateAudioBuffers(audioBufferList);
        //            totalAudioDurationMs = CalculateAudioDuration(flattenedBuffer);

        //            System.Diagnostics.Debug.WriteLine($"🔊 Starting iOS audio playback - {totalAudioDurationMs}ms");

        //            // For simulator, just log and return
        //            if (isSimulator)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ Simulator detected - skipping audio playback");
        //                return;
        //            }

        //            if (!isAudioEngineInitialized || playerNode == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ Audio engine not initialized, skipping playback");
        //                return;
        //            }

        //            isPlaybackActive = true;
        //            shouldStopPlayback = false;
        //            currentStatus = StatusR.isPlaying;

        //            // 🔧 ADDED: Local timing like Android
        //            localPlaybackTimer = Stopwatch.StartNew();

        //            // 🔧 ADDED: Thread-based playback like Android
        //            playbackThread = new System.Threading.Thread(() => PlaybackLoop(flattenedBuffer))
        //            {
        //                Priority = ThreadPriority.AboveNormal,
        //                IsBackground = true,
        //                Name = "iOSAudioPlaybackThread"
        //            };
        //            playbackThread.Start();

        //            System.Diagnostics.Debug.WriteLine($"▶️ iOS audio playback started");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS audio playback error: {ex.Message}");
        //            StopPlayback();
        //        }
        //    }

        //    // 🔧 ADDED: Playback loop like Android
        //    private void PlaybackLoop(byte[] buffer)
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🔊 iOS playback loop started");

        //            const int chunkSize = 8192;
        //            int position = 0;

        //            while (!shouldStopPlayback && isPlaybackActive && position < buffer.Length)
        //            {
        //                try
        //                {
        //                    int remainingBytes = buffer.Length - position;
        //                    int bytesToPlay = Math.Min(chunkSize, remainingBytes);

        //                    if (bytesToPlay > 0)
        //                    {
        //                        // Convert PCM16 to AVAudioPcmBuffer and play
        //                        PlayChunk(buffer, position, bytesToPlay);
        //                        position += bytesToPlay;
        //                    }

        //                    System.Threading.Thread.Sleep(20); // Stable timing like Android
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ Playback chunk error: {ex.Message}");
        //                    break;
        //                }
        //            }

        //            System.Diagnostics.Debug.WriteLine("✅ iOS audio playback completed");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS playback loop error: {ex.Message}");
        //        }
        //        finally
        //        {
        //            isPlaybackActive = false;
        //            localPlaybackTimer?.Stop();
        //            currentStatus = StatusR.playingStopped;
        //        }
        //    }

        //    private void PlayChunk(byte[] buffer, int offset, int length)
        //    {
        //        try
        //        {
        //            if (playerNode == null || !isPlaybackActive) return;

        //            var frameCount = length / 2; // 16-bit samples
        //            var format = new AVAudioFormat(samplingRate, 1); // Match our recording format
        //            if (format == null) return;

        //            var audioBuffer = new AVAudioPcmBuffer(format, (uint)frameCount);
        //            if (audioBuffer?.FloatChannelData == IntPtr.Zero)
        //            {
        //                audioBuffer?.Dispose();
        //                return;
        //            }

        //            try
        //            {
        //                unsafe
        //                {
        //                    float* samples = (float*)audioBuffer.FloatChannelData.ToPointer();
        //                    if (samples != null)
        //                    {
        //                        for (int i = 0; i < frameCount && (offset + i * 2 + 1) < buffer.Length; i++)
        //                        {
        //                            short pcmValue = (short)(buffer[offset + i * 2] | (buffer[offset + i * 2 + 1] << 8));
        //                            samples[i] = pcmValue / (float)short.MaxValue;
        //                        }
        //                    }
        //                }

        //                audioBuffer.FrameLength = (uint)frameCount;

        //                // Schedule buffer for playback
        //                playerNode.ScheduleBuffer(audioBuffer, () =>
        //                {
        //                    audioBuffer?.Dispose();
        //                });
        //            }
        //            catch (Exception bufferEx)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ Buffer creation error: {bufferEx.Message}");
        //                audioBuffer?.Dispose();
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ PlayChunk error: {ex.Message}");
        //        }
        //    }

        //    // 🔧 ADDED: Helper methods like Android
        //    private byte[] ConcatenateAudioBuffers(List<byte[]> buffers)
        //    {
        //        int totalLength = buffers.Sum(b => b.Length);
        //        byte[] result = new byte[totalLength];
        //        int offset = 0;

        //        foreach (var buffer in buffers)
        //        {
        //            Buffer.BlockCopy(buffer, 0, result, offset, buffer.Length);
        //            offset += buffer.Length;
        //        }

        //        return result;
        //    }

        //    private long CalculateAudioDuration(byte[] buffer)
        //    {
        //        if (buffer == null || buffer.Length == 0) return 0;
        //        int bytesPerSecond = samplingRate * channels * 2; // 16-bit
        //        return (long)((buffer.Length * 1000.0) / bytesPerSecond);
        //    }

        //    public void StartPlayback(byte[] buffer)
        //    {
        //        if (buffer != null && buffer.Length > 0)
        //        {
        //            StartPlayback(new List<byte[]> { buffer });
        //        }
        //    }

        //    // 🔧 ADDED: Stop playback like Android
        //    public void StopPlayback()
        //    {
        //        try
        //        {
        //            shouldStopPlayback = true;
        //            isPlaybackActive = false;
        //            currentStatus = StatusR.playingStopped;

        //            localPlaybackTimer?.Stop();
        //            localPlaybackTimer = null;

        //            playbackThread?.Join(2000);
        //            playbackThread = null;

        //            if (playerNode != null)
        //            {
        //                try
        //                {
        //                    playerNode.Stop();
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"⚠️ Minor error stopping player node: {ex.Message}");
        //                }
        //            }

        //            System.Diagnostics.Debug.WriteLine("✅ iOS audio playback stopped");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS audio stop error: {ex.Message}");
        //        }
        //    }

        //    public List<byte[]> StopRecording()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🛑 Stopping iOS audio recording...");

        //            if (currentStatus != StatusR.onRecord)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ No active recording to stop.");
        //                lock (bufferLock)
        //                {
        //                    return new List<byte[]>(audBuffer);
        //                }
        //            }

        //            isRecordingActive = false;
        //            currentStatus = StatusR.RecordStopped;

        //            // For simulator, just return buffer
        //            if (isSimulator)
        //            {
        //                System.Diagnostics.Debug.WriteLine("✅ Simulator audio recording stopped");
        //                lock (bufferLock)
        //                {
        //                    return new List<byte[]>(audBuffer);
        //                }
        //            }

        //            // Stop audio components in background to avoid blocking
        //            Task.Run(async () =>
        //            {
        //                try
        //                {
        //                    if (isAudioEngineInitialized)
        //                    {
        //                        try
        //                        {
        //                            inputNode?.RemoveTapOnBus(0);
        //                            playerNode?.Stop();
        //                            audioEngine?.Stop();
        //                        }
        //                        catch (Exception ex)
        //                        {
        //                            System.Diagnostics.Debug.WriteLine($"⚠️ Minor error stopping audio components: {ex.Message}");
        //                        }

        //                        // Deactivate audio session
        //                        try
        //                        {
        //                            var audioSession = AVAudioSession.SharedInstance();
        //                            audioSession.SetActive(false);
        //                        }
        //                        catch (Exception ex)
        //                        {
        //                            System.Diagnostics.Debug.WriteLine($"⚠️ Minor error deactivating audio session: {ex.Message}");
        //                        }
        //                    }

        //                    System.Diagnostics.Debug.WriteLine("🔴 iOS audio recording stopped successfully.");
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ Background stop error: {ex.Message}");
        //                }
        //            });

        //            lock (bufferLock)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"✅ iOS audio recording stopped - {audBuffer.Count} buffers");
        //                return new List<byte[]>(audBuffer);
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS audio stop error: {ex.Message}");
        //            lock (bufferLock)
        //            {
        //                return new List<byte[]>(audBuffer);
        //            }
        //        }
        //    }

        //    // Add disposal method
        //    public void Dispose()
        //    {
        //        try
        //        {
        //            StopRecording();
        //            StopPlayback();
        //            Task.Run(async () => await CleanupAudioEngineAsync());
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ Disposal error: {ex.Message}");
        //        }
        //    }
        //}
    }
}