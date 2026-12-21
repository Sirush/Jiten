"""Step 2 of Production WSD Build:
Trains the unified pure-C# M1+DirectDense (128d) WSD model on the full production training corpus:
  - Top 100k lemma PCA-128d float16 static embeddings (from fastText cc.ja.300.bin)
  - Contextual Kanji Homograph models (with dense-book Bayes prior-shift debiasing, gamma=0.75)
  - Contextual Kana Homophone models (from masked unambiguous non-uk kanji in tokenized corpus)
  - Long-tail JMDict-valid unigram base priors for Pass 1
Exports Shared/resources/wsd_model.bin (JWSD v1 binary format, CC BY-SA 4.0)
and parity_samples.json for C# unit-test verification.
"""
import collections
from concurrent.futures import ThreadPoolExecutor
import json
import math
import os
import re
import struct
import time
import warnings
import fasttext
import numpy as np
from scipy import sparse
from sklearn.decomposition import IncrementalPCA
from sklearn.feature_extraction import DictVectorizer
from sklearn.linear_model import LogisticRegression

warnings.filterwarnings("ignore")

PROD_DIR = os.environ.get("WSD_PROD_DIR", "data/wsd_prod")
FT_MODEL = os.environ.get("FASTTEXT_JA_BIN", "cc.ja.300.bin")
OUTPUT_BIN = os.path.join("Shared", "resources", "wsd_model.bin")

EMB_DIM = 128
MAX_VOCAB = 100_000
DENSE_SCALE = 2.0
DEFAULT_TAU = 0.75
GAMMA = 0.85
PSHIFT_CLIP = 4.0
MAX_DENSE_PER_BOOK_PAIR = 25
WEIGHT_PRUNE_EPS = 0.08

SKIP_POS = {"Symbol", "SupplementarySymbol", "BlankSpace"}
CONTENT_POS = {
    "Noun", "CommonNoun", "Name", "Verb", "IAdjective", "NaAdjective",
    "Adverb", "AdverbTo", "Pronoun", "Expression", "Counter", "Prefix", "Suffix",
}
CASE_PARTICLES = {"を", "に", "が", "で", "の", "は", "も", "と", "へ", "から", "まで", "より"}
KANJI_RE = re.compile(r"[一-鿿㐀-䶿々]")


def fnv1a_64(text: str) -> int:
    """Exact 64-bit FNV-1a over UTF-8 bytes (matches C# WsdScorer.Fnv1a64 bit-for-bit)."""
    h = 0xCBF29CE484222325
    for b in text.encode("utf-8"):
        h ^= b
        h = (h * 0x100000001B3) & 0xFFFFFFFFFFFFFFFF
    return h


def clean_tokens(toks):
    out = []
    for t in toks:
        surf, df, rd, pos = t[0], t[1], t[2], t[3]
        if pos in SKIP_POS:
            continue
        norm_df = "<NUM>" if pos == "Numeral" else df
        out.append((surf, norm_df, rd, pos))
    return out


def extract_features(ctoks, pos_idx, include_sudachi=True, include_surface=True):
    """Exact feature set shared with C# WsdScorer."""
    n = len(ctoks)
    surf, df, rd, pos = ctoks[pos_idx]
    feats = {}

    def get_df(j):
        if j < 0:
            return "<BOS>"
        if j >= n:
            return "<EOS>"
        return ctoks[j][1]

    def get_pos(j):
        if j < 0:
            return "BOS"
        if j >= n:
            return "EOS"
        return ctoks[j][3]

    l1, l2, l3 = get_df(pos_idx - 1), get_df(pos_idx - 2), get_df(pos_idx - 3)
    r1, r2, r3 = get_df(pos_idx + 1), get_df(pos_idx + 2), get_df(pos_idx + 3)

    feats[f"L1={l1}"] = 1.0
    feats[f"L2={l2}"] = 1.0
    feats[f"L3={l3}"] = 1.0
    feats[f"R1={r1}"] = 1.0
    feats[f"R2={r2}"] = 1.0
    feats[f"R3={r3}"] = 1.0
    feats[f"L1R1={l1}|{r1}"] = 1.0
    feats[f"L2L1={l2}|{l1}"] = 1.0
    feats[f"R1R2={r1}|{r2}"] = 1.0

    feats[f"LP1={get_pos(pos_idx - 1)}"] = 1.0
    feats[f"LP2={get_pos(pos_idx - 2)}"] = 1.0
    feats[f"RP1={get_pos(pos_idx + 1)}"] = 1.0
    feats[f"RP2={get_pos(pos_idx + 2)}"] = 1.0
    feats[f"TP={pos}"] = 1.0

    if pos_idx > 0:
        ls = ctoks[pos_idx - 1][0]
        feats[f"L1S={ls}"] = 1.0
        feats[f"L1INFL={int(ls != ctoks[pos_idx - 1][1])}"] = 1.0
    if pos_idx + 1 < n:
        rs = ctoks[pos_idx + 1][0]
        feats[f"R1S={rs}"] = 1.0
        feats[f"R1INFL={int(rs != ctoks[pos_idx + 1][1])}"] = 1.0

    if include_surface:
        feats[f"SF={surf}"] = 1.0
    if include_sudachi and rd:
        feats[f"SD={rd}"] = 1.0

    prt_l = ""
    for j in range(pos_idx - 1, max(-1, pos_idx - 6), -1):
        t_df, t_pos = ctoks[j][1], ctoks[j][3]
        if not prt_l and t_df in CASE_PARTICLES:
            prt_l = t_df
        elif t_pos in CONTENT_POS and t_df != "<NUM>":
            feats[f"CL={t_df}"] = 1.0
            if prt_l:
                feats[f"CLP={t_df}:{prt_l}"] = 1.0
            break

    prt_r = ""
    for j in range(pos_idx + 1, min(n, pos_idx + 6)):
        t_df, t_pos = ctoks[j][1], ctoks[j][3]
        if not prt_r and t_df in CASE_PARTICLES:
            prt_r = t_df
        elif t_pos in CONTENT_POS and t_df != "<NUM>":
            feats[f"CR={t_df}"] = 1.0
            if prt_r:
                feats[f"CRP={prt_r}:{t_df}"] = 1.0
            break

    for j in range(max(0, pos_idx - 6), min(n, pos_idx + 7)):
        if j == pos_idx:
            continue
        t_df, t_pos = ctoks[j][1], ctoks[j][3]
        if t_pos in CONTENT_POS and t_df != "<NUM>":
            feats[f"BW={t_df}"] = 1.0

    return feats


