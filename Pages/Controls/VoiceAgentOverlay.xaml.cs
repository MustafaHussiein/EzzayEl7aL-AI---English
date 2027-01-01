// Pages/Controls/VoiceAgentOverlay.xaml.cs
//
// State is driven directly from VoiceAgentPageModel events.
// Shows ONLY the agent's answer (plus a small status chip while listening / processing).
// The single AI icon is draggable; tapping it toggles listening.

using EzzayEl7aL.PageModels;
using EzzayEl7aL.Services;
using System.Diagnostics;
using System.Globalization;

namespace EzzayEl7aL.Pages.Controls
{
    public partial class VoiceAgentOverlay : Grid
    {
        private const string PositionKey = "AgentBadgePosition";
        private const double Inset = 8;          // must match Dock.Margin in the XAML
        private const double FabSize = 84;       // must match FabHost size in the XAML

        private VoiceAgentPageModel? _vm;
        private CancellationTokenSource? _pulseCts;
        private CancellationTokenSource? _replyCts;

        // shared by every overlay instance (one per page), so a new page starts in the right state
        private static bool s_online = true;
        private static bool s_checkedOnce;

        private bool _online = true;
        private bool _listening;
        private bool _userCheckingServer;

        // fab position: top-left in overlay coordinates + which corner the Dock is anchored to
        private double _fx, _fy, _startFx, _startFy;
        private double _fracX = 1.0, _fracY = 0.90;
        private bool _right = true, _bottom = true, _anchored;
        private DateTime _lastDragEnd = DateTime.MinValue;

        public VoiceAgentOverlay()
        {
            InitializeComponent();
            LoadSavedPosition();
            SizeChanged += (_, _) => ApplyPosition();

            // One overlay lives on every page. It listens to the agent only while its page is on screen,
            // so pages that were closed do not leak subscriptions.
            Loaded += (_, _) => Hook();
            Unloaded += (_, _) => Unhook();
        }

        /// <summary>Called from MainPage code-behind after DI resolves the ViewModel.</summary>
        public void Initialize(VoiceAgentPageModel vm)
        {
            _vm = vm;
            if (IsLoaded) Hook();          // otherwise the Loaded event does it
        }

        private void Hook()
        {
            if (_vm == null) return;
            Unhook();                      // never subscribe twice

            _vm.ListeningStateChanged += OnListeningChanged;
            _vm.TranscriptReady += OnTranscriptReady;
            _vm.CommandReady += OnCommandReady;
            _vm.AgentReply += OnAgentReply;
            _vm.ErrorOccurred += OnError;
            _vm.ServerStatusChanged += OnServerStatusChanged;

            // start in the state the agent is in right now
            _online = s_online;
            _listening = _vm.IsListening;
            SetFabState();
            if (_listening)
            {
                PulseRing.Stroke = new SolidColorBrush(Color.FromArgb("#DC2626"));
                ShowStatus("I am listening...");
                StartPulse();
            }

            if (!s_checkedOnce)
            {
                s_checkedOnce = true;
                _ = _vm.CheckServerAsync();    // loads the models once, when the first page appears
            }
        }

        private void Unhook()
        {
            if (_vm == null) return;
            _vm.ListeningStateChanged -= OnListeningChanged;
            _vm.TranscriptReady -= OnTranscriptReady;
            _vm.CommandReady -= OnCommandReady;
            _vm.AgentReply -= OnAgentReply;
            _vm.ErrorOccurred -= OnError;
            _vm.ServerStatusChanged -= OnServerStatusChanged;
            StopPulse();
        }

        // ── Icon colour states ────────────────────────────────────────────────

