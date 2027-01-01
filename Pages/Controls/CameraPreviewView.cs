using Microsoft.Maui.Controls;
using System.ComponentModel;

namespace EzzayEl7aL.Pages.Controls
{
    // Enhanced Camera Preview with better lifecycle management
    public class CameraPreviewView : View
    {
        public static readonly BindableProperty IsInitializedProperty =
            BindableProperty.Create(nameof(IsInitialized), typeof(bool), typeof(CameraPreviewView), false);

        public static readonly BindableProperty IsPreviewActiveProperty =
            BindableProperty.Create(nameof(IsPreviewActive), typeof(bool), typeof(CameraPreviewView), false);

        public bool IsInitialized
        {
            get => (bool)GetValue(IsInitializedProperty);
            set => SetValue(IsInitializedProperty, value);
        }

        public bool IsPreviewActive
        {
            get => (bool)GetValue(IsPreviewActiveProperty);
            set => SetValue(IsPreviewActiveProperty, value);
        }

#if ANDROID
        // Event to notify when the native view is ready
        public event EventHandler<AndroidX.Camera.View.PreviewView>? NativeViewReady;

        private AndroidX.Camera.View.PreviewView? _nativePreviewView;

        public AndroidX.Camera.View.PreviewView? GetNativePreviewView() => _nativePreviewView;

        public void OnNativeViewCreated(AndroidX.Camera.View.PreviewView previewView)
        {
            _nativePreviewView = previewView;
            IsInitialized = true;
            IsPreviewActive = true;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                NativeViewReady?.Invoke(this, previewView);
            });
        }

        public void OnNativeViewDestroyed()
        {
            IsPreviewActive = false;
            _nativePreviewView = null;
        }
#elif IOS
        // Event to notify when the native view is ready  
        public event EventHandler<UIKit.UIView>? NativeViewReady;
        
        private UIKit.UIView? _nativeContainerView;
        
        public UIKit.UIView? GetNativeContainerView() => _nativeContainerView;
        
        public void OnNativeViewCreated(UIKit.UIView containerView)
        {
            _nativeContainerView = containerView;
            IsInitialized = true;
            IsPreviewActive = true;
            
            MainThread.BeginInvokeOnMainThread(() =>
            {
                NativeViewReady?.Invoke(this, containerView);
            });
        }
        
        public void OnNativeViewDestroyed()
        {
            IsPreviewActive = false;
            _nativeContainerView = null;
        }
