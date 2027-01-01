using EzzayEl7aL.PageModels;
using Microsoft.Maui.Controls.PlatformConfiguration;
using System.Diagnostics;

namespace EzzayEl7aL.Pages;
[QueryProperty(nameof(ViewModel), "ViewModel")]
public partial class MediaRecord : ContentPage
{
    private MediaRecordManagerPageModel _viewModel;
    public MediaRecordManagerPageModel ViewModel
    {
        get => _viewModel;
        set
        {
            _viewModel = value;
            BindingContext = _viewModel; // ✅ Bind here, when Shell sets it
            Debug.WriteLine("✅ ViewModel injected via Shell and bound to BindingContext");
        }
    }
#if ANDROID
    private AndroidX.Camera.View.PreviewView nativePreviewView;
    private bool cameraViewInitialized = false;
#endif

    public MediaRecord()
    {
        try
        {
            Debug.WriteLine("🏗️ MediaRecord constructor starting...");

            InitializeComponent();

            Debug.WriteLine("✅ InitializeComponent completed");

            // ✅ CRITICAL: Defensive initialization
            try
            {
                ConfigurePlatformUI();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ ConfigurePlatformUI error (non-fatal): {ex.Message}");
            }

            try
            {
                SetupCustomControlEvents();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ SetupCustomControlEvents error (non-fatal): {ex.Message}");
            }

            Debug.WriteLine("✅ MediaRecord constructor completed");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ FATAL: MediaRecord constructor error: {ex.Message}");
            Debug.WriteLine($"Stack: {ex.StackTrace}");

            // Don't throw - try to recover
            DisplayAlert("Error", "Failed to initialize recording page", "OK");
        }
    }

    private void SetupPlaybackMode()
    {
        try
        {
            Debug.WriteLine("🎬 Setting up playback mode");

            // Update title and status
            Title = "Playback Mode";

//#if ANDROID
//            // For Android, we might want to hide the local camera preview during playback
//            if (LocalCameraPreview != null)
//            {
//                LocalCameraPreview.IsVisible = false;
//            }
//#endif
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error setting up playback mode: {ex.Message}");
        }
    }

    private void SetupCustomControlEvents()
    {
        try
        {
//#if ANDROID
//        // ✅ CRITICAL: Null check BEFORE accessing
//        if (LocalCameraPreview != null)
//        {
//            LocalCameraPreview.NativeViewReady += OnCameraPreviewReady;
//            Debug.WriteLine("✅ Subscribed to CameraPreviewView NativeViewReady event");
//        }
//        else
//        {
//            Debug.WriteLine("⚠️ LocalCameraPreview is NULL - cannot subscribe to events");
//        }
//#else
//            Debug.WriteLine("ℹ️ Not Android - skipping camera preview setup");
//#endif
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error setting up custom control events: {ex.Message}");
            // Don't throw - non-fatal
        }
    }


#if ANDROID
    private void OnCameraPreviewReady(object sender, AndroidX.Camera.View.PreviewView previewView)
    {
        nativePreviewView = previewView;
        cameraViewInitialized = true;

        ViewModel?.SetLocalPreviewView(previewView);
    }
#endif

    private void ConfigurePlatformUI()
    {
        try
        {
#if WINDOWS
            // Windows configuration
            if (MobileControlsSection != null)
                MobileControlsSection.IsVisible = false;
#endif
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error configuring platform UI: {ex.Message}");
        }
    }

    protected override void OnAppearing()
    {
        try
        {
            base.OnAppearing();

            // ✅ CRITICAL: Check ViewModel exists BEFORE accessing properties
            if (ViewModel == null)
            {
                Debug.WriteLine("⚠️ ViewModel is NULL in OnAppearing - initializing default");
                // Don't verify UI state if ViewModel is null
                return;
            }

            Debug.WriteLine($"👋 MediaRecord page appearing");

            // Only verify UI state if ViewModel exists
            VerifyUIState();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error in OnAppearing: {ex.Message}");
            Debug.WriteLine($"Stack: {ex.StackTrace}");
        }
    }

    protected override void OnDisappearing()
    {
        try
        {
            base.OnDisappearing();
            // Stop recording when leaving recording mode
            if (ViewModel?.IsRecording == true)
            {
                Debug.WriteLine("🛑 Stopping recording on page disappear");
                ViewModel.StopVideoRecordCommand.Execute(null);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error during cleanup: {ex.Message}");
        }
    }

    protected override bool OnBackButtonPressed()
    {
        try
        {
            Debug.WriteLine("🔙 Back button pressed");
            // In recording mode, ensure recording is stopped
            if (ViewModel?.IsRecording == true)
            {
                ViewModel.StopVideoRecordCommand.Execute(null);
                Debug.WriteLine("🛑 Video recording stopped via back button");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error handling back button: {ex.Message}");
        }

        return base.OnBackButtonPressed();
    }

    public void VerifyUIState()
    {
        try
        {
            Debug.WriteLine("🔍 Verifying UI state:");
            Debug.WriteLine($"  BindingContext: {BindingContext?.GetType().Name}");
            Debug.WriteLine($"  Video recording: {ViewModel?.IsRecording}");
            Debug.WriteLine($"  Current playback ID: {ViewModel?.CurrentPlaybackId}");

#if ANDROID
            Debug.WriteLine($"  Platform: Android");
            Debug.WriteLine($"  Camera view initialized: {cameraViewInitialized}");
            Debug.WriteLine($"  Native PreviewView null: {nativePreviewView == null}");
            //Debug.WriteLine($"  LocalCameraPreview null: {LocalCameraPreview == null}");
            //Debug.WriteLine($"  LocalCameraPreview visible: {LocalCameraPreview?.IsVisible}");
            Debug.WriteLine($"  Mobile controls visible: {MobileControlsSection?.IsVisible}");
#elif WINDOWS
            Debug.WriteLine($"  Platform: Windows");
            Debug.WriteLine($"  Mobile controls visible: {MobileControlsSection?.IsVisible}");
#else
            Debug.WriteLine($"  Platform: iOS");
            Debug.WriteLine($"  Mobile controls visible: {MobileControlsSection?.IsVisible}");
#endif
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error in UI state verification: {ex.Message}");
        }
    }

    // Helper method to switch between recording and playback modes
    public void SwitchToPlaybackMode(int recordingId)
    {
        try
        {
            Debug.WriteLine($"🎬 Switching to playback mode for recording {recordingId}");

            // This would be called if we need to dynamically switch modes
            // Currently, the mode is set during construction

            if (ViewModel != null)
            {
                ViewModel.CurrentPlaybackId = recordingId;
                SetupPlaybackMode();
                ConfigurePlatformUI();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error switching to playback mode: {ex.Message}");
        }
    }
}