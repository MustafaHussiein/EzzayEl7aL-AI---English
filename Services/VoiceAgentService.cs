//// Services/VoiceAgentService.cs
//using EzzayEl7aL.PageModels;
//using System.Collections.ObjectModel;
//using System.Diagnostics;
//using System.Net.Http.Json;
//using System.Text.Json;
//using System.Text.Json.Serialization;

//namespace EzzayEl7aL.Services
//{
//    public class AgentCommand
//    {
//        [JsonPropertyName("action")] public string Action { get; set; } = "unknown";
//        [JsonPropertyName("contact_name")] public string? ContactName { get; set; }
//        [JsonPropertyName("message_text")] public string? MessageText { get; set; }
//        [JsonPropertyName("confidence")] public double Confidence { get; set; } = 1.0;
//        [JsonPropertyName("raw_transcript")] public string? RawTranscript { get; set; }
//        [JsonPropertyName("reply")] public string? Reply { get; set; }
//    }

//    public class TranscribeResponse
//    {
//        [JsonPropertyName("transcript")] public string Transcript { get; set; } = "";
//        [JsonPropertyName("language")] public string Language { get; set; } = "";
//        [JsonPropertyName("confidence")] public double Confidence { get; set; }
//    }

//    public class VoiceAgentService : IDisposable
//    {
//        private readonly ObservableCollection<ContactManagerPageModel> _contacts;
//        private HttpClient _http;
//        private CancellationTokenSource? _listenCts;
//        private bool _isListening;

//        public event Action<string>? TranscriptReady;
//        public event Action<AgentCommand>? CommandReady;
//        public event Action<string>? AgentReply;
//        public event Action<bool>? ListeningStateChanged;
//        public event Action<string>? ErrorOccurred;

//        public bool IsListening => _isListening;

//        public VoiceAgentService(ObservableCollection<ContactManagerPageModel> contacts)
//        {
//            _contacts = contacts;
//            _http = new HttpClient
//            {
//                Timeout = TimeSpan.FromSeconds(30),
//                BaseAddress = new Uri(VoiceAgentConfig.ServerBaseUrl),
//            };
//        }
//        public void RefreshConnection()
//        {
//            var oldHttp = _http;
//            _http = new HttpClient
//            {
//                Timeout = TimeSpan.FromSeconds(30),
//                BaseAddress = new Uri(VoiceAgentConfig.ServerBaseUrl),
//            };
//            oldHttp?.Dispose(); // Clean up the old connection safely
//        }

//        // ════════════════════════════════════════════════════════════════
//        //  PUBLIC
//        // ════════════════════════════════════════════════════════════════

//        public async Task StartListeningAsync()
//        {
//            if (_isListening) return;
//            if (!await IsServerReachableAsync())
//            {
//                ErrorOccurred?.Invoke("تعذّر الاتصال بالخادم. تأكد من تشغيل setup_and_run.bat.");
//                return;
//            }
//            _listenCts = new CancellationTokenSource();
//            _isListening = true;
//            ListeningStateChanged?.Invoke(true);
//            try { await RunListenLoopAsync(_listenCts.Token); }
//            catch (OperationCanceledException) { Debug.WriteLine("🎤 Listening cancelled"); }
//            finally
//            {
//                _isListening = false;
//                ListeningStateChanged?.Invoke(false);
//            }
//        }

//        public void StopListening() => _listenCts?.Cancel();

//        public async Task ProcessAudioAsync(byte[] wavBytes, string filename = "audio.wav")
//        {
//            try
//            {
//                var contactsJson = JsonSerializer.Serialize(
//                    _contacts.Select(c => $"{c.Name}|{c.IPAddress}").ToList());

//                // Detect context from navigation stack
//                var navStack = Application.Current?.MainPage?.Navigation?.NavigationStack;
//                string context = navStack?.LastOrDefault()?.GetType().Name == "Chat"
//                    ? "chat" : "main";

//                using var form = new MultipartFormDataContent();
//                form.Add(new ByteArrayContent(wavBytes), "audio", filename);
//                form.Add(new StringContent(contactsJson), "contacts");
//                form.Add(new StringContent(context), "agent_context");

//                var resp = await _http.PostAsync("/process", form);
//                resp.EnsureSuccessStatusCode();

//                var cmd = await resp.Content.ReadFromJsonAsync<AgentCommand>();
//                if (cmd == null) return;

