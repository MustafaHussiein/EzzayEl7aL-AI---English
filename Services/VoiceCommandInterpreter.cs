//// Services/VoiceCommandInterpreter.cs
//// C# port of the guardrails in server.py: noise/hallucination filters, Arabic "sounds-like"
//// matching, contact snapping, message extraction, context rules and Arabic replies.
//// The classifier decides the ACTION; this code decides contact, message text and what is allowed.
//using System.Text;
//using System.Text.RegularExpressions;

//namespace EzzayEl7aL.Services
//{
//    // ════════════════════════════════════════════════════════════════════
//    //  Arabic text helpers
//    // ════════════════════════════════════════════════════════════════════
//    public static class ArabicText
//    {
//        private static readonly Regex Diacritics = new(@"[\u064B-\u065F\u0670\u0640]");
//        private static readonly Regex NonWord = new(@"[^\w\s]");
//        private static readonly Regex Spaces = new(@"\s+");
//        private static readonly Regex ArabicLetter = new(@"[\u0600-\u06FF]");

//        private static readonly Dictionary<char, char> LetterMap = new()
//        {
//            ['أ'] = 'ا',
//            ['إ'] = 'ا',
//            ['آ'] = 'ا',
//            ['ٱ'] = 'ا',
//            ['ى'] = 'ي',
//            ['ئ'] = 'ي',
//            ['ؤ'] = 'و',
//            ['ة'] = 'ه',
//            ['ک'] = 'ك',
//            ['ی'] = 'ي',
//        };

//        // Letters that ASR engines and dialects constantly swap
//        private static readonly Dictionary<char, char> SoundMap = new()
//        {
//            ['ص'] = 'س',
//            ['ث'] = 'س',
//            ['ط'] = 'ت',
//            ['ض'] = 'د',
//            ['ظ'] = 'ز',
//            ['ذ'] = 'ز',
//            ['ق'] = 'ك',
//            ['ح'] = 'ه',
//            ['ع'] = 'ا',
//            ['غ'] = 'خ',
//            ['ء'] = 'ا',
//        };

//        private static readonly HashSet<string> NoiseWords = new()
//        {
//            "نحن", "هو", "هي", "هذا", "هذه", "ذلك", "تلك", "كان", "كانت",
//            "يكون", "لديه", "لديها", "لدي", "الذي", "التي", "شكرا",
//            "عليكم", "السلام", "صلبي", "سلبي", "بيبي", "فافا",
//        };

//        private static string Translate(string s, Dictionary<char, char> map)
//        {
//            var sb = new StringBuilder(s.Length);
//            foreach (var c in s) sb.Append(map.TryGetValue(c, out var r) ? r : c);
//            return sb.ToString();
//        }

//        public static string Norm(string? text)
//        {
//            text = Translate(Diacritics.Replace(text ?? "", ""), LetterMap);
//            text = NonWord.Replace(text, " ");
//            return Spaces.Replace(text, " ").Trim().ToLowerInvariant();
//        }

//        public static string Skeleton(string text) => Translate(Norm(text), SoundMap);

//        /// <summary>Best of spelling similarity and sounds-like similarity (0..1).</summary>
//        public static double Sim(string a, string b) =>
//            Math.Max(Ratio(Norm(a), Norm(b)), Ratio(Skeleton(a), Skeleton(b)));

//        // Ratcliff/Obershelp – the same measure as Python's difflib.SequenceMatcher.ratio()
//        private static double Ratio(string a, string b)
//        {
//            int total = a.Length + b.Length;
//            return total == 0 ? 1.0 : 2.0 * Matches(a, 0, a.Length, b, 0, b.Length) / total;
//        }

//        private static int Matches(string a, int al, int ah, string b, int bl, int bh)
//        {
//            int best = 0, bi = al, bj = bl;
//            for (int i = al; i < ah; i++)
//                for (int j = bl; j < bh; j++)
//                {
//                    int k = 0;
//                    while (i + k < ah && j + k < bh && a[i + k] == b[j + k]) k++;
//                    if (k > best) { best = k; bi = i; bj = j; }
//                }
//            if (best == 0) return 0;
//            return best + Matches(a, al, bi, b, bl, bj) + Matches(a, bi + best, ah, b, bj + best, bh);
//        }

//        public static bool IsHallucination(string text)
//        {
//            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
//            if (words.Length < 6) return false;
//            var top = words.GroupBy(w => w).OrderByDescending(g => g.Count()).First();
//            return (double)top.Count() / words.Length > 0.38 && top.Count() > 5;
//        }

//        public static bool IsNoise(string text)
//        {
//            if (string.IsNullOrWhiteSpace(text) || !ArabicLetter.IsMatch(text)) return true;
//            var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
//            if (words.Length == 1 && words[0].Length < 2) return true;     // keeps 2-letter commands like "قف"
//            return words.Length > 0 && words.All(w => NoiseWords.Contains(w));
//        }
//    }

//    // ════════════════════════════════════════════════════════════════════
//    //  Interpreter
//    // ════════════════════════════════════════════════════════════════════
//    public sealed class CommandInterpreter
//    {
//        private static readonly HashSet<string> MainOnly = new() { "open_chat", "get_location" };
//        private static readonly HashSet<string> ChatOnly = new()
//            { "send_message", "audio_call", "video_call", "record_audio", "stop_recording", "stop_call" };
//        private static readonly string[] CmdWords =
//            { "ابعت", "ابعته", "ارسل", "ارسله", "اكتب", "اكتبله", "قول", "قوله", "له", "رساله", "الرساله" };

