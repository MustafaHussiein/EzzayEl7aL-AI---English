// Services/LocalVoiceEngines.cs
// On-device speech-to-text + intent classification. No server, no network.
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
//using SherpaOnnx;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
//using Whisper.net;

namespace EzzayEl7aL.Services
{
    public sealed record SttResult(string Text, double Confidence);
    public sealed record IntentPrediction(string Action, double Confidence);

    // Named "Local…" on purpose: CommunityToolkit.Maui already has an ISpeechToText.
    public interface ILocalSpeechToText
    {
        bool IsReady { get; }
        Task InitializeAsync();
        Task<SttResult> TranscribeAsync(byte[] wav, IReadOnlyList<string> contactNames, CancellationToken ct = default);
    }

    public interface ILocalIntentClassifier
    {
        bool IsReady { get; }
        Task InitializeAsync();
        IntentPrediction Predict(string transcript);
    }

    // ════════════════════════════════════════════════════════════════════
    //  Model files: shipped as MauiAssets, copied once to AppDataDirectory
    //  (Whisper.net / ONNX need a real file path).
    // ════════════════════════════════════════════════════════════════════
    internal static class ModelFiles
    {
        /// <summary>Bump when you ship new model files so every device re-copies them.</summary>
        public const string Version = "2";

        public static async Task<string> EnsureAsync(string assetPath)      // e.g. "models/stt/ggml-model.bin"
        {
            var target = Path.Combine(FileSystem.AppDataDirectory,
                                      assetPath.Replace('/', Path.DirectorySeparatorChar));
            var key = $"ModelVer:{assetPath}";
            if (File.Exists(target) && Preferences.Default.Get(key, "") == Version) return target;

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var tmp = target + ".tmp";
                using (var src = await FileSystem.OpenAppPackageFileAsync(assetPath))
                using (var dst = File.Create(tmp))
                    await src.CopyToAsync(dst);
                File.Move(tmp, target, true);
                Preferences.Default.Set(key, Version);
                return target;
            }
            catch when (File.Exists(target))
            {
                return target;      // side-loaded file (dev) – use it
            }
        }


    }

    // ════════════════════════════════════════════════════════════════════
    //  WAV → mono 16 kHz float samples (what Whisper expects)
    // ════════════════════════════════════════════════════════════════════
    internal static class WavDecoder
    {
        public static float[] ToMono16k(byte[] wav)
        {
            int channels = 1, rate = 16000, bits = 16, format = 1, dataStart = 0, dataLen = wav.Length;

            if (wav.Length > 44 && Encoding.ASCII.GetString(wav, 0, 4) == "RIFF")
            {
                int pos = 12;
                dataStart = -1;
                while (pos + 8 <= wav.Length)
                {
                    var id = Encoding.ASCII.GetString(wav, pos, 4);
                    int size = BitConverter.ToInt32(wav, pos + 4);
                    if (id == "fmt ")
                    {
                        format = BitConverter.ToInt16(wav, pos + 8);
                        channels = Math.Max(1, (int)BitConverter.ToInt16(wav, pos + 10));
                        rate = BitConverter.ToInt32(wav, pos + 12);
                        bits = BitConverter.ToInt16(wav, pos + 22);
                    }
                    else if (id == "data")
                    {
                        dataStart = pos + 8;
                        dataLen = (size <= 0 || dataStart + size > wav.Length) ? wav.Length - dataStart : size;
                        break;
                    }
                    pos += 8 + Math.Max(0, size) + (size & 1);
                }
                if (dataStart < 0) return Array.Empty<float>();
            }
            // else: treat as raw PCM16 16 kHz mono

            int bytesPer = bits / 8;
            int frames = dataLen / (bytesPer * channels);
            var mono = new float[frames];
            for (int i = 0; i < frames; i++)
            {
                float sum = 0;
                for (int c = 0; c < channels; c++)
                {
                    int o = dataStart + (i * channels + c) * bytesPer;
                    sum += (bits == 16) ? BitConverter.ToInt16(wav, o) / 32768f
                         : (bits == 32 && format == 3) ? BitConverter.ToSingle(wav, o)
                         : 0f;
                }
                mono[i] = sum / channels;
            }

            if (rate == 16000) return mono;
            int outLen = (int)((long)mono.Length * 16000 / rate);
            var res = new float[outLen];
            double step = (double)rate / 16000;
            for (int i = 0; i < outLen; i++)                     // linear interpolation
            {
                double p = i * step; int i0 = (int)p; double f = p - i0;
                float a = mono[Math.Min(i0, mono.Length - 1)], b = mono[Math.Min(i0 + 1, mono.Length - 1)];
                res[i] = (float)(a + (b - a) * f);
            }
            return res;
        }
    }

   
    // ════════════════════════════════════════════════════════════════════
    //  STT – Arabic FastConformer (NeMo, e.g. Sabeq-ASR) exported to ONNX
    //  and run by sherpa-onnx (offline CTC). Fully local, no network.
    //
    //  Files in Resources/Raw/models/stt-sherpa/ (build action: MauiAsset):
    //    model.int8.onnx   exported + metadata added + int8 quantized
    //    tokens.txt        "<token> <id>" per line, blank token last
    //  Produce them with export_sabeq_for_sherpa.py.
    //
    //  To use it, register this class instead of WhisperNetSpeechToText:
    //    builder.Services.AddSingleton<ILocalSpeechToText, SherpaNemoCtcSpeechToText>();
    //
    //  Note: a CTC model has no text prompt, so the contact-name biasing that
    //  the Whisper version does is not available here. Names are matched later
    //  by VoiceAgentService.FindContact.
    // ════════════════════════════════════════════════════════════════════
    // ════════════════════════════════════════════════════════════════════
    //  Intent classifier – your trained model exported to ONNX
    //
    //  Files in Resources/Raw/models/intent/:
    //    model.onnx      inputs: input_ids [+ attention_mask] [+ token_type_ids]; output: logits [1,N]
    //    vocab.txt       one token per line (line number = id)
    //    labels.json     ["open_chat","get_location",...]  in class-index order
    //    config.json     see IntentConfig below (all fields optional)
    // ════════════════════════════════════════════════════════════════════
    public sealed class OnnxIntentClassifier : ILocalIntentClassifier, IDisposable
    {
        private sealed class IntentConfig
        {
            public string Tokenizer { get; set; } = "wordpiece";   // "wordpiece" | "char"
            public int MaxLen { get; set; } = 48;
            public bool Lowercase { get; set; } = true;
            public bool NormalizeArabic { get; set; } = false;     // set true if you trained on normalised text
            public string ClsToken { get; set; } = "[CLS]";
            public string SepToken { get; set; } = "[SEP]";
            public string PadToken { get; set; } = "[PAD]";
            public string UnkToken { get; set; } = "[UNK]";
        }

        private InferenceSession? _session;
        private SimpleTokenizer? _tok;
        private string[] _labels = Array.Empty<string>();

        public bool IsReady => _session != null;

        public async Task InitializeAsync()
        {
            if (_session != null) return;
            var model = await ModelFiles.EnsureAsync("models/intent/model.onnx");
            var vocab = await ModelFiles.EnsureAsync("models/intent/vocab.txt");
            var labels = await ModelFiles.EnsureAsync("models/intent/labels.json");
            string? cfgPath = null;
            try { cfgPath = await ModelFiles.EnsureAsync("models/intent/config.json"); } catch { }

            var cfg = cfgPath != null && File.Exists(cfgPath)
                ? JsonSerializer.Deserialize<IntentConfig>(File.ReadAllText(cfgPath),
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower }) ?? new()
                : new IntentConfig();

            _labels = JsonSerializer.Deserialize<string[]>(File.ReadAllText(labels)) ?? Array.Empty<string>();
            _tok = new SimpleTokenizer(File.ReadAllLines(vocab), cfg);
            await Task.Run(() => _session = new InferenceSession(model,
                new SessionOptions { IntraOpNumThreads = 2, InterOpNumThreads = 1 }));
        }

        public IntentPrediction Predict(string transcript)
        {
            if (_session == null || _tok == null || _labels.Length == 0)
                return new IntentPrediction("unknown", 0);

            try
            {
                var (ids, mask) = _tok.Encode(transcript ?? "");

                if (ids == null || mask == null ||
                    ids.Length == 0 || ids.Length != mask.Length)
                {
                    return new IntentPrediction("unknown", 0);
                }

                var dims = new[] { 1, ids.Length };
                var inputs = new List<NamedOnnxValue>();

                foreach (var (name, meta) in _session.InputMetadata)
                {
                    long[] values;

                    if (name.Contains("mask", StringComparison.OrdinalIgnoreCase))
                    {
                        values = mask;
                    }
                    else if (name.Contains("token_type", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("type_ids", StringComparison.OrdinalIgnoreCase))
                    {
                        values = new long[ids.Length];
                    }
                    else if (name.Contains("position", StringComparison.OrdinalIgnoreCase))
                    {
                        values = Enumerable.Range(0, ids.Length)
                            .Select(i => (long)i)
                            .ToArray();
                    }
                    else if (name.Contains("input_ids", StringComparison.OrdinalIgnoreCase) ||
                             name.Equals("input", StringComparison.OrdinalIgnoreCase) ||
                             name.Equals("ids", StringComparison.OrdinalIgnoreCase) ||
                             name.Contains("token_ids", StringComparison.OrdinalIgnoreCase))
                    {
                        values = ids;
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"Unsupported ONNX input: {name}");

                        return new IntentPrediction("unknown", 0);
                    }

                    if (meta.ElementType == typeof(long))
                    {
                        inputs.Add(NamedOnnxValue.CreateFromTensor(
                            name,
                            new DenseTensor<long>(values, dims)));
                    }
                    else if (meta.ElementType == typeof(int))
                    {
                        inputs.Add(NamedOnnxValue.CreateFromTensor(
                            name,
                            new DenseTensor<int>(
                                values.Select(v => checked((int)v)).ToArray(),
                                dims)));
                    }
                    else
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"Unsupported input type: {name} ({meta.ElementType})");

                        return new IntentPrediction("unknown", 0);
                    }
                }

                if (inputs.Count == 0)
                    return new IntentPrediction("unknown", 0);

                // Prefer an output whose final dimension matches the label count.
                var outputMetadata = _session.OutputMetadata;

                var matchingOutputs = outputMetadata
                    .Where(kv =>
                        kv.Value.Dimensions.Length == 2 &&
                        kv.Value.Dimensions[^1] == _labels.Length)
                    .Select(kv => kv.Key)
                    .ToList();

                string? outputName = null;

                if (matchingOutputs.Count == 1)
                {
                    outputName = matchingOutputs[0];
                }
                else if (outputMetadata.Count == 1)
                {
                    outputName = outputMetadata.Keys.First();
                }
                else
                {
                    System.Diagnostics.Debug.WriteLine(
                        "Could not uniquely identify the ONNX classification output.");

                    return new IntentPrediction("unknown", 0);
                }

                using var results = _session.Run(inputs);

                var output = results.FirstOrDefault(r => r.Name == outputName);

                if (output == null)
                    return new IntentPrediction("unknown", 0);

                var logits = output.AsEnumerable<float>().ToArray();

                if (logits.Length != _labels.Length ||
                    logits.Any(v => float.IsNaN(v) || float.IsInfinity(v)))
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"Invalid classifier output: {outputName}");

                    return new IntentPrediction("unknown", 0);
                }

                // Numerically stable softmax.
                double max = logits.Max();
                var exp = logits
                    .Select(v => Math.Exp((double)v - max))
                    .ToArray();

                double sum = exp.Sum();

                if (sum <= 0 || double.IsNaN(sum) || double.IsInfinity(sum))
                    return new IntentPrediction("unknown", 0);

                int best = Array.IndexOf(logits, logits.Max());

                double confidence = exp[best] / sum;
                string label = _labels[best];

                System.Diagnostics.Debug.WriteLine(
                    $"Intent={label}, confidence={confidence:F3}, output={outputName}");

                return new IntentPrediction(label, confidence);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"Intent prediction error: {ex}");

                return new IntentPrediction("unknown", 0);
            }
        }
        public void Dispose() => _session?.Dispose();

        // ── Tokenizer: BERT-style WordPiece or character level ───────────
        private sealed class SimpleTokenizer
        {
            private readonly Dictionary<string, int> _vocab = new();
            private readonly bool _wordpiece, _lower, _normalize;
            private readonly int _maxLen, _cls, _sep, _pad, _unk;

            public SimpleTokenizer(string[] vocabLines, IntentConfig cfg)
            {
                for (int i = 0; i < vocabLines.Length; i++)
                    _vocab.TryAdd(vocabLines[i].TrimEnd('\r', '\n'), i);
                _wordpiece = cfg.Tokenizer.Equals("wordpiece", StringComparison.OrdinalIgnoreCase);
                _lower = cfg.Lowercase; _normalize = cfg.NormalizeArabic; _maxLen = cfg.MaxLen;
                _cls = Id(cfg.ClsToken); _sep = Id(cfg.SepToken); _pad = Math.Max(0, Id(cfg.PadToken)); _unk = Id(cfg.UnkToken);
            }

            private int Id(string t) => _vocab.TryGetValue(t, out var i) ? i : -1;

            public (long[] ids, long[] mask) Encode(string text)
            {
                text = _normalize ? ArabicText.Norm(text) : _lower ? text.ToLowerInvariant() : text;

                var toks = new List<int>();
                if (_wordpiece)
                    foreach (var w in BasicSplit(text)) toks.AddRange(WordPiece(w));
                else
                    foreach (var ch in text)
                    {
                        if (_vocab.TryGetValue(ch.ToString(), out var id)) toks.Add(id);
                        else if (!char.IsWhiteSpace(ch) && _unk >= 0) toks.Add(_unk);
                    }

                int room = _maxLen - (_cls >= 0 ? 1 : 0) - (_sep >= 0 ? 1 : 0);
                if (toks.Count > room) toks.RemoveRange(room, toks.Count - room);

                var ids = new List<int>();
                if (_cls >= 0) ids.Add(_cls);
                ids.AddRange(toks);
                if (_sep >= 0) ids.Add(_sep);

                var outIds = new long[_maxLen]; var mask = new long[_maxLen];
                for (int i = 0; i < _maxLen; i++)
                {
                    if (i < ids.Count) { outIds[i] = ids[i]; mask[i] = 1; }
                    else outIds[i] = _pad;
                }
                return (outIds, mask);
            }

            private static IEnumerable<string> BasicSplit(string text)
            {
                var sb = new StringBuilder();
                foreach (var ch in text)
                {
                    if (char.IsWhiteSpace(ch)) { if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); } }
                    else if (char.IsPunctuation(ch) || char.IsSymbol(ch))
                    {
                        if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
                        yield return ch.ToString();
                    }
                    else sb.Append(ch);
                }
                if (sb.Length > 0) yield return sb.ToString();
            }

            private IEnumerable<int> WordPiece(string word)
            {
                if (word.Length > 100) { if (_unk >= 0) yield return _unk; yield break; }
                var pieces = new List<int>();
                int start = 0;
                while (start < word.Length)
                {
                    int end = word.Length, found = -1;
                    while (start < end)
                    {
                        var sub = (start > 0 ? "##" : "") + word.Substring(start, end - start);
                        if (_vocab.TryGetValue(sub, out var id)) { found = id; break; }
                        end--;
                    }
                    if (found < 0) { if (_unk >= 0) yield return _unk; yield break; }   // whole word -> [UNK]
                    pieces.Add(found);
                    start = end;
                }
                foreach (var p in pieces) yield return p;
            }
        }
    }
}