using Android.Graphics;
using Android.Views;
using Android.Widget;
using AndroidX.AppCompat.Widget;
using AndroidX.Camera.View;
using EzzayEl7aL.Pages.Controls;
using Microsoft.Maui.Handlers;
using System.Collections.Concurrent;
using static AndroidX.Camera.View.PreviewView;
using Color = Android.Graphics.Color;

namespace EzzayEl7aL.Platforms.Android.Handlers
{
    public class CameraPreviewViewHandler : ViewHandler<CameraPreviewView, PreviewView>
    {
        public static IPropertyMapper<CameraPreviewView, CameraPreviewViewHandler> PropertyMapper =
            new PropertyMapper<CameraPreviewView, CameraPreviewViewHandler>(ViewHandler.ViewMapper);

        public CameraPreviewViewHandler() : base(PropertyMapper)
        {
        }

        protected override PreviewView CreatePlatformView()
        {
            var previewView = new PreviewView(Context);

            // Recommended for compatibility across Android versions
            previewView.SetImplementationMode(ImplementationMode.Compatible);
            previewView.SetScaleType(ScaleType.FillCenter);

            // Enable hardware acceleration
            previewView.SetLayerType(LayerType.Hardware, null);

            // Distinct background to avoid transparency issues
            previewView.SetBackgroundColor(Color.DarkGray);

            // Explicit layout params
            var layoutParams = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MatchParent,
                FrameLayout.LayoutParams.MatchParent);
            layoutParams.SetMargins(0, 0, 0, 0);
            previewView.LayoutParameters = layoutParams;

            // Notify virtual view the native view is created
            VirtualView?.OnNativeViewCreated(previewView);

            System.Diagnostics.Debug.WriteLine("✅ CameraPreviewView created");

            return previewView;
        }

        protected override void ConnectHandler(PreviewView platformView)
        {
            base.ConnectHandler(platformView);

            if (platformView != null)
            {
                System.Diagnostics.Debug.WriteLine("✅ CameraPreviewView handler connected");
            }
        }

        protected override void DisconnectHandler(PreviewView platformView)
        {
            if (platformView != null)
            {
                System.Diagnostics.Debug.WriteLine("🧹 CameraPreviewView surface cleaned up");
            }

            base.DisconnectHandler(platformView);
        }
    }

    public class ReceivedVideoPreviewHandler : ViewHandler<ReceivedVideoPreviewView, AppCompatImageView>
    {
        private bool isDisposed = false;
        private Bitmap currentBitmap;
        private readonly object bitmapLock = new object();
        private volatile bool isProcessingFrame = false;

        public static IPropertyMapper<ReceivedVideoPreviewView, ReceivedVideoPreviewHandler> Mapper =
            new PropertyMapper<ReceivedVideoPreviewView, ReceivedVideoPreviewHandler>(ViewHandler.ViewMapper)
            {
                [nameof(ReceivedVideoPreviewView.VideoFrame)] = MapVideoFrame,
            };

        public ReceivedVideoPreviewHandler() : base(Mapper)
        {
        }

        protected override AppCompatImageView CreatePlatformView()
        {
            var context = Context ?? throw new InvalidOperationException("Context cannot be null");
            var imageView = new AppCompatImageView(context);

            // OPTIMIZED for low-res upscaling
            imageView.SetScaleType(ImageView.ScaleType.FitCenter); // Better for small images
            imageView.SetBackgroundColor(Color.Black);

            // Enable hardware acceleration and filtering for smooth upscaling
            imageView.SetLayerType(LayerType.Hardware, null);

            var layoutParams = new FrameLayout.LayoutParams(
                FrameLayout.LayoutParams.MatchParent,
                FrameLayout.LayoutParams.MatchParent);
            imageView.LayoutParameters = layoutParams;

            System.Diagnostics.Debug.WriteLine("✅ Low-res optimized ReceivedVideoPreviewView created");
            return imageView;
        }

        protected override void ConnectHandler(AppCompatImageView platformView)
        {
            base.ConnectHandler(platformView);

            if (VirtualView != null)
            {
                VirtualView.FrameUpdateRequested += OnFrameUpdated;
                System.Diagnostics.Debug.WriteLine("✅ Handler connected");
            }
        }

        protected override void DisconnectHandler(AppCompatImageView platformView)
        {
            if (VirtualView != null)
            {
                VirtualView.FrameUpdateRequested -= OnFrameUpdated;
            }

            CleanupBitmap();
            isDisposed = true;
            base.DisconnectHandler(platformView);
            System.Diagnostics.Debug.WriteLine("🧹 Handler disconnected");
        }

        // In ReceivedVideoPreviewHandler, replace OnFrameUpdated:
        private void OnFrameUpdated(byte[] frameData)
        {
            if (isDisposed || PlatformView == null || frameData == null || frameData.Length == 0)
            {
                return;
            }

            // Skip if still processing previous frame
            if (isProcessingFrame)
            {
                return;
            }

            isProcessingFrame = true;

            // ✅ Process on background thread to avoid blocking
            Task.Run(() =>
            {
                try
                {
                    // ✅ VALIDATE JPEG HEADER before decoding
                    if (frameData.Length < 2 || frameData[0] != 0xFF || frameData[1] != 0xD8)
                    {
                        System.Diagnostics.Debug.WriteLine("⚠️ Invalid JPEG header, skipping frame");
                        isProcessingFrame = false;
                        return;
                    }

                    // Fast decode with minimal options
                    var options = new BitmapFactory.Options
                    {
                        InPreferredConfig = Bitmap.Config.Rgb565, // Fastest format
                        InDither = false,
                        InScaled = false,
                        InPurgeable = true,
                        InInputShareable = true,
                        InSampleSize = 1
                    };

                    var newBitmap = BitmapFactory.DecodeByteArray(frameData, 0, frameData.Length, options);

                    // ✅ VALIDATE decoded bitmap
                    if (newBitmap == null || newBitmap.Width == 0 || newBitmap.Height == 0)
                    {
                        newBitmap?.Recycle();
                        isProcessingFrame = false;
                        return;
                    }

                    // Update UI on main thread
                    Microsoft.Maui.ApplicationModel.MainThread.BeginInvokeOnMainThread(() =>
                    {
                        try
                        {
                            if (!isDisposed && PlatformView != null)
                            {
                                lock (bitmapLock)
                                {
                                    currentBitmap?.Recycle();
                                    currentBitmap = newBitmap;
                                }

                                PlatformView.SetImageBitmap(newBitmap);
                                System.Diagnostics.Debug.WriteLine($"✅ Frame displayed: {newBitmap.Width}x{newBitmap.Height}");
                            }
                            else
                            {
                                newBitmap.Recycle();
                            }
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine($"UI update error: {ex.Message}");
                            newBitmap.Recycle();
                        }
                        finally
                        {
                            isProcessingFrame = false;
                        }
                    });
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"OnFrameUpdated error: {ex.Message}");
                    isProcessingFrame = false;
                }
            });
        }

        public static void MapVideoFrame(ReceivedVideoPreviewHandler handler, ReceivedVideoPreviewView view)
        {
            if (view.VideoFrame != null)
            {
                handler.OnFrameUpdated(view.VideoFrame);
            }
        }

        private void CleanupBitmap()
        {
            lock (bitmapLock)
            {
                currentBitmap?.Recycle();
                currentBitmap = null;
            }
        }
    }
}