def extract_context_vectors(ctoks, pos_idx, w2i, mat):
    n = len(ctoks)
    dim = mat.shape[1]
    v_l = np.zeros(dim, dtype=np.float32)
    v_r = np.zeros(dim, dtype=np.float32)

    found_l = False
    for j in range(pos_idx - 1, max(-1, pos_idx - 7), -1):
        t_df, t_pos = ctoks[j][1], ctoks[j][3]
        if t_pos not in CONTENT_POS or t_df == "<NUM>":
            continue
        wi = w2i.get(t_df)
        if wi is None:
            continue
        w = 1.0 / (1.0 + 0.35 * (pos_idx - j))
        if not found_l:
            w *= 1.5
            found_l = True
        v_l += w * mat[wi]

    found_r = False
    for j in range(pos_idx + 1, min(n, pos_idx + 7)):
        t_df, t_pos = ctoks[j][1], ctoks[j][3]
        if t_pos not in CONTENT_POS or t_df == "<NUM>":
            continue
        wi = w2i.get(t_df)
        if wi is None:
            continue
        w = 1.0 / (1.0 + 0.35 * (j - pos_idx))
        if not found_r:
            w *= 1.5
            found_r = True
        v_r += w * mat[wi]

    nl = float(np.linalg.norm(v_l))
    if nl > 1e-8:
        v_l /= nl
    nr = float(np.linalg.norm(v_r))
    if nr > 1e-8:
        v_r /= nr
    return v_l, v_r


def fit_pruned_vectorizer(feat_dicts, min_df):
    counts = collections.Counter()
    for d in feat_dicts:
        counts.update(d.keys())
    keep = {k for k, c in counts.items() if c >= min_df}
    pruned = [{k: v for k, v in d.items() if k in keep} for d in feat_dicts]
    vec = DictVectorizer(sparse=True)
    X = vec.fit_transform(pruned)
    return vec, X


def compute_pass1_scores(probs, total_count, max_bonus=35, max_penalty=20):
    k = max(len(probs), 2)
    uniform_logp = math.log(1.0 / k)
    scale = min(1.0, math.log(max(total_count, 2)) / math.log(50.0))
    eff_max = max_bonus * scale
    eff_min = max_penalty * scale
    scores = []
    for p in probs:
        raw = 18.0 * (math.log(max(p, 1e-6)) - uniform_logp)
        scores.append(float(max(-eff_min, min(eff_max, round(raw)))))
    return scores