//                cmd.RawTranscript ??= "";
//                TranscriptReady?.Invoke(cmd.RawTranscript);
//                CommandReady?.Invoke(cmd);
//                await ExecuteCommandAsync(cmd, context);

//                if (!string.IsNullOrEmpty(cmd.Reply))
//                {
//                    AgentReply?.Invoke(cmd.Reply);
//                    await SpeakAsync(cmd.Reply);
//                }
//            }
//            catch (Exception ex)
//            {
//                Debug.WriteLine($"❌ ProcessAudioAsync: {ex.Message}");
//                ErrorOccurred?.Invoke("حدث خطأ أثناء معالجة الصوت.");
//            }
//        }

//        public async Task ProcessTranscriptAsync(string arabicText)
//        {
//            if (string.IsNullOrWhiteSpace(arabicText)) return;
//            TranscriptReady?.Invoke(arabicText);
//            try
//            {
//                var navStack = Application.Current?.MainPage?.Navigation?.NavigationStack;
//                string context = navStack?.LastOrDefault()?.GetType().Name == "Chat"
//                    ? "chat" : "main";

//                var contactList = _contacts.Select(c => $"{c.Name}|{c.IPAddress}").ToList();
//                var payload = new
//                {
//                    transcript = arabicText,
//                    contacts = contactList,
//                    agent_context = context
//                };
//                var resp = await _http.PostAsJsonAsync("/parse_command", payload);
//                resp.EnsureSuccessStatusCode();

//                var cmd = await resp.Content.ReadFromJsonAsync<AgentCommand>();
//                if (cmd == null) return;

//                cmd.RawTranscript = arabicText;
//                CommandReady?.Invoke(cmd);
//                await ExecuteCommandAsync(cmd, context);

//                if (!string.IsNullOrEmpty(cmd.Reply))
//                {
//                    AgentReply?.Invoke(cmd.Reply);
//                    await SpeakAsync(cmd.Reply);
//                }
//            }
//            catch (Exception ex)
//            {
//                Debug.WriteLine($"❌ ProcessTranscriptAsync: {ex.Message}");
//                ErrorOccurred?.Invoke("تعذّر الاتصال بالخادم.");
//            }
//        }

//        public async Task<bool> IsServerReachableAsync()
//        {
//            try { var r = await _http.GetAsync("/health"); return r.IsSuccessStatusCode; }
//            catch { return false; }
//        }

//        // ════════════════════════════════════════════════════════════════
//        //  PRIVATE – Listen loop
//        // ════════════════════════════════════════════════════════════════

//        private async Task RunListenLoopAsync(CancellationToken ct)
//        {
//            while (!ct.IsCancellationRequested)
//            {
//                var wavBytes = await VoiceAgentBridge.RecordAudioAsync!(ct);
//                if (wavBytes != null && wavBytes.Length > 0)
//                    await ProcessAudioAsync(wavBytes);
//                else
//                {
//                    try { await Task.Delay(1000, ct); }
//                    catch (TaskCanceledException) { break; }
//                }
//            }
//        }

//        // ════════════════════════════════════════════════════════════════
//        //  PRIVATE – Command executor
//        //
//        //  KEY FIX: chat-context commands (audio_call, video_call,
//        //  send_message, record_audio, stop_recording) do NOT have a
//        //  ContactName — the chat page already knows the contact.
//        //  We use VoiceAgentBridge.CurrentChatContact for those.
//        // ════════════════════════════════════════════════════════════════

//        private async Task ExecuteCommandAsync(AgentCommand cmd, string context)
//        {
//            Debug.WriteLine($"⚡ Action={cmd.Action}  Contact={cmd.ContactName}  Context={context}");

//            await MainThread.InvokeOnMainThreadAsync(async () =>
//            {
//                // For main-context commands we need to resolve the contact from the name
//                ContactManagerPageModel? contact = context == "main"
//                    ? FindContact(cmd.ContactName)
//                    : VoiceAgentBridge.CurrentChatContact; // chat context: use active chat

//                switch (cmd.Action)
//                {
//                    // ── MAIN context only ──────────────────────────────────
//                    case "open_chat":
//                        if (contact != null) VoiceAgentBridge.NavigateToChat?.Invoke(contact);
//                        else NoContactFeedback(cmd.ContactName);
//                        break;

//                    case "get_location":
//                        if (contact != null) VoiceAgentBridge.ShowContactLocation?.Invoke(contact);
//                        else NoContactFeedback(cmd.ContactName);
//                        break;