#endif
    }

    // Completely redesigned smooth video preview - inherits from View instead of ContentView
    public class ReceivedVideoPreviewView : View, INotifyPropertyChanged
    {
        private byte[]? _currentFrame;
        private bool _isFrameReady;
        private readonly object _frameLock = new object();
        private DateTime _lastFrameTime = DateTime.MinValue;
        private int _frameCount = 0;
        private double _currentFps = 0;

        // Bindable properties
        public static readonly BindableProperty VideoFrameProperty =
            BindableProperty.Create(nameof(VideoFrame), typeof(byte[]), typeof(ReceivedVideoPreviewView), null,
                propertyChanged: OnVideoFrameChanged);

        public static readonly BindableProperty MaxFpsProperty =
            BindableProperty.Create(nameof(MaxFps), typeof(int), typeof(ReceivedVideoPreviewView), 30);

        public static readonly BindableProperty EnableUpscalingProperty =
            BindableProperty.Create(nameof(EnableUpscaling), typeof(bool), typeof(ReceivedVideoPreviewView), true);

        public static readonly BindableProperty ScaleModeProperty =
            BindableProperty.Create(nameof(ScaleMode), typeof(VideoScaleMode), typeof(ReceivedVideoPreviewView), VideoScaleMode.FitCenter);

        public static readonly BindableProperty ShowFpsCounterProperty =
            BindableProperty.Create(nameof(ShowFpsCounter), typeof(bool), typeof(ReceivedVideoPreviewView), false);

        // Properties
        public byte[] VideoFrame
        {
            get => (byte[])GetValue(VideoFrameProperty);
            set => SetValue(VideoFrameProperty, value);
        }

        public int MaxFps
        {
            get => (int)GetValue(MaxFpsProperty);
            set => SetValue(MaxFpsProperty, value);
        }

        public bool EnableUpscaling
        {
            get => (bool)GetValue(EnableUpscalingProperty);
            set => SetValue(EnableUpscalingProperty, value);
        }

        public VideoScaleMode ScaleMode
        {
            get => (VideoScaleMode)GetValue(ScaleModeProperty);
            set => SetValue(ScaleModeProperty, value);
        }

        public bool ShowFpsCounter
        {
            get => (bool)GetValue(ShowFpsCounterProperty);
            set => SetValue(ShowFpsCounterProperty, value);
        }

        public double CurrentFps
        {
            get => _currentFps;
            private set
            {
                _currentFps = value;
                OnPropertyChanged();
            }
        }

        public bool IsFrameReady
        {
            get => _isFrameReady;
            private set
            {
                _isFrameReady = value;
                OnPropertyChanged();
            }
        }

        // Events
        public event Action<byte[]>? FrameUpdateRequested;
        public event Action<string>? ErrorOccurred;
        public event PropertyChangedEventHandler? PropertyChanged;

        protected override void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        // Frame update with rate limiting and validation
        private static void OnVideoFrameChanged(BindableObject bindable, object oldValue, object newValue)
        {
            if (bindable is ReceivedVideoPreviewView view && newValue is byte[] frameData)
            {
                view.UpdateFrame(frameData);
            }
        }

        private void UpdateFrame(byte[] frameData)
        {
            if (frameData == null || frameData.Length == 0)
            {
                return;
            }

            // Frame rate limiting
            var now = DateTime.UtcNow;
            var minInterval = TimeSpan.FromMilliseconds(1000.0 / MaxFps);

            if (now - _lastFrameTime < minInterval)
            {
                return; // Skip frame to maintain target FPS
            }

            _lastFrameTime = now;

            // Validate frame data (basic JPEG/PNG header check)
            if (!IsValidImageData(frameData))
            {
                ErrorOccurred?.Invoke("Invalid frame data received");
                return;
            }

            lock (_frameLock)
            {
                _currentFrame = frameData;
                IsFrameReady = true;
                _frameCount++;
            }

            // Calculate FPS
            UpdateFpsCounter();

            // Notify handler
            try
            {
                FrameUpdateRequested?.Invoke(frameData);
            }
            catch (Exception ex)
            {
                ErrorOccurred?.Invoke($"Frame update error: {ex.Message}");
            }
        }

        private bool IsValidImageData(byte[] data)
        {
            if (data.Length < 4) return false;

            // Check for JPEG header (FF D8 FF)
            if (data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
                return true;

            // Check for PNG header (89 50 4E 47)
            if (data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
                return true;

            return false;
        }

        private void UpdateFpsCounter()
        {
            if (!ShowFpsCounter) return;

            // Simple FPS calculation - could be enhanced with rolling average
            var timeSinceStart = DateTime.UtcNow - _lastFrameTime;
            if (timeSinceStart.TotalSeconds > 0)
            {
                CurrentFps = Math.Round(1.0 / timeSinceStart.TotalSeconds, 1);
            }
        }

        // Public methods
        public byte[]? GetCurrentFrame()
        {
            lock (_frameLock)
            {
                return _currentFrame;
            }
        }

        public void ClearFrame()
        {
            lock (_frameLock)
            {
                _currentFrame = null;
                IsFrameReady = false;
            }
        }

        public (int width, int height) GetFrameDimensions()
        {
            // This would need to be implemented in the platform-specific handler
            // by decoding the current frame
            return (0, 0);
        }
    }

    // Enum for different scaling modes
    public enum VideoScaleMode
    {
        FitCenter,    // Fit entire image, maintain aspect ratio
        FillCenter,   // Fill entire view, may crop, maintain aspect ratio  
        FitXY,        // Stretch to fill, may distort aspect ratio
        CenterCrop,   // Center and crop to fill
        Center        // Center without scaling
    }

}