def pack_model_record(key, classes, bias, pass1_scores, clf, vec):
    n_cls = len(classes)
    coef = clf.coef_  # shape (1, n_f) for binary or (C, n_f) for multiclass
    if coef.shape[0] == 1:
        # Exact binary expansion: logit[1] - logit[0] = (+0.5*z) - (-0.5*z) = z -> softmax == sigmoid(z).
        coef = np.vstack([-0.5 * coef, 0.5 * coef])

    n_sparse = len(vec.feature_names_)
    sparse_coef = coef[:, :n_sparse]
    dense_coef = coef[:, n_sparse:] * DENSE_SCALE  # pre-bake DENSE_SCALE so runtime skips multiply

    # Keep sparse features where max_c |w_{c,f}| > WEIGHT_PRUNE_EPS
    max_abs = np.max(np.abs(sparse_coef), axis=0)
    keep_cols = np.where(max_abs > WEIGHT_PRUNE_EPS)[0]

    # Deduplicate/sort by 64-bit FNV-1a hash
    hash_map = {}
    for col in keep_cols:
        fname = vec.feature_names_[col]
        h = fnv1a_64(fname)
        wvec = sparse_coef[:, col].astype(np.float16)
        if h not in hash_map:
            hash_map[h] = wvec
    sorted_hashes = sorted(hash_map.keys())
    if sorted_hashes:
        hashes_arr = np.array(sorted_hashes, dtype=np.uint64)
        sweights_arr = np.vstack([hash_map[h] for h in sorted_hashes]).astype(np.float16)
    else:
        hashes_arr = np.zeros(0, dtype=np.uint64)
        sweights_arr = np.zeros((0, n_cls), dtype=np.float16)

    return {
        "key": key,
        "classes": classes,
        "bias": np.array(bias, dtype=np.float32),
        "pass1": np.array(pass1_scores, dtype=np.float32),
        "dense": dense_coef.astype(np.float16),  # shape (C, 256)
        "hashes": hashes_arr,                    # shape (M,)
        "sweights": sweights_arr,                # shape (M, C)
    }


def write_binary(path, vocab, emb_f16, kanji_models, kana_models, unigram_priors):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "wb") as f:
        # Header
        f.write(b"JWSD")
        f.write(struct.pack(
            "<HHIIIIff",
            1,                       # version
            EMB_DIM,                 # emb_dim = 128
            len(vocab),              # vocab_count
            len(kanji_models),       # kanji_model_count
            len(kana_models),        # kana_model_count
            len(unigram_priors),     # unigram_count
            DEFAULT_TAU,             # default_tau
            1.0,                     # dense_scale (pre-baked into weights)
        ))

        # Section 1: Vocab strings + contiguous Half[V * 128]
        for w in vocab:
            b = w.encode("utf-8")
            f.write(struct.pack("<H", len(b)))
            f.write(b)
        f.write(np.ascontiguousarray(emb_f16, dtype="<f2").tobytes())

        # Helper to write a model section
        def write_models(models):
            for m in models:
                kb = m["key"].encode("utf-8")
                f.write(struct.pack("<H", len(kb)))
                f.write(kb)
                n_cls = len(m["classes"])
                f.write(struct.pack("<B", n_cls))
                for c in m["classes"]:
                    cb = c.encode("utf-8")
                    f.write(struct.pack("<H", len(cb)))
                    f.write(cb)
                f.write(np.ascontiguousarray(m["bias"], dtype="<f4").tobytes())
                f.write(np.ascontiguousarray(m["pass1"], dtype="<f4").tobytes())
                f.write(np.ascontiguousarray(m["dense"], dtype="<f2").tobytes())
                f.write(struct.pack("<I", len(m["hashes"])))
                if len(m["hashes"]) > 0:
                    f.write(np.ascontiguousarray(m["hashes"], dtype="<u8").tobytes())
                    f.write(np.ascontiguousarray(m["sweights"], dtype="<f2").tobytes())

        write_models(kanji_models)
        write_models(kana_models)

        # Section 4: Long-tail unigram base priors
        for key, pairs in unigram_priors:
            kb = key.encode("utf-8")
            f.write(struct.pack("<H", len(kb)))
            f.write(kb)
            f.write(struct.pack("<B", len(pairs)))
            for rd, sc in pairs:
                rb = rd.encode("utf-8")
                f.write(struct.pack("<H", len(rb)))
                f.write(rb)
                f.write(struct.pack("<f", float(sc)))

    sz_mb = os.path.getsize(path) / 1024 / 1024
    print(f"Wrote {path}: {sz_mb:.2f} MB (vocab={len(vocab):,}, kanji={len(kanji_models):,}, kana={len(kana_models):,}, unigrams={len(unigram_priors):,})")


