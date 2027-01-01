using EzzayEl7aL.PageModels;
using EzzayEl7aL.Pages.Controls;
using EzzayEl7aL.Services;
using System.Diagnostics;

#if ANDROID
using AndroidX.Camera.View;
#endif

namespace EzzayEl7aL.Pages;

[QueryProperty(nameof(ViewModel), "ViewModel")]
public partial class MediaCall : ContentPage
{
    private MediaCallManagerPageModel? _viewModel;

    public MediaCallManagerPageModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (_viewModel != null)
                _viewModel.CallEnded -= OnRemoteCallEnded;   // unsubscribe old

            _viewModel = value;
            BindingContext = _viewModel;

            if (_viewModel != null)
                _viewModel.CallEnded += OnRemoteCallEnded;   // subscribe new
        }
    }

#if ANDROID
    private AndroidX.Camera.View.PreviewView? nativePreviewView;
    private bool cameraViewInitialized = false;
#endif

    public MediaCall()
    {
        InitializeComponent();
    }

    // ════════════════════════════════════════════════════════════════════
    //  BUTTON HANDLERS
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Start / already in audio call — highlight button while active.</summary>
    private async void OnAudioCallTapped(object sender, EventArgs e)
    {
        if (_viewModel == null) return;
        try
        {
            if (_viewModel.IsAudioCalling)
            {
                Debug.WriteLine("🎵 Audio call already active");
                return;
            }
            AudioCallButton.BackgroundColor = Color.FromArgb("#15803D");
            await _viewModel.StartAudioCall();
        }
        catch (Exception ex) { Debug.WriteLine($"❌ AudioCall: {ex.Message}"); }
    }

    /// <summary>Start / already in video call.</summary>
    private async void OnVideoCallTapped(object sender, EventArgs e)
    {
        if (_viewModel == null) return;
        try
        {
            if (_viewModel.IsVideoCalling)
            {
                Debug.WriteLine("📹 Video call already active");
                return;
            }
            VideoCallButton.BackgroundColor = Color.FromArgb("#1D4ED8");
            await _viewModel.StartVideoCall();
        }
        catch (Exception ex) { Debug.WriteLine($"❌ VideoCall: {ex.Message}"); }
    }

    /// <summary>Red end-call button — stops everything and pops back to chat.</summary>
    private async void OnEndCallTapped(object sender, EventArgs e)
    {
        try
        {
            await EndCallAndNavigateBackAsync();
        }
        catch (Exception ex) { Debug.WriteLine($"❌ EndCall: {ex.Message}"); }
    }

    // ── Mute ──────────────────────────────────────────────────────────────
    private void OnMuteButtonPointerEntered(object sender, PointerEventArgs e) =>
        MuteButtonTooltip.IsVisible = true;
    private void OnMuteButtonPointerExited(object sender, PointerEventArgs e) =>
        MuteButtonTooltip.IsVisible = false;
    private void OnMuteButtonPressed(object sender, PointerEventArgs e) =>
        MuteButton.BackgroundColor = Color.FromArgb("#374151");
    private void OnMuteButtonReleased(object sender, PointerEventArgs e) =>
        MuteButton.BackgroundColor = Color.FromArgb("#2C3E50");
    private async void OnMuteButtonTapped(object sender, EventArgs e)
    {
        try
        {
            if (_viewModel != null) await _viewModel.MuteAudioCall();
        }
        catch (Exception ex) { Debug.WriteLine($"❌ Mute: {ex.Message}"); }
    }

    // ── Switch Camera ─────────────────────────────────────────────────────
    private void OnSwitchCameraButtonPointerEntered(object sender, PointerEventArgs e) =>
        SwitchCameraButtonTooltip.IsVisible = true;
    private void OnSwitchCameraButtonPointerExited(object sender, PointerEventArgs e) =>
        SwitchCameraButtonTooltip.IsVisible = false;
    private void OnSwitchCameraButtonPressed(object sender, PointerEventArgs e) =>
        SwitchCameraButton.BackgroundColor = Color.FromArgb("#374151");
    private void OnSwitchCameraButtonReleased(object sender, PointerEventArgs e) =>
        SwitchCameraButton.BackgroundColor = Color.FromArgb("#2C3E50");
    private async void OnSwitchCameraButtonTapped(object sender, EventArgs e)
    {
        if (_viewModel != null) await _viewModel.SwitchCamera();
    }

