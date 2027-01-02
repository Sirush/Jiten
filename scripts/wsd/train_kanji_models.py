"""Retrains the kanji homograph models of a few words and splices them into Shared/resources/wsd_model.bin,
leaving everything else in the file byte-identical.

Most sources carry furigana only where a reading is unusual, so in them 前に with a reading attached is mostly ぜん or
さき. They show what the rare readings look like, but not how often they occur. Books with furigana on every word do,
so those count in full, and the other examples of each reading are weighted down to how often those books use it.

Those books are older than most of what the parser reads, so this helps some words and hurts others (身体, 他, 懐く).
Compare the parses of a corpus before adding a word to WORDS.

Inputs: WSD_PROD_DIR/prod_meta.json, prod_train_raw.jsonl, prod_train_tokens.jsonl, prod_emb_100k_128d.npz.
Run from the repository root: python scripts/wsd/train_kanji_models.py [--words 前 事] [--model PATH] [--out PATH]
"""
import argparse
import collections
import json
import os
import random
import time

import numpy as np
from scipy import sparse
from sklearn.linear_model import LogisticRegression

import train_prod_model as wf
from train_kana_models import MODEL_BIN, PROD_DIR, ModelFile

WORDS = ["前", "事", "認める", "止める", "見"]
MAX_SELECTIVE_PER_READING = 5000
MAX_PER_DENSE_BOOK = 60
MIN_DENSE_EXAMPLES = 20
MIN_DENSE_BOOKS = 3
MIN_READING_EXAMPLES = 15
REGULARISATION = 0.7


class Corpus:
    """Annotated examples of the given words, as (tokens, index, reading)."""

    def __init__(self, words):
        meta = json.load(open(os.path.join(PROD_DIR, "prod_meta.json"), encoding="utf-8"))
        self.valid = {word: set(readings) for word, readings in meta["ambig_kanji"].items() if word in words}
        self.dense_sources = set(meta["dense_srcs"])
        self.selective = collections.defaultdict(list)
        self.dense = collections.defaultdict(lambda: collections.defaultdict(list))
        self._selective_seen = collections.Counter()
        self._dense_seen = collections.Counter()
        self._rng = random.Random(11)
        self._load()

    def _load(self):
        raw_path = os.path.join(PROD_DIR, "prod_train_raw.jsonl")
        tok_path = os.path.join(PROD_DIR, "prod_train_tokens.jsonl")
        with open(raw_path, encoding="utf-8") as f_raw, open(tok_path, encoding="utf-8") as f_tok:
            raw_at, raw_line = -1, None
            for line in f_tok:
                record = json.loads(line)
                while raw_at < record["i"]:
                    raw_line = f_raw.readline()
                    raw_at += 1
                raw = json.loads(raw_line)
                annotations = [(a["b"], a["r"]) for a in raw["r"] if a["r"] in self.valid.get(a["b"], ())]
                if annotations:
                    self._add(raw["src"], wf.clean_tokens(record["toks"]), annotations)

    def _add(self, source, tokens, annotations):
        for word, reading in annotations:
            at = [k for k, t in enumerate(tokens) if t[1] == word or t[0] == word]
            if len(at) != 1:
                continue
            start = max(0, at[0] - 6)
            example = (tuple(tokens[start:at[0] + 7]), at[0] - start, reading)
            if source in self.dense_sources:
                self._sample_dense(word, source, example)
            elif self._selective_seen[(word, reading)] < MAX_SELECTIVE_PER_READING:
                self._selective_seen[(word, reading)] += 1
                self.selective[word].append(example)

    def _sample_dense(self, word, source, example):
        """Caps a book across all its readings together, which keeps their proportions."""
        self._dense_seen[(word, source)] += 1
        kept = self.dense[word][source]
        if len(kept) < MAX_PER_DENSE_BOOK:
            kept.append(example)
        elif (slot := self._rng.randrange(self._dense_seen[(word, source)])) < MAX_PER_DENSE_BOOK:
            kept[slot] = example


def train(word, corpus, w2i, embeddings):
    selective = corpus.selective.get(word, [])
    books = corpus.dense.get(word, {})
    dense = [example for examples in books.values() for example in examples]
    counts = collections.Counter(e[2] for e in selective + dense)
    readings = [r for r, n in counts.most_common() if n >= MIN_READING_EXAMPLES]
    if len(readings) < 2 or len(dense) < MIN_DENSE_EXAMPLES or len(books) < MIN_DENSE_BOOKS:
        raise SystemExit(f"{word}: too few examples from fully annotated books")

    index = {r: i for i, r in enumerate(readings)}
    selective = [e for e in selective if e[2] in index]
    dense = [e for e in dense if e[2] in index]
    examples = selective + dense
    y = np.array([index[e[2]] for e in examples], dtype=np.int32)
    n_selective = len(selective)

    rates = (np.bincount(y[n_selective:], minlength=len(readings)) + 0.5) / (len(dense) + 0.5 * len(readings))
    per_selective = len(dense) * rates / np.maximum(np.bincount(y[:n_selective], minlength=len(readings)), 1)
    weights = np.concatenate([np.minimum(per_selective, 1.0)[y[:n_selective]], np.ones(len(dense))])
    pass1 = wf.compute_pass1_scores(rates, len(dense), max_bonus=35, max_penalty=20)

    features = [wf.extract_features(e[0], e[1], True, True) for e in examples]
    vec, sparse_part = wf.fit_pruned_vectorizer(features, min_df=3 if len(examples) >= 300 else 2)
    left, right = zip(*(wf.extract_context_vectors(e[0], e[1], w2i, embeddings) for e in examples))
    dense_part = np.hstack([np.vstack(left), np.vstack(right)]) * wf.DENSE_SCALE
    clf = LogisticRegression(C=REGULARISATION, max_iter=200).fit(
        sparse.hstack([sparse_part, sparse.csr_matrix(dense_part)], format="csr"), y, sample_weight=weights)
    intercept = clf.intercept_
    if intercept.shape[0] == 1:
        intercept = np.array([-0.5 * intercept[0], 0.5 * intercept[0]])
    return wf.pack_model_record(word, readings, intercept, pass1, clf, vec)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--words", nargs="+", default=WORDS)
    parser.add_argument("--model", default=MODEL_BIN, help="model to take the other sections from")
    parser.add_argument("--out", default=MODEL_BIN)
    args = parser.parse_args()

    t0 = time.time()
    base = ModelFile(args.model)
    cached = np.load(os.path.join(PROD_DIR, "prod_emb_100k_128d.npz"), allow_pickle=True)
    w2i = {w: i for i, w in enumerate(cached["vocab"].tolist())}
    embeddings = cached["v128"].astype(np.float32)
    corpus = Corpus(set(args.words))
    base.replace(args.out, "kanji", {w: train(w, corpus, w2i, embeddings) for w in args.words})
    print(f"Wrote {len(args.words)} kanji models to {args.out} in {time.time() - t0:.0f}s")


if __name__ == "__main__":
    main()