//                    // ── CHAT context: contact already known ────────────────
//                    case "send_message":
//                        if (contact == null) { AgentReply?.Invoke("افتح محادثة أولاً."); break; }
//                        if (string.IsNullOrWhiteSpace(cmd.MessageText))
//                        { AgentReply?.Invoke("لم أتعرف على نص الرسالة."); break; }
//                        VoiceAgentBridge.SendTextMessage?.Invoke(contact, cmd.MessageText!);
//                        break;

//                    case "audio_call":
//                        if (contact == null) { AgentReply?.Invoke("افتح محادثة أولاً."); break; }
//                        VoiceAgentBridge.StartAudioCall?.Invoke(contact);
//                        break;

//                    case "video_call":
//                        if (contact == null) { AgentReply?.Invoke("افتح محادثة أولاً."); break; }
//                        VoiceAgentBridge.StartVideoCall?.Invoke(contact);
//                        break;

//                    case "record_audio":
//                        VoiceAgentBridge.StartAudioRecording?.Invoke();
//                        break;

//                    case "stop_recording":
//                        VoiceAgentBridge.StopAudioRecording?.Invoke();
//                        break;

//                    case "stop_call":
//                        VoiceAgentBridge.StopCurrentCall?.Invoke();
//                        break;

//                    case "needs_contact":
//                        AgentReply?.Invoke("مع مين؟ قول اسم جهة الاتصال.");
//                        break;

//                    default:
//                        AgentReply?.Invoke("لم أفهم الأمر. جرّب: افتح محادثة، اتصل، ابعت رسالة...");
//                        break;
//                }
//            });
//        }

//        // ── Helpers ───────────────────────────────────────────────────────

//        private ContactManagerPageModel? FindContact(string? nameHint)
//        {
//            if (string.IsNullOrWhiteSpace(nameHint)) return null;
//            return _contacts.FirstOrDefault(c =>
//                       c.Name.Equals(nameHint, StringComparison.OrdinalIgnoreCase))
//                ?? _contacts.FirstOrDefault(c =>
//                       c.Name.Contains(nameHint, StringComparison.OrdinalIgnoreCase) ||
//                       nameHint.Contains(c.Name, StringComparison.OrdinalIgnoreCase));
//        }

//        private void NoContactFeedback(string? name) =>
//            AgentReply?.Invoke($"لم أجد \"{name}\" في جهات الاتصال.");

//        private static async Task SpeakAsync(string text)
//        {
//            try { await TextToSpeech.Default.SpeakAsync(text); }
//            catch (Exception ex) { Debug.WriteLine($"TTS: {ex.Message}"); }
//        }

//        public void Dispose()
//        {
//            _listenCts?.Cancel();
//            _listenCts?.Dispose();
//            _http.Dispose();
//        }
//    }

//    // ════════════════════════════════════════════════════════════════════
//    //  Config
//    // ════════════════════════════════════════════════════════════════════

//    public static class VoiceAgentConfig
//    {
//        private static string _serverBaseUrl = "http://localhost:8765";
//        public static string ServerBaseUrl
//        {
//            get => _serverBaseUrl;
//            set => _serverBaseUrl = value.TrimEnd('/');
//        }
//        public static void Configure(string? pcLocalIp = null)
//        {
//#if ANDROID
//            _serverBaseUrl = !string.IsNullOrWhiteSpace(pcLocalIp)
//                ? $"http://{pcLocalIp}:8765"
//                : "http://10.0.2.2:8765";
//#else
//            _serverBaseUrl = "http://localhost:8765";
//#endif
//        }
//    }

//    // ════════════════════════════════════════════════════════════════════
//    //  Bridge
//    // ════════════════════════════════════════════════════════════════════

//    public static class VoiceAgentBridge
//    {
//        public static Func<CancellationToken, Task<byte[]?>>? RecordAudioAsync { get; set; }

//        /// <summary>
//        /// Set this whenever the user opens a Chat page, clear it on close.
//        /// VoiceAgentService uses it so chat-context commands work without
//        /// needing the contact name in the transcript.
//        /// </summary>
//        public static ContactManagerPageModel? CurrentChatContact { get; set; }

