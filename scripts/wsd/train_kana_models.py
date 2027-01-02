"""Trains the kana homophone section of Shared/resources/wsd_model.bin and splices it into the existing file,
leaving the embeddings, kanji models and unigram priors byte-identical.

Contexts come from words spelled in kanji, but the model is asked about words spelled in kana, and the two
have very different odds (やる is almost always 遣る, although 殺る is as common in kanji). Each class is
therefore re-weighted from its kanji-spelling frequency to its estimated kana-spelling frequency.

Inputs: WSD_PROD_DIR/prod_train_tokens.jsonl, WSD_PROD_DIR/prod_emb_100k_128d.npz, JMDict in Postgres.
Run from the repository root: python scripts/wsd/train_kana_models.py [--model PATH] [--out PATH]
"""
import argparse
import collections
from concurrent.futures import ThreadPoolExecutor
import json
import math
import os
import random
import re
import struct
import sys
import time

import numpy as np
from scipy import sparse
from sklearn.linear_model import LogisticRegression

import train_prod_model as wf

PROD_DIR = os.environ.get("WSD_PROD_DIR", "data/wsd_prod")
MODEL_BIN = os.path.join("Shared", "resources", "wsd_model.bin")

NAME_TAGS = {"name", "name-fem", "name-masc", "surname", "place", "person", "given", "unclass"}
STOP_KANA_READINGS = {
    "こと", "もの", "ため", "わけ", "はず", "ほど", "ところ", "とき", "よう",
    "いる", "ある", "なる", "する", "いく", "くる", "おく", "しまう", "くれる", "もらう",
    "つく", "みる", "あう",
}
KANA_RE = re.compile(r"^[ぁ-ゖァ-ヺー]+$")
COARSE_POS = {"Verb": "V", "IAdjective": "ADJ", "Noun": "N", "CommonNoun": "N", "NaAdjective": "N"}

MAX_EXAMPLES = 5000
MAX_KANA_WINDOWS = 3000
MIN_SUPPORT = {"V": 40, "ADJ": 40, "N": 80}
MIN_SUPPORT_USUALLY_KANA = 15
GROUPS_PER_KIND = 200

# Median and spread of ln(kana count / kanji count) over the words whose kana spelling is unambiguous in the
# training corpus. Usually-kana (uk) words sit around even odds.
KANA_LOG_ODDS = {"V": -3.7, "ADJ": -4.1, "N": -5.7}
KANA_LOG_ODDS_SD = {("V", True): 2.8, ("V", False): 1.45, ("ADJ", True): 2.2, ("ADJ", False): 1.7, ("N", True): 3.2, ("N", False): 1.7}
UNEXPLAINED_KANA_RATIO = 50
USUALLY_KANA_SHIFT = 0.5
PRIOR_STRENGTH = 20
CONTEXT_STRENGTH = 300


def to_hira(text):
    return "".join(chr(ord(c) - 0x60) if "ァ" <= c <= "ヶ" else c for c in text)


def coarse_pos(tags):
    if any(p.startswith(("v1", "v5", "vk", "vs-s", "vs-i", "vz")) for p in tags):
        return "V"
    if any(p in ("adj-i", "adj-ix") for p in tags):
        return "ADJ"
    if any(p in ("n", "n-adv", "n-t", "adj-na") for p in tags):
        return "N"
    return "O"


class Word:
    def __init__(self, tags, priorities):
        self.cp = coarse_pos(tags)
        self.usually_kana = "uk" in tags
        self.common = any(p != "jiten" for p in priorities)
        self.kanji, self.kana = [], []

    @property
    def stated_log_odds(self):
        """Prior ln(kana/kanji). The uk tag is only half trusted on a noun without a priority tag (楓, 澱)."""
        base = KANA_LOG_ODDS[self.cp]
        if not self.usually_kana:
            return base
        return 0.0 if self.common or self.cp != "N" else base / 2


