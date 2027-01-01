using EzzayEl7aL.PageModels;
using EzzayEl7aL.Services;
using NAudio.Wave;
using System.Diagnostics;

namespace EzzayEl7aL.Platforms.Windows.Services
{
    public class WindowsAudioRecorder : IDisposable
    {
        private readonly MediaCallManagerPageModel _callManager;
        private readonly MediaRecordManagerPageModel _recordManager;

        // ── State ─────────────────────────────────────────────────────────────
        private WaveInEvent? _waveIn;
        private MemoryStream? _memStream;
        private WaveFileWriter? _writer;
        private TaskCompletionSource<byte[]?>? _tcs;
        private CancellationTokenSource? _internalCts;
        private readonly object _lockObj = new();

        private volatile float _peakRms;
        private volatile bool _speechDetected;
        private bool _hasStartedNatively;
        private bool _isCleaningUp;

        // ── Tuning ────────────────────────────────────────────────────────────
        private const int SAMPLE_RATE = 16_000;
        private const int CHANNELS = 1;
        private const int BITS = 16;
        private const float SPEECH_THRESHOLD = 0.02f;
        private const float NOISE_FLOOR = 0.005f;
        private const double SILENCE_AFTER_SPEECH_MS = 1_500;
        private const double MAX_WAIT_FOR_SPEECH_MS = 8_000;
        private const double MAX_DURATION_MS = 12_000;
        private const int POLL_MS = 100;

        public WindowsAudioRecorder(
            MediaCallManagerPageModel callManager,
            MediaRecordManagerPageModel recordManager)
        {
            _callManager = callManager;
            _recordManager = recordManager;
            VoiceAgentBridge.RecordAudioAsync = RecordAsync;
            VoiceAgentBridge.IsMediaBusy = () =>
                _callManager.IsAudioCalling || _callManager.IsVideoCalling || _recordManager.IsRecording;
            LogAvailableDevices();
        }

        // ════════════════════════════════════════════════════════════════════
        //  PUBLIC RECORD ENGINE
        // ════════════════════════════════════════════════════════════════════

        public async Task<byte[]?> RecordAsync(CancellationToken externalCt)
        {
            lock (_lockObj)
            {
                // A call / recording being active is NOT a reason to refuse any more: the agent must stay
                // able to hear "stop call" / "stop recording" (VoiceAgentService ignores other commands then).
                if (_waveIn != null)
                {
                    Debug.WriteLine("⚠️ VoiceAgent: already recording, ignoring activation request.");
                    return null;
                }

                _peakRms = 0;
                _speechDetected = false;
                _hasStartedNatively = false;
                _isCleaningUp = false;
                _tcs = new TaskCompletionSource<byte[]?>();
                _internalCts = new CancellationTokenSource();

                var format = new WaveFormat(SAMPLE_RATE, BITS, CHANNELS);
                _memStream = new MemoryStream();
                _writer = new WaveFileWriter(_memStream, format);

                _waveIn = new WaveInEvent
                {
                    WaveFormat = format,
                    BufferMilliseconds = 80,
                    DeviceNumber = FindBestMicDevice(),
                };

                _waveIn.DataAvailable += OnDataAvailable;
                _waveIn.RecordingStopped += OnRecordingStopped;
            }

            try
            {
                try
                {
                    _waveIn.StartRecording();
                    _hasStartedNatively = true;
                }
                catch (Exception nativeEx)
                {
                    Debug.WriteLine($"❌ Native WaveIn Interop Allocation Failed: {nativeEx.Message}");
                    SafeCleanUpAudioObjects();
                    _tcs?.TrySetResult(null);
                    return null;
                }

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                    externalCt, _internalCts.Token);

                double elapsed = 0;
                double silenceMs = 0;

                while (!linked.Token.IsCancellationRequested && elapsed < MAX_DURATION_MS)
                {
                    await Task.Delay(POLL_MS, linked.Token).ContinueWith(_ => { });
                    elapsed += POLL_MS;

                    float peak = _peakRms;
                    _peakRms = 0;

                    if (!_speechDetected)
                    {
                        if (peak >= SPEECH_THRESHOLD)
                        {
                            _speechDetected = true;
                            silenceMs = 0;
                        }
                        else if (elapsed >= MAX_WAIT_FOR_SPEECH_MS)
                        {
                            break;
                        }
                    }
                    else
                    {
                        if (peak < NOISE_FLOOR)
                        {
                            silenceMs += POLL_MS;
                            if (silenceMs >= SILENCE_AFTER_SPEECH_MS) break;
                        }
                        else
                        {
                            silenceMs = 0;
                        }
                    }
                }

                RequestStopRecording();
                return await _tcs.Task;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Runtime recording loop exception handled: {ex.Message}");
                RequestStopRecording();
                return null;
            }
        }

