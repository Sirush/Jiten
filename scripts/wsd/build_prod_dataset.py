"""Step 1 of Production WSD Build:
Streams all 54.2M lines of ruby_report.jsonl directly from RubyPriors.7z
(strictly excluding the 1,043 held-out eval book hashes from ruby_eval_raw.jsonl):
  1. Selects all JMDict-valid reading-ambiguous kanji targets with 2nd reading >= 50 (~950 targets).
  2. Samples up to 8,000 sentences per (target, reading) -> prod_train_raw.jsonl (~1.5M-2M lines).
  3. Tracks per-book ruby density across kept sentences so dense/full-furigana books calibrate
     unbiased base priors (Bayes prior-shift debiasing).
  4. Saves long-tail JMDict-valid unigram priors from ruby_report.txt for rarer multi-reading kanji.
"""
import collections
import json
import os
import re
import shutil
import subprocess
import time
import psycopg2

OUT_DIR = os.environ.get("WSD_EVAL_DIR", "data/wsd_eval")
PROD_DIR = os.environ.get("WSD_PROD_DIR", "data/wsd_prod")
ARCHIVE = os.environ.get("RUBY_PRIORS_ARCHIVE", "RubyPriors.7z")
SEVEN_ZIP = os.environ.get("SEVEN_ZIP_BIN") or shutil.which("7z") or "7z"
RUBY_REPORT_TXT = os.path.join(OUT_DIR, "ruby_report.txt")
EVAL_RAW = os.path.join(OUT_DIR, "ruby_eval_raw.jsonl")

NAME_TAGS = {"name", "surname", "place", "person", "given", "unclass"}
KANJI_RE = re.compile(r"[一-鿿㐀-䶿々]")
MIN_SECOND_READING = 50
MAX_PER_PAIR = 8000


def to_hira(text: str) -> str:
    return "".join(chr(ord(c) - 0x60) if "ァ" <= c <= "ヶ" else c for c in text)


def load_jmdict():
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

    kanji_by_w = collections.defaultdict(list)
    kana_by_w = collections.defaultdict(list)
    pos_by_w = {}
    pri_by_w = {}

    for wid, pos, pri, ridx, ft, txt in cur.fetchall():
        pos_by_w[wid] = pos or []
        pri_by_w[wid] = pri or []
        if ft == 0:
            kanji_by_w[wid].append(txt)
        else:
            kana_by_w[wid].append(to_hira(txt))

    conn.close()

    jmdict_readings = collections.defaultdict(set)
    # Track readings that have a common uk or pure-kana non-name word (must guard kana homophones!)
    uk_or_pure_kana_readings = set()
    # Map unambiguous kanji lemma -> reading (for kana homophone mining)
    unambig_kanji_to_reading = {}

    for wid in set(kanji_by_w) | set(kana_by_w):
        pos = pos_by_w.get(wid, [])
        if any(p in NAME_TAGS for p in pos):
            continue
        kanjis = kanji_by_w.get(wid, [])
        kanas = kana_by_w.get(wid, [])
        if not kanas:
            continue
        is_uk = "uk" in pos
        has_pri = bool(pri_by_w.get(wid))
        if (not kanjis or is_uk) and has_pri:
            for k in kanas:
                uk_or_pure_kana_readings.add(k)
        for ktext in kanjis:
            jmdict_readings[ktext].update(kanas)

    ambig_kanji = {k: sorted(v) for k, v in jmdict_readings.items() if len(v) >= 2}

    # For kana homophone mining: kanji forms with a single valid reading whose reading is NOT uk/pure-kana dominated
    by_reading = collections.defaultdict(set)
    for ktext, rs in jmdict_readings.items():
        if len(rs) == 1 and KANJI_RE.search(ktext):
            rd = next(iter(rs))
            if len(rd) >= 2 and rd not in uk_or_pure_kana_readings:
                by_reading[rd].add(ktext)
                unambig_kanji_to_reading[ktext] = rd

    kana_homophones = {rd: sorted(ks) for rd, ks in by_reading.items() if len(ks) >= 2}
    return ambig_kanji, kana_homophones, sorted(uk_or_pure_kana_readings)


def load_ruby_report_targets(ambig_kanji):
    ambig_sets = {k: set(v) for k, v in ambig_kanji.items()}
    ctx_targets = set()
    long_tail_unigrams = collections.defaultdict(dict)

    section = None
    with open(RUBY_REPORT_TXT, encoding="utf-8-sig") as f:
        for line in f:
            if line.startswith("## "):
                section = line.strip()
                continue
            if not line.strip():
                continue
            if section and section.startswith("## All Valid Pairs"):
                p = line.strip().split("\t")
                if len(p) >= 5 and p[4] == "Y":
                    b, r, cnt = p[0], p[1], int(p[2])
                    if b in ambig_sets and r in ambig_sets[b] and cnt >= 5:
                        long_tail_unigrams[b][r] = cnt
            elif section and section.startswith("## Multi-Observed"):
                p = line.strip().split("\t")
                b = p[0]
                if b not in ambig_sets:
                    continue
                rc = {}
                for item in p[1].split("|"):
                    r, c = item.rsplit(":", 1)
                    if r in ambig_sets[b]:
                        rc[r] = int(c)
                if len(rc) >= 2:
                    vals = sorted(rc.values(), reverse=True)
                    if vals[1] >= MIN_SECOND_READING:
                        ctx_targets.add(b)

    return ctx_targets, dict(long_tail_unigrams)


