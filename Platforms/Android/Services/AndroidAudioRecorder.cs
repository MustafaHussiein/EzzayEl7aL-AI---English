// Platforms/Android/Services/AndroidAudioRecorder.cs
// Records ONE spoken command and returns it as a 16 kHz mono 16-bit WAV (what WavDecoder/Whisper expect).
// Uses AudioRecord (raw PCM) instead of MediaRecorder: no 3GP/AMR container, and silence is detected from
// the real audio level instead of from file growth.
#if ANDROID
using Android.Media;
using EzzayEl7aL.PageModels;
using EzzayEl7aL.Services;
using System.Diagnostics;

// This namespace contains a segment called "Android", so Android.Media.* must be aliased / global::-qualified
using AudioEncoding = global::Android.Media.Encoding;
using AudioState = global::Android.Media.State;

namespace EzzayEl7aL.Platforms.Android.Services
{
    public class AndroidAudioRecorder : IDisposable
    {
        private readonly MediaCallManagerPageModel _callManager;
        private readonly MediaRecordManagerPageModel _recordManager;

        private volatile bool _isRecording;
        private volatile bool _stopRequested;

        private const int SampleRate = 16000;
        private const int ChunkBytes = 3200;          // 100 ms of 16-bit mono
        private const int ChunkMs = 100;
        private const int EndSilenceMs = 900;         // a pause this long ends the command
        private const int MinSpeechMs = 300;          // shorter blips (clicks, taps) are ignored
        private const int MaxUtteranceMs = 12000;
        private const int PreRollChunks = 3;          // keep 300 ms before speech starts
        private const double MinThreshold = 0.015;    // RMS 0..1; raised automatically in noisy rooms

        public AndroidAudioRecorder(
            MediaCallManagerPageModel callManager,
            MediaRecordManagerPageModel recordManager)
        {
            _callManager = callManager;
            _recordManager = recordManager;
            VoiceAgentBridge.RecordAudioAsync = RecordAsync;
            VoiceAgentBridge.IsMediaBusy = () => MicBusy;
        }

        private bool MicBusy => _callManager.IsAudioCalling || _callManager.IsVideoCalling || _recordManager.IsRecording;

        /// <summary>Waits for speech, records until a pause, returns a WAV. Returns null if the mic is busy or permission is missing.</summary>
        public async Task<byte[]?> RecordAsync(CancellationToken ct)
        {
            if (_isRecording) { Debug.WriteLine("⚠️ VoiceAgent: already recording, skip"); return null; }
            // Do NOT bail out when a call / recording is active: the agent must stay able to hear
            // "stop call" / "stop recording". VoiceAgentService ignores every other command while busy.

            var status = await MainThread.InvokeOnMainThreadAsync(async () =>
            {
                var s = await Permissions.CheckStatusAsync<Permissions.Microphone>();
                if (s != PermissionStatus.Granted)
                    s = await Permissions.RequestAsync<Permissions.Microphone>();
                return s;
            });
            if (status != PermissionStatus.Granted)
            {
                Debug.WriteLine("❌ VoiceAgent: microphone permission not granted");
                return null;
            }

            _isRecording = true;
            _stopRequested = false;
            try
            {
                return await Task.Run(() => Capture(ct), ct);
            }
            catch (OperationCanceledException) { return null; }
            catch (Exception ex)
            {
                Debug.WriteLine($"❌ AndroidAudioRecorder: {ex}");
                return null;
            }
            finally { _isRecording = false; }
        }

        /// <summary>Asks the current recording to finish now. The pending RecordAsync call returns what was captured.</summary>
        public Task<byte[]?> StopAndReadAsync()
        {
            _stopRequested = true;
            return Task.FromResult<byte[]?>(null);
        }

        private byte[]? Capture(CancellationToken ct)
        {
            int minBuf = AudioRecord.GetMinBufferSize(SampleRate, ChannelIn.Mono, AudioEncoding.Pcm16bit);
            if (minBuf <= 0) return null;

            using var rec = new AudioRecord(AudioSource.VoiceRecognition, SampleRate, ChannelIn.Mono,
                                            AudioEncoding.Pcm16bit, Math.Max(minBuf, ChunkBytes * 4));
            if (rec.State != AudioState.Initialized)
            {
                Debug.WriteLine("❌ VoiceAgent: AudioRecord failed to initialise (mic in use by another app?)");
                return null;
            }

            rec.StartRecording();
            Debug.WriteLine("🎤 VoiceAgent: listening…");
            try
            {
                var pre = new Queue<byte[]>();
                var pcm = new MemoryStream();
                double noise = 0.01;
                bool speaking = false;
                int speechMs = 0, silentMs = 0, utterMs = 0;

                while (!ct.IsCancellationRequested)
                {
                    var buf = new byte[ChunkBytes];
                    int n = ReadFully(rec, buf);
                    if (n <= 0) return null;

                    double rms = Rms(buf, n);
                    bool voice = rms > Math.Max(MinThreshold, noise * 3);

                    if (!speaking)
                    {
                        if (voice)
                        {
                            speaking = true;
                            speechMs = utterMs = ChunkMs;
                            silentMs = 0;
                            foreach (var p in pre) pcm.Write(p, 0, p.Length);
                            pre.Clear();
                            pcm.Write(buf, 0, n);
                        }
                        else
                        {
                            noise = noise * 0.95 + rms * 0.05;          // learn the room's background level
                            pre.Enqueue(buf);
                            if (pre.Count > PreRollChunks) pre.Dequeue();
                        }
                        continue;
                    }

                    pcm.Write(buf, 0, n);
                    utterMs += ChunkMs;
                    if (voice) { speechMs += ChunkMs; silentMs = 0; }
                    else silentMs += ChunkMs;

                    if (silentMs >= EndSilenceMs || utterMs >= MaxUtteranceMs || _stopRequested)
                    {
                        if (speechMs >= MinSpeechMs)
                        {
                            Debug.WriteLine($"🎤 VoiceAgent: captured {utterMs} ms");
                            return ToWav(pcm.ToArray());
                        }
                        if (_stopRequested) return null;
                        pcm.SetLength(0);                                // too short: start over
                        speaking = false;
                    }
                }
                return null;
            }
            finally
            {
                try { rec.Stop(); } catch { }
            }
        }

        private static int ReadFully(AudioRecord rec, byte[] buf)
        {
            int total = 0;
            while (total < buf.Length)
            {
                int n = rec.Read(buf, total, buf.Length - total);
                if (n <= 0) return total > 0 ? total : n;
                total += n;
            }
            return total;
        }

        private static double Rms(byte[] buf, int bytes)
        {
            int samples = bytes / 2;
            double sum = 0;
            for (int i = 0; i < samples; i++)
            {
                short s = (short)(buf[2 * i] | (buf[2 * i + 1] << 8));
                sum += (double)s * s;
            }
            return Math.Sqrt(sum / Math.Max(1, samples)) / 32768.0;
        }

        private static byte[] ToWav(byte[] pcm)
        {
            using var ms = new MemoryStream(44 + pcm.Length);
            using var w = new BinaryWriter(ms);
            w.Write("RIFF"u8); w.Write(36 + pcm.Length); w.Write("WAVE"u8);
            w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1);
            w.Write(SampleRate); w.Write(SampleRate * 2); w.Write((short)2); w.Write((short)16);
            w.Write("data"u8); w.Write(pcm.Length); w.Write(pcm);
            w.Flush();
            return ms.ToArray();
        }

        public void Dispose() => _stopRequested = true;
    }
}
#endif