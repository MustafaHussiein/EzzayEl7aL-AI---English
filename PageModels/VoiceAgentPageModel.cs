// PageModels/VoiceAgentPageModel.cs
using EzzayEl7aL.Services;
using System.Diagnostics;

namespace EzzayEl7aL.PageModels
{
    /// <summary>
    /// ViewModel for the voice agent overlay.
    /// Uses plain C# events instead of ObservableProperty so the overlay
    /// code-behind can subscribe directly without compiled-binding issues.
    /// </summary>
    public class VoiceAgentPageModel
    {
        private readonly VoiceAgentService _agent;
        private bool _isListening;

        // ── Events consumed by VoiceAgentOverlay code-behind ─────────────────
        public event Action<bool>? ListeningStateChanged;
        public event Action<string>? TranscriptReady;
        public event Action<AgentCommand>? CommandReady;
        public event Action<string>? AgentReply;
        public event Action<string>? ErrorOccurred;
        public event Action<bool, string>? ServerStatusChanged;  // (online, displayText)

        public bool IsListening => _isListening;

        public VoiceAgentPageModel(VoiceAgentService agentService)
        {
            _agent = agentService;

            _agent.ListeningStateChanged += v =>
            {
                _isListening = v;
                ListeningStateChanged?.Invoke(v);
            };
            _agent.TranscriptReady += t => TranscriptReady?.Invoke(t);
            _agent.CommandReady += c => CommandReady?.Invoke(c);
            _agent.AgentReply += r => AgentReply?.Invoke(r);
            _agent.ErrorOccurred += e => ErrorOccurred?.Invoke(e);  
        }

        // ── Called by overlay mic button ──────────────────────────────────────

        public async Task ToggleListenAsync()
        {
            if (_isListening)
            {
                _agent.StopListening();
                return;
            }


            // Verify bridge is wired (recorder registered)
            if (VoiceAgentBridge.RecordAudioAsync == null)
            {
                ErrorOccurred?.Invoke("مسجّل الصوت غير جاهز بعد، أعد تشغيل التطبيق.");
                return;
            }

            // Check server before starting
            bool online = await _agent.IsServerReachableAsync();
            if (!online)
            {
                ServerStatusChanged?.Invoke(false, "🔴 نماذج الصوت غير جاهزة");
                return;   // the service has already raised ErrorOccurred with the real reason
            }

            // Fire and forget — loop runs until StopListening() is called
            _ = _agent.StartListeningAsync();
        }

        public async Task CheckServerAsync()
        {
            bool online = await _agent.IsServerReachableAsync();
            string text = "🟢المساعد الصوتى ";
            ServerStatusChanged?.Invoke(online, text);
        }

        /// <summary>
        /// Test without mic – send Arabic text directly to server.
        /// </summary>
        public async Task ProcessManualTextAsync(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            await _agent.ProcessTranscriptAsync(text);
        }
    }
}