class Lexicon:
    def __init__(self):
        import psycopg2
        settings = json.load(open("Shared/sharedsettings.json", encoding="utf-8-sig"))
        parts = dict(x.split("=", 1) for x in settings["ConnectionStrings"]["JitenDatabase"].split(";") if "=" in x)
        conn = psycopg2.connect(host=parts["Host"], dbname=parts["Database"], user=parts["Username"], password=parts["Password"])
        cur = conn.cursor()
        cur.execute("""
            SELECT w."WordId", w."PartsOfSpeech", w."Priorities", f."FormType", f."Text"
            FROM jmdict."Words" w
            JOIN jmdict."WordForms" f ON f."WordId" = w."WordId"
            WHERE NOT f."IsObsolete" AND NOT f."IsSearchOnly" AND w."WordId" < 5000000
            ORDER BY w."WordId", f."ReadingIndex"
        """)
        self.words = {}
        for wid, tags, pri, form_type, text in cur.fetchall():
            tags, pri = tags or [], pri or []
            if "name" in pri or any(t in NAME_TAGS or t.startswith("name-") for t in tags):
                continue
            word = self.words.setdefault(wid, Word(tags, pri))
            if form_type == 0:
                word.kanji.append(text)
            else:
                word.kana.append(to_hira(text))
        conn.close()

        self.pure_kana = set()
        self.by_kanji = collections.defaultdict(list)
        self.groups = collections.defaultdict(list)
        for wid, word in self.words.items():
            if not word.kana or word.cp == "O":
                continue
            if not word.kanji:
                if word.common:
                    self.pure_kana.update(f"{k}|{word.cp}" for k in word.kana)
                continue
            if not wf.KANJI_RE.search(word.kanji[0]):
                continue
            for k in word.kanji:
                if wf.KANJI_RE.search(k):
                    self.by_kanji[k, word.cp].append(wid)
            for k in dict.fromkeys(word.kana):
                self.groups[f"{k}|{word.cp}"].append(wid)

    def word_for_token(self, dict_form, reading, cp):
        matches = [
            wid for wid in self.by_kanji.get((dict_form, cp), ())
            if any(reading == k if cp == "N" else reading.startswith(k[:-1] if len(k) > 1 else k) for k in self.words[wid].kana)
        ]
        return matches[0] if len(matches) == 1 else None


class Reservoir:
    def __init__(self, cap, rng):
        self.cap, self.rng, self.seen, self.items = cap, rng, 0, []

    def add(self, make):
        self.seen += 1
        if len(self.items) < self.cap:
            self.items.append(make())
            return
        slot = self.rng.randrange(self.seen)
        if slot < self.cap:
            self.items[slot] = make()


class Corpus:
    """Kanji-spelled examples per word and kana-spelled contexts per reading, with their full counts."""

    def __init__(self, lexicon, path):
        rng = random.Random(7)
        ambiguous = {k for k, v in lexicon.groups.items() if len(v) > 1 and len(k.split("|")[0]) > 1}
        wanted = {w for k in ambiguous for w in lexicon.groups[k]}
        self.kanji = collections.defaultdict(lambda: Reservoir(MAX_EXAMPLES, rng))
        self.kana = collections.defaultdict(lambda: Reservoir(MAX_KANA_WINDOWS, rng))
        t0 = time.time()
        for n, line in enumerate(open(path, encoding="utf-8"), 1):
            if n % 1_000_000 == 0:
                print(f"  read {n:,} sentences ({time.time() - t0:.0f}s)...", flush=True)
            toks = [tuple(map(sys.intern, t)) for t in wf.clean_tokens(json.loads(line)["toks"])]
            for i, (surface, dict_form, reading, pos) in enumerate(toks):
                cp = COARSE_POS.get(pos)
                if cp is None or (cp == "V" and i and toks[i - 1][1] in ("て", "で")):
                    continue
                if KANA_RE.match(surface):
                    key = f"{to_hira(dict_form if KANA_RE.match(dict_form) else surface)}|{cp}"
                    if key in ambiguous:
                        self.kana[key].add(lambda: window(toks, i))
                elif wf.KANJI_RE.search(surface):
                    wid = lexicon.word_for_token(dict_form, reading, cp)
                    if wid in wanted:
                        self.kanji[wid].add(lambda: window(toks, i))
        print(f"Read {n:,} sentences in {time.time() - t0:.0f}s")

    def kanji_count(self, wid):
        return self.kanji[wid].seen if wid in self.kanji else 0

    def kana_count(self, key):
        return self.kana[key].seen if key in self.kana else 0


def window(toks, i):
    lo = max(0, i - 6)
    return tuple(toks[lo:i + 7]), i - lo


