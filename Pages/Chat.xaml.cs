using CommunityToolkit.Mvvm.Input;
using EzzayEl7aL.Models;
using EzzayEl7aL.Services;
using System.Diagnostics;
using Message = EzzayEl7aL.Models.Message;
using ViewExtensions = Microsoft.Maui.Controls.ViewExtensions;

namespace EzzayEl7aL.Pages
{
    public partial class Chat : ContentPage
    {
        private readonly ChatPageModel _chatPageModel;
        private Slider _currentSlider;
        private Label _currentTimeLabel;
        private System.Timers.Timer _playbackTimer;
        private int _bytesPlayed = 0;
        private bool _isCurrentlyPlaying = false;
        private List<byte> _activeAudioFullBuffer; // Stores original audio for seeking
        private Button _activePlayBtn;
        private bool firstTimePlay = true;
        private Message currentMsg;
        // true while the call/record page is pushed on top of Chat, so the voice agent keeps the chat context
        private bool _goingToMediaPage;

        // ✅ CRITICAL: Frame size is 40 bytes
        private const int FRAME_SIZE = 40;
        private const double FRAME_DURATION_MS = 40.0; // 20ms per frame

        public Chat(ContactManagerPageModel selectedContact, ChatPageModel vm)
        {
            InitializeComponent();
            HookAndroidMicTouch();
            BindingContext = _chatPageModel = vm;
            _chatPageModel.Contact = selectedContact;

            // ✅ Setup MediaManager connections
            _chatPageModel.MediaRecordManager.setContact(selectedContact);
            _chatPageModel.MediaCallManager.setContact(selectedContact);
            MediaManager.setmediaCallManager(_chatPageModel.MediaCallManager);
            MediaManager.setmediaRecordManager(_chatPageModel.MediaRecordManager);

            ContactLabel.Text = $"{_chatPageModel.Contact.Name}";

            // ✅ Subscribe to events FIRST
            SubscribeToContactEvents();

            // ✅ CRITICAL: Load messages AFTER page appears, not in constructor
            Loaded += async (s, e) => await LoadMessageHistoryAsync();
        }

        private async void OnPlayPauseAudioClicked(object sender, EventArgs e)
        {
            _activePlayBtn = (Button)sender;
            var message = (Message)_activePlayBtn.BindingContext;

            if (_isCurrentlyPlaying && message == currentMsg)
            {
                // Functionality 1: Pause and Change Icon
                MediaHw.Pause_Play(true);
                _isCurrentlyPlaying = false;
                _playbackTimer?.Stop();
                _activePlayBtn.Text = "▶";
            }
            else
            {
                var parentGrid = _activePlayBtn.Parent as Grid;
                var stack = parentGrid?.Parent as VerticalStackLayout;
                _currentSlider = parentGrid?.FindByName<Slider>("AudioSlider");
                _currentTimeLabel = stack?.FindByName<Label>("PlayTimeLabel");

                // Functionality 1: Start/Resume and Change Icon
                _activePlayBtn.Text = "⏸";
                if (firstTimePlay || message != currentMsg)
                {
                    _bytesPlayed = 0;
                    await PlayRecording(message);
                    firstTimePlay = false;
                    currentMsg = message;
                }
                else
                {
                    MediaHw.Pause_Play(false);
                    _isCurrentlyPlaying = true;
                    _playbackTimer?.Start();
                }
            }
        }