//        private static readonly Dictionary<string, string> Replies = new()
//        {
//            ["send_message"] = "تم إرسال الرسالة.",
//            ["audio_call"] = "بتصل دلوقتي.",
//            ["video_call"] = "بفتح مكالمة فيديو.",
//            ["record_audio"] = "بدأت التسجيل.",
//            ["stop_recording"] = "وقفت التسجيل.",
//            ["stop_call"] = "تمام، قفلت المكالمة.",
//        };

//        private const double TextMatch = 0.72;          // contact name found by scanning the transcript
//        private static readonly TimeSpan FollowUpWindow = TimeSpan.FromSeconds(45);

//        /// <summary>Below this the command is rejected with "مش متأكد". Tune it on your validation set.</summary>
//        public double MinConfidence { get; set; } = 0.5;

//        // Follow-up memory ("افتح محادثة" ... then just "أحمد"). Per device, so no sessions needed.
//        private string? _pendingIntent;
//        private DateTime _pendingAt;

//        public AgentCommand Interpret(string transcript, IReadOnlyList<string> contacts, string context,
//                                      ILocalIntentClassifier classifier)
//        {
//            transcript = (transcript ?? "").Trim();
//            if (ArabicText.IsHallucination(transcript)) return Make(transcript: transcript, reply: "تكلم بوضوح من فضلك.");
//            if (ArabicText.IsNoise(transcript)) return Make(transcript: transcript);

//            bool inChat = context == "chat";
//            var pred = classifier.Predict(transcript);

//            // A bare contact name right after "open chat" without a name
//            bool pendingValid = _pendingIntent != null && DateTime.UtcNow - _pendingAt < FollowUpWindow;
//            if (pendingValid && !inChat && (pred.Action == "unknown" || pred.Confidence < MinConfidence))
//            {
//                var (c, amb) = ResolveContact(transcript, contacts);
//                if (c != null) { var intent = _pendingIntent!; _pendingIntent = null; return Finish(intent, c, 0.85, transcript); }
//                if (amb.Count > 0) return NeedsContact(_pendingIntent!, amb, 0.85, transcript);
//            }

//            if (pred.Action == "unknown" || (!MainOnly.Contains(pred.Action) && !ChatOnly.Contains(pred.Action)))
//                return Make(transcript: transcript);                                  // silent unknown

//            if (pred.Confidence < MinConfidence)
//                return Make(conf: pred.Confidence, transcript: transcript, reply: "مش متأكد، ممكن تعيد الأمر؟");

//            // Context rules enforced in code
//            if (inChat && MainOnly.Contains(pred.Action))
//                return Make(conf: pred.Confidence, transcript: transcript, reply: "الأمر ده من الشاشة الرئيسية. ارجع للرئيسية الأول.");
//            if (!inChat && ChatOnly.Contains(pred.Action))
//                return Make(conf: pred.Confidence, transcript: transcript, reply: "افتح المحادثة الأول وبعدين قول الأمر.");

//            if (MainOnly.Contains(pred.Action))
//            {
//                var (contact, ambiguous) = ResolveContact(transcript, contacts);
//                if (ambiguous.Count > 0) return NeedsContact(pred.Action, ambiguous, pred.Confidence, transcript);
//                if (contact == null) return NeedsContact(pred.Action, null, pred.Confidence, transcript);
//                _pendingIntent = null;
//                return Finish(pred.Action, contact, pred.Confidence, transcript);
//            }

//            _pendingIntent = null;
//            return Finish(pred.Action, null, pred.Confidence, transcript);
//        }

//        // ── Result builders ──────────────────────────────────────────────

//        private AgentCommand Finish(string action, string? contact, double conf, string transcript)
//        {
//            if (action == "open_chat")
//                return Make("open_chat", contact, null, conf, $"تمام، بفتح المحادثة مع {contact}.", transcript);
//            if (action == "get_location")
//                return Make("get_location", contact, null, conf, $"ثانية واحدة، بجيب موقع {contact}.", transcript);

//            if (action == "send_message")
//            {
//                var text = StripCommandWords(transcript);
//                if (string.IsNullOrWhiteSpace(text))
//                    return Make(conf: conf, transcript: transcript, reply: "قول الرسالة اللي عايز تبعتها.");
//                return Make(action, null, text, conf, Replies[action], transcript);
//            }
//            return Make(action, null, null, conf, Replies.GetValueOrDefault(action, ""), transcript);
//        }

//        private AgentCommand NeedsContact(string intent, List<string>? ambiguous, double conf, string transcript)
//        {
//            _pendingIntent = intent;
//            _pendingAt = DateTime.UtcNow;
//            var reply = ambiguous is { Count: > 0 }
//                ? "تقصد مين؟ " + string.Join(" ولا ", ambiguous) + "؟"
//                : "مع مين؟ قول اسم جهة الاتصال.";
//            return Make("needs_contact", null, null, conf, reply, transcript);
//        }

//        private static AgentCommand Make(string action = "unknown", string? contact = null, string? message = null,
//                                         double conf = 0, string reply = "", string transcript = "") =>
//            new()
//            {
//                Action = action,
//                ContactName = contact,
//                MessageText = message,
//                Confidence = conf,
//                Reply = reply,
//                RawTranscript = transcript
//            };