#if ANDROID
    private void OnCameraPreviewReady(object sender, AndroidX.Camera.View.PreviewView previewView)
    {
        nativePreviewView = previewView;
        cameraViewInitialized = true;
        _viewModel?.SetLocalPreviewView(previewView);
    }
#endif

    // ════════════════════════════════════════════════════════════════════
    //  REMOTE CALL ENDED  ← KEY FIX
    //  MediaCallManagerPageModel raises CallEnded when the other side
    //  sends the 0x11 hang-up signal (StopCallByAnotherSide).
    //  We navigate back here instead of inside the ViewModel so we have
    //  access to Navigation.
    // ════════════════════════════════════════════════════════════════════

    private void OnRemoteCallEnded()
    {
        MainThread.BeginInvokeOnMainThread(async () =>
        {
            Debug.WriteLine("📴 Remote call ended — navigating back");
            await NavigateBackAsync();
        });
    }

    // ════════════════════════════════════════════════════════════════════
    //  PAGE LIFECYCLE
    // ════════════════════════════════════════════════════════════════════

    protected override void OnAppearing()
    {
        base.OnAppearing();
        UpdateButtonColors();
        Debug.WriteLine($"👋 MediaCall appearing  video={_viewModel?.IsVideoCalling}  audio={_viewModel?.IsAudioCalling}");
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();

        // Unsubscribe to avoid leaks when page is destroyed
        if (_viewModel != null)
            _viewModel.CallEnded -= OnRemoteCallEnded;

        // Safety stop — if the user navigates away without pressing End Call
        if (_viewModel?.IsVideoCalling == true)
            _ = _viewModel.StopVideoCall();
        else if (_viewModel?.IsAudioCalling == true)
            _ = _viewModel.StopAudioCall();
    }

    protected override bool OnBackButtonPressed()
    {
        _ = EndCallAndNavigateBackAsync();
        return true; // handled
    }

    // ════════════════════════════════════════════════════════════════════
    //  HELPERS
    // ════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Stops the active call then pops back to the previous page (Chat).
    /// Single path for: End Call button, back button, remote hang-up.
    /// </summary>
    private async Task EndCallAndNavigateBackAsync()
    {
        try
        {
            if (_viewModel != null)
            {
                if (_viewModel.IsVideoCalling)
                    await _viewModel.StopVideoCall();
                else if (_viewModel.IsAudioCalling)
                    await _viewModel.StopAudioCall();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"⚠️ EndCall stop error: {ex.Message}");
        }

        await NavigateBackAsync();
    }

    private async Task NavigateBackAsync()
    {
        try
        {
            // Shell GoToAsync("..") goes up one level
            if (Shell.Current != null)
                await Shell.Current.GoToAsync("..");
            else
                await Navigation.PopAsync();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"⚠️ Navigation back error: {ex.Message}");
            try { await Navigation.PopAsync(); } catch { }
        }
    }

    private void UpdateButtonColors()
    {
        if (_viewModel == null) return;
        AudioCallButton.BackgroundColor = _viewModel.IsAudioCalling
            ? Color.FromArgb("#15803D") : Color.FromArgb("#16A34A");
        VideoCallButton.BackgroundColor = _viewModel.IsVideoCalling
            ? Color.FromArgb("#1D4ED8") : Color.FromArgb("#2563EB");
    }

    public void VerifyUIState()
    {
        Debug.WriteLine($"🔍 MediaCall  video={_viewModel?.IsVideoCalling}  audio={_viewModel?.IsAudioCalling}  ip={_viewModel?.TargetIp}");
    }
}