def load_clean_kana_homophones_and_unigrams():
    """Queries Postgres JMDict for:
    1) Clean POS-scoped kana homophone groups keyed by "{reading}|{coarse_pos}" (V / ADJ / N)
       with DISTINCT WordIds, disambiguated by (kanji_form, primary_reading) so multi-reading
       kanji like 弾く(ひく), 吐く(はく), 後(あと), 端(はし) are cleanly included, and mapping
       all unique kanji forms of each WordId (e.g. 穿く->履く, 聴く->聞く, 利く->効く) to its
       canonical class.
    2) Valid non-name kanji->readings map for cleaning long-tail unigrams from ruby_reading_priors.msgpack.
    """
    import psycopg2, msgpack
    s = json.load(open("Shared/sharedsettings.json", encoding="utf-8-sig"))
    parts = dict(x.split("=", 1) for x in s["ConnectionStrings"]["JitenDatabase"].split(";") if "=" in x)
    conn = psycopg2.connect(
        host=parts["Host"], dbname=parts["Database"],
        user=parts["Username"], password=parts["Password"],
    )
    cur = conn.cursor()
    cur.execute("""
        SELECT w."WordId", w."PartsOfSpeech", w."Priorities", f."ReadingIndex", f."FormType", f."Text"
        FROM jmdict."Words" w
        JOIN jmdict."WordForms" f ON f."WordId" = w."WordId"
        WHERE NOT f."IsObsolete" AND NOT f."IsSearchOnly"
        ORDER BY w."WordId", f."ReadingIndex"
    """)

    NAME_TAGS = {"name", "name-fem", "name-masc", "surname", "place", "person", "given", "unclass"}
    # High-frequency grammatical / pure-kana-dominant readings that should never be overridden by kana WSD
    STOP_KANA_READINGS = {
        "こと", "もの", "ため", "わけ", "はず", "ほど", "ところ", "とき", "よう",
        "いる", "ある", "なる", "する", "いく", "くる", "おく", "しまう", "くれる", "もらう",
        "つく", "みる", "あう",
    }

    def to_hira(t):
        return "".join(chr(ord(c) - 0x60) if "ァ" <= c <= "ヶ" else c for c in t)

    def is_name_entry(wid, pos, pri):
        if wid >= 5_000_000 or "name" in pri:
            return True
        return any(p in NAME_TAGS or p.startswith("name-") for p in pos)

    def coarse_pos(pos_list):
        if any(p.startswith(("v1", "v5", "vk", "vs-s", "vs-i", "vz")) for p in pos_list):
            return "V"
        if any(p in ("adj-i", "adj-ix") for p in pos_list):
            return "ADJ"
        if any(p in ("n", "n-adv", "n-t", "adj-na") for p in pos_list):
            return "N"
        return "O"

    kanji_w = collections.defaultdict(list)
    kana_w = collections.defaultdict(list)
    pos_w = {}
    pri_w = {}
    for wid, pos, pri, ridx, ft, txt in cur.fetchall():
        pos_w[wid] = pos or []
        pri_w[wid] = pri or []
        if ft == 0:
            kanji_w[wid].append(txt)
        else:
            kana_w[wid].append(to_hira(txt))
    conn.close()

    all_kanji_readings = collections.defaultdict(set)
    pure_kana_guarded = set()  # (reading, cp) where a prioritized pure-kana word exists
    kanji_rd_to_wids = collections.defaultdict(set)  # (kanji_text, reading) -> set of wids
    word_entries = {}

    for wid in set(kanji_w) | set(kana_w):
        pos = pos_w.get(wid, [])
        pri = pri_w.get(wid, [])
        if is_name_entry(wid, pos, pri):
            continue
        kanjis = kanji_w.get(wid, [])
        kanas = kana_w.get(wid, [])
        if not kanas:
            continue
        cp = coarse_pos(pos)
        has_pri = bool(pri)
        if not kanjis and has_pri:
            for k in kanas:
                pure_kana_guarded.add((k, cp))
        for kt in kanjis:
            all_kanji_readings[kt].update(kanas)
            for rd in kanas:
                kanji_rd_to_wids[(kt, rd)].add(wid)
        if kanjis:
            word_entries[wid] = (kanjis, kanas[0], cp, has_pri)

    # Group by (primary_rd, cp) -> distinct WordIds with at least one unique (kanji, primary_rd) form
    by_grp = collections.defaultdict(list)
    for wid, (kanjis, primary_rd, cp, has_pri) in word_entries.items():
        if cp == "O" or len(primary_rd) < 2 or primary_rd in STOP_KANA_READINGS:
            continue
        if (primary_rd, cp) in pure_kana_guarded:
            continue
        canon_k = kanjis[0]
        if not KANJI_RE.search(canon_k):
            continue
        uniq_forms = [
            kt for kt in kanjis
            if KANJI_RE.search(kt) and len(kanji_rd_to_wids[(kt, primary_rd)]) == 1
        ]
        if not uniq_forms:
            continue
        by_grp[(primary_rd, cp)].append((wid, canon_k, uniq_forms))

    # Map (kanji_form, cp) -> list of (rd_prefix, exact_rd, grp_key, canon_k)
    # For V/ADJ, Sudachi emits conjugated readings (e.g. はいた/はいて for 吐く/履く), so we match on
    # stem reading prefix (rd[:-1]); for N we match exact rd.
    kanji_cp_to_kana = collections.defaultdict(list)
    for (rd, cp), entries in by_grp.items():
        canon_set = {e[1] for e in entries}
        if len(canon_set) < 2:
            continue
        grp_key = f"{rd}|{cp}"
        rd_prefix = rd[:-1] if cp in ("V", "ADJ") and len(rd) >= 2 else rd
        for wid, canon_k, uniq_forms in entries:
            for kf in uniq_forms:
                kanji_cp_to_kana[(kf, cp)].append((rd_prefix, rd, grp_key, canon_k))

    # Deduplicate (kf, cp) entries with identical prefix to avoid ambiguous mapping
    clean_kanji_cp = {}
    for key_kcp, lst in kanji_cp_to_kana.items():
        by_pref = collections.defaultdict(list)
        for item in lst:
            by_pref[item[0]].append(item)
        uniq_items = [items[0] for items in by_pref.values() if len(items) == 1]
        if uniq_items:
            clean_kanji_cp[key_kcp] = uniq_items

    # Extract clean JMDict-valid long-tail unigrams from existing ruby_reading_priors.msgpack
    clean_unigrams = {}
    msgpack_path = r"Shared\resources\ruby_reading_priors.msgpack"
    if os.path.exists(msgpack_path):
        with open(msgpack_path, "rb") as f:
            raw_uni = msgpack.unpackb(f.read(), raw=False).get("Unigrams", {})
        for k, rc in raw_uni.items():
            valid_rs = all_kanji_readings.get(k)
            if not valid_rs or len(valid_rs) < 2:
                continue
            filtered = {r: int(c) for r, c in rc.items() if r in valid_rs and int(c) >= 5}
            if filtered:
                clean_unigrams[k] = filtered

    return clean_kanji_cp, clean_unigrams