//        // ── Message extraction: everything after the leading command words, verbatim ──

//        private static string StripCommandWords(string transcript)
//        {
//            var words = transcript.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
//            while (words.Count > 0 && CmdWords.Any(w => ArabicText.Sim(words[0], w) >= 0.75))
//                words.RemoveAt(0);
//            return string.Join(" ", words).Trim();
//        }

//        // ── Contact snapping: scan the transcript for the most similar contact name ──

//        private static (string? contact, List<string> ambiguous) ResolveContact(string transcript, IReadOnlyList<string> contacts)
//        {
//            var none = new List<string>();
//            if (contacts.Count == 0) return (null, none);

//            var words = ArabicText.Norm(transcript).Split(' ', StringSplitOptions.RemoveEmptyEntries);
//            var ranked = contacts.Select(c =>
//            {
//                int k = Math.Max(1, c.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length);
//                double best = 0;
//                for (int i = 0; i < Math.Max(1, words.Length - k + 1); i++)
//                {
//                    var window = string.Join(" ", words.Skip(i).Take(k));
//                    if (window.Length > 0) best = Math.Max(best, ArabicText.Sim(window, c));
//                }
//                return (score: best, k, name: c);
//            })
//                .OrderByDescending(r => r.score).ThenByDescending(r => r.k)
//                .ThenByDescending(r => r.name, StringComparer.Ordinal)
//                .ToList();

//            if (ranked.Count == 0 || ranked[0].score < TextMatch) return (null, none);

//            var top = ranked[0];
//            var close = ranked.Skip(1)
//                .Where(r => r.score >= TextMatch && top.score - r.score < 0.04 && r.k == top.k)
//                .ToList();
//            if (close.Count > 0)
//                return (null, new[] { top.name }.Concat(close.Select(r => r.name)).ToList());
//            return (top.name, none);
//        }
//    }
//}


// Services/VoiceCommandInterpreter.cs
// Local Arabic command interpretation and guardrails.
// Keeps the existing AgentCommand and ILocalIntentClassifier contracts.
#if ANDROID
using Android.Speech.Tts;
#endif
using System.Text;
using System.Text.RegularExpressions;

namespace EzzayEl7aL.Services
{
    public static class ArabicText
    {
        private static readonly Regex Diacritics = new(@"[\u064B-\u065F\u0670\u0640]", RegexOptions.Compiled);
        private static readonly Regex NonWord = new(@"[^\w\s]", RegexOptions.Compiled);
        private static readonly Regex Spaces = new(@"\s+", RegexOptions.Compiled);
        private static readonly Regex ArabicLetter = new(@"[\u0600-\u06FF]", RegexOptions.Compiled);

        private static readonly Dictionary<char, char> LetterMap = new()
        {
            ['أ'] = 'ا',
            ['إ'] = 'ا',
            ['آ'] = 'ا',
            ['ٱ'] = 'ا',
            ['ى'] = 'ي',
            ['ئ'] = 'ي',
            ['ؤ'] = 'و',
            ['ة'] = 'ه',
            ['ک'] = 'ك',
            ['ی'] = 'ي'
        };

        // Optional dialect/ASR approximation. Use for similarity only, never to rewrite user messages.
        private static readonly Dictionary<char, char> SoundMap = new()
        {
            ['ص'] = 'س',
            ['ث'] = 'س',
            ['ط'] = 'ت',
            ['ض'] = 'د',
            ['ظ'] = 'ز',
            ['ذ'] = 'ز',
            ['ق'] = 'ك',
            ['ح'] = 'ه',
            ['ع'] = 'ا',
            ['غ'] = 'خ',
            ['ء'] = 'ا'
        };

        private static readonly HashSet<string> NoiseWords = new(StringComparer.Ordinal)
        {
            "نحن", "هو", "هي", "هذا", "هذه", "ذلك", "تلك", "كان", "كانت",
            "يكون", "لديه", "لديها", "لدي", "الذي", "التي", "شكرا",
            "عليكم", "السلام", "صلبي", "سلبي", "بيبي", "فافا"
        };

        private static string Translate(string value, IReadOnlyDictionary<char, char> map)
        {
            var builder = new StringBuilder(value.Length);
            foreach (char ch in value)
                builder.Append(map.TryGetValue(ch, out char replacement) ? replacement : ch);
            return builder.ToString();
        }

        public static string Norm(string? text)
        {
            string value = Translate(Diacritics.Replace(text ?? string.Empty, string.Empty), LetterMap);
            value = NonWord.Replace(value, " ");
            return Spaces.Replace(value, " ").Trim().ToLowerInvariant();
        }

        public static string Skeleton(string? text) => Translate(Norm(text), SoundMap);

        public static double Sim(string? a, string? b)
        {
            string normalA = Norm(a);
            string normalB = Norm(b);
            return Math.Max(Ratio(normalA, normalB), Ratio(Translate(normalA, SoundMap), Translate(normalB, SoundMap)));
        }

        // Ratcliff/Obershelp-style matching retained from the original implementation.
        private static double Ratio(string a, string b)
        {
            int total = a.Length + b.Length;
            return total == 0 ? 1.0 : (2.0 * Matches(a, 0, a.Length, b, 0, b.Length)) / total;
        }

