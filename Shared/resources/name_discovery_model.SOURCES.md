# Name Discovery Model Sources & License (`name_discovery_model.json`, `name_phonotactics.json`, `franchise_span_df.bin`)

`Shared/resources/name_discovery_model.json` is a document-level LightGBM + 128d WSD context projection model
for discovering unknown and common-word-colliding proper names (katakana and kanji) in Japanese media.
`Shared/resources/name_phonotactics.json` holds companion character n-gram log-odds tables, and
`Shared/resources/franchise_span_df.bin` holds optional one-way FNV-1a 64-bit hashed cross-franchise document frequency statistics.

- **Author:** jiten.moe
- **License:** **CC BY-SA 4.0** (https://creativecommons.org/licenses/by-sa/4.0/)

## Upstream Attributions

1. **JMdict & JMnedict / EDRDG**
   - Source: Electronic Dictionary Research and Development Group (https://www.edrdg.org/)
   - Upstream license: **CC BY-SA 4.0**
   - Usage: Exact-katakana and kanji character n-gram phonotactic log-odds (`name_phonotactics.json`), lexical POS/priority metadata, and person-name vs. unclassified-name inventories used during training and runtime feature extraction.

2. **Meta fastText Japanese Word Vectors (`cc.ja.300.bin`, via `wsd_model.bin`)**
   - Source: https://fasttext.cc/docs/en/crawl-vectors.html (Grave et al., 2018, *Learning Word Vectors for 157 Languages*, LREC)
   - Upstream license: **CC BY-SA 3.0**, https://creativecommons.org/licenses/by-sa/3.0/ (shipped via `Shared/resources/wsd_model.bin` under **CC BY-SA 4.0**)
   - Usage: 128d `float16` lemma embeddings averaged over ±4 content-word context windows to fit three 128d projection vectors (`wsd_linear_w`, `wsd_pos_centroid`, `wsd_neg_centroid`).

3. **Sudachi / SudachiDict**
   - Source: Works Applications Co., Ltd. (https://github.com/WorksApplications/Sudachi)
   - Upstream license: **Apache 2.0**
   - Usage: Tokenization, lemmatization, and POS tagging during training export and runtime inference.

4. **LightGBM**
   - Source: Microsoft Corporation (https://github.com/microsoft/LightGBM)
   - Upstream license: **MIT**
   - Usage: Offline gradient-boosted decision tree training; evaluated at runtime by Jiten's pure-C# tree walker (`Jiten.Parser/NameDiscovery/NameDiscoveryModel.cs`).

## Privacy & Regeneration

- `name_discovery_model.json` contains only numeric decision-tree splits and three 128d projection vectors (no raw text or memorized deck/word strings).
- `franchise_span_df.bin` is intentionally **not checked into git** (it is gitignored). It stores only one-way FNV-1a 64-bit hashes with `(franchiseDf, meanRatePer10k)` counts, is **auto-built in the background on first launch** if missing, and is refreshed nightly by `RebuildFranchiseDfJob` into `StaticFilesPath` (or `Parser:FranchiseDfCachePath`). When absent, the model falls back cleanly to its trained `NaN` DF paths.
- Manual CLI rebuild and parity verification:
  - `Jiten.Cli --build-franchise-df-cache <path>`
  - `Jiten.Cli --export-name-candidates <dir>`
  - `Jiten.Cli --name-discovery-parity <model.json>`
