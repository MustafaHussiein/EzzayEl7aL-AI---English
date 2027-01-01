using EzzayEl7aL.Models;
using EzzayEl7aL.PageModels;
using EzzayEl7aL.Services;
using System.Diagnostics;

namespace EzzayEl7aL.Pages;

[QueryProperty(nameof(ViewModel), "ViewModel")]
[QueryProperty(nameof(VideoFrames), "VideoFrames")]
[QueryProperty(nameof(AudioBytes), "AudioBytes")]
public partial class MediaRecordPlay : ContentPage
{
    private System.Timers.Timer _playbackTimer;
    private int _bytesPlayed = 0;
    private bool _isCurrentlyPlaying = false;
    private List<byte> _activeAudioFullBuffer; // Stores original audio for seeking
    private Button _activePlayBtn;
    private bool firstTimePlay = true;
    private Slider _currentSlider;
    private Label _currentTimeLabel;

    // ✅ CRITICAL: Frame size is 40 bytes
    private const int FRAME_SIZE = 40;
    private const double FRAME_DURATION_MS = 40.0; // 20ms per frame
    private MediaRecordPlayManagerPageModel _viewModel;
    public MediaRecordPlayManagerPageModel ViewModel
    {
        get => _viewModel;
        set
        {
            _viewModel = value;
            BindingContext = _viewModel; // ✅ Bind here, when Shell sets it
            Debug.WriteLine("✅ ViewModel injected via Shell and bound to BindingContext");
        }
    }
    public List<byte[]> VideoFrames { get; set; }
    public List<byte> AudioBytes { get; set; }

    public MediaRecordPlay()
    {
        try
        {
            InitializeComponent();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error in MediaRecord_Play constructor: {ex.Message}");
            throw;
        }
    }
    private async void OnPlayPauseAudioClicked(object sender, EventArgs e)
    {
        _activePlayBtn = (Button)sender;

        if (_isCurrentlyPlaying)
        {
            // Functionality 1: Pause and Change Icon
            MediaHw.Pause_Play(true);
            ViewModel.VideoRecordInstance.PausePlay();
            _isCurrentlyPlaying = false;
            _playbackTimer?.Stop();
            _activePlayBtn.Text = "▶";
        }
        else
        {
            var parentGrid = _activePlayBtn.Parent as Grid;
            var stack = parentGrid?.Parent as VerticalStackLayout;
            _currentSlider = parentGrid?.FindByName<Slider>("MediaSlider");
            _currentTimeLabel = stack?.FindByName<Label>("TimeLabel");

            // Functionality 1: Start/Resume and Change Icon
            _activePlayBtn.Text = "⏸";
            if (firstTimePlay)
            {
                await StartPlayback(VideoFrames, AudioBytes);
                firstTimePlay = false;
            }
            else
            {
                MediaHw.Pause_Play(false);
                ViewModel.VideoRecordInstance.PausePlay();
                _isCurrentlyPlaying = true;
                _playbackTimer?.Start();
            }
        }
    }

    // ✅ FIXED: Functionality 2: Manual Seeker Change - 40-byte frame alignment
    private async void OnSliderDragCompleted(object sender, EventArgs e)
    {
        _currentSlider = sender as Slider;
        // Ensure both buffers and the slider exist
        if (_activeAudioFullBuffer == null || _currentSlider == null || VideoFrames == null) return;

        // 1. Calculate the percentage ratio from the slider
        double ratio = _currentSlider.Value / 100.0;

        // 2. Audio Seek: Align to 40-byte G.729 frame boundary
        int seekByteIndex = (int)(ratio * _activeAudioFullBuffer.Count);
        seekByteIndex = (seekByteIndex / FRAME_SIZE) * FRAME_SIZE;
        _bytesPlayed = seekByteIndex;

        // Slice audio: Skip seekByteIndex and the 1-byte control flag (+1)
        var seekedAudioBuffer = _activeAudioFullBuffer.Skip(seekByteIndex + 1).ToList();

        // 3. Video Seek: Calculate frame index based on 10 FPS
        // Since video and audio are recorded together, we use the same ratio
        int seekFrameIndex = (int)(ratio * VideoFrames.Count);

        // Slice video frames
        var seekedVideoFrames = VideoFrames.Skip(seekFrameIndex).ToList();

        // 4. Hardware Reset & Clear State
        await ViewModel.StopPlayback();
        await Task.Delay(250); // Small wait to ensure hardware registers are flushed

        // 5. Resume Playback with both seeked buffers
        // Note: Passing 'true' for the skipped/seeked flag to bypass initial flag-byte logic
        await ViewModel.PlayRecording(seekedVideoFrames, seekedAudioBuffer, true);

        // 6. Update UI State
        _isCurrentlyPlaying = true;
        _playbackTimer?.Start();

        if (_activePlayBtn != null)
            _activePlayBtn.Text = "⏸";

        System.Diagnostics.Debug.WriteLine($"🎬 Seeked to: {seekFrameIndex} frame | 🎵 {seekByteIndex} bytes");
    }