        // ════════════════════════════════════════════════════════════════════
        //  NATIVE BUFFER HANDLING & CLEANUP
        // ════════════════════════════════════════════════════════════════════

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            // Thread-safe isolation check to ensure we aren't writing into closed unmanaged pipelines
            if (_isCleaningUp || _writer == null) return;

            try
            {
                _writer.Write(e.Buffer, 0, e.BytesRecorded);
            }
            catch { return; }

            float peak = 0;
            for (int i = 0; i < e.BytesRecorded - 1; i += 2)
            {
                float n = Math.Abs(BitConverter.ToInt16(e.Buffer, i) / 32768f);
                if (n > peak) peak = n;
            }
            if (peak > _peakRms) _peakRms = peak;
        }

        private void OnRecordingStopped(object? sender, StoppedEventArgs e)
        {
            try
            {
                if (_writer != null)
                {
                    _writer.Flush();
                }

                var bytes = _memStream?.ToArray();
                if (!_speechDetected || bytes == null || bytes.Length < 8_000)
                {
                    _tcs?.TrySetResult(null);
                }
                else
                {
                    _tcs?.TrySetResult(bytes);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ Recording pipeline completion fault: {ex.Message}");
                _tcs?.TrySetResult(null);
            }
            finally
            {
                SafeCleanUpAudioObjects();
            }
        }

        private void RequestStopRecording()
        {
            lock (_lockObj)
            {
                if (!_hasStartedNatively)
                {
                    SafeCleanUpAudioObjects();
                    return;
                }

                try
                {
                    _waveIn?.StopRecording();
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"⚠️ waveInStop Driver Failure: {ex.Message}");
                    _tcs?.TrySetResult(null);
                    SafeCleanUpAudioObjects();
                }
            }
        }

        private void SafeCleanUpAudioObjects()
        {
            // CRITICAL FIX: The lock object paired with the _isCleaningUp flag stops 
            // concurrent execution across your poll loop and OnRecordingStopped.
            lock (_lockObj)
            {
                if (_isCleaningUp) return;
                _isCleaningUp = true;

                if (_waveIn != null)
                {
                    try
                    {
                        // Disconnect unmanaged hook handlers so late driver loops never hit disposed code
                        _waveIn.DataAvailable -= OnDataAvailable;
                        _waveIn.RecordingStopped -= OnRecordingStopped;
                        _waveIn.Dispose();
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"⚠️ Execution isolation on waveInUnprepareHeader skipped: {ex.Message}");
                    }
                    finally
                    {
                        _waveIn = null;
                    }
                }

                try { _writer?.Dispose(); } catch { } finally { _writer = null; }
                try { _memStream?.Dispose(); } catch { } finally { _memStream = null; }

                _hasStartedNatively = false;
            }
        }

        private static int FindBestMicDevice()
        {
            try
            {
                int count = WaveInEvent.DeviceCount;
                for (int i = 0; i < count; i++)
                {
                    var capabilities = WaveInEvent.GetCapabilities(i);
                    var name = (capabilities.ProductName ?? "").ToLower();
                    if (name.Contains("mic") || name.Contains("microphone"))
                    {
                        return i;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ Device capability scan exception: {ex.Message}");
            }
            return 0;
        }

        private static void LogAvailableDevices()
        {
            try
            {
                int count = WaveInEvent.DeviceCount;
                Debug.WriteLine($"🎤 Audio input devices detected ({count}):");
                for (int i = 0; i < count; i++)
                    Debug.WriteLine($"   [{i}] {WaveInEvent.GetCapabilities(i).ProductName}");
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"⚠️ Audio capabilities log blocked: {ex.Message}");
            }
        }

        public void Dispose()
        {
            _internalCts?.Cancel();
            _internalCts?.Dispose();
            RequestStopRecording();
        }
    }
}