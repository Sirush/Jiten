# WSD Model Sources & License (`wsd_model.bin`)

`Shared/resources/wsd_model.bin` is a unified `M1+DirectDense` (128d) Word Sense Disambiguation model
covering kanji homograph reading disambiguation, kana homophone disambiguation, and long-tail
multi-reading kanji base priors.

**License:** **CC BY-SA 4.0** (https://creativecommons.org/licenses/by-sa/4.0/)

## Upstream Attributions

1. **Meta fastText Japanese Word Vectors (`cc.ja.300.bin`)**
   - Source: https://fasttext.cc/docs/en/crawl-vectors.html (Grave et al., 2018, *Learning Word Vectors for 157 Languages*, LREC)
   - Upstream license: **CC BY-SA 3.0**, https://creativecommons.org/licenses/by-sa/3.0/ (derived from Common Crawl and Wikipedia)
   - Usage: PCA-compressed 128d `float16` lemma embeddings for the top 100,000 Japanese lemmas.

2. **JMdict / EDRDG**
   - Source: Electronic Dictionary Research and Development Group (https://www.edrdg.org/)
   - Upstream license: **CC BY-SA 4.0**
   - Usage: Valid reading inventories, headword groupings, and `uk` (usually kana) / name POS filters used during training.

3. **Sudachi / SudachiDict**
   - Source: Works Applications Co., Ltd. (https://github.com/WorksApplications/Sudachi)
   - Upstream license: **Apache 2.0**
   - Usage: Tokenization, lemmatization, and POS tagging during feature extraction.

## Regeneration

Generated offline via:
- `scripts/wsd/build_prod_dataset.py`
- `Jiten.Cli --export-wsd-tokens`
- `scripts/wsd/train_prod_model.py` (embeddings, kanji models, base priors)
- `scripts/wsd/train_kanji_models.py` (replaces the kanji models of 前, 事, 認める, 止める and 見)
- `scripts/wsd/train_kana_models.py` (kana models; also runs alone on an existing model file)
