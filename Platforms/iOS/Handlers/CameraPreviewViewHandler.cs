using UIKit;
using Foundation;
using Microsoft.Maui.Handlers;
using EzzayEl7aL.Pages.Controls;
using System.Threading;
using System.Threading.Tasks;

namespace EzzayEl7aL.Platforms.iOS.Handlers
{
    public class CameraPreviewViewHandler : ViewHandler<CameraPreviewView, UIView>
    {
        public static IPropertyMapper<CameraPreviewView, CameraPreviewViewHandler> PropertyMapper =
            new PropertyMapper<CameraPreviewView, CameraPreviewViewHandler>(ViewHandler.ViewMapper);

        public CameraPreviewViewHandler() : base(PropertyMapper)
        {
        }

        protected override UIView CreatePlatformView()
        {
            var containerView = new UIView();

            // Set background color to distinguish from received video
            containerView.BackgroundColor = UIColor.DarkGray;

            // Enable user interaction for tap gestures
            containerView.UserInteractionEnabled = true;

            // Set content mode
            containerView.ContentMode = UIViewContentMode.ScaleAspectFill;
            containerView.ClipsToBounds = true;

            // Notify virtual view
            VirtualView?.OnNativeViewCreated(containerView);

            System.Diagnostics.Debug.WriteLine("✅ iOS CameraPreviewView created");

            return containerView;
        }

        protected override void ConnectHandler(UIView platformView)
        {
            base.ConnectHandler(platformView);

            if (platformView != null)
            {
                System.Diagnostics.Debug.WriteLine("✅ iOS CameraPreviewView handler connected");
            }
        }

        protected override void DisconnectHandler(UIView platformView)
        {
            if (platformView != null)
            {
                // Clean up any sublayers
                if (platformView.Layer.Sublayers != null)
                {
                    foreach (var layer in platformView.Layer.Sublayers)
                    {
                        layer.RemoveFromSuperLayer();
                    }
                }

                System.Diagnostics.Debug.WriteLine("🧹 iOS CameraPreviewView cleaned up");
            }

            base.DisconnectHandler(platformView);
        }
    }

    public class ReceivedVideoPreviewHandler : ViewHandler<ReceivedVideoPreviewView, UIImageView>
    {
        private volatile bool isDisposed = false;
        private UIImage currentImage;
        private readonly object imageLock = new object();
        private readonly SemaphoreSlim processingLock = new SemaphoreSlim(1, 1);
        private long frameCounter = 0;

        public static IPropertyMapper<ReceivedVideoPreviewView, ReceivedVideoPreviewHandler> Mapper =
            new PropertyMapper<ReceivedVideoPreviewView, ReceivedVideoPreviewHandler>(ViewHandler.ViewMapper)
            {
                [nameof(ReceivedVideoPreviewView.VideoFrame)] = MapVideoFrame,
            };

        public ReceivedVideoPreviewHandler() : base(Mapper) { }

        protected override UIImageView CreatePlatformView()
        {
            var imageView = new UIImageView();

            // Optimized for immediate display
            imageView.ContentMode = UIViewContentMode.ScaleAspectFill;
            imageView.BackgroundColor = UIColor.Black;
            imageView.ClipsToBounds = true;

            // Enable hardware acceleration
            imageView.Layer.DrawsAsynchronously = true;

            System.Diagnostics.Debug.WriteLine("✅ iOS ReceivedVideoPreviewView created");
            return imageView;
        }

        protected override void ConnectHandler(UIImageView platformView)
        {
            base.ConnectHandler(platformView);

            if (VirtualView != null)
            {
                VirtualView.FrameUpdateRequested += OnFrameUpdated;
                System.Diagnostics.Debug.WriteLine("✅ iOS ReceivedVideoPreviewView handler connected");
            }
        }

        protected override void DisconnectHandler(UIImageView platformView)
        {
            isDisposed = true;

            if (VirtualView != null)
            {
                VirtualView.FrameUpdateRequested -= OnFrameUpdated;
            }

            // Wait for processing to complete
            processingLock.Wait(100);

            CleanupImage();

            // Clear the image view
            platformView?.Dispose();

            base.DisconnectHandler(platformView);
        }

        private async void OnFrameUpdated(byte[] frameData)
        {
            if (isDisposed || frameData == null || frameData.Length == 0 || PlatformView == null)
                return;

            // Non-blocking frame processing
            if (!await processingLock.WaitAsync(1))
            {
                System.Diagnostics.Debug.WriteLine("⚠️ iOS Frame dropped - processing busy");
                return;
            }

            try
            {
                frameCounter++;
                System.Diagnostics.Debug.WriteLine($"📺 iOS Processing received frame {frameCounter}: {frameData.Length} bytes");

                // Process on background thread
                await Task.Run(async () =>
                {
                    try
                    {
                        var image = await DecodeFrameOptimized(frameData);
                        if (image != null && !isDisposed)
                        {
                            await UpdateUIWithImage(image);
                        }
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine($"❌ iOS Frame processing error: {ex.Message}");
                    }
                });
            }
            finally
            {
                processingLock.Release();
            }
        }

        private async Task<UIImage> DecodeFrameOptimized(byte[] frameData)
        {
            return await Task.Run(() =>
            {
                try
                {
                    using (var data = NSData.FromArray(frameData))
                    {
                        var image = UIImage.LoadFromData(data);
                        if (image == null)
                        {
                            System.Diagnostics.Debug.WriteLine("⚠️ iOS Failed to decode received frame");
                        }
                        return image;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ iOS Decode error: {ex.Message}");
                    return null;
                }
            });
        }

        private async Task UpdateUIWithImage(UIImage image)
        {
            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                if (isDisposed || PlatformView == null)
                {
                    image?.Dispose();
                    return;
                }

                lock (imageLock)
                {
                    var oldImage = currentImage;
                    currentImage = image;
                    oldImage?.Dispose();
                }

                PlatformView.Image = image;
                System.Diagnostics.Debug.WriteLine($"✅ iOS Frame {frameCounter} displayed");
            });
        }

        public static void MapVideoFrame(ReceivedVideoPreviewHandler handler, ReceivedVideoPreviewView view)
        {
            if (view.VideoFrame != null)
            {
                handler.OnFrameUpdated(view.VideoFrame);
            }
        }

        private void CleanupImage()
        {
            lock (imageLock)
            {
                currentImage?.Dispose();
                currentImage = null;
            }
        }
    }
}