def main():
    os.makedirs(PROD_DIR, exist_ok=True)
    t0 = time.time()

    print("Loading JMDict metadata from Postgres...")
    ambig_kanji, kana_homophones, uk_readings = load_jmdict()
    ctx_targets, long_tail_unigrams = load_ruby_report_targets(ambig_kanji)

    # Also ensure all 258 benchmark targets from jmdict_meta.json are included
    old_meta = json.load(open(os.path.join(OUT_DIR, "jmdict_meta.json"), encoding="utf-8"))
    for k in old_meta["selected_targets"]:
        if k in ambig_kanji:
            ctx_targets.add(k)

    print(f"  Contextual kanji targets: {len(ctx_targets):,}")
    print(f"  Long-tail unigram kanji:  {len(long_tail_unigrams):,}")
    print(f"  Clean kana homophone grps (non-uk): {len(kana_homophones):,} (excluded {len(uk_readings):,} uk/pure-kana readings)")

    # Collect held-out eval book hashes to exclude (100% leak-free evaluation!)
    eval_srcs = set()
    with open(EVAL_RAW, encoding="utf-8") as f:
        for line in f:
            eval_srcs.add(json.loads(line)["src"])
    print(f"  Excluding {len(eval_srcs):,} held-out eval book hashes")

    # Also load known dense book hashes from ruby_train_raw.jsonl
    known_dense_srcs = set()
    with open(os.path.join(OUT_DIR, "ruby_train_raw.jsonl"), encoding="utf-8") as f:
        for line in f:
            d = json.loads(line)
            if d.get("dense"):
                known_dense_srcs.add(d["src"])

    # Fast byte-level pre-filter: match any escaped target in "b":"..."
    valid_sets = {w: set(ambig_kanji[w]) for w in ctx_targets}
    # For ~950 targets, a single regex of 950 alternations is still slow; instead, extract "b":"..." fast in bytes!
    target_bytes = set()
    for w in ctx_targets:
        esc = "".join(f"\\u{ord(c):04X}" for c in w).encode("ascii")
        target_bytes.add(esc)
        target_bytes.add(w.encode("utf-8"))
    b_field_re = re.compile(rb'"b":"([^"]+)"')

    seen = collections.Counter()
    src_kanji = collections.Counter()
    src_ruby_kanji = collections.Counter()
    out_path = os.path.join(PROD_DIR, "prod_train_raw.jsonl")
    n_scanned = 0
    n_written = 0

    proc = subprocess.Popen(
        [SEVEN_ZIP, "e", "-so", ARCHIVE, "ruby_report.jsonl"],
        stdout=subprocess.PIPE,
        stderr=subprocess.DEVNULL,
        bufsize=2 * 1024 * 1024,
    )

    with open(out_path, "w", encoding="utf-8") as out:
        for raw_line in proc.stdout:
            n_scanned += 1
            if n_scanned % 5_000_000 == 0:
                print(f"  scanned {n_scanned:,} lines, written {n_written:,} ({time.time() - t0:.1f}s)...")

            # Fast byte-level check on all "b":"..." values before decoding JSON
            bs = b_field_re.findall(raw_line)
            if not bs or not any(b in target_bytes for b in bs):
                continue

            try:
                d = json.loads(raw_line.decode("utf-8-sig"))
            except Exception:
                continue

            src = d.get("src", "")
            if src in eval_srcs:
                continue

            s = d["s"]
            r_list = d.get("r", [])
            # Track per-src density from all ruby spans on matched lines
            k_tot = len(KANJI_RE.findall(s))
            k_rub = sum(len(KANJI_RE.findall(a.get("b", ""))) for a in r_list)
            src_kanji[src] += k_tot
            src_ruby_kanji[src] += k_rub

            keep = []
            for a in r_list:
                b, r = a.get("b"), a.get("r")
                if b in valid_sets and r in valid_sets[b] and seen[(b, r)] < MAX_PER_PAIR:
                    keep.append({"b": b, "r": r})
            if not keep:
                continue

            for a in keep:
                seen[(a["b"], a["r"])] += 1
            out.write(json.dumps({"s": s, "r": keep, "src": src}, ensure_ascii=False) + "\n")
            n_written += 1

    proc.wait()

    # Identify dense/near-full-furigana books across the full streamed corpus
    dense_srcs = set(known_dense_srcs)
    for src, tk in src_kanji.items():
        if tk >= 400 and (src_ruby_kanji[src] / tk) >= 0.55:
            dense_srcs.add(src)
    print(f"Done streaming in {time.time() - t0:.1f}s: scanned {n_scanned:,}, wrote {n_written:,} sentences")
    print(f"  Identified {len(dense_srcs):,} dense/full-furigana train books")

    meta_out = os.path.join(PROD_DIR, "prod_meta.json")
    with open(meta_out, "w", encoding="utf-8") as f:
        json.dump({
            "ctx_targets": sorted(ctx_targets),
            "ambig_kanji": {k: ambig_kanji[k] for k in ctx_targets},
            "long_tail_unigrams": long_tail_unigrams,
            "kana_homophones": kana_homophones,
            "dense_srcs": sorted(dense_srcs),
        }, f, ensure_ascii=False)
    print(f"Saved metadata to {meta_out}")


if __name__ == "__main__":
    main()