def main():
    t0 = time.time()
    meta = json.load(open(os.path.join(PROD_DIR, "prod_meta.json"), encoding="utf-8"))
    valid_kanji = {k: set(v) for k, v in meta["ambig_kanji"].items()}
    dense_srcs = set(meta["dense_srcs"])

    print("Loading POS-scoped distinct-WordId kana homophones & clean long-tail unigrams...")
    kanji_rd_to_kana_grp, clean_unigrams = load_clean_kana_homophones_and_unigrams()
    # Merge with ruby_report.txt long-tail unigrams
    long_tail_unigrams = dict(meta["long_tail_unigrams"])
    for k, rc in clean_unigrams.items():
        if k not in long_tail_unigrams:
            long_tail_unigrams[k] = rc
    print(f"  Clean POS-scoped kana homophone (kanji,rd,pos) mappings: {len(kanji_rd_to_kana_grp):,}; long-tail unigrams: {len(long_tail_unigrams):,}")

    def tok_coarse_pos(pos):
        if pos == "Verb":
            return "V"
        if pos == "IAdjective":
            return "ADJ"
        if pos in ("Noun", "CommonNoun", "NaAdjective"):
            return "N"
        return "O"

    raw_path = os.path.join(PROD_DIR, "prod_train_raw.jsonl")
    tok_path = os.path.join(PROD_DIR, "prod_train_tokens.jsonl")

    print("Pass 1: stream-joining raw annotations + tokenized corpus for vocab, kanji & kana examples...")
    vocab_counts = collections.Counter()
    kanji_exs = collections.defaultdict(list)
    kanji_seen = collections.Counter()
    kanji_dense_seen = collections.Counter()
    kanji_dense_book_seen = collections.Counter()  # (src, b, r) -> cap per book to prevent Bible skew!
    kanji_dense_books = collections.defaultdict(set)  # b -> set of distinct dense book hashes
    kana_exs = collections.defaultdict(list)
    kana_seen = collections.Counter()
    MAX_KANJI_PER_PAIR = 5000
    MAX_DENSE_PER_PAIR = 2500
    MAX_KANA_PER_FORM = 5000

    def slice_window(ctoks, idx):
        lo = max(0, idx - 6)
        hi = min(len(ctoks), idx + 7)
        return tuple(ctoks[lo:hi]), idx - lo

    n_tok_lines = 0
    with open(raw_path, encoding="utf-8") as f_raw, open(tok_path, encoding="utf-8") as f_tok:
        raw_idx = -1
        raw = None
        for line in f_tok:
            n_tok_lines += 1
            if n_tok_lines % 500_000 == 0:
                print(f"  loaded {n_tok_lines:,} tokenized sentences ({time.time() - t0:.1f}s)...")
            trec = json.loads(line)
            target_i = trec["i"]
            while raw_idx < target_i:
                rline = f_raw.readline()
                raw_idx += 1
            raw = json.loads(rline)
            ctoks = clean_tokens(trec["toks"])
            if not ctoks:
                continue

            for ct in ctoks:
                if ct[3] in CONTENT_POS and ct[1] != "<NUM>":
                    vocab_counts[ct[1]] += 1

            # Kanji homograph examples (book-capped dense obs prevent single-book skew like Bible 主=しゅ!)
            src = raw["src"]
            is_dense = src in dense_srcs
            for ann in raw["r"]:
                b, r = ann["b"], ann["r"]
                valid = valid_kanji.get(b)
                if not valid or r not in valid:
                    continue
                if is_dense:
                    if kanji_dense_book_seen[(src, b, r)] >= MAX_DENSE_PER_BOOK_PAIR:
                        continue
                    if kanji_dense_seen[(b, r)] >= MAX_DENSE_PER_PAIR:
                        continue
                elif kanji_seen[(b, r)] >= MAX_KANJI_PER_PAIR:
                    continue
                idxs = [k for k, ct in enumerate(ctoks) if ct[1] == b or ct[0] == b]
                if len(idxs) != 1:
                    continue
                if is_dense:
                    kanji_dense_book_seen[(src, b, r)] += 1
                    kanji_dense_seen[(b, r)] += 1
                    kanji_dense_books[b].add(src)
                else:
                    kanji_seen[(b, r)] += 1
                win, widx = slice_window(ctoks, idxs[0])
                kanji_exs[b].append((win, widx, r, is_dense))

            # Kana homophone examples (unambiguous (kanji, stem-reading, coarse_pos) tokens -> mask surface!)
            for idx, ct in enumerate(ctoks):
                surf, df, rd, pos = ct
                if not KANJI_RE.search(surf):
                    continue
                cp = tok_coarse_pos(pos)
                if cp == "O":
                    continue
                # Skip auxiliary-verb constructions like てみる / ていく
                if cp == "V" and idx > 0 and ctoks[idx - 1][1] in ("て", "で"):
                    continue
                cands = kanji_rd_to_kana_grp.get((df, cp))
                if not cands:
                    continue
                hit = None
                for rd_pref, exact_rd, grp_key, canon_k in cands:
                    if (cp == "N" and rd == exact_rd) or (cp != "N" and rd.startswith(rd_pref)):
                        hit = (grp_key, canon_k)
                        break
                if hit is None:
                    continue
                grp_key, canon_k = hit
                if kana_seen[(grp_key, canon_k)] >= MAX_KANA_PER_FORM:
                    continue
                kana_seen[(grp_key, canon_k)] += 1
                win, widx = slice_window(ctoks, idx)
                kana_exs[grp_key].append((win, widx, canon_k))

    print(f"Loaded {n_tok_lines:,} lines in {time.time() - t0:.1f}s: "
          f"{sum(len(v) for v in kanji_exs.values()):,} kanji exs ({len(kanji_exs)} targets), "
          f"{sum(len(v) for v in kana_exs.values()):,} kana exs")

    # Build top 100k lemma float16 PCA-128d embeddings from cc.ja.300.bin
    emb_cache_path = os.path.join(PROD_DIR, "prod_emb_100k_128d.npz")
    if os.path.exists(emb_cache_path):
        print(f"Loading cached production embeddings from {emb_cache_path}...")
        ed = np.load(emb_cache_path, allow_pickle=True)
        vocab = ed["vocab"].tolist()
        emb_f16 = ed["v128"].astype(np.float16)
    else:
        vocab = [w for w, _ in vocab_counts.most_common(MAX_VOCAB) if w]
        print(f"Building PCA-128d embeddings for top {len(vocab):,} lemmas from {FT_MODEL}...")
        t_ft = time.time()
        ft = fasttext.load_model(FT_MODEL)
        vecs = np.zeros((len(vocab), 300), dtype=np.float32)
        for i, w in enumerate(vocab):
            vecs[i] = ft.get_word_vector(w)
        del ft
        norms = np.linalg.norm(vecs, axis=1, keepdims=True)
        vecs /= np.where(norms > 1e-8, norms, 1.0)
        pca = IncrementalPCA(n_components=EMB_DIM, batch_size=4096)
        v128 = pca.fit_transform(vecs).astype(np.float32)
        del vecs
        n128 = np.linalg.norm(v128, axis=1, keepdims=True)
        v128 /= np.where(n128 > 1e-8, n128, 1.0)
        emb_f16 = v128.astype(np.float16)
        np.savez(emb_cache_path, vocab=np.array(vocab, dtype=object), v128=emb_f16)
        print(f"Saved {emb_cache_path} in {time.time() - t_ft:.1f}s")

    w2i = {w: i for i, w in enumerate(vocab)}
    mat128 = emb_f16.astype(np.float32)

    # Train Kanji Homograph Contextual Models (parallelized across 8 threads)
    print("\nTraining Kanji Homograph M1+DirectDense (128d) models (8 threads)...")
    t_k = time.time()
    kanji_models = []
    parity_samples = []
    covered_kanji = set()
    parity_kanji_set = {"下", "方", "表", "数", "開く", "止める", "弾く", "身体", "主", "人気"}

    def train_one_kanji(target):
        exs = kanji_exs[target]
        if len(exs) < 40:
            return None
        cls_counts = collections.Counter(r for _, _, r, _ in exs)
        classes = [c for c, cnt in cls_counts.most_common() if cnt >= 15]
        if len(classes) < 2:
            return None
        c2i = {c: i for i, c in enumerate(classes)}
        nc = len(classes)
        exs = [e for e in exs if e[2] in c2i]
        y = np.array([c2i[e[2]] for e in exs], dtype=np.int32)

        dense_exs = [e for e in exs if e[3]]
        n_dense_books = len(kanji_dense_books.get(target, ()))
        pt = np.array([cls_counts[c] for c in classes], dtype=np.float64)
        pt = (pt + 0.5) / (pt.sum() + 0.5 * nc)
        if len(dense_exs) >= 20 and n_dense_books >= 3:
            dc = collections.Counter(e[2] for e in dense_exs)
            pb = np.array([dc[c] for c in classes], dtype=np.float64)
            pb = (pb + 1.0) / (pb.sum() + nc)
            pshift = np.clip(np.log(pb) - np.log(pt), -PSHIFT_CLIP, PSHIFT_CLIP) * GAMMA
            pass1 = compute_pass1_scores(pb, len(dense_exs), max_bonus=35, max_penalty=20)
        else:
            # No multi-book dense calibration: center intercept toward uniform so biased selective EPUB
            # base rates (e.g. 認める->したためる, 捩る->よじる, 得る->うる) don't override without strong context.
            uniform_p = np.full(nc, 1.0 / nc, dtype=np.float64)
            pshift = np.clip(np.log(uniform_p) - np.log(pt), -3.0, 3.0) * 0.75
            pass1 = compute_pass1_scores(pt, len(exs), max_bonus=15, max_penalty=10)

        min_df = 3 if len(exs) >= 300 else 2
        vec, X = fit_pruned_vectorizer([extract_features(e[0], e[1], True, True) for e in exs], min_df=min_df)
        vl, vr = zip(*(extract_context_vectors(e[0], e[1], w2i, mat128) for e in exs))
        D = np.hstack([np.vstack(vl), np.vstack(vr)]) * DENSE_SCALE

        clf = LogisticRegression(C=0.7, max_iter=200, solver="lbfgs").fit(
            sparse.hstack([X, sparse.csr_matrix(D)], format="csr"), y
        )
        intercept = clf.intercept_
        if intercept.shape[0] == 1:
            intercept = np.array([-0.5 * intercept[0], 0.5 * intercept[0]], dtype=np.float64)
        bias = intercept + pshift

        rec = pack_model_record(target, classes, bias, pass1, clf, vec)

        psamp = None
        if target in parity_kanji_set:
            ctoks, idx, gold, _ = exs[0]
            fdict = extract_features(ctoks, idx, True, True)
            v_l, v_r = extract_context_vectors(ctoks, idx, w2i, mat128)
            h_to_row = {int(h): r_i for r_i, h in enumerate(rec["hashes"])}
            logits = rec["bias"].astype(np.float64).copy()
            for fn in fdict.keys():
                h = fnv1a_64(fn)
                ri = h_to_row.get(h)
                if ri is not None:
                    logits += rec["sweights"][ri].astype(np.float64)
            dw = rec["dense"].astype(np.float64)
            for c_i in range(nc):
                logits[c_i] += float(np.dot(v_l, dw[c_i, :EMB_DIM]) + np.dot(v_r, dw[c_i, EMB_DIM:]))
            psamp = {
                "kind": "kanji",
                "key": target,
                "idx": idx,
                "toks": [[c[0], c[1], c[2], c[3]] for c in ctoks],
                "classes": classes,
                "logits": [round(float(x), 5) for x in logits],
            }
        return rec, psamp

    with ThreadPoolExecutor(max_workers=8) as ex:
        for res in ex.map(train_one_kanji, sorted(kanji_exs.keys())):
            if res is None:
                continue
            rec, psamp = res
            kanji_models.append(rec)
            covered_kanji.add(rec["key"])
            if psamp is not None:
                parity_samples.append(psamp)
            if len(kanji_models) % 100 == 0:
                print(f"  ... trained {len(kanji_models)} kanji models ({time.time() - t_k:.1f}s)")

    print(f"Trained {len(kanji_models):,} kanji homograph models in {time.time() - t_k:.1f}s")

    # Train Kana Homophone Contextual Models (parallelized across 8 threads)
    print("\nTraining Kana Homophone M1+DirectDense (128d) models (8 threads)...")
    t_kn = time.time()
    kana_models = []
    # Balance kana homophone budget: up to 200 V/ADJ groups (min 40) + up to 200 N groups (min 80)
    va_cands, n_cands = [], []
    for grp, exs in kana_exs.items():
        cc = collections.Counter(e[2] for e in exs)
        is_n = grp.endswith("|N")
        min_c = 80 if is_n else 40
        valid_cls = [c for c, cnt in cc.most_common() if cnt >= min_c]
        if len(valid_cls) >= 2:
            entry = (cc[valid_cls[1]], len(exs), grp, valid_cls)
            (n_cands if is_n else va_cands).append(entry)
    va_cands.sort(reverse=True)
    n_cands.sort(reverse=True)
    kana_candidates = va_cands[:200] + n_cands[:200]
    print(f"  Selected {len(kana_candidates)} high-support POS-scoped kana homophone groups ({min(len(va_cands),200)} V/ADJ + {min(len(n_cands),200)} N)")
    parity_kana_set = {"きく|V", "ひく|V", "あと|N", "はし|N", "はく|V", "かえる|V"}

    def train_one_kana(item):
        _, _, grp, classes = item
        c2i = {c: i for i, c in enumerate(classes)}
        nc = len(classes)
        exs = [e for e in kana_exs[grp] if e[2] in c2i]
        y = np.array([c2i[e[2]] for e in exs], dtype=np.int32)

        min_df = 3 if len(exs) >= 300 else 2
        vec, X = fit_pruned_vectorizer([extract_features(e[0], e[1], False, False) for e in exs], min_df=min_df)
        vl, vr = zip(*(extract_context_vectors(e[0], e[1], w2i, mat128) for e in exs))
        D = np.hstack([np.vstack(vl), np.vstack(vr)]) * DENSE_SCALE

        clf = LogisticRegression(C=0.7, max_iter=200, solver="lbfgs").fit(
            sparse.hstack([X, sparse.csr_matrix(D)], format="csr"), y
        )
        intercept = clf.intercept_
        if intercept.shape[0] == 1:
            intercept = np.array([-0.5 * intercept[0], 0.5 * intercept[0]], dtype=np.float64)
        pass1 = [0.0] * nc

        rec = pack_model_record(grp, classes, intercept, pass1, clf, vec)
        psamp = None
        if grp in parity_kana_set:
            ctoks, idx, _ = exs[0]
            fdict = extract_features(ctoks, idx, False, False)
            v_l, v_r = extract_context_vectors(ctoks, idx, w2i, mat128)
            h_to_row = {int(h): r_i for r_i, h in enumerate(rec["hashes"])}
            logits = rec["bias"].astype(np.float64).copy()
            for fn in fdict.keys():
                h = fnv1a_64(fn)
                ri = h_to_row.get(h)
                if ri is not None:
                    logits += rec["sweights"][ri].astype(np.float64)
            dw = rec["dense"].astype(np.float64)
            for c_i in range(nc):
                logits[c_i] += float(np.dot(v_l, dw[c_i, :EMB_DIM]) + np.dot(v_r, dw[c_i, EMB_DIM:]))
            psamp = {
                "kind": "kana",
                "key": grp,
                "idx": idx,
                "toks": [[c[0], c[1], c[2], c[3]] for c in ctoks],
                "classes": classes,
                "logits": [round(float(x), 5) for x in logits],
            }
        return rec, psamp

    with ThreadPoolExecutor(max_workers=8) as ex:
        for rec, psamp in ex.map(train_one_kana, kana_candidates):
            kana_models.append(rec)
            if psamp is not None:
                parity_samples.append(psamp)
            if len(kana_models) % 50 == 0:
                print(f"  ... trained {len(kana_models)} kana models ({time.time() - t_kn:.1f}s)")

    print(f"Trained {len(kana_models):,} kana homophone models in {time.time() - t_kn:.1f}s")

    # Long-tail unigram base priors (for reading-ambiguous kanji not covered by a contextual model)
    unigram_priors = []
    for k, rc in sorted(long_tail_unigrams.items()):
        if k in covered_kanji:
            continue
        tot = sum(rc.values())
        if tot < 20:
            continue
        items = sorted(rc.items(), key=lambda x: -x[1])
        probs = [(c + 0.5) / (tot + 0.5 * max(len(items), 2)) for _, c in items]
        scores = compute_pass1_scores(probs, tot, max_bonus=18, max_penalty=12)
        unigram_priors.append((k, [(r, s) for (r, _), s in zip(items, scores)]))

    write_binary(OUTPUT_BIN, vocab, emb_f16, kanji_models, kana_models, unigram_priors)

    parity_path = os.path.join(PROD_DIR, "parity_samples.json")
    with open(parity_path, "w", encoding="utf-8") as f:
        json.dump(parity_samples, f, ensure_ascii=False, indent=2)
    print(f"Wrote {len(parity_samples)} C# parity samples -> {parity_path}")
    print(f"Total build time: {time.time() - t0:.1f}s")


if __name__ == "__main__":
    main()
