using AVFoundation;
using CoreFoundation;
using CoreGraphics;
using CoreMedia;
using CoreVideo;
using EzzayEl7aL.Services;
using Foundation;
using Microsoft.Maui.Controls.Platform;
using Syncfusion.Maui.Toolkit.NavigationDrawer;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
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
    public class MediaCallManager
    {
        //public class Video : IVideoCall
        //{
        //    StatusC currentStatus;
        //    public Action<byte[]>? OnFrameSent;
        //    public Action<byte[]>? OnFrameReceived;
        //    public bool isDisposed;
        //    public string TIp = "";
        //    public Task? _callingTask;

        //    // iOS-specific camera properties
        //    private AVCaptureSession? captureSession;
        //    private AVCaptureDevice? currentCamera;
        //    private AVCaptureDeviceInput? cameraInput;
        //    private AVCaptureVideoDataOutput? videoOutput;
        //    private AVCaptureVideoPreviewLayer? previewLayer;
        //    private UIView? localPreviewView;
        //    private OptimizedVideoDelegate? outputDelegate;

        //    // State tracking and threading - matching Android structure
        //    private readonly object previewLock = new object();
        //    private readonly object frameLock = new object();
        //    private readonly object stateLock = new object();
        //    private bool isPreviewSet = false;
        //    private bool isCameraInitialized = false;
        //    private bool isCompletelyDisposed = false;
        //    private long lastSentFrameId = 0;
        //    private byte[] lastSentFrame;

        //    // iOS threading
        //    private DispatchQueue videoQueue;
        //    private readonly SemaphoreSlim previewSemaphore = new SemaphoreSlim(1, 1);

        //    public Size defaultTargetResolution => new Size(320, 240);

        //    public Video()
        //    {
        //        // Create dedicated video processing queue - single thread like Android
        //        videoQueue = new DispatchQueue("VideoProcessingQueue", false);
        //        currentStatus = StatusC.ready;
        //    }

        //    // SetPreviewView method matching Android pattern
        //    public void SetPreviewView(UIView previewView)
        //    {
        //        lock (previewLock)
        //        {
        //            localPreviewView = previewView;
        //            isPreviewSet = previewView != null;

        //            System.Diagnostics.Debug.WriteLine($"✅ iOS PreviewView set: {isPreviewSet}");

        //            // SIMPLIFIED: Only reconnect if camera is already initialized
        //            if (isPreviewSet && previewLayer != null && isCameraInitialized && !isDisposed)
        //            {
        //                try
        //                {
        //                    MainThread.BeginInvokeOnMainThread(() =>
        //                    {
        //                        try
        //                        {
        //                            // SAFE: Clear and reset preview layer
        //                            previewLayer.RemoveFromSuperLayer();
        //                            previewLayer.Frame = localPreviewView.Bounds;
        //                            localPreviewView.Layer.AddSublayer(previewLayer);
        //                            System.Diagnostics.Debug.WriteLine("✅ iOS Preview surface reconnected");
        //                        }
        //                        catch (Exception ex)
        //                        {
        //                            System.Diagnostics.Debug.WriteLine($"❌ Error reconnecting iOS preview: {ex.Message}");
        //                        }
        //                    });
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ Error in iOS preview reconnection: {ex.Message}");
        //                }
        //            }
        //        }
        //    }

        //    public async void Startcalling(int index = 0, string TargetIp = "")
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🚀 Starting iOS video call...");

        //            // Reset state completely - matching Android
        //            lock (stateLock)
        //            {
        //                isDisposed = false;
        //                isCompletelyDisposed = false;
        //                isCameraInitialized = false;
        //            }

        //            TIp = TargetIp;

        //            var cameraPermission = await RequestPermission<Permissions.Camera>();
        //            if (!cameraPermission)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ iOS Camera permission denied");
        //                return;
        //            }

        //            await InitializeCameraCompletelyFreshAsync(index);
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Startcalling error: {ex.Message}");
        //        }
        //    }

        //    // Complete fresh camera initialization - matching Android pattern
        //    private async Task InitializeCameraCompletelyFreshAsync(int index = 0)
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🔄 Initializing completely fresh iOS camera...");

        //            // CRITICAL: Wait longer after cleanup to ensure complete resource release
        //            await Task.Delay(1000);

        //            // CRITICAL: Complete resource cleanup first
        //            await CompleteResourceCleanupAsync();

        //            // Wait for preview to be ready
        //            await WaitForPreviewViewAsync();

        //            await SetupFreshCamera(index);
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Camera initialization error: {ex.Message}");
        //            throw;
        //        }
        //    }

        //    // Complete resource cleanup - matching Android
        //    private async Task CompleteResourceCleanupAsync()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🧹 Complete iOS resource cleanup...");

        //            await MainThread.InvokeOnMainThreadAsync(() =>
        //            {
        //                try
        //                {
        //                    if (captureSession != null)
        //                    {
        //                        if (captureSession.Running)
        //                            captureSession.StopRunning();

        //                        // Remove all inputs and outputs
        //                        if (cameraInput != null)
        //                        {
        //                            captureSession.RemoveInput(cameraInput);
        //                            cameraInput.Dispose();
        //                            cameraInput = null;
        //                        }

        //                        if (videoOutput != null)
        //                        {
        //                            captureSession.RemoveOutput(videoOutput);
        //                            videoOutput.Dispose();
        //                            videoOutput = null;
        //                        }

        //                        captureSession.Dispose();
        //                        captureSession = null;
        //                    }

        //                    if (previewLayer != null)
        //                    {
        //                        previewLayer.RemoveFromSuperLayer();
        //                        previewLayer.Dispose();
        //                        previewLayer = null;
        //                    }

        //                    outputDelegate?.Dispose();
        //                    outputDelegate = null;
        //                    currentCamera = null;
        //                }
        //                catch (Exception cleanupEx)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS Main thread cleanup error: {cleanupEx.Message}");
        //                }
        //            });

        //            // CRITICAL: Wait for complete cleanup
        //            await Task.Delay(500);
        //            System.Diagnostics.Debug.WriteLine("✅ Complete iOS cleanup finished");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Cleanup error: {ex.Message}");
        //        }
        //    }

        //    private async Task WaitForPreviewViewAsync()
        //    {
        //        var timeout = DateTime.UtcNow.AddSeconds(5);
        //        while (!isPreviewSet && DateTime.UtcNow < timeout)
        //        {
        //            await Task.Delay(100);
        //        }

        //        if (!isPreviewSet)
        //        {
        //            System.Diagnostics.Debug.WriteLine("⚠️ iOS PreviewView not ready after timeout");
        //        }
        //    }

        //    // Setup fresh camera - optimized for low-resolution processing like Android
        //    private async Task SetupFreshCamera(int cameraIndex)
        //    {
        //        try
        //        {
        //            if (isDisposed) return;

        //            System.Diagnostics.Debug.WriteLine("🔄 Setting up iOS camera for low-res RGB processing");

        //            await MainThread.InvokeOnMainThreadAsync(() =>
        //            {
        //                try
        //                {
        //                    if (isDisposed) return;

        //                    // Create new session with optimized preset
        //                    captureSession = new AVCaptureSession();
        //                    captureSession.SessionPreset = AVCaptureSession.Preset352x288; // Low resolution for performance

        //                    // Get camera device
        //                    var devices = AVCaptureDevice.DevicesWithMediaType("Video");
        //                    if (devices.Length == 0)
        //                    {
        //                        System.Diagnostics.Debug.WriteLine("❌ No iOS camera devices found");
        //                        return;
        //                    }

        //                    // Select camera based on index (matching Android logic)
        //                    currentCamera = null;
        //                    foreach (var device in devices)
        //                    {
        //                        if (cameraIndex == 0 && device.Position == AVCaptureDevicePosition.Front)
        //                        {
        //                            currentCamera = device;
        //                            break;
        //                        }
        //                        else if (cameraIndex > 0 && device.Position == AVCaptureDevicePosition.Back)
        //                        {
        //                            currentCamera = device;
        //                            break;
        //                        }
        //                    }

        //                    if (currentCamera == null)
        //                        currentCamera = devices[0]; // Fallback

        //                    // Create input
        //                    var error = new NSError();
        //                    cameraInput = new AVCaptureDeviceInput(currentCamera, out error);
        //                    if (error != null)
        //                    {
        //                        System.Diagnostics.Debug.WriteLine($"❌ iOS Camera input error: {error.LocalizedDescription}");
        //                        return;
        //                    }

        //                    if (captureSession.CanAddInput(cameraInput))
        //                    {
        //                        captureSession.AddInput(cameraInput);
        //                    }

        //                    // Create output with optimized settings
        //                    videoOutput = new AVCaptureVideoDataOutput();
        //                    videoOutput.AlwaysDiscardsLateVideoFrames = true;

        //                    // Set video settings for RGB processing
        //                    var videoSettings = new NSMutableDictionary();
        //                    videoSettings[CVPixelBuffer.PixelFormatTypeKey] = new NSNumber((int)CVPixelFormatType.CV32BGRA);
        //                    videoOutput.WeakVideoSettings = videoSettings;

        //                    // Create optimized output delegate (matching Android frame analyzer)
        //                    outputDelegate = new OptimizedVideoDelegate(OnFrameAnalyzed);
        //                    videoOutput.SetSampleBufferDelegate(outputDelegate, videoQueue);

        //                    if (captureSession.CanAddOutput(videoOutput))
        //                    {
        //                        captureSession.AddOutput(videoOutput);
        //                    }

        //                    // Create preview layer
        //                    previewLayer = new AVCaptureVideoPreviewLayer(captureSession);
        //                    previewLayer.VideoGravity = AVLayerVideoGravity.ResizeAspectFill;

        //                    // Connect preview if view is available
        //                    lock (previewLock)
        //                    {
        //                        if (localPreviewView != null && isPreviewSet)
        //                        {
        //                            previewLayer.Frame = localPreviewView.Bounds;
        //                            localPreviewView.Layer.AddSublayer(previewLayer);
        //                            System.Diagnostics.Debug.WriteLine("✅ iOS Preview surface connected");
        //                        }
        //                    }

        //                    // Start session
        //                    captureSession.StartRunning();

        //                    lock (stateLock)
        //                    {
        //                        isCameraInitialized = true;
        //                        currentStatus = StatusC.onCall;
        //                    }

        //                    System.Diagnostics.Debug.WriteLine("✅ iOS Camera session started - optimized for network transmission");
        //                }
        //                catch (Exception setupEx)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS Camera setup error: {setupEx.Message}");
        //                }
        //            });
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS SetupFreshCamera error: {ex.Message}");
        //        }
        //    }

        //    // Optimized frame processing - matching Android OnFrameAnalyzed
        //    private void OnFrameAnalyzed(byte[] jpegData)
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine($"🎯 iOS OnFrameAnalyzed called - Data: {jpegData?.Length ?? 0} bytes");

        //            if (jpegData == null || jpegData.Length == 0)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ Empty frame data in iOS OnFrameAnalyzed");
        //                return;
        //            }

        //            lock (frameLock)
        //            {
        //                lastSentFrame = jpegData;
        //                lastSentFrameId++;
        //            }

        //            System.Diagnostics.Debug.WriteLine($"📤 Processing iOS frame for network: {jpegData.Length} bytes");

        //            // Trigger sent frame event
        //            try
        //            {
        //                OnFrameSent?.Invoke(jpegData);
        //                System.Diagnostics.Debug.WriteLine($"✅ iOS OnFrameSent event triggered");
        //            }
        //            catch (Exception ex)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ iOS OnFrameSent event error: {ex.Message}");
        //            }

        //            // Send over network
        //            if (MediaManager._videoCallServer != null && !string.IsNullOrEmpty(TIp))
        //            {
        //                try
        //                {
        //                    byte[] packet = new byte[jpegData.Length + 1];
        //                    packet[0] = 0x02; // Video marker
        //                    System.Buffer.BlockCopy(jpegData, 0, packet, 1, jpegData.Length);

        //                    MediaManager._videoCallServer.SendVData(packet, TIp, MediaManager.Ports["VideoCall"]);
        //                    System.Diagnostics.Debug.WriteLine($"📡 iOS Video packet sent: {jpegData.Length} bytes to {TIp}");
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS Network send error: {ex.Message}");
        //                }
        //            }
        //            else
        //            {
        //                System.Diagnostics.Debug.WriteLine($"⚠️ iOS Cannot send - Server: {MediaManager._videoCallServer != null}, IP: '{TIp}'");
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS OnFrameAnalyzed error: {ex.Message}");
        //        }
        //    }

        //    public void StartPlayback(byte[] receivedJpeg, byte type = 0x01)
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine($"🎬 iOS StartPlayback called - Data: {receivedJpeg?.Length ?? 0} bytes");

        //            if (receivedJpeg == null || receivedJpeg.Length == 0)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ No JPEG data for iOS playback");
        //                return;
        //            }

        //            System.Diagnostics.Debug.WriteLine($"📥 iOS RECEIVED frame for playback: {receivedJpeg.Length} bytes");

        //            MainThread.BeginInvokeOnMainThread(() =>
        //            {
        //                try
        //                {
        //                    if (currentCamera.Position == AVCaptureDevicePosition.Back)
        //                    {
        //                        var flippedData = FlipReceivedFrame(receivedJpeg);
        //                        OnFrameReceived?.Invoke(flippedData);
        //                    }
        //                    else
        //                        OnFrameReceived?.Invoke(receivedJpeg);
        //                    System.Diagnostics.Debug.WriteLine($"✅ iOS OnFrameReceived event triggered");
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS StartPlayback event error: {ex.Message}");
        //                }
        //            });
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS StartPlayback exception: {ex.Message}");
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
        //    public async Task SwitchCameraAsync(int _, bool sending = false)
        //    {
        //        try
        //        {
        //            if (currentCamera != null && captureSession != null)
        //            {
        //                await MainThread.InvokeOnMainThreadAsync(() =>
        //                {
        //                    try
        //                    {
        //                        // Determine new camera position
        //                        var newPosition = currentCamera.Position == AVCaptureDevicePosition.Front
        //                            ? AVCaptureDevicePosition.Back
        //                            : AVCaptureDevicePosition.Front;

        //                        // Find new camera
        //                        var devices = AVCaptureDevice.DevicesWithMediaType("Video");
        //                        AVCaptureDevice newCamera = null;

        //                        foreach (var device in devices)
        //                        {
        //                            if (device.Position == newPosition)
        //                            {
        //                                newCamera = device;
        //                                break;
        //                            }
        //                        }

        //                        if (newCamera != null)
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
        //                    catch (Exception ex)
        //                    {
        //                        System.Diagnostics.Debug.WriteLine($"❌ iOS Camera switch error: {ex.Message}");
        //                    }
        //                });
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS SwitchCameraAsync error: {ex}");
        //        }
        //    }

        //    // Complete disposal - matching Android pattern
        //    public async void Stopcalling()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🛑 Stopping iOS video call completely...");

        //            lock (stateLock)
        //            {
        //                isDisposed = true;
        //                isCompletelyDisposed = true;
        //                currentStatus = StatusC.callStopped;
        //                isCameraInitialized = false;
        //            }

        //            // Complete camera cleanup
        //            await CompleteResourceCleanupAsync();

        //            // Reset preview state
        //            lock (previewLock)
        //            {
        //                isPreviewSet = false;
        //                localPreviewView = null;
        //            }

        //            System.Diagnostics.Debug.WriteLine("✅ iOS Video call stopped completely");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Stop error: {ex.Message}");
        //        }
        //    }

        //    private async Task<bool> RequestPermission<T>() where T : Permissions.BasePermission, new()
        //    {
        //        try
        //        {
        //            var status = await Permissions.RequestAsync<T>();
        //            return status == PermissionStatus.Granted;
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Permission request error: {ex.Message}");
        //            return false;
        //        }
        //    }
        //}

        //// Optimized video delegate - matching Android OptimizedFrameAnalyzer functionality
        //internal class OptimizedVideoDelegate : AVCaptureVideoDataOutputSampleBufferDelegate
        //{
        //    private readonly Action<byte[]> _onFrameAnalyzed;
        //    private long lastFrameTime = 0;
        //    private const long FRAME_INTERVAL_MS = 40; // 25 FPS - matching Android
        //    private volatile bool isProcessing = false;

        //    // Background processing
        //    private readonly SemaphoreSlim _conversionSemaphore = new SemaphoreSlim(2, 2);
        //    private readonly CancellationTokenSource _cancellationTokenSource = new CancellationTokenSource();

        //    public OptimizedVideoDelegate(Action<byte[]> onFrameAnalyzed)
        //    {
        //        _onFrameAnalyzed = onFrameAnalyzed;
        //    }

        //    public override void DidOutputSampleBuffer(AVCaptureOutput captureOutput, CMSampleBuffer sampleBuffer, AVCaptureConnection connection)
        //    {
        //        try
        //        {
        //            if (isProcessing)
        //            {
        //                sampleBuffer?.Dispose();
        //                return;
        //            }

        //            long currentTime = DateTimeOffset.Now.ToUnixTimeMilliseconds();
        //            if (currentTime - lastFrameTime < FRAME_INTERVAL_MS)
        //            {
        //                sampleBuffer?.Dispose();
        //                return;
        //            }

        //            lastFrameTime = currentTime;
        //            isProcessing = true;

        //            // Process on background thread like Android
        //            _ = Task.Run(async () => await ProcessFrameAsync(sampleBuffer), _cancellationTokenSource.Token);
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Frame delegate error: {ex.Message}");
        //            isProcessing = false;
        //            sampleBuffer?.Dispose();
        //        }
        //    }

        //    private async Task ProcessFrameAsync(CMSampleBuffer sampleBuffer)
        //    {
        //        if (!await _conversionSemaphore.WaitAsync(50, _cancellationTokenSource.Token))
        //        {
        //            System.Diagnostics.Debug.WriteLine("⏰ iOS Conversion queue full, skipping frame");
        //            sampleBuffer?.Dispose();
        //            isProcessing = false;
        //            return;
        //        }

        //        try
        //        {
        //            await Task.Run(() =>
        //            {
        //                try
        //                {
        //                    byte[] jpegData = ConvertToHighResRGBJpeg(sampleBuffer);

        //                    if (jpegData != null && jpegData.Length > 0)
        //                    {
        //                        System.Diagnostics.Debug.WriteLine($"📤 iOS High-res RGB frame: {jpegData.Length} bytes");
        //                        _onFrameAnalyzed?.Invoke(jpegData);
        //                    }
        //                    else
        //                    {
        //                        System.Diagnostics.Debug.WriteLine("⚠️ iOS Frame conversion failed");
        //                    }
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS Background frame processing error: {ex.Message}");
        //                }
        //                finally
        //                {
        //                    sampleBuffer?.Dispose();
        //                }
        //            }, _cancellationTokenSource.Token);
        //        }
        //        finally
        //        {
        //            _conversionSemaphore.Release();
        //            isProcessing = false;
        //        }
        //    }

        //    // Optimized iOS RGB conversion - matching Android's approach
        //    private byte[] ConvertToHighResRGBJpeg(CMSampleBuffer sampleBuffer)
        //    {
        //        try
        //        {
        //            if (sampleBuffer?.GetImageBuffer() is not CVPixelBuffer pixelBuffer)
        //                return null;

        //            pixelBuffer.Lock(CVPixelBufferLock.ReadOnly);

        //            try
        //            {
        //                var width = (int)pixelBuffer.Width;
        //                var height = (int)pixelBuffer.Height;

        //                System.Diagnostics.Debug.WriteLine($"🎨 iOS Converting to high-res RGB: {width}x{height}");

        //                // Create CGImage from pixel buffer
        //                using var context = new CGBitmapContext(
        //                    pixelBuffer.BaseAddress,
        //                    width,
        //                    height,
        //                    8,
        //                    pixelBuffer.BytesPerRow,
        //                    CGColorSpace.CreateDeviceRGB(),
        //                    CGImageAlphaInfo.NoneSkipFirst);

        //                if (context?.ToImage() is not CGImage cgImage)
        //                    return null;

        //                // Create UIImage and compress to JPEG with higher quality
        //                var uiImage = new UIImage(cgImage);
        //                var jpegData = uiImage.AsJPEG(0.85f); // 85% quality for better results

        //                if (jpegData != null)
        //                {
        //                    var result = jpegData.ToArray();
        //                    System.Diagnostics.Debug.WriteLine($"✅ iOS High-res RGB JPEG: {result.Length} bytes");
        //                    return result;
        //                }

        //                return null;
        //            }
        //            finally
        //            {
        //                pixelBuffer.Unlock(CVPixelBufferLock.ReadOnly);
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS RGB conversion error: {ex.Message}");
        //            return null;
        //        }
        //    }

        //    public new void Dispose()
        //    {
        //        _cancellationTokenSource?.Cancel();
        //        _conversionSemaphore?.Dispose();
        //        _cancellationTokenSource?.Dispose();
        //        base.Dispose();
        //    }
        //}

        //public class Audio : IAudioCall
        //{
        //    public StatusC currentStatus;
        //    private byte[] newBuffer, audioData;
        //    //public GroovyCodecs.G729.G729Encoder encoder;
        //    //public GroovyCodecs.G729.G729Decoder decoder;
        //    public string TIp = "";
        //    public Task? _callingTask;
        //    public int samplingRate, channels, depth;

        //    // iOS Audio Engine components
        //    public AVAudioEngine? audioEngine;
        //    public AVAudioInputNode? inputNode;
        //    public AVAudioPlayerNode? playerNode;
        //    public AVAudioMixerNode? mixerNode;

        //    private readonly object deviceLock = new object();
        //    private bool isRecordingActive = false;
        //    private bool isAudioEngineInitialized = false;

        //    public Audio()
        //    {
        //        samplingRate = 16000;
        //        currentStatus = StatusC.ready;
        //    }

        //    public async Task<string> Startcalling(string TargetIp = "", bool isVideoCall = false)
        //    {
        //        if (currentStatus == StatusC.onCall)
        //        {
        //            System.Diagnostics.Debug.WriteLine("⚠️ iOS Audio calling is already active.");
        //            return "⚠️ iOS Audio calling is already active.";
        //        }

        //        try
        //        {
        //            var micStatus = await Permissions.RequestAsync<Permissions.Microphone>();
        //            if (micStatus != PermissionStatus.Granted)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ iOS Microphone permission denied");
        //                return "Microphone permission denied";
        //            }

        //            TIp = TargetIp;
        //            currentStatus = StatusC.onCall;
        //            // Initialize iOS Audio Engine
        //            if (!await InitializeAudioEngineAsync())
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ iOS Audio engine initialization failed");
        //                Stopcalling();
        //                return "Audio engine initialization failed";
        //            }

        //            // Configure and start audio session
        //            var audioSession = AVAudioSession.SharedInstance();
        //            var categoryError = audioSession.SetCategory(
        //                AVAudioSessionCategory.PlayAndRecord,
        //                AVAudioSessionCategoryOptions.DefaultToSpeaker |
        //                AVAudioSessionCategoryOptions.MixWithOthers
        //            );

        //            if (categoryError != null)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ iOS Audio session error: {categoryError.LocalizedDescription}");
        //                Stopcalling();
        //                return "Audio session setup failed";
        //            }

        //            var activationError = audioSession.SetActive(true);
        //            if (activationError != null)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ iOS Audio session activation error: {activationError.LocalizedDescription}");
        //                Stopcalling();
        //                return "Audio session activation failed";
        //            }

        //            // Start audio engine
        //            var engineStartError = new Foundation.NSError();
        //            bool started = audioEngine.StartAndReturnError(out engineStartError);

        //            if (!started || engineStartError != null)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ iOS Audio engine failed to start: {engineStartError?.LocalizedDescription}");
        //                Stopcalling();
        //                return "Audio engine start failed";
        //            }

        //            // Install tap on input node for recording - matching Android recording thread
        //            var inputFormat = inputNode.GetBusOutputFormat(0);
        //            if (inputFormat == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ iOS Failed to get input format");
        //                Stopcalling();
        //                return "Failed to get input format";
        //            }

        //            System.Diagnostics.Debug.WriteLine($"🎤 iOS Input format: {inputFormat.SampleRate}Hz, {inputFormat.ChannelCount} channels");

        //            uint bufferSize = 512; // Smaller buffer for real-time audio

        //            inputNode.InstallTapOnBus(0, bufferSize, inputFormat, (buffer, time) =>
        //            {
        //                if (isRecordingActive && currentStatus == StatusC.onCall)
        //                {
        //                    try
        //                    {
        //                        ProcessAudioBuffer(buffer);
        //                    }
        //                    catch (Exception bufferEx)
        //                    {
        //                        System.Diagnostics.Debug.WriteLine($"❌ iOS Buffer processing error: {bufferEx.Message}");
        //                    }
        //                }
        //            });

        //            isRecordingActive = true;

        //            // Start player node
        //            if (playerNode != null)
        //            {
        //                playerNode.Play();
        //            }

        //            System.Diagnostics.Debug.WriteLine("🎤 iOS audio calling started successfully.");
        //            return "true";
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Audio start calling error: {ex.Message}");
        //            Stopcalling();
        //            return $"Error: {ex.Message}";
        //        }
        //    }

        //    private async Task<bool> InitializeAudioEngineAsync()
        //    {
        //        if (isAudioEngineInitialized)
        //        {
        //            System.Diagnostics.Debug.WriteLine("✅ iOS Audio engine already initialized");
        //            return true;
        //        }

        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🔧 Initializing iOS Audio Engine...");

        //            // Create audio engine
        //            audioEngine = new AVAudioEngine();
        //            if (audioEngine == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ Failed to create iOS AVAudioEngine");
        //                return false;
        //            }

        //            // Get nodes
        //            inputNode = audioEngine.InputNode;
        //            mixerNode = audioEngine.MainMixerNode;

        //            if (inputNode == null || mixerNode == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ iOS Failed to get audio nodes");
        //                return false;
        //            }

        //            // Create player node
        //            playerNode = new AVAudioPlayerNode();
        //            if (playerNode == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ iOS Failed to create AVAudioPlayerNode");
        //                return false;
        //            }

        //            // Attach and connect nodes
        //            audioEngine.AttachNode(playerNode);

        //            var outputFormat = mixerNode.GetBusOutputFormat(0);
        //            if (outputFormat == null)
        //            {
        //                outputFormat = new AVAudioFormat(8000, 1); // 8kHz mono fallback
        //            }

        //            audioEngine.Connect(playerNode, mixerNode, outputFormat);

        //            isAudioEngineInitialized = true;
        //            System.Diagnostics.Debug.WriteLine("✅ iOS Audio Engine initialized successfully");
        //            return true;
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Audio engine initialization error: {ex.Message}");
        //            await CleanupAudioEngineAsync();
        //            return false;
        //        }
        //    }

        //    // Process audio buffer - matching Android's buffer processing
        //    private void ProcessAudioBuffer(AVAudioPcmBuffer buffer)
        //    {
        //        try
        //        {
        //            if (buffer?.FloatChannelData == IntPtr.Zero || buffer.FrameLength == 0)
        //            {
        //                return;
        //            }

        //            // Convert float samples to PCM16 - matching Android audio processing
        //            var frameLength = (int)buffer.FrameLength;
        //            var pcmData = new byte[frameLength * 2]; // 16-bit = 2 bytes per sample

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

        //            // Encode and send - matching Android pattern
        //            try
        //            {
        //                //var encoded = encoder.Process(pcmData);
        //                if (pcmData != null && pcmData.Length > 0)
        //                {
        //                    lock (deviceLock)
        //                    {
        //                        if (MediaManager._audioCallServer != null && currentStatus == StatusC.onCall)
        //                        {
        //                            if (MediaManager._audioCallServer != null) MediaManager._audioCallServer.SendAData(pcmData, TIp, MediaManager.Ports["AudioCall"]);
        //                            System.Diagnostics.Debug.WriteLine($"📤 iOS Audio packet sent: {pcmData.Length} bytes");
        //                        }
        //                    }
        //                }
        //            }
        //            catch (Exception encodeEx)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ iOS Encoding error: {encodeEx.Message}");
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS ProcessAudioBuffer error: {ex.Message}");
        //        }
        //    }

        //    public void Stopcalling()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🛑 Stopping iOS audio call...");

        //            currentStatus = StatusC.callStopped;
        //            isRecordingActive = false;

        //            // Stop audio components in background to avoid blocking - matching Android threading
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
        //                            System.Diagnostics.Debug.WriteLine($"⚠️ iOS Minor error stopping audio components: {ex.Message}");
        //                        }

        //                        // Deactivate audio session
        //                        try
        //                        {
        //                            var audioSession = AVAudioSession.SharedInstance();
        //                            audioSession.SetActive(false);
        //                        }
        //                        catch (Exception ex)
        //                        {
        //                            System.Diagnostics.Debug.WriteLine($"⚠️ iOS Minor error deactivating audio session: {ex.Message}");
        //                        }
        //                    }

        //                    await CleanupAudioEngineAsync();
        //                    System.Diagnostics.Debug.WriteLine("✅ iOS audio calling stopped successfully.");
        //                }
        //                catch (Exception ex)
        //                {
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS Background stop error: {ex.Message}");
        //                }
        //            });
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Audio stop calling error: {ex.Message}");
        //        }
        //    }

        //    public void StartPlayback(byte[] buffer)
        //    {
        //        if (buffer == null || buffer.Length == 0)
        //        {
        //            System.Diagnostics.Debug.WriteLine("⚠️ iOS Playback aborted: No audio data.");
        //            return;
        //        }

        //        try
        //        {
        //            if (!isAudioEngineInitialized || playerNode == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("⚠️ iOS Audio engine not initialized, skipping playback");
        //                return;
        //            }

        //            // Decode G.729 audio data - matching Android
        //            //byte[] decodedAudio;
        //            try
        //            {
        //                //decodedAudio = decoder.Process(buffer);
        //                if (buffer == null || buffer.Length == 0)
        //                {
        //                    return;
        //                }
        //            }
        //            catch (Exception decodeEx)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ iOS Decoding error: {decodeEx.Message}");
        //                return;
        //            }

        //            // Convert PCM16 to float samples
        //            var frameCount = buffer.Length / 2;
        //            var format = new AVAudioFormat(samplingRate, 1); // 8kHz mono
        //            if (format == null)
        //            {
        //                System.Diagnostics.Debug.WriteLine("❌ iOS Failed to create audio format");
        //                return;
        //            }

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
        //                        for (int i = 0; i < frameCount && (i * 2 + 1) < buffer.Length; i++)
        //                        {
        //                            short pcmValue = (short)(buffer[i * 2] | (buffer[i * 2 + 1] << 8));
        //                            samples[i] = pcmValue / (float)short.MaxValue;
        //                        }
        //                    }
        //                }

        //                audioBuffer.FrameLength = (uint)frameCount;

        //                // Schedule buffer for playback - matching Android playback pattern
        //                playerNode.ScheduleBuffer(audioBuffer, () =>
        //                {
        //                    audioBuffer?.Dispose();
        //                });

        //                System.Diagnostics.Debug.WriteLine($"🔊 iOS Played {frameCount} frames of audio.");
        //            }
        //            catch (Exception bufferEx)
        //            {
        //                System.Diagnostics.Debug.WriteLine($"❌ iOS Buffer creation error: {bufferEx.Message}");
        //                audioBuffer?.Dispose();
        //            }
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS audio playback error: {ex.Message}");
        //        }
        //    }

        //    private async Task CleanupAudioEngineAsync()
        //    {
        //        try
        //        {
        //            System.Diagnostics.Debug.WriteLine("🧹 Cleaning up iOS Audio Engine...");

        //            isRecordingActive = false;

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
        //                    System.Diagnostics.Debug.WriteLine($"❌ iOS Error in cleanup task: {ex.Message}");
        //                }
        //            });

        //            isAudioEngineInitialized = false;
        //            System.Diagnostics.Debug.WriteLine("✅ iOS Audio Engine cleanup completed");
        //        }
        //        catch (Exception ex)
        //        {
        //            System.Diagnostics.Debug.WriteLine($"❌ iOS Error during audio engine cleanup: {ex.Message}");
        //        }
        //    }
        //}
    }
}