class Group:
    """One kana reading and the words that compete for it."""

    def __init__(self, key, lexicon, corpus):
        self.key = key
        self.reading, self.cp = key.split("|")
        self.lexicon, self.corpus = lexicon, corpus
        self.classes = self._choose_classes()

    def _expected_kana(self, wid):
        return (self.corpus.kanji_count(wid) + 0.5) * math.exp(self.lexicon.words[wid].stated_log_odds)

    def _choose_classes(self):
        """Words read primarily this way. A secondary reading joins only when it is a usually-kana word and the
        primary words cannot account for how often the kana occurs (物 for もん, but not 嘴 for はし)."""
        words, key = self.lexicon.words, self.key
        if self.reading in STOP_KANA_READINGS or key in self.lexicon.pure_kana or len(self.reading) < 2:
            return []
        members = self.lexicon.groups[key]
        explained = sum(self._expected_kana(w) for w in members if words[w].kana[0] == self.reading)
        unexplained = self.corpus.kana_count(key) >= UNEXPLAINED_KANA_RATIO * (1 + explained)
        by_kanji = collections.defaultdict(list)
        for wid in members:
            uk = words[wid].usually_kana
            if words[wid].kana[0] != self.reading and not (uk and unexplained):
                continue
            if self.corpus.kanji_count(wid) >= (MIN_SUPPORT_USUALLY_KANA if uk else MIN_SUPPORT[self.cp]):
                by_kanji[words[wid].kanji[0]].append(wid)
        return [(kanji, wids[0]) for kanji, wids in by_kanji.items() if len(wids) == 1]

    @property
    def support(self):
        return sorted((min(self.corpus.kanji_count(w), MAX_EXAMPLES) for _, w in self.classes), reverse=True)[1]

    def train(self, w2i, embeddings):
        examples = [(toks, i, c) for c, (_, wid) in enumerate(self.classes) for toks, i in self.corpus.kanji[wid].items]
        y = np.array([e[2] for e in examples])
        vec, x = wf.fit_pruned_vectorizer(
            [wf.extract_features(t, i, False, False) for t, i, _ in examples], min_df=3 if len(examples) >= 300 else 2)
        clf = LogisticRegression(C=0.7, max_iter=200, solver="lbfgs").fit(
            sparse.hstack([x, dense_block(examples, w2i, embeddings)], format="csr"), y)
        intercept = clf.intercept_
        if len(intercept) == 1:
            intercept = np.array([-0.5 * intercept[0], 0.5 * intercept[0]])

        trained_on = np.bincount(y, minlength=len(self.classes)) + 0.5
        trained_on = trained_on / trained_on.sum()
        target, strength = self._kana_shares(self._kana_logits(clf, vec, intercept, w2i, embeddings), trained_on)
        shift = strength * (np.log(np.maximum(target, 1e-6)) - np.log(trained_on))
        return wf.pack_model_record(
            self.key, [k for k, _ in self.classes], intercept + shift - shift.mean(), [0.0] * len(self.classes), clf, vec)

    def _kana_logits(self, clf, vec, intercept, w2i, embeddings):
        windows = self.corpus.kana[self.key].items if self.key in self.corpus.kana else []
        if len(windows) < 50:
            return None
        x = vec.transform([wf.extract_features(t, i, False, False) for t, i in windows])
        z = sparse.hstack([x, dense_block(windows, w2i, embeddings)], format="csr") @ clf.coef_.T
        return (np.hstack([-0.5 * z, 0.5 * z]) if z.shape[1] == 1 else z) + intercept

    def _kana_shares(self, kana_logits, trained_on):
        """Estimated share of each word among kana spellings, and how much of the correction to apply."""
        words = [self.lexicon.words[wid] for _, wid in self.classes]
        expected = np.array([self._expected_kana(wid) for _, wid in self.classes])
        stated = expected / expected.sum()
        if not any(w.usually_kana for w in words):
            return (stated, 1.0) if kana_logits is None else (shares_from_context(kana_logits, trained_on, stated), 1.0)

        observed = self.corpus.kana_count(self.key) + 1
        ratio = observed / (expected.sum() + 1)
        unexplained = ratio >= UNEXPLAINED_KANA_RATIO and any(w.usually_kana and w.common for w in words)
        if ratio >= 1 and not unexplained:
            return stated, USUALLY_KANA_SHIFT
        counts = np.array([self.corpus.kanji_count(wid) + 0.5 for _, wid in self.classes])
        odds = np.array([w.stated_log_odds for w in words])
        sd = np.array([KANA_LOG_ODDS_SD[w.cp, w.usually_kana] for w in words])
        return shares_from_total(counts, odds, sd, observed), 1.0 if unexplained else USUALLY_KANA_SHIFT


def dense_block(items, w2i, embeddings):
    left, right = zip(*(wf.extract_context_vectors(item[0], item[1], w2i, embeddings) for item in items))
    return sparse.csr_matrix(np.hstack([np.vstack(left), np.vstack(right)]) * wf.DENSE_SCALE)


def shares_from_context(logits, trained_on, stated):
    """EM for label shift, with the evidence capped so a noisy group stays near its stated shares."""
    base = logits - np.log(trained_on)
    weight = min(1.0, CONTEXT_STRENGTH / len(logits))
    shares = stated.copy()
    for _ in range(100):
        z = base + np.log(shares)
        p = np.exp(z - z.max(axis=1, keepdims=True))
        p /= p.sum(axis=1, keepdims=True)
        shares = weight * p.sum(axis=0) + PRIOR_STRENGTH * stated
        shares /= shares.sum()
    return shares