        private static int Matches(string a, int al, int ah, string b, int bl, int bh)
        {
            int best = 0, bestA = al, bestB = bl;
            for (int i = al; i < ah; i++)
            {
                for (int j = bl; j < bh; j++)
                {
                    int length = 0;
                    while (i + length < ah && j + length < bh && a[i + length] == b[j + length])
                        length++;
                    if (length > best)
                    {
                        best = length;
                        bestA = i;
                        bestB = j;
                    }
                }
            }

            if (best == 0) return 0;
            return best
                + Matches(a, al, bestA, b, bl, bestB)
                + Matches(a, bestA + best, ah, b, bestB + best, bh);
        }

        public static bool IsHallucination(string? text)
        {
            string normalized = Norm(text);
            var words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length < 6) return false;

            int mostFrequent = words.GroupBy(w => w, StringComparer.Ordinal).Max(g => g.Count());
            return (double)mostFrequent / words.Length > 0.38 && mostFrequent > 5;
        }

        public static bool IsNoise(string? text)
        {
            if (string.IsNullOrWhiteSpace(text) || !ArabicLetter.IsMatch(text)) return true;

            var words = Norm(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return true;
            if (words.Length == 1 && words[0].Length < 2) return true; // preserves short commands such as "قف"

            return words.All(NoiseWords.Contains);
        }
    }

    public sealed class CommandInterpreter
    {
        private static readonly HashSet<string> MainOnly = new(StringComparer.Ordinal)
            { "open_chat", "get_location" };

        private static readonly HashSet<string> ChatOnly = new(StringComparer.Ordinal)
            { "send_message", "audio_call", "video_call", "record_audio", "stop_recording", "stop_call" };

        private static readonly string[] CmdWords =
            { "ابعت", "ابعته", "ارسل", "ارسله", "اكتب", "اكتبله", "قول", "قوله", "له", "رساله", "الرساله" };

        private static readonly Dictionary<string, string> Replies = new(StringComparer.Ordinal)
        {
            ["send_message"] = "تم إرسال الرسالة.",
            ["audio_call"] = "بتصل دلوقتي.",
            ["video_call"] = "بفتح مكالمة فيديو.",
            ["record_audio"] = "بدأت التسجيل.",
            ["stop_recording"] = "وقفت التسجيل.",
            ["stop_call"] = "تمام، قفلت المكالمة."
        };
        private static readonly string[] HomeNavVerbs = { "ارجع", "رجعني", "ارجعلي", "روح", "اذهب", "خدني", "وديني", "افتح", "رجوع", "عودة", "امشي" };

        // ── "End the call" phrases (forms are post-Norm: ة→ه, ى→ي, أ/إ→ا) ──
        // e.g. "انهي المكالمة" / "انهاء المكالمه" / "اقفل السكة" / "اقف السكه" / "خلص المكالمة" / "hang up"
        private static readonly string[] EndVerbs =
        {
            "انهي", "انهاء", "انهيها", "نهي", "انه", "اقفل", "اقفلها", "اقفلي", "قفل", "قفلها", "اقف", "قف",
            "وقف", "اوقف", "وقفها", "اوقفها", "سكر", "اسكر", "سكرها", "اقطع", "قطع", "اقطعها",
            "خلص", "خلصها", "خلاص", "اغلق", "اغلاق", "كفايه", "نهاء"
        };

        // "Cancel" verbs: only count together with a call noun, so "الغاء التحديد" never hangs up.
        private static readonly string[] CancelCallVerbs =
            { "الغي", "الغ", "الغاء", "الغيها", "الغيه", "كنسل" };

        private static bool IsEndVerbCore(string w) =>
            EndVerbs.Any(v => w == v || (v.Length >= 4 && ArabicText.Sim(w, v) >= 0.8));

        // also accepts the "and" prefix: "وانهاء المكالمة" / "ونهاء المكالمة"
        private static bool IsEndVerb(string w) =>
            IsEndVerbCore(w) || (w.Length > 3 && w[0] == 'و' && IsEndVerbCore(w[1..]));

        // ── "Track" phrases: "تتبع" / "تتبع أحمد" / "تتبعه" ──
        private static readonly string[] SendVerbs =
            { "ابعت", "ابعته", "ارسل", "ارسله", "اكتب", "اكتبله", "قول", "قوله" };

        private static bool IsTrackWord(string w) =>
            w.StartsWith("تتبع") || w.StartsWith("وتتبع") || w.StartsWith("تعقب") ||
            w.StartsWith("track") || w is "تراك" or "تراكنج";

        private static bool IsTrackCommand(string transcript)
        {
            var words = ArabicText.Norm(transcript).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words.Length > 6) return false;       // commands are short
            if (words.Any(w => SendVerbs.Contains(w))) return false;       // "ابعت ... تتبع ..." is a message, not a command
            return words.Any(IsTrackWord);
        }

        private static bool IsCallNoun(string w) =>
            w.Contains("مكالم") || w.Contains("اتصال") || w.Contains("سكه") ||
            w is "الخط" or "خط" or "كول" or "الكول" or "call";

        private static bool IsStopCallCommand(string transcript, bool mediaBusy)
        {
            var words = ArabicText.Norm(transcript).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words.Length > 6) return false;   // commands are short
            if (words.Any(w => SendVerbs.Contains(w))) return false;   // "ابعت ... انهاء المكالمة ..." is a message to send