        // ✅ FIXED: Functionality 2: Manual Seeker Change - 40-byte frame alignment
        private async void OnSliderDragCompleted(object sender, EventArgs e)
        {
            if (_activeAudioFullBuffer == null || _currentSlider == null) return;

            double ratio = _currentSlider.Value / 100.0;
            int seekByteIndex = (int)(ratio * _activeAudioFullBuffer.Count);

            await Task.Delay(200);
            seekByteIndex = (seekByteIndex / FRAME_SIZE) * FRAME_SIZE;
            _bytesPlayed = seekByteIndex;

            // ✅ Slice the buffer
            var seekedBuffer = _activeAudioFullBuffer.Skip(seekByteIndex + 1).ToList();

            // ✅ FIX: Stop, Wait, and Clear Hardware State
            await _chatPageModel.MediaRecordPlayManager.StopPlayback();
            await Task.Delay(200); // Increased delay to ensure hardware buffers clear

            // ✅ PLAY: Use the 'skipped' parameter as true to skip flag-byte logic
            await _chatPageModel.MediaRecordPlayManager.PlayRecording(null, seekedBuffer, true);

            _isCurrentlyPlaying = true;
            _playbackTimer?.Start();

            if (_activePlayBtn != null) _activePlayBtn.Text = "⏸";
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

        // ========== ICON BUTTON EVENT HANDLERS ==========
        #region Audio Record Button Events
        private void OnAudioRecordPointerPressed(object sender, PointerEventArgs e)
        {
            OnAudioPressed(sender, e);
        }
        private void OnAudioRecordPointerReleased(object sender, PointerEventArgs e)
        {
            OnAudioReleased(sender, e);
        }
        #endregion

        // ========== ORIGINAL FUNCTIONALITY (PRESERVED) ==========
        private async Task LoadMessageHistoryAsync()
        {
            try
            {
                System.Diagnostics.Debug.WriteLine("📥 Loading message history...");
                var sw = Stopwatch.StartNew();

                var history = await Task.Run(async () =>
                    await _chatPageModel.Storage.LoadMessagesAsync(_chatPageModel.Contact.Id.ToString())
                );

                System.Diagnostics.Debug.WriteLine($"⏱️ Loaded {history.Count} messages in {sw.ElapsedMilliseconds}ms");

                _chatPageModel.Messages.Clear();

                int recentCount = Math.Min(50, history.Count);
                var recentMessages = history.Skip(Math.Max(0, history.Count - recentCount)).ToList();

                foreach (var message in recentMessages)
                {
                    SetupMessageCommands(message);
                    _chatPageModel.Messages.Add(message);
                }

                ScrollToBottom();

                if (history.Count > 50)
                {
                    _ = Task.Run(() => LoadOlderMessagesInBackground(history.Take(history.Count - 50).ToList()));
                }

                System.Diagnostics.Debug.WriteLine($"✅ Displayed {recentMessages.Count} recent messages");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error loading history: {ex.Message}");
            }
        }

        private void SetupMessageCommands(Message message)
        {
            if (message.Type == MessageType.Recording)
            {
                message.PlayCommand = new Command(async () => await PlayRecording(message));
            }
            else if (message.Type == MessageType.File)
            {
                message.OpenFileCommand = new Command(async () => await OpenFile(message));
            }
        }

        private async Task LoadOlderMessagesInBackground(List<Message> olderMessages)
        {
            await Task.Delay(500);

            foreach (var message in olderMessages)
            {
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    SetupMessageCommands(message);
                    _chatPageModel.Messages.Insert(0, message);
                });

                await Task.Delay(10);
            }

            System.Diagnostics.Debug.WriteLine($"✅ Loaded {olderMessages.Count} older messages in background");
        }

        private void SubscribeToContactEvents()
        {
            if (!_chatPageModel.IsSubscribedToEvents)
            {
                if (!MediaManager.IsInitialized)
                    MediaManager.InitializeSingletonServices();
                MediaManager.MessageReceived += OnMessageReceivedForContact;
                MediaManager.FileReceived += OnFileReceivedForContact;
                MediaManager.CallEventOccurred += OnCallEventForContact;
                _chatPageModel.MediaRecordManager.RecordingCompleted += OnRecordingCompleted;
                _chatPageModel.MediaRecordManager.RecordingSent += OnRecordingSent;

                _chatPageModel.IsSubscribedToEvents = true;
                VoiceAgentBridge.SendTextMessage = async (contact, text) =>
                {
                    // _chatPageModel is the ChatPageModel bound to this page
                    // Just call whatever method sends a text message in your Chat page
                    // e.g. if you have a SendMessageCommand:
                    if (_chatPageModel != null && !string.IsNullOrWhiteSpace(text))
                    {
                        // Option A: if ChatPageModel has a text input property + send command:
                        // _chatPageModel.MessageText = text;
                        // _chatPageModel.SendMessageCommand.Execute(null);

                        var message = new Message
                        {
                            Type = MessageType.Text,
                            Text = text,
                            IsFromSender = true,
                            Timestamp = DateTime.Now,
                            DeliveryStatus = MessageDeliveryStatus.Sending,
                            DeliveryStatusText = "Sending..."
                        };
                        _chatPageModel.Messages.Add(message);
                        ChatInput.Text = string.Empty;

                        bool delivered = await MediaManager.SendTextMessageAsync(text, contact.IPAddress);
                        message.FromIP = _chatPageModel.Contact.IPAddress;

                        if (delivered)
                        {
                            message.DeliveryStatus = MessageDeliveryStatus.Delivered;
                            message.DeliveryStatusText = "Delivered";
                        }
                        else
                        {
                            message.DeliveryStatus = MessageDeliveryStatus.Failed;
                            message.DeliveryStatusText = "Failed";
                        }
                        await _chatPageModel.Storage.SaveMessageAsync(_chatPageModel.Contact.Id.ToString(), message);
                        ScrollToBottom();
                    }
                };
                System.Diagnostics.Debug.WriteLine($"✅ Chat subscribed to events for {_chatPageModel.Contact.IPAddress}");
            }
        }