def shares_from_total(counts, odds, sd, observed):
    """Most likely per-word kana odds given that together they must produce the observed kana count."""
    def solve(pull):
        x = odds.copy()
        for _ in range(400):
            z = np.log(counts) + x
            p = np.exp(z - z.max())
            x = 0.8 * x + 0.2 * (odds + pull * sd ** 2 * p / p.sum())
        return x

    low, high = -6.0, 3.0
    for _ in range(40):
        mid = (low + high) / 2
        x = solve(mid)
        if np.exp(np.log(counts) + x).sum() > observed:
            high = mid
        else:
            low = mid
    z = np.log(counts) + x
    p = np.exp(z - z.max())
    return p / p.sum()


class ModelFile:
    """Locates the model sections of a JWSD v1 file so one can be replaced in place."""

    HEADER = "<HHIIIIff"
    COUNT_AT = {"kanji": 3, "kana": 4}

    def __init__(self, path):
        self.data = open(path, "rb").read()
        self.header = list(struct.unpack_from(self.HEADER, self.data, 4))
        _, self.dim, vocab, kanji, kana, _, _, _ = self.header
        pos = self.vocab_start = 4 + struct.calcsize(self.HEADER)
        for _ in range(vocab):
            pos = self._skip_text(pos)
        pos += vocab * self.dim * 2
        self.sections, self.keys = {}, {}
        for name, count in (("kanji", kanji), ("kana", kana)):
            start, keys = pos, []
            for _ in range(count):
                pos, key = self._skip_model(pos)
                keys.append(key)
            self.sections[name], self.keys[name] = (start, pos), keys

    def _skip_text(self, pos):
        return pos + 2 + struct.unpack_from("<H", self.data, pos)[0]

    def _skip_model(self, pos):
        end = self._skip_text(pos)
        key = self.data[pos + 2:end].decode("utf-8")
        n = self.data[end]
        pos = end + 1
        for _ in range(n):
            pos = self._skip_text(pos)
        pos += n * 8 + n * self.dim * 4
        features = struct.unpack_from("<I", self.data, pos)[0]
        return pos + 4 + features * 8 + features * n * 2, key

    def write(self, path, section, records):
        start, end = self.sections[section]
        self.header[self.COUNT_AT[section]] = len(records)
        with open(path, "wb") as f:
            f.write(b"JWSD" + struct.pack(self.HEADER, *self.header) + self.data[self.vocab_start:start])
            for r in records:
                f.write(wf.pack_model_bytes(r))
            f.write(self.data[end:])

    def replace(self, path, section, records):
        """Swaps the named models for new ones and keeps the rest of the section as it is."""
        start, end = self.sections[section]
        missing = records.keys() - set(self.keys[section])
        if missing:
            raise SystemExit(f"not in the model: {' '.join(sorted(missing))}")
        with open(path, "wb") as f:
            f.write(self.data[:start])
            pos = start
            for key in self.keys[section]:
                after, _ = self._skip_model(pos)
                f.write(wf.pack_model_bytes(records[key]) if key in records else self.data[pos:after])
                pos = after
            f.write(self.data[end:])


def select_groups(lexicon, corpus, keys):
    if keys:
        return [g for k in keys if len((g := Group(k, lexicon, corpus)).classes) > 1]
    groups = [g for k, v in lexicon.groups.items() if len(v) > 1 and len((g := Group(k, lexicon, corpus)).classes) > 1]
    groups.sort(key=lambda g: -g.support)
    return [g for g in groups if g.cp != "N"][:GROUPS_PER_KIND] + [g for g in groups if g.cp == "N"][:GROUPS_PER_KIND]


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--model", default=MODEL_BIN, help="model to take the other sections and the list of readings from")
    parser.add_argument("--out", default=MODEL_BIN)
    parser.add_argument("--reselect", action="store_true", help="choose the readings again instead of keeping the model's")
    args = parser.parse_args()

    t0 = time.time()
    base = ModelFile(args.model)
    cached = np.load(os.path.join(PROD_DIR, "prod_emb_100k_128d.npz"), allow_pickle=True)
    w2i = {w: i for i, w in enumerate(cached["vocab"].tolist())}
    embeddings = cached["v128"].astype(np.float32)
    lexicon = Lexicon()
    corpus = Corpus(lexicon, os.path.join(PROD_DIR, "prod_train_tokens.jsonl"))
    groups = select_groups(lexicon, corpus, None if args.reselect or not base.keys["kana"] else base.keys["kana"])
    print(f"Training {len(groups)} kana groups...")
    with ThreadPoolExecutor(max_workers=8) as pool:
        records = list(pool.map(lambda g: g.train(w2i, embeddings), groups))
    base.write(args.out, "kana", records)
    print(f"Wrote {args.out} ({os.path.getsize(args.out) / 1024 / 1024:.1f} MB) in {time.time() - t0:.0f}s")


if __name__ == "__main__":
    main()