    // The audio is PCM: 8 kHz, 16-bit, mono = 16 bytes per millisecond.
    private const int BytesPerMs = 16;

    private void StartSeekerLogic(int totalBytes)
    {
        _playbackTimer?.Stop();
        _isCurrentlyPlaying = true;

        // Timer matches frame duration (20ms)
        _playbackTimer = new System.Timers.Timer(FRAME_DURATION_MS);
        long lastTick = Environment.TickCount64;
        _playbackTimer.Elapsed += (s, e) =>
        {
            // ✅ Each tick represents one frame (40 bytes)
            // Use the real elapsed time: timers fire late.
            long now = Environment.TickCount64;
            long elapsed = now - lastTick;
            lastTick = now;
            if (elapsed > 200) elapsed = FRAME_SIZE;   // first tick after a pause
            _bytesPlayed = Math.Min(totalBytes, _bytesPlayed + (int)elapsed * BytesPerMs);

            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_currentSlider != null)
                {
                    // Update slider position
                    _currentSlider.Value = ((double)_bytesPlayed / totalBytes) * 100;
                }

                if (_currentTimeLabel != null)
                {
                    // Calculate time based on frames: (bytesPlayed / 40) * 20ms
                    double timeSeconds = _bytesPlayed / (BytesPerMs * 1000.0);
                    _currentTimeLabel.Text = TimeSpan.FromSeconds(timeSeconds).ToString(@"mm\:ss");
                }
            });

            // Functionality 3: Reinitialize at end
            if (_bytesPlayed >= totalBytes)
            {
                ((System.Timers.Timer)s!).Stop();
                MainThread.BeginInvokeOnMainThread(ResetUI);
            }
        };
        _playbackTimer.Start();
    }

    private void ResetUI()
    {
        _playbackTimer?.Stop();
        _isCurrentlyPlaying = false;
        _bytesPlayed = 0;
        firstTimePlay = true;
        if (_currentSlider != null) _currentSlider.Value = 0;
        if (_currentTimeLabel != null) _currentTimeLabel.Text = "00:00";
        if (_activePlayBtn != null) _activePlayBtn.Text = "▶";
    }

    protected override async void OnAppearing()
    {
        try
        {
            base.OnAppearing();
            VerifyUIState();
            // Give the UI time to fully load
            await Task.Delay(500);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error in OnAppearing: {ex.Message}");
        }
    }

    protected override void OnDisappearing()
    {
        try
        {
            base.OnDisappearing();
            Debug.WriteLine($"👋 MediaRecord_Play page disappearing");

            // Stop playback when leaving
            if (ViewModel?.IsPlaying == true)
            {
                Debug.WriteLine("🛑 Stopping playback on page disappear");
                StopPlayback();
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error during cleanup: {ex.Message}");
        }
    }

    private async Task StartPlayback(List<byte[]> frames, List<byte> audio)
    {
        try
        {
            _isCurrentlyPlaying = true;
            ViewModel.IsPlaying = true;
            _activeAudioFullBuffer = new List<byte>(AudioBytes);
            if (VideoFrames == null && AudioBytes == null)
            {
                await DisplayAlert("Error", "Recording not found.", "OK");
                //await GoBackToChat();
                return;
            }
            StartSeekerLogic(audio.Count);
            bool success = await ViewModel.PlayRecording(frames, audio);

            if (!success)
            {
                await DisplayAlert("Playback Error", "Failed to start playback.", "OK");
                //await GoBackToChat();
                return;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error starting playback: {ex.Message}");
            await DisplayAlert("Playback Error", "An error occurred while starting playback.", "OK");
        }
    }

    private void StopPlayback()
    {
        try
        {
            ViewModel.StopPlayback();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error stopping playback: {ex.Message}");
        }
    }

    public void VerifyUIState()
    {
        try
        {
            Debug.WriteLine("🔍 Verifying UI state:");
            Debug.WriteLine($"  BindingContext: {BindingContext?.GetType().Name}");
            Debug.WriteLine($"  Is playing: {ViewModel?.IsPlaying}");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"❌ Error in UI state verification: {ex.Message}");
        }
    }
}