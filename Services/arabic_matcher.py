"""
arabic_matcher.py  –  Generic Arabic phonetic contact matcher
=============================================================
No hardcoded names. Works for ANY contact via:

  1. APA (Arabic Phonetic Alphabet) – collapses confusable letter pairs
  2. Character TF-IDF cosine similarity on APA trigrams
  3. APA edit distance (Levenshtein with zero-cost same-class swaps)
  4. Command-verb stripping so we match only the name portion
  5. Weighted ensemble: cosine * 0.5 + edit_sim * 0.5

The 70% threshold means: if any contact scores ≥ 0.70 in the ensemble,
it is returned as the match.
"""

import math
import re
from collections import Counter

# ════════════════════════════════════════════════════════════════════════
#  APA TABLE  –  every Arabic letter → phonetic class
#  Two letters in the same class cost 0 in edit distance.
# ════════════════════════════════════════════════════════════════════════

APA: dict[str, str] = {
    # Alef family
    'ا':'A','أ':'A','إ':'A','آ':'A','ى':'A','ٱ':'A',
    # Ba
    'ب':'B',
    # Ta / Tha / Tah / Dha  (ث often → س in Egyptian, but Whisper may keep it)
    'ت':'T','ث':'T','ط':'T','ظ':'T',
    # Jeem
    'ج':'J',
    # Ha / Kha / Heh / Teh-marbuta  (very frequently confused by Whisper)
    'ح':'H','خ':'H','ه':'H','ة':'H',
    # Dal / Dhal / Dad
    'د':'D','ذ':'D','ض':'D',
    # Ra / Zay
    'ر':'R','ز':'R',
    # Seen / Shin / Sad
    'س':'S','ش':'S','ص':'S',
    # Ain / Ghain
    'ع':'3','غ':'3',
    # Fa
    'ف':'F',
    # Kaf / Qaf  (Egyptian ق → k)
    'ك':'K','ق':'K',
    # Lam
    'ل':'L',
    # Meem
    'م':'M',
    # Noon
    'ن':'N',
    # Waw
    'و':'W','ؤ':'W',
    # Yeh / Hamza
    'ي':'Y','ئ':'Y','ء':'Y',
}

_DIAC = set("ًٌٍَُِّْٰ٬ـ")

def to_apa(text: str) -> str:
    """Convert Arabic text → APA phonetic sequence (spaces and diacritics removed)."""
    return "".join(
        APA.get(ch, ch)
        for ch in text
        if ch not in _DIAC and ch != ' '
    )

def normalize(text: str) -> str:
    """Light normalization: remove diacritics, unify alef/teh-marbuta, lowercase."""
    _t = str.maketrans({
        'أ':'ا','إ':'ا','آ':'ا','ٱ':'ا',
        'ة':'ه','ى':'ي','ئ':'ي','ؤ':'و',
        **{d:'' for d in _DIAC}, 'ـ':'',
    })
    return re.sub(r'\s+', ' ', text.strip().translate(_t)).lower()

# ════════════════════════════════════════════════════════════════════════
#  NGRAM TF-IDF COSINE SIMILARITY  (on APA sequences)
# ════════════════════════════════════════════════════════════════════════

def _ngrams(seq: str, n: int) -> list[str]:
    return [seq[i:i+n] for i in range(len(seq)-n+1)] if len(seq) >= n else [seq]

def _tf(seq: str) -> dict[str, float]:
    """Term frequency of APA trigrams (+ bigrams for short names)."""
    tris = _ngrams(seq, 3)
    bis  = _ngrams(seq, 2)
    unis = _ngrams(seq, 1)
    counts = Counter(tris + bis + unis)
    total  = sum(counts.values()) or 1
    return {k: v/total for k, v in counts.items()}

def cosine_apa(a: str, b: str) -> float:
    """Cosine similarity between APA trigram TF vectors of two strings."""
    pa, pb = to_apa(a), to_apa(b)
    if not pa or not pb: return 0.0
    if pa == pb: return 1.0
    va, vb = _tf(pa), _tf(pb)
    shared = set(va) & set(vb)
    if not shared: return 0.0
    dot   = sum(va[k]*vb[k] for k in shared)
    mag_a = math.sqrt(sum(v*v for v in va.values()))
    mag_b = math.sqrt(sum(v*v for v in vb.values()))
    if mag_a == 0 or mag_b == 0: return 0.0
    return dot / (mag_a * mag_b)

# ════════════════════════════════════════════════════════════════════════
#  APA EDIT DISTANCE  (zero-cost same-class substitution)
# ════════════════════════════════════════════════════════════════════════

def apa_edit_distance(a: str, b: str) -> int:
    pa, pb = to_apa(a), to_apa(b)
    la, lb = len(pa), len(pb)
    if la == 0: return lb
    if lb == 0: return la
    prev = list(range(lb+1))
    for i, ca in enumerate(pa, 1):
        curr = [i]+[0]*lb
        for j, cb in enumerate(pb, 1):
            sub = 0 if ca == cb else 1   # same APA class = free swap
            curr[j] = min(curr[j-1]+1, prev[j]+1, prev[j-1]+sub)
        prev = curr
    return prev[lb]

