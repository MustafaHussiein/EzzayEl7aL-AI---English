// Services/TinyAsrSpeechToText.cs
// On-device Arabic speech recognition with Telegram's TinyASR (Rust library with a C API, Apache-2.0).
// Drop-in replacement for SherpaNemoCtcSpeechToText: same ILocalSpeechToText contract, so the rest of the
// voice pipeline (interpreter, agent service, bridge) does not change.
//
// Files (build action MauiAsset) in Resources/Raw/models/tinyasr/ :
//     ar.tzf.gz            from the tinyasr repo, models/ar.tzf.gz           (31 MB, un-gzipped once on first start)
//     silero_vad.onnx.gz   from the tinyasr repo, models/silero_vad.onnx.gz (2 MB)
// Native library named "tinyasr": libtinyasr.so (Android arm64-v8a) / tinyasr.dll (Windows x64).
// Register it with:  builder.Services.AddSingleton<ILocalSpeechToText, TinyAsrSpeechToText>();
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace EzzayEl7aL.Services
{
    internal static class TinyAsrNative
    {
        private const string Lib = "tinyasr";

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint tinyasr_version();

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr tinyasr_load_file(
            [MarshalAs(UnmanagedType.LPUTF8Str)] string asrPath,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string vadPath,
            byte[] err, UIntPtr errLen);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern void tinyasr_free(IntPtr models);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern void tinyasr_set_threads(IntPtr models, uint threads);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr tinyasr_session_new(
            IntPtr models,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string lang,
            IntPtr clock, uint beam, int lowCpu,
            byte[] err, UIntPtr errLen);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr tinyasr_session_push(IntPtr session, float[] pcm, UIntPtr n);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr tinyasr_session_finish(IntPtr session);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern void tinyasr_session_set_context(
            IntPtr session,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? title,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? description,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string? caption,
            float score);

        [DllImport(Lib, CallingConvention = CallingConvention.Cdecl)]
        public static extern void tinyasr_session_free(IntPtr session);
    }

    public sealed class TinyAsrSpeechToText : ILocalSpeechToText, IDisposable
    {
        private const string ModelAsset = "models/tinyasr/ar.tzf.gz";
        private const string VadAsset = "models/tinyasr/silero_vad.onnx.gz";

        /// <summary>"ar" = Modern Standard, "ar-EG" = Egyptian. Other dialects: ar-Levantine, ar-Gulf, ar-IQ, ar-MA ...</summary>
        public string Language { get; set; } = "ar-EG";

        // Words that help the recogniser hear the commands of this app (biasing, not a restriction).
        private const string CommandHints =
            "افتح محادثة اتصل مكالمة صوتية مكالمة فيديو ابعت رسالة سجل وقف التسجيل انهاء المكالمة تتبع الخريطة حدد الكل احذف المحادثات جهات الاتصال نعم لا";

        private IntPtr _models;
        private readonly SemaphoreSlim _run = new(1, 1);

        public bool IsReady => _models != IntPtr.Zero;

        public async Task InitializeAsync()
        {
            if (_models != IntPtr.Zero) return;
            var sw = Stopwatch.StartNew();

            string asr = await EnsureUnzippedAsync(ModelAsset).ConfigureAwait(false);
            string vad = await EnsureUnzippedAsync(VadAsset).ConfigureAwait(false);
            Debug.WriteLine($"TinyASR files ready in {sw.ElapsedMilliseconds} ms");

            _models = await Task.Run(() =>
            {
                var err = new byte[512];
                var m = TinyAsrNative.tinyasr_load_file(asr, vad, err, (UIntPtr)err.Length);
                if (m == IntPtr.Zero)
                    throw new InvalidOperationException("TinyASR load failed: " + Text(err));

                // 2 threads: on phones more threads are not faster (see tinyasr.h)
                TinyAsrNative.tinyasr_set_threads(m, (uint)Math.Clamp(Environment.ProcessorCount / 4, 1, 2));
                return m;
            }).ConfigureAwait(false);

            Debug.WriteLine($"TinyASR ready (lib v{TinyAsrNative.tinyasr_version()}) in {sw.ElapsedMilliseconds} ms");
        }

        public async Task<SttResult> TranscribeAsync(byte[] wav, IReadOnlyList<string> contactNames,
                                                      CancellationToken ct = default)
        {
            if (_models == IntPtr.Zero) await InitializeAsync().ConfigureAwait(false);

            var samples = WavDecoder.ToMono16k(wav);
            if (samples.Length < 16000 / 4) return new SttResult("", 0);       // < 0.25 s

            await _run.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                string text = await Task.Run(() => Recognize(samples, contactNames), ct).ConfigureAwait(false);
                Debug.WriteLine($"🎤 STT(tinyasr): '{text}'");
                return new SttResult(text, text.Length == 0 ? 0 : 1.0);
            }
            finally { _run.Release(); }
        }

        // One session per utterance. Sessions are cheap, and a fresh one starts with a clean decoder state.
        private string Recognize(float[] samples, IReadOnlyList<string> contactNames)
        {
            var err = new byte[512];
            IntPtr s = TinyAsrNative.tinyasr_session_new(_models, Language, IntPtr.Zero, 0, 0, err, (UIntPtr)err.Length);
            if (s == IntPtr.Zero)
                throw new InvalidOperationException("TinyASR session failed: " + Text(err));

            try
            {
                // Contact names as the "title" (highest priority biasing) restore what the CTC model could not do:
                // names of your contacts are heard as names, not as similar-sounding words.
                string names = string.Join(" ", contactNames.Where(n => !string.IsNullOrWhiteSpace(n)).Take(25));
                TinyAsrNative.tinyasr_session_set_context(s, names.Length > 0 ? names : null, CommandHints, null, 0f);

                var words = new List<string>();
                List<string> lastPartial = new();

                const int chunk = 8000;                       // 0.5 s
                var buf = new float[chunk];
                for (int i = 0; i < samples.Length; i += chunk)
                {
                    int n = Math.Min(chunk, samples.Length - i);
                    if (n != buf.Length) buf = new float[n];
                    Array.Copy(samples, i, buf, 0, n);
                    Collect(TinyAsrNative.tinyasr_session_push(s, buf, (UIntPtr)n), words, ref lastPartial);
                }
                // a little silence so the end-of-turn detection closes the last sentence
                Collect(TinyAsrNative.tinyasr_session_push(s, new float[8000], (UIntPtr)8000), words, ref lastPartial);
                Collect(TinyAsrNative.tinyasr_session_finish(s), words, ref lastPartial);

                if (words.Count == 0) words.AddRange(lastPartial);      // nothing committed: use the last open words
                return Clean(string.Join(" ", words));
            }
            finally { TinyAsrNative.tinyasr_session_free(s); }
        }

        // The library returns a JSON array of events (valid only until its next call, so read it right away):
        //   commit  = final words, appended      replace = full-context words replacing all committed ones
        //   partial = not final yet (open + tail)   eou = end of turn
        private static void Collect(IntPtr json, List<string> words, ref List<string> lastPartial)
        {
            if (json == IntPtr.Zero) return;
            string? raw = Marshal.PtrToStringUTF8(json);
            if (string.IsNullOrEmpty(raw)) return;

            try
            {
                using var doc = JsonDocument.Parse(raw);
                foreach (var ev in doc.RootElement.EnumerateArray())
                {
                    string type = ev.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                    switch (type)
                    {
                        case "commit":
                            words.AddRange(WordTexts(ev, "words"));
                            break;
                        case "replace":
                            words.Clear();
                            words.AddRange(WordTexts(ev, "words"));
                            break;
                        case "partial":
                            lastPartial = WordTexts(ev, "open").Concat(WordTexts(ev, "tail")).ToList();
                            break;
                    }
                }
            }
            catch (Exception ex) { Debug.WriteLine($"TinyASR json: {ex.Message}"); }
        }

        private static List<string> WordTexts(JsonElement ev, string prop)
        {
            var list = new List<string>();
            if (!ev.TryGetProperty(prop, out var arr) || arr.ValueKind != JsonValueKind.Array) return list;
            foreach (var w in arr.EnumerateArray())
            {
                var text = w.ValueKind == JsonValueKind.String ? w.GetString()
                         : w.TryGetProperty("text", out var tx) ? tx.GetString() : null;
                if (!string.IsNullOrWhiteSpace(text)) list.Add(text!);
            }
            return list;
        }

        /// <summary>
        /// false (default): punctuation is removed, like the old model's output. Your intent classifier was trained on
        /// text without it, and "ابعت ، مرحبا" would be split differently by its tokenizer.
        /// true: keep TinyASR's punctuation and capitalisation (nicer for typed messages, risky for the classifier).
        /// </summary>
        public bool KeepPunctuation { get; set; } = false;

        private string Clean(string s)
        {
            s = s.Replace("...", " ");
            if (!KeepPunctuation)
                s = System.Text.RegularExpressions.Regex.Replace(s, @"[\p{P}\p{S}]+", " ");   // ، ؟ . ! " etc.
            return System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        }

        private static string Text(byte[] err)
        {
            int n = Array.IndexOf(err, (byte)0);
            return Encoding.UTF8.GetString(err, 0, n < 0 ? err.Length : n);
        }

        // Asset "x.gz" -> AppData/x (un-gzipped once; redone when ModelFiles.Version changes)
        private static async Task<string> EnsureUnzippedAsync(string gzAsset)
        {
            string gzPath = await ModelFiles.EnsureAsync(gzAsset).ConfigureAwait(false);
            string target = gzPath[..^3];
            string key = $"TinyAsrUnzipped:{gzAsset}";

            if (File.Exists(target) && Preferences.Default.Get(key, "") == ModelFiles.Version) return target;

            await Task.Run(() =>
            {
                string tmp = target + ".tmp";
                using (var src = File.OpenRead(gzPath))
                using (var gz = new GZipStream(src, CompressionMode.Decompress))
                using (var dst = File.Create(tmp))
                    gz.CopyTo(dst);
                File.Move(tmp, target, true);
                try { File.Delete(gzPath); } catch { }          // the .gz copy is no longer needed
            }).ConfigureAwait(false);

            Preferences.Default.Set(key, ModelFiles.Version);
            return target;
        }

        public void Dispose()
        {
            if (_models != IntPtr.Zero) { TinyAsrNative.tinyasr_free(_models); _models = IntPtr.Zero; }
        }
    }
}