        private static Brush Gradient(string from, string to) =>
            new LinearGradientBrush(
                new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(from), 0f),
                    new GradientStop(Color.FromArgb(to), 1f)
                },
                new Point(0, 0), new Point(1, 1));

        private void SetFabState()
        {
            MicButton.Fill = !_online ? Gradient("#6B7280", "#9CA3AF")              // offline: grey
                           : _listening ? Gradient("#DC2626", "#F97316")           // listening: red/orange
                           : Gradient("#7C4DFF", "#00B0FF");                       // idle: purple/blue
        }

        // ── Tap ───────────────────────────────────────────────────────────────

        private async void OnFabTapped(object? sender, TappedEventArgs e)
        {
            if ((DateTime.UtcNow - _lastDragEnd).TotalMilliseconds < 250) return; // tap fired after a drag
            if (_vm == null) return;

            _ = FabHost.ScaleTo(0.92, 60).ContinueWith(_ =>
                MainThread.BeginInvokeOnMainThread(() => _ = FabHost.ScaleTo(1.0, 90)));

            if (!_online)
            {
                // offline: a tap re-checks the server instead of listening
                _userCheckingServer = true;
                ShowStatus("⏳Checking Models...", spinner: true);
                await _vm.CheckServerAsync();
                return;
            }

            await _vm.ToggleListenAsync();
        }

        private void OnReplyTapped(object? sender, TappedEventArgs e) => ReplyBubble.IsVisible = false;

        // ── Dragging (Dock is anchored to the nearest corner, so bubbles always stay on screen) ──

        private (double minX, double maxX, double minY, double maxY) Bounds() =>
            (Inset, Width - FabSize - Inset, Inset, Height - FabSize - Inset);

        private void ApplyPosition()
        {
            if (Width <= 0 || Height <= 0) return;
            var (minX, maxX, minY, maxY) = Bounds();
            if (maxX <= minX || maxY <= minY) return;

            _fx = minX + _fracX * (maxX - minX);
            _fy = minY + _fracY * (maxY - minY);
            UpdateAnchors();
            PlaceDock();
        }

        /// <summary>Anchors the Dock to the corner nearest the icon and puts the bubbles on the roomy side.</summary>
        private void UpdateAnchors()
        {
            bool right = _fx + FabSize / 2 > Width / 2;
            bool bottom = _fy + FabSize / 2 > Height / 2;
            if (_anchored && right == _right && bottom == _bottom) return;

            _anchored = true;
            _right = right;
            _bottom = bottom;

            var h = right ? LayoutOptions.End : LayoutOptions.Start;
            Dock.HorizontalOptions = h;
            Dock.VerticalOptions = bottom ? LayoutOptions.End : LayoutOptions.Start;
            FabHost.HorizontalOptions = h;
            InfoPanel.HorizontalOptions = h;
            foreach (var child in InfoPanel.Children.OfType<View>()) child.HorizontalOptions = h;

            Grid.SetRow(InfoPanel, bottom ? 0 : 1);   // bubbles above the icon when it is low, below when it is high
            Grid.SetRow(FabHost, bottom ? 1 : 0);
            FabHost.VerticalOptions = bottom ? LayoutOptions.End : LayoutOptions.Start;
        }

        private void PlaceDock()
        {
            Dock.TranslationX = _right ? _fx - (Width - Inset - FabSize) : _fx - Inset;
            Dock.TranslationY = _bottom ? _fy - (Height - Inset - FabSize) : _fy - Inset;
        }

        private void OnFabPanUpdated(object? sender, PanUpdatedEventArgs e)
        {
            var (minX, maxX, minY, maxY) = Bounds();
            switch (e.StatusType)
            {
                case GestureStatus.Started:
                    _startFx = _fx;
                    _startFy = _fy;
                    _ = FabHost.ScaleTo(1.12, 80);
                    break;

                case GestureStatus.Running:
                    _fx = Math.Clamp(_startFx + e.TotalX, minX, maxX);
                    _fy = Math.Clamp(_startFy + e.TotalY, minY, maxY);
                    PlaceDock();
                    break;

                case GestureStatus.Completed:
                case GestureStatus.Canceled:
                    _lastDragEnd = DateTime.UtcNow;
                    _ = FabHost.ScaleTo(1.0, 80);

                    double sx = _fx, sy = _fy;
                    UpdateAnchors();
                    PlaceDock();   // keep the icon exactly where it is after re-anchoring

                    double tx = (sx + FabSize / 2) < Width / 2 ? minX : maxX;   // snap to nearest side
                    double ty = Math.Clamp(sy, minY, maxY);

                    new Animation(t =>
                    {
                        _fx = sx + (tx - sx) * t;
                        _fy = sy + (ty - sy) * t;
                        PlaceDock();
                    }, 0, 1, Easing.CubicOut).Commit(this, "AgentSnap", 16, 180, finished: (_, _) =>
                    {
                        _fx = tx; _fy = ty;
                        PlaceDock();
                        _fracX = maxX > minX ? (tx - minX) / (maxX - minX) : 1;
                        _fracY = maxY > minY ? (ty - minY) / (maxY - minY) : 0.9;
                        SavePosition();
                    });
                    break;
            }
        }

        private void LoadSavedPosition()
        {
            try
            {
                var parts = Preferences.Default.Get(PositionKey, "").Split('|');
                if (parts.Length == 2 &&
                    double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var fx) &&
                    double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var fy))
                {
                    _fracX = Math.Clamp(fx, 0, 1);
                    _fracY = Math.Clamp(fy, 0, 1);
                }
            }
            catch { }
        }

        private void SavePosition()
        {
            try
            {
                Preferences.Default.Set(PositionKey,
                    string.Create(CultureInfo.InvariantCulture, $"{_fracX:F4}|{_fracY:F4}"));
            }
            catch { }
        }

        // ── Small helpers ─────────────────────────────────────────────────────

        private void ShowStatus(string text, bool spinner = false)
        {
            StatusLabel.Text = text;
            ProcessingSpinner.IsRunning = spinner;
            ProcessingSpinner.IsVisible = spinner;
            StatusChip.IsVisible = true;
        }

        private void HideStatus()
        {
            StatusChip.IsVisible = false;
            ProcessingSpinner.IsRunning = false;
            ProcessingSpinner.IsVisible = false;
        }

        private void ShowReply(string text)
        {
            HideStatus();
            ReplyLabel.Text = text;
            ReplyBubble.IsVisible = true;

            _replyCts?.Cancel();
            var cts = _replyCts = new CancellationTokenSource();
            _ = Task.Delay(12000, cts.Token).ContinueWith(t =>
            {
                if (!t.IsCanceled)
                    MainThread.BeginInvokeOnMainThread(() => ReplyBubble.IsVisible = false);
            });
        }

        // ── ViewModel event handlers ──────────────────────────────────────────

        private void OnListeningChanged(bool listening)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _listening = listening;
                SetFabState();

                if (listening)
                {
                    _replyCts?.Cancel();
                    ReplyBubble.IsVisible = false;
                    PulseRing.Stroke = new SolidColorBrush(Color.FromArgb("#DC2626"));
                    ShowStatus("I am listening...");
                    StartPulse();
                }
                else
                {
                    PulseRing.Stroke = new SolidColorBrush(Color.FromArgb("#6366F1"));
                    HideStatus();
                    StopPulse();
                }
            });
        }

        // The heard text and the parsed command are NOT shown any more (only the answer is); they go to the log.
        private void OnTranscriptReady(string transcript) =>
            MainThread.BeginInvokeOnMainThread(() => ShowReply(transcript));

        private void OnCommandReady(AgentCommand cmd) => Debug.WriteLine($"⚙️ command: {cmd}");

        private void OnAgentReply(string reply) =>
            Debug.WriteLine($"reply: {reply}");

        private void OnError(string msg) =>
            MainThread.BeginInvokeOnMainThread(() =>
            {
                StopPulse();
                _listening = false;
                SetFabState();
                ShowReply("⚠️ " + msg);
            });

        private void OnServerStatusChanged(bool online, string text)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _online = online;
                s_online = online;
                SetFabState();

                if (_userCheckingServer)
                {
                    _userCheckingServer = false;
                    ShowReply(text);          // only answer the user's own re-check
                }
                else if (online && !_listening)
                {
                    HideStatus();
                }
            });
        }

        // ── Pulse animation ───────────────────────────────────────────────────

        private void StartPulse()
        {
            _pulseCts?.Cancel();
            _pulseCts = new CancellationTokenSource();
            _ = RunPulseAsync(_pulseCts.Token);
        }

        private void StopPulse()
        {
            _pulseCts?.Cancel();
            PulseRing.Opacity = 0;
            PulseRing.Scale = 1;
        }

        private async Task RunPulseAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    PulseRing.Scale = 1;
                    PulseRing.Opacity = 0.75;
                    await PulseRing.ScaleTo(1.5, 700, Easing.SinOut);
                    await PulseRing.FadeTo(0, 200);
                    await Task.Delay(150, ct);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex) { Debug.WriteLine($"Pulse: {ex.Message}"); break; }
            }
        }
    }
}