//        public static Action<ContactManagerPageModel>? NavigateToChat { get; set; }
//        public static Action<ContactManagerPageModel, string>? SendTextMessage { get; set; }
//        public static Action<ContactManagerPageModel>? ShowContactLocation { get; set; }
//        public static Action<ContactManagerPageModel>? StartAudioCall { get; set; }
//        public static Action<ContactManagerPageModel>? StartVideoCall { get; set; }
//        public static Action? StopCurrentCall { get; set; }
//        public static Action? StartAudioRecording { get; set; }
//        public static Action? StopAudioRecording { get; set; }
//    }
//}

// Services/VoiceAgentService.cs  (on-device version – no server, no HTTP)
using EzzayEl7aL.PageModels;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace EzzayEl7aL.Services
{
    /// <summary>What is on screen right now; lets the interpreter pick the right meaning for short answers like "نعم" / "لا".</summary>
    public sealed record VoiceUi(bool IncomingCall = false, bool ConfirmDialog = false, bool SelectionMode = false, bool OnMainPage = false)
    {
        public static VoiceUi None { get; } = new();
    }

    public class AgentCommand
    {
        [JsonPropertyName("action")] public string Action { get; set; } = "unknown";
        [JsonPropertyName("contact_name")] public string? ContactName { get; set; }
        [JsonPropertyName("message_text")] public string? MessageText { get; set; }
        [JsonPropertyName("confidence")] public double Confidence { get; set; } = 1.0;
        [JsonPropertyName("raw_transcript")] public string? RawTranscript { get; set; }
        [JsonPropertyName("reply")] public string? Reply { get; set; }
        [JsonPropertyName("contacts")] public List<string>? Contacts { get; set; }
        [JsonPropertyName("all")] public bool All { get; set; }
    }

    public class VoiceAgentService : IDisposable
    {
        private readonly ObservableCollection<ContactManagerPageModel> _contacts;
        private readonly ILocalSpeechToText _stt;
        private readonly ILocalIntentClassifier _classifier;
        private readonly CommandInterpreter _interpreter = new();

        private readonly SemaphoreSlim _initLock = new(1, 1);
        private readonly SemaphoreSlim _processLock = new(1, 1);   // one utterance at a time on this device
        private CancellationTokenSource? _listenCts;
        private bool _isListening;

        public event Action<string>? TranscriptReady;
        public event Action<AgentCommand>? CommandReady;
        public event Action<string>? AgentReply;
        public event Action<bool>? ListeningStateChanged;
        public event Action<string>? ErrorOccurred;

        public bool IsListening => _isListening;

        public VoiceAgentService(ObservableCollection<ContactManagerPageModel> contacts,
                                 ILocalSpeechToText stt, ILocalIntentClassifier classifier)
        {
            _contacts = contacts;
            _stt = stt;
            _classifier = classifier;
        }

        // ════════════════════════════════════════════════════════════════
        //  PUBLIC
        // ════════════════════════════════════════════════════════════════

        /// <summary>Loads both models (first call takes a few seconds). Call it early to warm up.</summary>
        public async Task<bool> EnsureReadyAsync()
        {
            if (_stt.IsReady && _classifier.IsReady) return true;
            await _initLock.WaitAsync();
            try
            {
                if (!_stt.IsReady) await _stt.InitializeAsync();
                if (!_classifier.IsReady) await _classifier.InitializeAsync();
                return true;
            }
            catch (Exception ex)
            {
                var root = ex;
                while (root.InnerException != null) root = root.InnerException;
                Debug.WriteLine($"VOICEFAIL: {ex}");
                ErrorOccurred?.Invoke("تعذّر تحميل نماذج الصوت");
                return false;
            }
            finally { _initLock.Release(); }
        }

        public async Task StartListeningAsync()
        {
            if (_isListening) return;
            if (!await EnsureReadyAsync()) return;

            _listenCts = new CancellationTokenSource();
            _isListening = true;
            ListeningStateChanged?.Invoke(true);
            try { await RunListenLoopAsync(_listenCts.Token); }
            catch (OperationCanceledException) { Debug.WriteLine("🎤 Listening cancelled"); }
            finally
            {
                _isListening = false;
                ListeningStateChanged?.Invoke(false);
            }
        }

        public void StopListening() => _listenCts?.Cancel();

        /// <summary>Recorded WAV -> local STT -> local classifier -> action.</summary>
        public async Task ProcessAudioAsync(byte[] wavBytes, string filename = "audio.wav")
        {
            await _processLock.WaitAsync();
            try
            {
                if (!await EnsureReadyAsync()) return;

                var (names, context) = await SnapshotAsync();
                var stt = await Task.Run(() => _stt.TranscribeAsync(wavBytes, names));
                if (string.IsNullOrWhiteSpace(stt.Text)) return;

                TranscriptReady?.Invoke(stt.Text);
                await InterpretAndRunAsync(stt.Text, names, context);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ ProcessAudioAsync: {ex}");
                ErrorOccurred?.Invoke("حدث خطأ أثناء معالجة الصوت.");
            }
            finally { _processLock.Release(); }
        }

        /// <summary>Text already available (typed or from another STT) -> classifier -> action.</summary>
        public async Task ProcessTranscriptAsync(string arabicText)
        {
            if (string.IsNullOrWhiteSpace(arabicText)) return;
            await _processLock.WaitAsync();
            try
            {
                if (!await EnsureReadyAsync()) return;
                TranscriptReady?.Invoke(arabicText);
                var (names, context) = await SnapshotAsync();
                await InterpretAndRunAsync(arabicText, names, context);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ ProcessTranscriptAsync: {ex}");
                ErrorOccurred?.Invoke("حدث خطأ أثناء معالجة الأمر.");
            }
            finally { _processLock.Release(); }
        }

        /// <summary>Kept for compatibility with existing callers: "reachable" now means "models loaded".</summary>
        public Task<bool> IsServerReachableAsync() => EnsureReadyAsync();

        /// <summary>Kept for compatibility (old server-IP settings screen). Does nothing now.</summary>
        [Obsolete("The voice agent runs on-device; there is no server connection to refresh.")]
        public void RefreshConnection() { }

        // ════════════════════════════════════════════════════════════════
        //  PRIVATE
        // ════════════════════════════════════════════════════════════════

        private async Task RunListenLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                var wavBytes = await VoiceAgentBridge.RecordAudioAsync!(ct);
                if (wavBytes != null && wavBytes.Length > 0)
                    await ProcessAudioAsync(wavBytes);
                else
                {
                    try { await Task.Delay(1000, ct); }
                    catch (TaskCanceledException) { break; }
                }
            }
        }

        /// <summary>Reads UI-bound state (contacts, navigation stack) on the main thread, once per utterance.</summary>
        private Task<(List<string> names, string context)> SnapshotAsync() =>
            MainThread.InvokeOnMainThreadAsync(() =>
            {
                var names = _contacts.Select(c => c.Name)
                    .Where(n => !string.IsNullOrWhiteSpace(n) && !IsPlaceholderName(n))   // skip "Unknown (ip)" / "Device (ip)"
                    .Distinct().ToList();

                var navStack = Application.Current?.MainPage?.Navigation?.NavigationStack;
                // During a call / recording the top page is the call or record page, not Chat.
                // CurrentChatContact is still set then, so "stop call" / "stop recording" keep working.
                bool inChat = navStack?.LastOrDefault()?.GetType().Name == "Chat"
                              || VoiceAgentBridge.CurrentChatContact != null;
                string context = inChat ? "chat" : "main";
                return (names, context);
            });

        private static bool IsPlaceholderName(string n) => n.StartsWith("Device (") || n.StartsWith("Unknown (");

        private async Task InterpretAndRunAsync(string transcript, List<string> names, string context)
        {
            bool mediaBusy = VoiceAgentBridge.IsMediaBusy?.Invoke() == true;
            VoiceUi ui = await MainThread.InvokeOnMainThreadAsync(() => VoiceAgentBridge.GetUi?.Invoke() ?? VoiceUi.None);
            var cmd = await Task.Run(() => _interpreter.Interpret(transcript, names, context, _classifier, mediaBusy, ui));
            cmd.RawTranscript = transcript;

            // During a call / recording the mic also hears the conversation (and the other side on speaker).
            // Only accept "stop" commands then; ignore everything else silently (no reply, no TTS into the call).
            if (mediaBusy &&
                cmd.Action is not ("stop_call" or "stop_recording" or "accept_call" or "reject_call"))
            {
                Debug.WriteLine($"🔇 Ignored '{cmd.Action}' while call/recording is active");
                return;
            }

            CommandReady?.Invoke(cmd);
            await ExecuteCommandAsync(cmd, context);

            if (!string.IsNullOrEmpty(cmd.Reply))
            {
                AgentReply?.Invoke(cmd.Reply);
                await SpeakAsync(cmd.Reply);
            }
        }

        // ── Command executor (unchanged behaviour) ───────────────────────

        private async Task ExecuteCommandAsync(AgentCommand cmd, string context)
        {
            Debug.WriteLine($"⚡ Action={cmd.Action}  Contact={cmd.ContactName}  Context={context}");

            await MainThread.InvokeOnMainThreadAsync(() =>
            {
                ContactManagerPageModel? contact = context == "main"
                    ? FindContact(cmd.ContactName)
                    : VoiceAgentBridge.CurrentChatContact;

                switch (cmd.Action)
                {
                    case "open_chat":
                        if (contact != null) VoiceAgentBridge.NavigateToChat?.Invoke(contact);
                        else NoContactFeedback(cmd.ContactName);
                        break;

                    case "get_location":        // "فين أحمد": address popup
                        if (contact != null) VoiceAgentBridge.ShowContactLocation?.Invoke(contact);
                        else NoContactFeedback(cmd.ContactName);
                        break;

                    case "track_location":      // "تتبع": opens the map focused on the contact (in a chat: the chat's contact)
                        if (contact != null) VoiceAgentBridge.TrackContactOnMap?.Invoke(contact);
                        else NoContactFeedback(cmd.ContactName);
                        break;

                    case "send_message":
                        if (contact == null) { AgentReply?.Invoke("افتح محادثة أولاً."); break; }
                        if (string.IsNullOrWhiteSpace(cmd.MessageText))
                        { AgentReply?.Invoke("لم أتعرف على نص الرسالة."); break; }
                        VoiceAgentBridge.SendTextMessage?.Invoke(contact, cmd.MessageText!);
                        break;

                    case "go_home":
                        VoiceAgentBridge.NavigateToHome?.Invoke();
                        break;

                    case "audio_call":
                        if (contact == null) { AgentReply?.Invoke("افتح محادثة أولاً."); break; }
                        VoiceAgentBridge.StartAudioCall?.Invoke(contact);
                        break;

                    case "video_call":
                        if (contact == null) { AgentReply?.Invoke("افتح محادثة أولاً."); break; }
                        VoiceAgentBridge.StartVideoCall?.Invoke(contact);
                        break;

                    case "record_audio": VoiceAgentBridge.StartAudioRecording?.Invoke(); break;
                    case "stop_recording": VoiceAgentBridge.StopAudioRecording?.Invoke(); break;
                    case "stop_call": VoiceAgentBridge.StopCurrentCall?.Invoke(); break;

                    // ── main-screen voice control ──
                    case "go_map": VoiceAgentBridge.OpenMap?.Invoke(); break;
                    case "enter_selection": VoiceAgentBridge.SetSelectionMode?.Invoke(true); break;
                    case "exit_selection": VoiceAgentBridge.SetSelectionMode?.Invoke(false); break;
                    case "select_all": VoiceAgentBridge.SelectAllContacts?.Invoke(); break;

                    case "select_contacts":
                        {
                            var picked = ResolveContacts(cmd.Contacts);
                            if (picked.Count > 0) VoiceAgentBridge.SelectContacts?.Invoke(picked, false);
                            else NoContactFeedback(cmd.Contacts?.FirstOrDefault());
                            break;
                        }

                    case "delete_chats":
                    case "delete_contacts":
                        {
                            // select what was asked for (everything / the named people / keep the current selection), then ask to confirm
                            if (cmd.All) VoiceAgentBridge.SelectAllContacts?.Invoke();
                            else if (cmd.Contacts is { Count: > 0 })
                            {
                                var picked = ResolveContacts(cmd.Contacts);
                                if (picked.Count == 0) { NoContactFeedback(cmd.Contacts[0]); break; }
                                VoiceAgentBridge.SelectContacts?.Invoke(picked, true);
                            }
                            VoiceAgentBridge.RequestDelete?.Invoke(cmd.Action == "delete_chats" ? "chats" : "contacts");
                            break;
                        }

                    case "confirm_dialog": VoiceAgentBridge.AnswerDialog?.Invoke(true); break;
                    case "reject_dialog": VoiceAgentBridge.AnswerDialog?.Invoke(false); break;
                    case "accept_call": VoiceAgentBridge.AnswerIncomingCall?.Invoke(true); break;
                    case "reject_call": VoiceAgentBridge.AnswerIncomingCall?.Invoke(false); break;

                    case "needs_contact":
                    case "unknown":
                        break;      // the interpreter already put the right reply (or silence) in cmd.Reply
                }
            });
        }

        private List<ContactManagerPageModel> ResolveContacts(IEnumerable<string>? names) =>
            (names ?? Enumerable.Empty<string>())
                .Select(FindContact)
                .Where(c => c != null)
                .Cast<ContactManagerPageModel>()
                .Distinct()
                .ToList();

        private ContactManagerPageModel? FindContact(string? nameHint)
        {
            if (string.IsNullOrWhiteSpace(nameHint)) return null;
            return _contacts.FirstOrDefault(c => c.Name.Equals(nameHint, StringComparison.OrdinalIgnoreCase))
                ?? _contacts.FirstOrDefault(c =>
                       c.Name.Contains(nameHint, StringComparison.OrdinalIgnoreCase) ||
                       nameHint.Contains(c.Name, StringComparison.OrdinalIgnoreCase));
        }

        private void NoContactFeedback(string? name) =>
            AgentReply?.Invoke($"لم أجد \"{name}\" في جهات الاتصال.");

        private static async Task SpeakAsync(string text)
        {
            try { await TextToSpeech.Default.SpeakAsync(text); }
            catch (Exception ex) { Debug.WriteLine($"TTS: {ex.Message}"); }
        }

        public void Dispose()
        {
            _listenCts?.Cancel();
            _listenCts?.Dispose();
            (_stt as IDisposable)?.Dispose();
            (_classifier as IDisposable)?.Dispose();
        }
    }

    // ════════════════════════════════════════════════════════════════════
    //  Config – obsolete shim so MauiProgram / MainPage still compile.
    //  Delete it together with the "Server IP" UI.
    // ════════════════════════════════════════════════════════════════════
    public static class VoiceAgentConfig
    {
        [Obsolete("The voice agent runs on-device; no server address is needed.")]
        public static void Configure(string? pcLocalIp = null) { }
    }

    // ════════════════════════════════════════════════════════════════════
    //  Bridge (unchanged)
    // ════════════════════════════════════════════════════════════════════
    public static class VoiceAgentBridge
    {
        public static Func<CancellationToken, Task<byte[]?>>? RecordAudioAsync { get; set; }
        public static Action? NavigateToHome { get; set; }

        /// <summary>
        /// Set this whenever the user opens a Chat page, clear it on close.
        /// Chat-context commands use it so they work without a contact name in the transcript.
        /// </summary>
        public static ContactManagerPageModel? CurrentChatContact { get; set; }

        public static Action<ContactManagerPageModel>? NavigateToChat { get; set; }
        public static Action<ContactManagerPageModel, string>? SendTextMessage { get; set; }
        public static Action<ContactManagerPageModel>? ShowContactLocation { get; set; }

        /// <summary>Opens the map page focused on the given contact.</summary>
        public static Action<ContactManagerPageModel>? TrackContactOnMap { get; set; }
        public static Action<ContactManagerPageModel>? StartAudioCall { get; set; }
        public static Action<ContactManagerPageModel>? StartVideoCall { get; set; }
        public static Action? StopCurrentCall { get; set; }
        public static Action? StartAudioRecording { get; set; }
        public static Action? StopAudioRecording { get; set; }

        // ── main-screen voice control (set by MainPage) ──
        public static Func<VoiceUi>? GetUi { get; set; }
        public static Action? OpenMap { get; set; }
        public static Action<bool>? SetSelectionMode { get; set; }
        public static Action? SelectAllContacts { get; set; }
        /// <summary>(contacts, replace): replace=true swaps the current selection, false adds to it. Enters selection mode.</summary>
        public static Action<IReadOnlyList<ContactManagerPageModel>, bool>? SelectContacts { get; set; }
        /// <summary>"chats" or "contacts": opens the same confirm dialog as the Delete button.</summary>
        public static Action<string>? RequestDelete { get; set; }
        /// <summary>true = the dialog's confirm button, false = its cancel button.</summary>
        public static Action<bool>? AnswerDialog { get; set; }
        /// <summary>true = accept the ringing call, false = decline it.</summary>
        public static Action<bool>? AnswerIncomingCall { get; set; }

        /// <summary>Set by the platform recorder: true while a call or a voice/video recording owns the mic.</summary>
        public static Func<bool>? IsMediaBusy { get; set; }
    }
}