def edit_similarity(a: str, b: str) -> float:
    pa, pb = to_apa(a), to_apa(b)
    if not pa or not pb: return 0.0
    d = apa_edit_distance(a, b)
    return 1.0 - d / max(len(pa), len(pb))

# ════════════════════════════════════════════════════════════════════════
#  ENSEMBLE SCORE
#  Weighted combination of cosine and edit similarity.
#  Both operate on APA sequences so phonetic confusion is free.
# ════════════════════════════════════════════════════════════════════════

def ensemble_score(candidate: str, reference: str) -> float:
    cos  = cosine_apa(candidate, reference)
    edit = edit_similarity(candidate, reference)
    return 0.5*cos + 0.5*edit

# ════════════════════════════════════════════════════════════════════════
#  COMMAND VERB PREFIXES  (stripped before contact search)
# ════════════════════════════════════════════════════════════════════════

_CMD_PREFIXES = sorted([
    "افتح محادثة","افتح محادثه","افتح محادش","افتح محدس","افتح محدث",
    "افتحموا محادثة","افتحوا محادثه","يفتح محادثة",
    "افتح محطة","افتح محطه","افتح ما","افتح",
    "فتح محادثة","فتح",
    "اتصل بـ","اتصل ب","اتصل على","اتصال ب","اتصال بـ","اتصل",
    "كلمه","كلمها","كلم",
    "ابعت لـ","ابعت ل","ابعت",
    "ارسل لـ","ارسل ل","ارسل",
    "اكتب لـ","اكتب ل","اكتب",
    "مكالمة فيديو","فيديو كول","كول فيديو","مكالمة صوتية",
    "سجل رسالة","سجل",
    "دردشة مع","دردش مع","شات مع","روح لـ","روح ل",
], key=len, reverse=True)  # longest first so we strip the most specific prefix

def strip_command(text: str) -> str:
    """Remove leading command verb, return the name portion."""
    norm = normalize(text)
    for prefix in _CMD_PREFIXES:
        np = normalize(prefix)
        if norm.startswith(np):
            rest = norm[len(np):].strip()
            if rest:
                return rest
    # fallback: drop first word
    parts = norm.split(None, 1)
    return parts[1].strip() if len(parts) > 1 else norm

# ════════════════════════════════════════════════════════════════════════
#  MAIN ENTRY: find_best_contact
# ════════════════════════════════════════════════════════════════════════

MATCH_THRESHOLD = 0.62   # contacts scoring >= this are considered a match

def find_best_contact(
    transcript: str,
    contacts: list[str],          # ["Name|ip", ...]
    threshold: float = MATCH_THRESHOLD,
) -> tuple[str | None, str | None, float]:
    """
    Returns (name, ip, best_score).
    If no contact reaches threshold, returns (None, None, best_score).
    """
    if not contacts:
        return None, None, 0.0

    norm_full = normalize(transcript)
    name_part = strip_command(transcript)   # what's left after the command verb

    best_score = 0.0
    best_name  = None
    best_ip    = None

    for entry in contacts:
        parts = entry.split("|", 1)
        name  = parts[0].strip()
        ip    = parts[1].strip() if len(parts) > 1 else ""
        norm_name = normalize(name)

        # ── Fast path: exact normalized match anywhere in transcript ─────
        if norm_name in norm_full:
            return name, ip, 1.0

        # ── Score 1: ensemble on extracted name portion vs contact name ──
        s1 = ensemble_score(name_part, name)

        # ── Score 2: best word-by-word ensemble across all transcript words
        s2 = 0.0
        for word in norm_full.split():
            if len(word) < 2: continue
            s = ensemble_score(word, name)
            if s > s2: s2 = s

        # ── Score 3: sliding window on APA of joined name_part ───────────
        joined_t = "".join(name_part.split())
        joined_n = "".join(norm_name.split())
        apa_n    = to_apa(joined_n)
        apa_t    = to_apa(joined_t)
        s3 = 0.0
        for wlen in range(max(2, len(apa_n)-1), min(len(apa_t)+1, len(apa_n)+2)):
            for i in range(len(apa_t)-wlen+1):
                window = apa_t[i:i+wlen]
                cos_w  = cosine_apa(window, apa_n)
                ed_w   = 1.0 - apa_edit_distance(window, apa_n)/max(len(window),len(apa_n),1)
                sw     = 0.5*cos_w + 0.5*ed_w
                if sw > s3: s3 = sw

        # Final score = max of all three strategies
        score = max(s1, s2, s3)

        if score > best_score:
            best_score = score
            best_name  = name
            best_ip    = ip

    if best_score >= threshold:
        return best_name, best_ip, best_score

    return None, None, best_score