        private void UnsubscribeFromContactEvents()
        {
            if (_chatPageModel.IsSubscribedToEvents)
            {
                MediaManager.MessageReceived -= OnMessageReceivedForContact;
                MediaManager.FileReceived -= OnFileReceivedForContact;
                MediaManager.CallEventOccurred -= OnCallEventForContact;
                _chatPageModel.MediaRecordManager.RecordingCompleted -= OnRecordingCompleted;
                _chatPageModel.MediaRecordManager.RecordingSent -= OnRecordingSent;
                _chatPageModel.IsSubscribedToEvents = false;
                System.Diagnostics.Debug.WriteLine($"✅ Chat unsubscribed from events for {_chatPageModel.Contact.IPAddress}");
            }
        }

        private void OnMessageReceivedForContact(Message message)
        {
            if (message.FromIP != _chatPageModel.Contact.IPAddress)
                return;
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                _chatPageModel.Messages.Add(message);
                await _chatPageModel.Storage.SaveMessageAsync(_chatPageModel.Contact.Id.ToString(), message);
                ScrollToBottom();
            });
        }

        private void OnRecordingSent(RecordingCompletedProperties e)
        {
            StopRecordingUi();
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    var existingMessage = _chatPageModel.Messages.FirstOrDefault(m =>
                        m.Type == MessageType.Recording &&
                        m.RecordingId == e.RecordingId &&
                        m.IsFromSender == true);

                    if (existingMessage != null)
                    {
                        existingMessage.DeliveryStatus = MessageDeliveryStatus.Sent;
                        existingMessage.RecordingFileName = e.RecordingFileName;
                        System.Diagnostics.Debug.WriteLine($"Updated existing sent recording message: {e.RecordingId}");
                        return;
                    }

                    var message = new Models.Message
                    {
                        Type = MessageType.Recording,
                        IsFromSender = true,
                        FromIP = _chatPageModel.Contact.IPAddress,
                        Timestamp = DateTime.Now,
                        RecordingId = e.RecordingId,
                        RecordingFileName = e.RecordingFileName,
                        HasVideo = e.HasVideo,
                        HasAudio = e.HasAudio,
                        VideoFrameCount = e.VideoFrameCount,
                        AudioDataSize = e.AudioDataSize,
                        Duration = EstimateRecordingDuration(e.AudioDataSize),
                        Text = "Recording sent",
                        DeliveryStatus = MessageDeliveryStatus.Sent
                    };

                    message.PlayCommand = new Command(async () => await PlayRecording(message));

                    _chatPageModel.Messages.Add(message);
                    _chatPageModel.Storage.SaveMessageAsync(_chatPageModel.Contact.Id.ToString(), message);
                    ScrollToBottom();
                    System.Diagnostics.Debug.WriteLine($"Added sent recording to chat: {e.RecordingId}");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Error adding sent recording: {ex.Message}");
                }
            });
        }

        private void OnRecordingReceivedForContact(Message message)
        {
            if (message.FromIP != _chatPageModel.Contact.IPAddress)
                return;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    message.PlayCommand = new Command(async () => await PlayRecording(message));
                    _chatPageModel.Messages.Add(message);
                    ScrollToBottom();
                    System.Diagnostics.Debug.WriteLine($"🎬 Added received recording from {message.FromIP} to chat UI");
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"❌ Error adding recording to UI: {ex.Message}");
                }
            });
        }

        private async void OnRecordingCompleted(RecordingCompletedProperties e)
        {
            try
            {
                // ObservableCollection bound to the UI must be changed on the UI thread
                await MainThread.InvokeOnMainThreadAsync(() =>
                {
                    System.Diagnostics.Debug.WriteLine($"=== RECORDING COMPLETED DEBUG ===");
                    System.Diagnostics.Debug.WriteLine($"Recording ID: {e.RecordingId}");

                    var message = new Message
                    {
                        Type = MessageType.Recording,
                        IsFromSender = false,
                        Timestamp = DateTime.Now,
                        RecordingId = e.RecordingId,
                        RecordingFileName = e.RecordingFileName,
                        HasVideo = e.HasVideo,
                        HasAudio = e.HasAudio,
                        VideoFrameCount = e.VideoFrameCount,
                        AudioDataSize = e.AudioDataSize,
                        Duration = EstimateRecordingDuration(e.AudioDataSize),
                        Text = $"Recording received",
                        DeliveryStatus = MessageDeliveryStatus.Delivered,
                        FromIP = e.SenderIP
                    };

                    message.PlayCommand = new Command(async () => await PlayRecording(message));
                    _chatPageModel.Messages.Add(message);
                    ScrollToBottom();
                    System.Diagnostics.Debug.WriteLine($"=== END RECORDING DEBUG ===");
                });
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"Error in OnRecordingCompleted: {ex.Message}");
            }
        }

        private async void OnSendMessage(object sender, EventArgs e)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(ChatInput.Text))
                {
                    string messageText = ChatInput.Text.Trim();

                    var message = new Message
                    {
                        Type = MessageType.Text,
                        Text = messageText,
                        IsFromSender = true,
                        Timestamp = DateTime.Now,
                        DeliveryStatus = MessageDeliveryStatus.Sending,
                        DeliveryStatusText = "Sending..."
                    };
                    _chatPageModel.Messages.Add(message);
                    ChatInput.Text = string.Empty;

                    bool delivered = await MediaManager.SendTextMessageAsync(messageText, _chatPageModel.Contact.IPAddress);
                    message.FromIP = _chatPageModel.Contact.IPAddress;

                    if (delivered)
                    {
                        message.DeliveryStatus = MessageDeliveryStatus.Delivered;
                        message.DeliveryStatusText = "Delivered";
                    }
                    else
                    {
                        message.DeliveryStatus = MessageDeliveryStatus.Failed;
                        message.DeliveryStatusText = "Failed";
                    }
                    await _chatPageModel.Storage.SaveMessageAsync(_chatPageModel.Contact.Id.ToString(), message);
                    ScrollToBottom();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error sending message: {ex.Message}");
                await AppDialog.ShowAsync("خطأ في الإرسال", "فشل إرسال الرسالة. حاول مرة أخرى.", "موافق");
            }
        }

        // ✅ FIXED: PlayRecording - Store original buffer for proper seeking
        private async Task PlayRecording(Message message)
        {
            currentMsg = message;
            try
            {
                System.Diagnostics.Debug.WriteLine($"=== PLAYRECORDING DEBUG ===");
                System.Diagnostics.Debug.WriteLine($"Recording ID: {message.RecordingId}");

                List<byte[]>? videoFrames = null;
                List<byte>? audioBytes = null;

                // STEP 1: Try memory first
                if (_chatPageModel.MediaRecordManager.RecordedData.ContainsKey(message.RecordingId))
                {
                    (videoFrames, audioBytes) = _chatPageModel.MediaRecordManager.RecordedData[message.RecordingId];
                    System.Diagnostics.Debug.WriteLine($"Found in memory: Video={videoFrames?.Count ?? 0}, Audio={audioBytes?.Count ?? 0}");
                }

                // STEP 2: Try file storage
                if ((videoFrames == null || videoFrames.Count == 0) &&
                    (audioBytes == null || audioBytes.Count == 0) &&
                    !string.IsNullOrEmpty(message.RecordingFileName))
                {
                    System.Diagnostics.Debug.WriteLine($"Loading from file: {message.RecordingFileName}");
                    (videoFrames, audioBytes) = await _chatPageModel.Storage.LoadRecordingDataAsync(message.RecordingFileName);
                    System.Diagnostics.Debug.WriteLine($"Loaded from file: Video={videoFrames?.Count ?? 0}, Audio={audioBytes?.Count ?? 0}");
                }

                // STEP 3: Try server buffers
                if ((videoFrames == null || videoFrames.Count == 0) &&
                    (audioBytes == null || audioBytes.Count == 0) &&
                    !message.IsFromSender)
                {
                    System.Diagnostics.Debug.WriteLine("Trying server buffers...");
                    videoFrames = MediaManager._messageServer?.RV;
                    var serverAudio = MediaManager._messageServer?.RA;
                    audioBytes = serverAudio != null ? new List<byte>(serverAudio) : null;
                    System.Diagnostics.Debug.WriteLine($"From server: Video={videoFrames?.Count ?? 0}, Audio={audioBytes?.Count ?? 0}");
                }

                // STEP 4: Validate data
                if ((videoFrames == null || videoFrames.Count == 0) &&
                    (audioBytes == null || audioBytes.Count == 0))
                {
                    await AppDialog.ShowAsync("خطأ", "لم يتم العثور على التسجيل.", "موافق");
                    return;
                }

                _chatPageModel.CurrentPlaybackId = message.RecordingId;

                // STEP 5: Start playback
                if (message.HasVideo && videoFrames?.Count > 0)
                {
#if ANDROID || IOS || WINDOWS
                    await Shell.Current.GoToAsync("mediaplayback", new Dictionary<string, object>
                    {
                        { "ViewModel", _chatPageModel.MediaRecordPlayManager },
                        { "VideoFrames", videoFrames },
                        { "AudioBytes", audioBytes }
                    });
#endif
                }
                else if (message.HasAudio && audioBytes?.Count > 0)
                {
                    // ✅ Keep storing the original for future seeks
                    _activeAudioFullBuffer = new List<byte>(audioBytes);
                    int totalSize = audioBytes.Count;

                    // ✅ CHECK FOR SEEK POSITION:
                    // If _bytesPlayed is > 0, we slice the buffer so hardware starts where we want
                    List<byte> bufferToPlay = _bytesPlayed > 0
                        ? audioBytes.Skip(_bytesPlayed).ToList()
                        : audioBytes;

                    System.Diagnostics.Debug.WriteLine($"📦 Audio playback info:");
                    System.Diagnostics.Debug.WriteLine($"   Total size: {totalSize} bytes");
                    System.Diagnostics.Debug.WriteLine($"   Playing from byte: {_bytesPlayed}");

                    StartSeekerLogic(totalSize);

                    // ✅ PASS THE BUFFER (If _bytesPlayed > 0, this is the new sliced buffer)
                    // Pass 'true' for the skipped flag if your MediaRecordPlayManager supports it
                    await _chatPageModel.MediaRecordPlayManager.PlayRecording(null, bufferToPlay);

                    System.Diagnostics.Debug.WriteLine("✅ Audio playback started at correct position");
                }

                System.Diagnostics.Debug.WriteLine($"=== END PLAYRECORDING DEBUG ===");
            }
            catch (Exception ex)
            {
                _chatPageModel.CurrentPlaybackId = "";
                System.Diagnostics.Debug.WriteLine($"❌ Playback error: {ex.Message}");
                await AppDialog.ShowAsync("خطأ في التشغيل", $"فشل تشغيل التسجيل: {ex.Message}", "موافق");
            }
        }

        private TimeSpan EstimateRecordingDuration(int audioDataSize)
        {
            if (audioDataSize > 0)
            {
                double durationSeconds = audioDataSize / (BytesPerMs * 1000.0);
                return TimeSpan.FromSeconds(durationSeconds);
            }
            return TimeSpan.Zero;
        }

        // Coming back to the page, the list needs time to lay out again, so scroll twice.
        private async Task ShowLastMessageAsync()
        {
            ScrollToBottom();
            await Task.Delay(500);
            ScrollToBottom();
        }

        private void ScrollToBottom()
        {
            if (_chatPageModel.Messages == null || _chatPageModel.Messages.Count == 0 || MessagesView == null)
                return;

            MainThread.BeginInvokeOnMainThread(async () =>
            {
                try
                {
                    await Task.Delay(100);
                    int count = _chatPageModel.Messages.Count;
                    if (count > 0)
                    {
                        MessagesView.ScrollTo(count - 1, position: ScrollToPosition.End, animate: false);
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"⚠️ ScrollToBottom failed: {ex.Message}");
                }
            });
        }

        [RelayCommand]
        private async Task OpenFile(Message message)
        {
            try
            {
                string filePath = message.FilePath ?? message.RecordingFileName;

                if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
                {
                    await AppDialog.ShowAsync("خطأ", "الملف غير موجود.", "موافق");
                    return;
                }

#if ANDROID
                await Launcher.OpenAsync(new OpenFileRequest { File = new ReadOnlyFile(filePath), Title = "فتح باستخدام" });
#elif WINDOWS
                var processInfo = new System.Diagnostics.ProcessStartInfo { FileName = filePath, UseShellExecute = true, Verb = "open" };
                System.Diagnostics.Process.Start(processInfo);
#elif IOS
                await Launcher.OpenAsync(new OpenFileRequest { File = new ReadOnlyFile(filePath) });
#endif
            }
            catch (Exception ex)
            {
                await AppDialog.ShowAsync("خطأ", $"فشل فتح الملف: {ex.Message}", "موافق");
            }
        }

        private async void OnFileSend(object sender, EventArgs e)
        {
            try
            {
                var result = await FilePicker.PickAsync();
                if (result != null)
                {
                    var fileInfo = new FileInfo(result.FullPath);
                    if (fileInfo.Length > 20 * 1024 * 1024)
                    {
                        await AppDialog.ShowAsync("الملف كبير جداً", "من فضلك اختر ملفاً أصغر من 20 ميجابايت.", "موافق");
                        return;
                    }

                    bool sendFile = await AppDialog.ShowAsync("إرسال ملف", $"هل تريد إرسال {result.FileName}؟", "إرسال", "إلغاء");
                    if (sendFile)
                    {
                        await SendFileToContact(result.FullPath);
                    }
                }
            }
            catch (Exception ex)
            {
                await AppDialog.ShowAsync("خطأ", "فشل اختيار الملف.", "موافق");
            }
        }

        private async Task SendFileToContact(string filePath)
        {
            try
            {
                var fileInfo = new FileInfo(filePath);
                var fileData = await File.ReadAllBytesAsync(filePath);

                var fileMessage = new Message
                {
                    Type = MessageType.File,
                    Text = $"ملف: {fileInfo.Name}",
                    FileName = fileInfo.Name,
                    FilePath = filePath,
                    FileData = fileData,
                    FileSize = fileInfo.Length,
                    FileExtension = fileInfo.Extension,
                    IsFromSender = true,
                    Timestamp = DateTime.Now,
                    FromIP = _chatPageModel.Contact.IPAddress,
                    DeliveryStatus = MessageDeliveryStatus.Sending
                };

                fileMessage.OpenFileCommand = new Command(async () => await OpenFile(fileMessage));

                bool delivered = await MediaManager.SendFileAsync(filePath, fileInfo, fileData, _chatPageModel.Contact.IPAddress, fileMessage);

                fileMessage.DeliveryStatus = delivered ? MessageDeliveryStatus.Delivered : MessageDeliveryStatus.Failed;
                _chatPageModel.Messages.Add(fileMessage);
                await _chatPageModel.Storage.SaveMessageAsync(_chatPageModel.Contact.Id.ToString(), fileMessage);
                ScrollToBottom();
            }
            catch (Exception ex)
            {
                await AppDialog.ShowAsync("خطأ في الإرسال", "فشل إرسال الملف.", "موافق");
            }
        }

        private string FormatFileSize(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB" };
            double len = bytes;
            int order = 0;
            while (len >= 1024 && order < sizes.Length - 1)
            {
                order++;
                len = len / 1024;
            }
            return $"{len:0.##} {sizes[order]}";
        }

        private void OnFileReceivedForContact(Message message)
        {
            if (message.FromIP != _chatPageModel.Contact.IPAddress)
                return;

            MainThread.BeginInvokeOnMainThread(() =>
            {
                message.OpenFileCommand = new Command(async () => await OpenFile(message));
                _chatPageModel.Messages.Add(message);
                ScrollToBottom();
            });
        }
        private void OnCallEventForContact(Message message)
        {
            if (message.FromIP != _chatPageModel.Contact.IPAddress) return;

            MainThread.BeginInvokeOnMainThread(async () =>
            {
                _chatPageModel.Messages.Add(message);
                await _chatPageModel.Storage.SaveMessageAsync(
                    _chatPageModel.Contact.Id.ToString(), message);
                ScrollToBottom();
            });
        }
        #region UI Event Handlers
        private async void OnVideoClicked(object sender, EventArgs e)
        {
            _goingToMediaPage = true;
            _chatPageModel.MediaRecordManager.IsRecording = false;
            await Shell.Current.GoToAsync("mediarecord", new Dictionary<string, object> { { "ViewModel", _chatPageModel.MediaRecordManager } });
        }

        private bool _micHeld;

        private void OnAudioPressed(object sender, EventArgs e)
        {
            if (_micHeld) return;
            _micHeld = true;
            _chatPageModel.MediaRecordManager.StartAudioRecordCommand.Execute(null);
            StartRecordingUi();
        }

        private void OnAudioReleased(object sender, EventArgs e)
        {
            if (!_micHeld) return;
            _micHeld = false;
            _chatPageModel.MediaRecordManager.StopAudioRecordCommand.Execute(null);
            StopRecordingUi();
        }

        // PointerGestureRecognizer does not report finger touches on Android, so hook the native touch events there.
        private void HookAndroidMicTouch()
        {
#if ANDROID
            RecordMicButton.HandlerChanged += (s, _) =>
            {
                if (RecordMicButton.Handler?.PlatformView is global::Android.Views.View v)
                {
                    v.Touch -= OnAndroidMicTouch;
                    v.Touch += OnAndroidMicTouch;
                }
            };
#endif
        }