            string joined = string.Join(" ", words);
            if (joined.Contains("hang up") || joined.Contains("end call") || joined.Contains("stop call"))
                return true;

            // "الغى المكالمه" / "الغاء الاتصال" / "كنسل المكالمة"
            if (words.Any(IsCallNoun) && words.Any(w => InSet(w, CancelCallVerbs))) return true;

            if (!words.Any(IsEndVerb)) return false;
            if (words.Any(IsCallNoun)) return true;

            // Just "اقفل" / "خلص" with no noun: only trust it while a call/recording is actually running.
            return mediaBusy && words.Length <= 2;
        }

        private static bool IsGoHomeCommand(string transcript)
        {
            // Norm() already maps ة→ه and أ/إ→ا, and lowercases Latin text
            var words = ArabicText.Norm(transcript).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0 || words.Length > 6) return false;   // commands are short; avoids matching inside messages

            bool homeWord = words.Any(w =>
                w.Contains("رئيسي") ||
                w is "هوم" or "home" or "main" or "mainpage" ||
                ArabicText.Sim(w, "الرئيسيه") >= 0.8 ||
                ArabicText.Sim(w, "للرئيسيه") >= 0.8);
            if (!homeWord) return false;

            bool hasVerb = words.Any(w => HomeNavVerbs.Any(v => ArabicText.Sim(w, v) >= 0.8));
            bool hasScreenWord = words.Any(w => w is "الشاشه" or "للشاشه" or "الصفحه" or "للصفحه");

            return hasVerb || hasScreenWord;
        }
        private const double TextMatch = 0.72;
        private const double AmbiguityMargin = 0.06;
        private static readonly TimeSpan FollowUpWindow = TimeSpan.FromSeconds(45);

        private double _minConfidence = 0.5;
        public double MinConfidence
        {
            get => _minConfidence;
            set => _minConfidence = double.IsFinite(value) ? Math.Clamp(value, 0.0, 1.0) : 0.5;
        }

        private string? _pendingIntent;
        private DateTime _pendingAtUtc;

        public AgentCommand Interpret(
            string transcript,
            IReadOnlyList<string> contacts,
            string context,
            ILocalIntentClassifier classifier,
            bool mediaBusy = false,
            VoiceUi? ui = null)
        {
            ui ??= VoiceUi.None;
            transcript = (transcript ?? string.Empty).Trim();
            contacts ??= Array.Empty<string>();

            if (ArabicText.IsHallucination(transcript))
                return Make(transcript: transcript, reply: "تكلم بوضوح من فضلك.");

            if (ArabicText.IsNoise(transcript))
                return Make(transcript: transcript);

            string normalizedContext = (context ?? string.Empty).Trim().ToLowerInvariant();
            bool inChat = normalizedContext == "chat";

            // A confirm dialog / incoming-call prompt is on screen: only its answers are understood.
            if (TryDialogRules(transcript, ui, out var dialogCmd)) return dialogCmd;
            // Rule-based: any "end the call" phrase behaves like pressing the End button.
            // Works from every screen (the call page / incoming-call page is not "chat"), so it skips the context rules.
            if (IsStopCallCommand(transcript, mediaBusy))
            {
                ClearPending();
                return Make("stop_call", null, null, 1.0, Replies["stop_call"], transcript);
            }

            // Rule-based: "تتبع" opens the map focused on a contact.
            // In a chat the contact is the chat's own contact; on the main screen the name is taken from the sentence.
            if (IsTrackCommand(transcript))
            {
                if (inChat)
                {
                    ClearPending();
                    return Make("track_location", null, null, 1.0, "تمام، بفتح الخريطة على موقعه.", transcript);
                }

                var (trackContact, trackAmbiguous) = ResolveContact(transcript, contacts);
                if (trackAmbiguous.Count > 0) return NeedsContact("track_location", trackAmbiguous, 1.0, transcript);
                if (trackContact == null) return NeedsContact("track_location", null, 1.0, transcript);

                ClearPending();
                return Finish("track_location", trackContact, 1.0, transcript);
            }

            // Rule-based: map / selection / delete commands of the main screen
            if (TryScreenRules(transcript, contacts, inChat, ui, out var screenCmd)) return screenCmd;

            // Rule-based command: go back to the main screen (works from chat or any other page)
            if (IsGoHomeCommand(transcript))
            {
                ClearPending();
                return Make("go_home", null, null, 1.0, "تمام، رجعتك للشاشة الرئيسية.", transcript);
            }
            var prediction = classifier.Predict(transcript);
            string action = (prediction.Action ?? "unknown").Trim().ToLowerInvariant();
            double confidence = prediction.Confidence;
            bool validConfidence = double.IsFinite(confidence) && confidence >= 0.0 && confidence <= 1.0;

            DateTime now = DateTime.UtcNow;
            bool pendingValid = _pendingIntent != null && now - _pendingAtUtc < FollowUpWindow;
            if (_pendingIntent != null && !pendingValid)
                ClearPending();

            // If the user previously requested an action that needs a contact, allow the next
            // short utterance to supply that contact when the classifier cannot identify an action.
            if (pendingValid && !inChat &&
                (action == "unknown" || !validConfidence || confidence < MinConfidence))
            {
                var (contact, ambiguous) = ResolveContact(transcript, contacts);
                if (contact != null)
                {
                    string pendingAction = _pendingIntent!;
                    ClearPending();
                    return Finish(pendingAction, contact, 0.85, transcript);
                }

                if (ambiguous.Count > 0)
                    return NeedsContact(_pendingIntent!, ambiguous, 0.85, transcript);
            }

            if (action == "unknown" || (!MainOnly.Contains(action) && !ChatOnly.Contains(action)))
                return Make(transcript: transcript); // unknown/unsupported labels are not executed

            if (!validConfidence)
                return Make(transcript: transcript, reply: "مش متأكد، ممكن تعيد الأمر؟");

            if (confidence < MinConfidence)
                return Make(conf: confidence, transcript: transcript, reply: "مش متأكد، ممكن تعيد الأمر؟");

            if (inChat && MainOnly.Contains(action))
                return Make(conf: confidence, transcript: transcript,
                    reply: "الأمر ده من الشاشة الرئيسية. ارجع للرئيسية الأول.");

            if (!inChat && ChatOnly.Contains(action))
                return Make(conf: confidence, transcript: transcript,
                    reply: "افتح المحادثة الأول وبعدين قول الأمر.");

            if (MainOnly.Contains(action))
            {
                var (contact, ambiguous) = ResolveContact(transcript, contacts);
                if (ambiguous.Count > 0) return NeedsContact(action, ambiguous, confidence, transcript);
                if (contact == null) return NeedsContact(action, null, confidence, transcript);

                ClearPending();
                return Finish(action, contact, confidence, transcript);
            }

            ClearPending();
            return Finish(action, null, confidence, transcript);
        }

        // ════════ UI-state commands: dialogs, incoming call, map, selection, delete ════════
        // Word forms are post-Norm (ة→ه, ى→ي, أ/إ/آ→ا, ئ→ي). Destructive answers use strict matching only.
        private static readonly string[] ConfirmWords =
            { "تاكيد", "اكد", "اكيد", "اكدها", "نعم", "ايوه", "ايوا", "موافق", "احذف", "امسح", "حذف", "مسح", "ماشي", "اوكي", "اوك" };
        private static readonly string[] RejectWords =
            { "لا", "مش", "الغاء", "الغي", "الغ", "الغيه", "تراجع", "ارجع", "رفض", "ارفض", "بلاش", "كنسل" };
        private static readonly string[] AcceptCallWords =
            { "رد", "ارد", "ردي", "اقبل", "اقبلها", "قبول", "جاوب", "جاوبه", "استقبل", "ايوه", "ايوا", "اه", "موافق", "ماشي", "اوكي" };
        private static readonly string[] RejectCallWords =
            { "ارفض", "ارفضها", "رفض", "لا", "مش", "كنسل", "بلاش" };
        private static readonly string[] SelectVerbs =
            { "حدد", "حددلي", "حددهم", "تحديد", "اختار", "اختر", "اختارلي", "علم" };
        private static readonly string[] CancelSelVerbs =
            { "الغ", "الغي", "الغاء", "خلص", "اخرج", "خروج", "اقفل", "اغلق", "انهي", "انهاء" };
        private static readonly string[] DeleteVerbs =
            { "احذف", "احذفلي", "احذفهم", "حذف", "امسح", "امسحلي", "امسحهم", "مسح", "شيل", "شيلي", "ازل", "ازاله", "فضي", "نضف", "فرغ", "تفريغ" };
        private static readonly string[] AllWords =
            { "الكل", "كل", "كله", "كلها", "كلهم", "الجميع", "جميع", "جميعهم" };
        private static readonly string[] MapVerbs =
            { "افتح", "افتحلي", "روح", "اذهب", "وديني", "خدني", "اعرض", "اعرضلي", "وريني", "ورني", "اظهر", "شغل", "ادخل" };

        private static string[] Words(string transcript) =>
            ArabicText.Norm(transcript).Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // exact match, also with a leading "و" (and) or "ال" (the)
        private static bool InSet(string w, string[] set)
        {
            if (set.Contains(w)) return true;
            if (w.Length > 2 && w[0] == 'و' && set.Contains(w[1..])) return true;
            if (w.Length > 3 && w.StartsWith("ال") && set.Contains(w[2..])) return true;
            return false;
        }

        // same, plus a tolerant match for longer words (ASR slips like احزف)
        private static bool IsVerb(string w, string[] set) =>
            InSet(w, set) || (w.Length >= 4 && set.Any(v => v.Length >= 4 && ArabicText.Sim(w, v) >= 0.85));

        private bool TryDialogRules(string transcript, VoiceUi ui, out AgentCommand cmd)
        {
            cmd = null!;
            if (!ui.ConfirmDialog && !ui.IncomingCall) return false;

            var w = Words(transcript);
            if (w.Length == 0) return false;

            if (ui.ConfirmDialog)
            {
                // Only the dialog's answers count. Anything else (also the app's own spoken reply) is ignored.
                if (w.Length > 4 || w.Any(x => SendVerbs.Contains(x))) { cmd = Make(transcript: transcript); return true; }
                bool yes = w.Any(x => InSet(x, ConfirmWords));
                bool no = w.Any(x => InSet(x, RejectWords));
                if (yes == no) { cmd = Make(transcript: transcript); return true; }   // nothing / contradictory -> do nothing
                ClearPending();
                cmd = yes ? Make("confirm_dialog", null, null, 1.0, "تمام.", transcript)
                          : Make("reject_dialog", null, null, 1.0, "اتلغى.", transcript);
                return true;
            }

            // incoming call prompt: unrelated sentences fall through (e.g. "اقفل" still declines via stop_call)
            if (w.Length > 4 || w.Any(x => SendVerbs.Contains(x))) return false;
            bool accept = w.Any(x => InSet(x, AcceptCallWords));
            bool reject = w.Any(x => InSet(x, RejectCallWords));
            if (accept == reject) return false;
            ClearPending();
            cmd = accept ? Make("accept_call", null, null, 1.0, string.Empty, transcript)
                         : Make("reject_call", null, null, 1.0, "رفضت المكالمة.", transcript);
            return true;
        }

        private static bool IsMapCommand(string[] w)
        {
            if (w.Length == 0 || w.Length > 5) return false;
            bool hasMap = w.Any(x => x.Contains("خريط") || x.Contains("خرايط") || x.Contains("ماب") || x == "map");
            if (!hasMap) return false;
            return w.Length <= 2 || w.Any(x => InSet(x, MapVerbs) || InSet(x, HomeNavVerbs));
        }

        private bool TryScreenRules(string transcript, IReadOnlyList<string> contacts, bool inChat, VoiceUi ui, out AgentCommand cmd)
        {
            cmd = null!;
            if (!ui.OnMainPage || inChat) return false;           // these commands belong to the main screen only

            var w = Words(transcript);
            if (w.Length == 0 || w.Length > 10 || w.Any(x => SendVerbs.Contains(x))) return false;

            if (IsMapCommand(w))
            {
                ClearPending();
                cmd = Make("go_map", null, null, 1.0, "تمام، بفتح الخريطة.", transcript);
                return true;
            }

            bool hasDelete = w.Any(x => IsVerb(x, DeleteVerbs));
            bool hasSelect = w.Any(x => InSet(x, SelectVerbs));
            bool hasCancel = w.Any(x => InSet(x, CancelSelVerbs));
            bool hasSelNoun = w.Any(x => x.Contains("تحديد"));
            bool all = w.Any(x => InSet(x, AllWords));
            bool chatsNoun = w.Any(x => x.Contains("محادث") || x.Contains("شات") || x.Contains("دردش") || x.Contains("رسايل") || x == "chat");
            bool contactsNoun = w.Any(x => x.Contains("جهات") || x.Contains("جهه") || x.Contains("كونتاكت") ||
                                           x.Contains("اسماء") || x.Contains("ارقام") || x.Contains("اشخاص") || x == "contacts");

            // leave selection mode: "الغاء التحديد" / "خلص التحديد"
            if (hasCancel && hasSelNoun && !hasDelete)
            {
                ClearPending();
                cmd = Make("exit_selection", null, null, 1.0, "تمام، خرجت من التحديد.", transcript);
                return true;
            }

            // delete chats / contacts
            if (hasDelete && (chatsNoun || contactsNoun || all))
            {
                if (chatsNoun == contactsNoun)
                {
                    cmd = Make(conf: 1.0, transcript: transcript, reply: "تحذف المحادثات ولا جهات الاتصال؟");
                    return true;
                }

                var names = all ? new List<string>() : ResolveMany(transcript, contacts);
                if (!all && names.Count == 0 && !ui.SelectionMode)
                {
                    cmd = Make(conf: 1.0, transcript: transcript,
                        reply: "حدد جهات الاتصال الأول، أو قول اسم الشخص، أو قول احذف كل المحادثات.");
                    return true;
                }

                ClearPending();
                cmd = Make(chatsNoun ? "delete_chats" : "delete_contacts", null, null, 1.0,
                    "هل أنت متأكد؟ قل نعم أو لا.", transcript);
                cmd.All = all;
                cmd.Contacts = names;
                return true;
            }

            // select
            if (hasSelect && !hasDelete)
            {
                ClearPending();
                if (all)
                {
                    cmd = Make("select_all", null, null, 1.0, "حددت الكل.", transcript);
                    return true;
                }

                var names = ResolveMany(transcript, contacts);
                if (names.Count > 0)
                {
                    cmd = Make("select_contacts", null, null, 1.0, "تمام، حددت " + string.Join(" و ", names) + ".", transcript);
                    cmd.Contacts = names;
                    return true;
                }

                cmd = Make("enter_selection", null, null, 1.0, "تمام، قول اسم الشخص أو الكل.", transcript);
                return true;
            }

            return false;
        }

        /// <summary>Every contact named in the sentence (several names allowed: "حدد احمد ومحمد").</summary>
        private static List<string> ResolveMany(string transcript, IReadOnlyList<string> contacts)
        {
            var tw = Words(transcript);
            var found = new List<(string name, string norm, double score, int start, int size)>();

            foreach (var c in contacts.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct())
            {
                string n = ArabicText.Norm(c);
                if (n.Length == 0) continue;
                int size = n.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
                if (size > tw.Length) continue;

                double best = 0; int bestStart = 0;
                for (int s = 0; s <= tw.Length - size; s++)
                {
                    double sc = ArabicText.Sim(string.Join(" ", tw.Skip(s).Take(size)), n);
                    if (sc > best) { best = sc; bestStart = s; }
                }
                if (best >= 0.8) found.Add((c, n, best, bestStart, size));
            }

            bool Overlap((string name, string norm, double score, int start, int size) a,
                         (string name, string norm, double score, int start, int size) b) =>
                a.start < b.start + b.size && b.start < a.start + a.size;

            // a name that is only a part of another matched name, or a clearly worse match of the same spoken words, is dropped
            var result = found
                .Where(a => !found.Any(b => b.norm != a.norm && Overlap(a, b) &&
                                            (b.score > a.score + 0.05 || (b.size > a.size && b.score >= a.score))))
                .Select(a => a.name)
                .ToList();

            if (result.Count == 0)
            {
                var (one, _) = ResolveContact(transcript, contacts);
                if (one != null) result.Add(one);
            }
            return result;
        }

        private AgentCommand Finish(string action, string? contact, double confidence, string transcript)
        {
            if (action == "open_chat")
                return Make("open_chat", contact, null, confidence,
                    $"تمام، بفتح المحادثة مع {contact}.", transcript);

            if (action == "get_location")
                return Make("get_location", contact, null, confidence,
                    $"ثانية واحدة، بجيب موقع {contact}.", transcript);

            if (action == "track_location")
                return Make("track_location", contact, null, confidence,
                    $"تمام، بفتح الخريطة على موقع {contact}.", transcript);

            if (action == "send_message")
            {
                string message = StripCommandWords(transcript);
                if (string.IsNullOrWhiteSpace(message))
                    return Make(conf: confidence, transcript: transcript,
                        reply: "قول الرسالة اللي عايز تبعتها.");

                return Make(action, null, message, confidence, Replies[action], transcript);
            }

            return Make(action, null, null, confidence, Replies.GetValueOrDefault(action, string.Empty), transcript);
        }

        private AgentCommand NeedsContact(string intent, List<string>? ambiguous, double confidence, string transcript)
        {
            _pendingIntent = intent;
            _pendingAtUtc = DateTime.UtcNow;

            string reply = ambiguous is { Count: > 0 }
                ? "تقصد مين؟ " + string.Join(" ولا ", ambiguous) + "؟"
                : "مع مين؟ قول اسم جهة الاتصال.";

            return Make("needs_contact", null, null, confidence, reply, transcript);
        }

        private void ClearPending()
        {
            _pendingIntent = null;
            _pendingAtUtc = default;
        }

        private static AgentCommand Make(
            string action = "unknown",
            string? contact = null,
            string? message = null,
            double conf = 0,
            string reply = "",
            string transcript = "") => new()
            {
                Action = action,
                ContactName = contact,
                MessageText = message,
                Confidence = conf,
                Reply = reply,
                RawTranscript = transcript
            };

        private static string StripCommandWords(string transcript)
        {
            // Strip only recognized leading command tokens. Keep the rest of the user's
            // original text unchanged below, so normalization does not rewrite their message.
            int leadingWords = 0;
            var normalizedOriginalWords = transcript.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            while (leadingWords < normalizedOriginalWords.Length &&
                   CmdWords.Any(word => ArabicText.Sim(normalizedOriginalWords[leadingWords], word) >= 0.75))
            {
                leadingWords++;
            }

            return string.Join(" ", normalizedOriginalWords.Skip(leadingWords)).Trim();
        }

        private static (string? contact, List<string> ambiguous) ResolveContact(
            string transcript,
            IReadOnlyList<string> contacts)
        {
            var candidates = contacts
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .Select(c => new { Original = c.Trim(), Normalized = ArabicText.Norm(c) })
                .Where(c => c.Normalized.Length > 0)
                .GroupBy(c => c.Normalized, StringComparer.Ordinal)
                .Select(g => g.First())
                .ToList();

            if (candidates.Count == 0) return (null, new List<string>());

            string[] transcriptWords = ArabicText.Norm(transcript)
                .Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (transcriptWords.Length == 0) return (null, new List<string>());

            var ranked = candidates.Select(candidate =>
            {
                string[] contactWords = candidate.Normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                int windowSize = Math.Max(1, contactWords.Length);
                double best = 0;

                // Compare windows matching the contact's word count. If the spoken transcript
                // is shorter than a full contact name, do not silently match only a fragment.
                if (windowSize <= transcriptWords.Length)
                {
                    for (int start = 0; start <= transcriptWords.Length - windowSize; start++)
                    {
                        string window = string.Join(" ", transcriptWords.Skip(start).Take(windowSize));
                        best = Math.Max(best, ArabicText.Sim(window, candidate.Normalized));
                    }
                }

                return (score: best, name: candidate.Original, normalized: candidate.Normalized);
            })
            .OrderByDescending(c => c.score)
            .ThenBy(c => c.normalized, StringComparer.Ordinal)
            .ToList();

            if (ranked.Count == 0 || ranked[0].score < TextMatch)
                return (null, new List<string>());

            var bestCandidate = ranked[0];
            var closeMatches = ranked.Skip(1)
                .Where(c => c.score >= TextMatch && bestCandidate.score - c.score < AmbiguityMargin)
                .Select(c => c.name)
                .ToList();

            if (closeMatches.Count > 0)
                return (null, new[] { bestCandidate.name }.Concat(closeMatches).Distinct(StringComparer.Ordinal).ToList());

            return (bestCandidate.name, new List<string>());
        }
    }
}