#if ANDROID
        private async void OnAndroidMicTouch(object? sender, global::Android.Views.View.TouchEventArgs e)
        {
            var action = e.Event?.Action;
            if (action == global::Android.Views.MotionEventActions.Down)
            {
                e.Handled = true;
                (sender as global::Android.Views.View)?.Parent?.RequestDisallowInterceptTouchEvent(true);

                // first use: ask for the microphone instead of recording nothing
                var status = await Permissions.CheckStatusAsync<Permissions.Microphone>();
                if (status != PermissionStatus.Granted)
                {
                    await MainThread.InvokeOnMainThreadAsync(() => Permissions.RequestAsync<Permissions.Microphone>());
                    return;
                }
                OnAudioPressed(sender!, EventArgs.Empty);
            }
            else if (action == global::Android.Views.MotionEventActions.Up ||
                     action == global::Android.Views.MotionEventActions.Cancel)
            {
                e.Handled = true;
                OnAudioReleased(sender!, EventArgs.Empty);
            }
            else e.Handled = true;
        }
#endif

        // One call button, like WhatsApp: pick voice or video and it starts ringing straight away.
        private async void OnCallMenuClicked(object sender, EventArgs e)
        {
            var calls = _chatPageModel.MediaCallManager;
            if (calls.IsAudioCalling || calls.IsVideoCalling || calls.IsOutgoingCallPending || calls.IsInitiatingCall) return;

            const string voice = "📞 Voice Call", video = "📹 Video Call";
            var choice = await DisplayActionSheet("Call", "Cancel", null, voice, video);
            if (choice != voice && choice != video) return;

            _goingToMediaPage = true;   // keep the chat context while the call page is open
            if (choice == video) await calls.StartVideoCall();   // asks permissions, opens the page, rings
            else await calls.StartAudioCall();
        }

        #region Recording indicator
        private CancellationTokenSource? _recAnimCts;
        private DateTime _recStartedAt;

        private void StartRecordingUi()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_recAnimCts != null) return;                       // already showing
                _recAnimCts = new CancellationTokenSource();
                _recStartedAt = DateTime.Now;
                RecordingBanner.IsVisible = true;
                RecordMicButton.BackgroundColor = Colors.Transparent;
                MicFill.Fill = new SolidColorBrush(Colors.Red);
                _ = RunRecordingAnimationAsync(_recAnimCts.Token);
            });
        }

        private async Task RunRecordingAnimationAsync(CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested)
                {
                    RecTimeLabel.Text = $"جاري التسجيل {DateTime.Now - _recStartedAt:mm\\:ss}";
                    await Task.WhenAll(RecDot.FadeTo(0.2, 500), RecordMicButton.ScaleTo(1.15, 500));
                    if (ct.IsCancellationRequested) break;
                    RecTimeLabel.Text = $"جاري التسجيل {DateTime.Now - _recStartedAt:mm\\:ss}";
                    await Task.WhenAll(RecDot.FadeTo(1.0, 500), RecordMicButton.ScaleTo(1.0, 500));
                }
            }
            catch (Exception ex) { Debug.WriteLine($"Recording animation: {ex.Message}"); }
        }

        private void StopRecordingUi()
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                _recAnimCts?.Cancel();
                _recAnimCts?.Dispose();
                _recAnimCts = null;
                ViewExtensions.CancelAnimations(RecDot);
                ViewExtensions.CancelAnimations(RecordMicButton);
                RecDot.Opacity = 1;
                RecordMicButton.Scale = 1;
                RecordMicButton.BackgroundColor = Colors.Transparent;
                MicFill.Fill = new SolidColorBrush(Color.FromArgb("#4CAF50"));
                RecordingBanner.IsVisible = false;
            });
        }
        #endregion

        // 📍 Track the chat owner: opens the map page centred on this contact's broadcast location.
        private async void OnTrackLocationClicked(object sender, EventArgs e)
        {
            try
            {
                var contact = _chatPageModel.Contact;
                if (contact == null) return;

                if (!contact.HasLocation)
                {
                    await AppDialog.ShowAsync("الموقع", $"{contact.Name} لم يشارك موقعه بعد.", "موافق");
                    return;
                }

                MapMainPage.PendingFocusContact = contact;   // read by MapMainPage.OnAppearing
                var mapPage = ServiceHelper.GetService<MapMainPage>();
                await Navigation.PushAsync(mapPage);
            }
            catch (Exception ex)
            {
                MapMainPage.PendingFocusContact = null;
                System.Diagnostics.Debug.WriteLine($"Track location error: {ex}");
                await AppDialog.ShowAsync("الخريطة غير متاحة", "تعذر فتح الخريطة.", "موافق");
            }
        }

        private async void OnDeleteMessageClicked(object sender, EventArgs e)
        {
            try
            {
                // 1. Get the MenuFlyoutItem that was clicked
                var menuItem = sender as MenuFlyoutItem;
                if (menuItem == null) return;

                // 2. Extract the Message object from its BindingContext
                var message = menuItem.BindingContext as Message;
                if (message == null) return;

                // Optional: Ask for confirmation before permanent deletion
                bool confirm = await AppDialog.ShowAsync("حذف الرسالة", "هل تريد حذف هذه الرسالة نهائياً؟", "حذف", "إلغاء");
                if (!confirm) return;

                // 3. Remove from UI immediately
                if (_chatPageModel.Messages.Contains(message))
                {
                    _chatPageModel.Messages.Remove(message);
                }

                // 4. Remove permanently from local JSON Storage
                if (_chatPageModel.Contact != null)
                {
                    string contactId = _chatPageModel.Contact.Id.ToString();
                    var history = await _chatPageModel.Storage.LoadMessagesAsync(contactId);

                    var itemToDelete = history.FirstOrDefault(m => m.MessageId == message.MessageId);
                    if (itemToDelete != null)
                    {
                        history.Remove(itemToDelete);
                        // Save the newly updated list back to the device
                        await _chatPageModel.Storage.SaveMessagesListAsync(contactId, history);
                    }
                }

                // 5. Clean up associated media files (Recordings)
                if (message.Type == MessageType.Recording && !string.IsNullOrEmpty(message.RecordingFileName))
                {
                    await _chatPageModel.Storage.DeleteRecordingFileAsync(message.RecordingFileName);
                }

                // Optional: Add file deletion logic here if you also want to delete downloaded attachments
                else if (message.Type == MessageType.File && !string.IsNullOrEmpty(message.FilePath))
                {
                    if (File.Exists(message.FilePath)) File.Delete(message.FilePath);
                }
                ScrollToBottom();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"❌ Error deleting message: {ex.Message}");
                await AppDialog.ShowAsync("خطأ", "تعذر حذف الرسالة.", "موافق");
            }
        }
        #endregion

        #region Lifecycle Methods
        protected override async void OnAppearing()
        {
            base.OnAppearing();
            SubscribeToContactEvents();
            _ = ShowLastMessageAsync();
            _goingToMediaPage = false;
            VoiceAgentBridge.CurrentChatContact = _chatPageModel.Contact;

            // Let voice commands end a call / recording that was started from this chat.
            // (audio call, video call, ringing out, or an incoming-call dialog: whichever is active)
            VoiceAgentBridge.StopCurrentCall = () => MainThread.BeginInvokeOnMainThread(async () =>
                await _chatPageModel.MediaCallManager.EndCallFromVoiceAsync());
            VoiceAgentBridge.StartAudioRecording = () => MainThread.BeginInvokeOnMainThread(() =>
            {
                _chatPageModel.MediaRecordManager.StartAudioRecordCommand.Execute(null);
                StartRecordingUi();
            });
            VoiceAgentBridge.StopAudioRecording = () => MainThread.BeginInvokeOnMainThread(() =>
            {
                _chatPageModel.MediaRecordManager.StopAudioRecordCommand.Execute(null);
                StopRecordingUi();
            });

            await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                await Task.Delay(100);
                ScrollToBottom();
            });
        }

        protected override void OnDisappearing()
        {
            base.OnDisappearing();
            _playbackTimer?.Stop();
            StopRecordingUi();
            // Keep the chat context while the call/record page is on top, otherwise "stop call" is rejected
            if (!_goingToMediaPage) VoiceAgentBridge.CurrentChatContact = null;
            ResetUI();
        }

        public void Dispose()
        {
            UnsubscribeFromContactEvents();
            _playbackTimer?.Dispose();
            if (_chatPageModel.MediaRecordManager != null)
                _chatPageModel.MediaRecordManager.RecordingCompleted -= OnRecordingCompleted;
        }
        #endregion
    }
}