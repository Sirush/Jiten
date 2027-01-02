using CommandLine;

namespace Jiten.Cli;

public class CliOptions
{
    [Option('v', "verbose", Required = false, HelpText = "Set output to verbose messages.")]
    public bool Verbose { get; set; }

    [Option('i', "import", Required = false, HelpText = "Import the latest JMdict file.")]
    public bool Import { get; set; }

    [Option("xml", Required = false, HelpText = "Path to the JMDict dtd_xml file.")]
    public string? XmlPath { get; set; }

    [Option("dic", Required = false, HelpText = "Path to the JMdict dictionary file.")]
    public string? DictionaryPath { get; set; }

    [Option("namedic", Required = false, HelpText = "Path to the JMNedict dictionary file.")]
    public string? NameDictionaryPath { get; set; }

    [Option("furi", Required = false, HelpText = "Path to the JMDict Furigana dictionary file.")]
    public string? FuriganaPath { get; set; }

    [Option('e', "extract", Required = false, HelpText = "Extract text from a file or a folder and all its subfolders.")]
    public string? ExtractFilePath { get; set; }

    [Option('p', "parse", Required = false, HelpText = "Parse text in directory using metadata.json.")]
    public string? Parse { get; set; }

    [Option('t', "threads", Required = false, HelpText = "Number of threads to use.")]
    public int Threads { get; set; } = 1;

    [Option('s', "script", Required = false, HelpText = "Choose an available extraction script.")]
    public string? Script { get; set; }

    [Option('o', "output", Required = false, HelpText = "Output the operation to a file.")]
    public string? Output { get; set; }

    [Option('x', "extra", Required = false, HelpText = "Extra arguments for some operations.")]
    public string? Extra { get; set; }

    [Option('m', "metadata", Required = false, HelpText = "Download metadata for a folder.")]
    public string? Metadata { get; set; }

    [Option('a', "api", Required = false, HelpText = "API to retrieve metadata from.")]
    public string? Api { get; set; }

    [Option(longName: "deck-type", Required = false, HelpText = "Type of deck for the parser.")]
    public string? DeckType { get; set; }

    [Option(longName: "clean-subtitles", Required = false, HelpText = "Clean subtitles from extra info.")]
    public bool CleanSubtitles { get; set; }

    [Option(longName: "insert", Required = false, HelpText = "Insert the parsed deck.json into the database from a directory.")]
    public string? Insert { get; set; }

    [Option(longName: "update", Required = false,
            HelpText = "Update the parsed deck.json into the database from a directory if it's more recent'.")]
    public bool UpdateDecks { get; set; }

    [Option(longName: "compute-frequencies", Required = false,
            HelpText = "Compute global word frequencies, then compute and persist per-media-type frequencies")]
    public bool ComputeFrequencies { get; set; }

    [Option(longName: "debug-deck", Required = false, HelpText = "Debug a deck by id")]
    public int? DebugDeck { get; set; }

    [Option(longName: "user-dic-mass-add", Required = false,
            HelpText = "Add all JMDict words that are not in the list of word of this file")]
    public string? UserDicMassAdd { get; set; }

    [Option(longName: "apply-migrations", Required = false, HelpText = "Apply migrations to the database")]
    public bool ApplyMigrations { get; set; }

    [Option(longName: "import-pitch-accents", Required = false, HelpText = "Import pitch accents from a yomitan dictinoary directory.")]
    public string? ImportPitchAccents { get; set; }

    [Option("import-vocabulary-origin", Required = false, HelpText = "Path to the VocabularyOrigin CSV file.")]
    public string? ImportVocabularyOrigin { get; set; }

    [Option(longName: "extract-features", Required = false, HelpText = "Extract features from directory for ML.")]
    public string? ExtractFeatures { get; set; }

    [Option(longName: "extract-features-db", Required = false, HelpText = "Extract features from DB for ML.")]
    public string? ExtractFeaturesDb { get; set; }

    [Option(longName: "extract-morphemes", Required = false,
            HelpText = "Extract morphemes from words in the directionary and add them to the database.")]
    public bool ExtractMorphemes { get; set; }

    [Option(longName: "register-admin", Required = false, HelpText = "Register an admin, requires --email --username --password.")]
    public bool RegisterAdmin { get; set; }

    [Option(longName: "email", Required = false, HelpText = "Email for the admin.")]
    public string? Email { get; set; }

    [Option(longName: "username", Required = false, HelpText = "Username for the admin.")]
    public string? Username { get; set; }

    [Option(longName: "password", Required = false, HelpText = "Password for the admin.")]
    public string? Password { get; set; }

    [Option(longName: "compare-jmdict", Required = false, HelpText = "Compare two JMDict XML.")]
    public bool CompareJMDict { get; set; }

    [Option(longName: "prune-sudachi", Required = false, HelpText = "Prune CSV files from sudachi directory")]
    public string? PruneSudachiCsvDirectory { get; set; }

    [Option(longName: "import-word-composition", Required = false, HelpText = "Import word composition from SudachiDict CSVs at the given directory.")]
    public string? ImportWordCompositionDirectory { get; set; }

    [Option(longName: "split-type", Required = false, Default = "CB", HelpText = "SudachiDict split type to ingest (C, B, CB). Default CB.")]
    public string SplitType { get; set; } = "CB";

    [Option(longName: "cleanup-compositions", Required = false, HelpText = "Delete name-parent, particle-component, all-single-char and name-as-stem WordCompositions (idempotent/rerunnable). Combine with --dry-run to preview counts.")]
    public bool CleanupCompositions { get; set; }

    [Option(longName: "align-compositions", Required = false, HelpText = "Re-point kana WordComposition components at the homograph their kanji sibling form uses, and replace name-entry components (idempotent/rerunnable). Combine with --dry-run to preview.")]
    public bool AlignCompositions { get; set; }

    [Option(longName: "backfill-compositions", Required = false, HelpText = "Fill WordCompositions for compounds with no rows via Sudachi Mode A + sense resolver (idempotent/rerunnable). Combine with --dry-run for a sampled coverage report.")]
    public bool BackfillCompositions { get; set; }

    [Option(longName: "convert-series-relations", Required = false, HelpText = "Turn SameSeries (7) / SameSetting (8) relationships into Series membership. Dry run unless --apply is given: prints every group it would create and rolls back.")]
    public bool ConvertSeriesRelations { get; set; }

    [Option(longName: "apply", Required = false, HelpText = "Commit --convert-series-relations instead of rolling it back.")]
    public bool Apply { get; set; }

    [Option(longName: "sync-franchises", Required = false, HelpText = "Recompute every franchise from story links (types 1-6) and series membership: deck assignment, ids and automatic names. Prints the summary.")]
    public bool SyncFranchises { get; set; }

    [Option(longName: "build-derivations", Required = false, HelpText = "Truncate and rebuild jmdict.WordDerivations from the derivation rules and derivation_overrides.json. Runs automatically at the end of --sync-jmdict. Combine with --dry-run to report counts without writing, and --output to dump per-pair outcomes.")]
    public bool BuildDerivations { get; set; }

    [Option(longName: "build-form-redundancies", Required = false, HelpText = "Rebuild jmdict.WordFormRedundancies (intra-word kana-degradation and script-variant edges) from WordForms. Runs automatically at the end of --sync-jmdict.")]
    public bool BuildFormRedundancies { get; set; }

    [Option(longName: "derivation-classify-output", Required = false, HelpText = "With --build-derivations, write the pairs the automatic rule demotes that no override has judged yet (derived rank above the classified slice, or unranked) to this JSON path, as input for the agent classification pass.")]
    public string? DerivationClassifyOutput { get; set; }

    [Option(longName: "sync-jmnedict", Required = false, HelpText = "Sync missing JMNedict entries and update partial entries with missing readings/definitions.")]
    public string? SyncJMNedict { get; set; }

    [Option(longName: "sync-jmdict", Required = false, HelpText = "Sync JMDict metadata on WordForms and Definitions from XML source. Ends with --backfill-compositions (after --sync-jmnedict when both are given) unless --dry-run.")]
    public bool SyncJmDict { get; set; }

    [Option(longName: "migrate-moved-forms", Required = false, HelpText = "Follow JMdict forms that moved to another entry: remove the old entry's lookups for them and copy frequency ranks to the new entry. Runs automatically inside --sync-jmdict; combine with --dry-run and --output to preview.")]
    public bool MigrateMovedForms { get; set; }

    [Option(longName: "skip-kanji-rebuild", Required = false,
            HelpText = "Skip the WordKanji/KanjiReadingWords rebuild that normally closes a JMDict sync.")]
    public bool SkipKanjiRebuild { get; set; }

    [Option(longName: "dry-run", Required = false, HelpText = "Preview sync changes without applying them. Exports a report to --output or jmdict-sync-changes.txt.")]
    public bool DryRun { get; set; }

    [Option(longName: "import-kanjidic", Required = false, HelpText = "Import KANJIDIC2 kanji dictionary from XML file.")]
    public string? ImportKanjidic { get; set; }

    [Option(longName: "apply-kanji-jlpt-levels", Required = false,
            HelpText = "Set every kanji's JLPT level to its modern N5-N1 level from Shared/resources/kanji_scale_groups.tsv. Also runs at the end of --import-kanjidic.")]
    public bool ApplyKanjiJlptLevels { get; set; }

    [Option(longName: "populate-word-kanji", Required = false, HelpText = "Populate WordKanji junction table after kanji import.")]
    public bool PopulateWordKanji { get; set; }

    [Option(longName: "import-kanjivg", Required = false,
            HelpText = "Import kanji stroke order, stroke variants and component trees from a KanjiVG \"all\" release zip.")]
    public string? ImportKanjiVg { get; set; }

    [Option(longName: "generate-anchor-words", Required = false,
            HelpText = "Dev only: rewrite Shared/resources/kanji_anchor_words.csv from a global frequency list CSV (Word, Form, Rank), keeping rows marked curated or reviewed, then load it.")]
    public string? GenerateAnchorWords { get; set; }

    [Option(longName: "anchor-word-candidates", Required = false,
            HelpText = "With --generate-anchor-words: also write each kanji's leading candidate words to this JSON file, for review.")]
    public string? AnchorWordCandidates { get; set; }

    [Option(longName: "import-anchor-words", Required = false,
            HelpText = "Load kanji_anchor_words.csv into the database. Also runs at the end of --import-kanjivg.")]
    public bool ImportAnchorWords { get; set; }

    [Option(longName: "export-kanji-strokes", Required = false,
            HelpText = "Write kanji stroke paths, stroke types and variants to a JSON file. Limit it with --kanji-characters.")]
    public string? ExportKanjiStrokes { get; set; }

    [Option(longName: "kanji-characters", Required = false, HelpText = "Kanji to include in --export-kanji-strokes (default: all).")]
    public string? KanjiCharacters { get; set; }

    [Option(longName: "compute-kanji-readings", Required = false, HelpText = "Pre-compute kanji reading associations for the kanji grid.")]
    public bool ComputeKanjiReadings { get; set; }

    [Option(longName: "parse-test", Required = false, HelpText = "Parse text with verbose diagnostic output. Use @filepath to read from file.")]
    public string? ParseTest { get; set; }

    [Option(longName: "parse-batch", Required = false, HelpText = "Parse each line of a file as its own sentence and print one compact line per sentence: surface[WordId/ReadingIndex form]. Use with --parse-test-output to write to a file.")]
    public string? ParseBatch { get; set; }

    [Option(longName: "parse-deck-test", Required = false, HelpText = "Parse text in deck mode (ParseTextToDeck). Use @filepath to read from file. Combine with --watch-word to focus output.")]
    public string? ParseDeckTest { get; set; }

    [Option(longName: "watch-word", Required = false, HelpText = "Surface text to focus on during --parse-deck-test (e.g. さっき). Shows deck result + standalone sentence diagnostics.")]
    public string? WatchWord { get; set; }

    [Option(longName: "parse-test-names", Required = false, Separator = ',', HelpText = "Comma-separated person names to inject as user dictionary entries during parse-test (e.g. アーリャ,菰田重徳).")]
    public IEnumerable<string>? ParseTestNames { get; set; }

    [Option(longName: "parse-test-output", Required = false, HelpText = "Output file path for parse-test diagnostics. Defaults to stdout.")]
    public string? ParseTestOutput { get; set; }

    [Option(longName: "tatoeba-benchmark", Required = false, HelpText = "Score the parser against Tatoeba's JMdict-linked sentence index. Takes the folder holding jpn_indices.csv and jpn_sentences.tsv; prints agreement rates and writes every disagreement to --parse-test-output.")]
    public string? TatoebaBenchmark { get; set; }

    [Option(longName: "tatoeba-limit", Required = false, Default = 0, HelpText = "Only score the first N indexed sentences of --tatoeba-benchmark (0 = all).")]
    public int TatoebaLimit { get; set; }

    [Option(longName: "mine-margins", Required = false, HelpText = "Mine low-margin (uncertain segmentation) spans from a text file (or literal text). Uses Sudachi lattice margins; no DB needed. Files are streamed (multi-GB ok) with progress reports and incremental snapshots to --parse-test-output (default: <input>.margins.json).")]
    public string? MineMargins { get; set; }

    [Option(longName: "margin-threshold", Required = false, Default = 5000, HelpText = "Margin upper bound for --mine-margins; tokens below this are reported (lattice cost units).")]
    public int MarginThreshold { get; set; }

    [Option(longName: "margin-min", Required = false, Default = 0, HelpText = "Margin lower bound for --mine-margins; use 1 to exclude exact ties (compound-vs-parts).")]
    public int MarginMin { get; set; }

    [Option(longName: "margin-limit", Required = false, Default = 200, HelpText = "Maximum number of findings reported by --mine-margins.")]
    public int MarginLimit { get; set; }

    [Option(longName: "audit-user-dic", Required = false,
            HelpText = "Find user dictionary entries that capture across word boundaries by diffing tokenization with/without the user dic over a text file (or literal text). Streamed; findings to --parse-test-output (default: <input>.userdic-audit.json). Reuses --margin-limit for the report size.")]
    public string? AuditUserDic { get; set; }

    [Option(longName: "user-dic-xml", Required = false, HelpText = "Path to user_dic.xml for --audit-user-dic (default: resources/user_dic.xml next to the binary).")]
    public string? UserDicXmlPath { get; set; }

    [Option(longName: "run-parser-tests", Required = false, HelpText = "Run all parser tests with diagnostics and fix suggestions.")]
    public bool RunParserTests { get; set; }

    [Option(longName: "run-form-tests", Required = false, HelpText = "Run form selection tests (WordId/ReadingIndex correctness from FormSelectionTests).")]
    public bool RunFormTests { get; set; }

    [Option(longName: "search-word", Required = false, HelpText = "Search for a word in JMDict by reading or WordId.")]
    public string? SearchWord { get; set; }

    [Option(longName: "search-lookup", Required = false, HelpText = "Search the lookups table for a text and show all matching WordIds.")]
    public string? SearchLookup { get; set; }

    [Option(longName: "resolve-reading", Required = false,
            HelpText = "Resolve comma-separated word[reading] pairs the way an Anki import does, e.g. \"性質[たち]\".")]
    public string? ResolveReading { get; set; }

    [Option(longName: "romanize-test", Required = false, HelpText = "Romanise a title the way the add-media form's auto-romanise button does.")]
    public string? RomanizeTest { get; set; }

    [Option(longName: "deconjugate-test", Required = false, HelpText = "Show all deconjugation results for a word.")]
    public string? DeconjugateTest { get; set; }

    [Option(longName: "flush-redis", Required = false, HelpText = "Purge the dictionary and parser caches from Redis; other keys are kept.")]
    public bool FlushRedis { get; set; }

    [Option(longName: "warm-jmdict-cache", Required = false, HelpText = "Run the JMDict Redis prefill to completion (the API does this in the background; the CLI exits too early for it to finish on its own).")]
    public bool WarmJmDictCache { get; set; }

    [Option(longName: "warmup-tts", Required = false, HelpText = "Pre-generate and CDN-cache word TTS audio for the top N most frequent words across all voices (round-robin).")]
    public int WarmupTts { get; set; }

    [Option(longName: "warmup-tts-api-url", Required = false, HelpText = "Base API URL for TTS warmup (default: https://localhost:7299).")]
    public string? WarmupTtsApiUrl { get; set; }

    [Option(longName: "warmup-tts-concurrency", Required = false, HelpText = "Number of concurrent TTS warmup requests (default: 4).")]
    public int WarmupTtsConcurrency { get; set; }

    [Option(longName: "warmup-tts-voices", Required = false, HelpText = "Comma-separated voice keys to warm (default: all voices).")]
    public string? WarmupTtsVoices { get; set; }

    [Option(longName: "create-wordset-from-pos", Required = false, HelpText = "Create a WordSet from words with specific Part of Speech.")]
    public bool CreateWordSetFromPos { get; set; }

    [Option(longName: "create-wordset-from-csv", Required = false, HelpText = "Create a WordSet from a CSV file containing WordId,ReadingIndex pairs.")]
    public bool CreateWordSetFromCsv { get; set; }

    [Option(longName: "set-slug", Required = false, HelpText = "URL-friendly identifier for the WordSet.")]
    public string? SetSlug { get; set; }

    [Option(longName: "set-name", Required = false, HelpText = "Display name for the WordSet.")]
    public string? SetName { get; set; }

    [Option(longName: "set-description", Required = false, HelpText = "Description for the WordSet.")]
    public string? SetDescription { get; set; }

    [Option(longName: "pos", Required = false, HelpText = "Part of Speech to filter words by (e.g., 'name', 'place', 'proper noun').")]
    public string? Pos { get; set; }

    [Option(longName: "csv-file", Required = false, HelpText = "Path to CSV file containing WordId,ReadingIndex pairs.")]
    public string? CsvFile { get; set; }

    [Option(longName: "sync-kana", Required = false, Default = true, HelpText = "Sync kana readings when adding kanji readings to WordSet (default: true).")]
    public bool SyncKana { get; set; }

    [Option(longName: "import-deck-difficulty", Required = false, HelpText = "Import precomputed deck difficulty from a directory of JSON files named [DeckId].json.")]
    public string? ImportDeckDifficulty { get; set; }

    [Option(longName: "export-ml-tags", Required = false, HelpText = "Export genre/tag labels and raw text for ML training to the specified output directory.")]
    public string? ExportMlTags { get; set; }

    [Option(longName: "dict-diff", Required = false, HelpText = "Dictionary update harness: snapshot the parse of --dict-diff-decks, run the JMnedict + JMdict sync (needs --xml, --dic, --furi, --sync-jmnedict), snapshot again and write report.html into this directory.")]
    public string? DictDiff { get; set; }

    [Option(longName: "dict-diff-decks", Required = false, HelpText = "Comma-separated deck ids forming the dict-diff corpus (parent decks expand to their children).")]
    public string? DictDiffDecks { get; set; }

    [Option(longName: "dict-diff-snapshot", Required = false, HelpText = "Parse --dict-diff-decks and write a dict-diff snapshot (parse output + dictionary forms) to this JSON path. Runs after --flush-redis and --warm-jmdict-cache when combined.")]
    public string? DictDiffSnapshot { get; set; }

    [Option(longName: "dict-diff-report", Required = false, HelpText = "Write the dict-diff HTML report to this path from --dict-diff-before and --dict-diff-after snapshots.")]
    public string? DictDiffReport { get; set; }

    [Option(longName: "dict-diff-before", Required = false, HelpText = "Snapshot taken before the dictionary sync (for --dict-diff-report).")]
    public string? DictDiffBefore { get; set; }

    [Option(longName: "dict-diff-after", Required = false, HelpText = "Snapshot taken after the dictionary sync (for --dict-diff-report).")]
    public string? DictDiffAfter { get; set; }

    [Option(longName: "benchmark", Required = false, HelpText = "Run benchmark on txt files in a directory.")]
    public string? Benchmark { get; set; }

    [Option(longName: "benchmark-warmup", Required = false, Default = true, HelpText = "Run a warmup parse before benchmarking (default: true).")]
    public bool BenchmarkWarmup { get; set; }

    [Option(longName: "benchmark-dump", Required = false, HelpText = "Write a full per-file deck signature (stats, every DeckWord, example sentences) to this path for byte-identity diffing between benchmark runs.")]
    public string? BenchmarkDump { get; set; }

    [Option(longName: "benchmark-passes", Required = false, Default = 1, HelpText = "Parse the corpus this many times in one process and report the last pass; passes after the first show the warm in-process state a long-lived parse job runs in.")]
    public int BenchmarkPasses { get; set; }

    [Option(longName: "benchmark-sections", Required = false, HelpText = "Enable the fine-grained section timers (adjacent scoring phases, deconjugator BFS time). They cost a few percent themselves.")]
    public bool BenchmarkSections { get; set; }

    [Option(longName: "smart-deck-bench", Required = false, HelpText = "Time every stage of a Smart Deck rebuild and read at the plan caps against the local database.")]
    public bool SmartDeckBench { get; set; }

    [Option(longName: "smart-deck-bench-random", Required = false, HelpText = "Sample the benchmark titles at random instead of taking the largest decks.")]
    public bool SmartDeckBenchRandom { get; set; }

    [Option(longName: "smart-deck-bench-user", Required = false, HelpText = "User id whose cards and word sets act as exclusions for --smart-deck-bench (default: the user with the most cards).")]
    public string? SmartDeckBenchUser { get; set; }

    [Option(longName: "fsrs-eval", Required = false, HelpText = "Evaluate FSRS models on held-out reviews from a directory.")]
    public string? FsrsEval { get; set; }

    [Option(longName: "fsrs-eval-output", Required = false, HelpText = "JSON path for --fsrs-eval results (default: <dir>/fsrs_eval_<timestamp>.json).")]
    public string? FsrsEvalOutput { get; set; }

    [Option(longName: "fsrs-eval-max-users", Required = false, HelpText = "With --fsrs-eval: only evaluate the first N users.")]
    public int? FsrsEvalMaxUsers { get; set; }

    [Option(longName: "fsrs-eval-predictions", Required = false, HelpText = "With --fsrs-eval: directory to write every held-out prediction per model (<model>.bin: f32 p, u8 y, f32 elapsed days).")]
    public string? FsrsEvalPredictions { get; set; }

    [Option(longName: "fsrs-eval-train-fraction", Required = false, HelpText = "With --fsrs-eval: share of each user's reviews, oldest first, used for training (default 0.8).")]
    public double? FsrsEvalTrainFraction { get; set; }

    [Option(longName: "fsrs-eval-interval-retention", Required = false, HelpText = "With --fsrs-eval-predictions: also write <model>.intervals.bin (f32 days until recall falls to this retention, taken after each held-out review) for the FSRS-7 models.")]
    public double? FsrsEvalIntervalRetention { get; set; }

    [Option(longName: "scan-confidence", Required = false, HelpText = "Scan a corpus file for low-confidence token resolutions. Requires --input.")]
    public bool ScanConfidence { get; set; }

    [Option(longName: "audit-conjugations", Required = false,
            HelpText = "Scan a corpus file for merged/conjugated tokens whose Conjugations chain is empty (S-G invariant). Requires --input.")]
    public bool AuditConjugations { get; set; }

    [Option(longName: "snapshot-tokens", Required = false,
            HelpText = "Dump every token's (WordId,ReadingIndex,Conjugations) for a corpus to --parse-test-output, for before/after refactor diffing. Requires --input.")]
    public bool SnapshotTokens { get; set; }

    [Option(longName: "dump-tokens", Required = false,
            HelpText = "Parse every line of the .txt files in a folder and write one line per input line to --parse-test-output: wordId:readingIndex:surface per token, tab-separated, with a '## file' header per file. A folder of subfolders parses each subfolder as one deck instead, one line per file; a file named 'mediatype' in it (e.g. Anime) sets the deck's media type, and for subtitle types the assembled text goes to a .speech folder beside the output. A .choices file beside it holds the rule or stage behind each token. For mining collocations and corpus diffs.")]
    public string? DumpTokens { get; set; }

    [Option(longName: "token-diff", Required = false,
            HelpText = "Compare two --dump-tokens files given as before.tsv,after.tsv and group the changes by the rule or stage behind them. Use with --parse-test-output.")]
    public string? TokenDiff { get; set; }

    [Option(longName: "concurrency-smoke", Required = false,
            HelpText = "Parse all .txt files in the given directory and dump per-file (WordId:ReadingIndex:Text) signatures to --parse-test-output. Parses in parallel by default (concurrent cross-document stress on the shared JmDict cache); add --smoke-sequential for a single-threaded pass. Run twice cold (flush Redis between, fresh process each) and diff the outputs to prove parallel==sequential.")]
    public string? ConcurrencySmoke { get; set; }

    [Option(longName: "smoke-sequential", Required = false, HelpText = "Make --concurrency-smoke parse single-threaded instead of in parallel.")]
    public bool SmokeSequential { get; set; }

    [Option(longName: "measure-hints", Required = false,
            HelpText = "For each .epub in the given directory, extract ruby-annotated text and measure the furigana-hint cost (FindMatchingHint) as the wall-clock delta between parsing with hints vs the hint-stripped clean text. Reports tokens, hint count, and per-file delta.")]
    public string? MeasureHints { get; set; }

    [Option(longName: "input", Required = false, HelpText = "Input corpus file path (used with --scan-confidence).")]
    public string? Input { get; set; }

    [Option(longName: "threshold", Required = false, Default = 15, HelpText = "Confidence margin threshold for --scan-confidence (default: 15).")]
    public int Threshold { get; set; } = 15;

    [Option(longName: "cleanup-ghost-cards", Required = false, HelpText = "Delete kana-form ghost cards created by kana sync that have 0 review logs.")]
    public bool CleanupGhostCards { get; set; }

    [Option(longName: "cleanup-new-cards", Required = false, HelpText = "Delete legacy FsrsCards with State=New (pre-created cards that were never reviewed).")]
    public bool CleanupNewCards { get; set; }

    [Option(longName: "extract-ruby", Required = false, HelpText = "Extract ruby/furigana from EPUBs in comma-separated directories. Produces coverage report. Use with -t for threads, -o for detailed output.")]
    public string? ExtractRuby { get; set; }

    [Option(longName: "align-ruby", Required = false, HelpText = "Align ruby JSONL sentences to parser tokens and build n-gram reading prior tables. Use with -t for threads, -o for output path.")]
    public string? AlignRuby { get; set; }

    [Option(longName: "check-ruby-readings", Required = false, HelpText = "Compare Sudachi readings against ruby annotations to measure how often Sudachi already gets the reading right. Takes a JSONL path.")]
    public string? CheckRubyReadings { get; set; }

    [Option(longName: "ruby-changed-winners", Required = false, HelpText = "Run full parser on held-out ruby JSONL and report cases where ruby priors change the form selection winner. Use -o for JSONL output.")]
    public string? RubyChangedWinners { get; set; }

    [Option(longName: "ruby-reprune", Required = false, HelpText = "Re-prune an existing ruby_reading_priors.msgpack artifact with tighter thresholds. Shows size at various thresholds. Use -o to write the pruned output.")]
    public string? RubyReprune { get; set; }

    [Option(longName: "export-wsd-tokens", Required = false, HelpText = "Tokenize a JSONL file (with 's' text field) via MorphologicalAnalyser for offline WSD experiments. Use -o for output, -t for threads, and --wsd-full-parse to also include full Parser.ParseText baseline picks.")]
    public string? ExportWsdTokens { get; set; }

    [Option(longName: "wsd-full-parse", Required = false, HelpText = "With --export-wsd-tokens, also run full Parser.ParseText on each sentence to record current parser baseline WordId/ReadingIndex.")]
    public bool WsdFullParse { get; set; }

    [Option(longName: "backfill-speech-stats", Required = false, HelpText = "Backfill speech stats from subtitle files in a directory. Each subdirectory must have metadata.json. Requires --deck-type.")]
    public string? BackfillSpeechStats { get; set; }

    [Option(longName: "backfill-speech-stats-jimaku", Required = false, HelpText = "Backfill speech stats from Jimaku API. Requires --deck-type.")]
    public bool BackfillSpeechStatsJimaku { get; set; }

    [Option(longName: "backfill-vndb-anime-relations", Required = false, HelpText = "Create VN -> anime Adaptation relationships from Shared/resources/vndb_anime_mal.json, matching anime decks by MAL id. Regenerate the map with scripts/build_vndb_anime_mal.py.")]
    public bool BackfillVndbAnimeRelations { get; set; }

    [Option(longName: "resume", Required = false, HelpText = "Skip items that already have results (e.g. decks with speech stats already computed).")]
    public bool Resume { get; set; }

    [Option(longName: "compute-vectors", Required = false, HelpText = "Compute dense FastText deck vectors and store them in Postgres. Needs --ft-model or FastTextModelPath config.")]
    public bool ComputeVectors { get; set; }

    [Option(longName: "similar-to", Required = false, HelpText = "Debug: print the most similar decks to the given deck id (loads embeddings from Postgres).")]
    public int? SimilarTo { get; set; }

    [Option(longName: "similar-limit", Required = false, Default = 20, HelpText = "Number of results for --similar-to (default: 20).")]
    public int SimilarLimit { get; set; }

    [Option(longName: "embed-descriptions", Required = false, HelpText = "Embed parent deck descriptions for natural-language search (incremental; add --force to redo all). Needs DescriptionEmbeddingModelDir in config.")]
    public bool EmbedDescriptions { get; set; }

    [Option(longName: "describe-search", Required = false, HelpText = "Debug: rank decks against a free-text description query.")]
    public string? DescribeSearch { get; set; }

    [Option(longName: "force", Required = false, HelpText = "With --embed-descriptions: re-embed every description regardless of stored hashes.")]
    public bool Force { get; set; }

    [Option(longName: "ft-model", Required = false, HelpText = "Path to the fastText .bin model (e.g. cc.ja.300.bin) for building deck vectors. Falls back to FastTextModelPath in config.")]
    public string? FtModel { get; set; }

    [Option(longName: "explain", Required = false, HelpText = "With --similar-to: also print shared-vocabulary overlap per match (diagnostic for spurious similarity).")]
    public bool Explain { get; set; }

    [Option(longName: "overlap-floor", Required = false, HelpText = "Override the gated overlap floor for --explain probing (e.g. 0.05).")]
    public float? OverlapFloor { get; set; }

    [Option(longName: "min-shared", Required = false, HelpText = "Override the gated minimum shared-distinctive-word count for --explain probing.")]
    public int? MinShared { get; set; }

    [Option(longName: "webnovel-test", Required = false,
            HelpText = "Dry run a webnovel URL or ncode: metadata, table of contents, first episode and the subdeck split. Writes nothing.")]
    public string? WebNovelTest { get; set; }

    [Option(longName: "chunk-chars", Required = false,
            HelpText = "Subdeck character budget for --webnovel-test (default: 150000).")]
    public int? ChunkChars { get; set; }

    [Option(longName: "yt-test", Required = false,
            HelpText = "Dry run a YouTube channel or playlist URL: list videos, fetch metadata and manual ja subs, report each verdict. Writes only to the staging directory.")]
    public string? YtTest { get; set; }

    [Option(longName: "yt-import", Required = false,
            HelpText = "Import a YouTube channel or playlist as a parent deck with one subdeck per accepted video, and write the source ledger.")]
    public string? YtImport { get; set; }

    [Option(longName: "yt-register", Required = false,
            HelpText = "Complete a dashboard YouTube registration (id shown on the add page): lists the channel with this machine's yt-dlp, sends it to the API, then drains it.")]
    public int? YtRegister { get; set; }

    [Option(longName: "yt-bootstrap", Required = false,
            HelpText = "Re-list a tracked YouTube source (parent deck id) or 'all' with this machine's yt-dlp, add unseen videos as pending on the API, then drain them.")]
    public string? YtBootstrap { get; set; }

    [Option(longName: "yt-drain", Required = false,
            HelpText = "Fetch pending videos for a tracked YouTube source (parent deck id) or 'all' from this machine's connection. Parsing happens server-side.")]
    public string? YtDrain { get; set; }

    [Option(longName: "yt-max", Required = false, HelpText = "With --yt-test/--yt-import: only consider the first N listed videos (newest first for channels).")]
    public int? YtMax { get; set; }

    [Option(longName: "yt-include", Required = false, HelpText = "With --yt-test/--yt-import: regex a video title must match to be ingested.")]
    public string? YtInclude { get; set; }

    [Option(longName: "yt-exclude", Required = false, HelpText = "With --yt-test/--yt-import: regex; matching video titles are skipped.")]
    public string? YtExclude { get; set; }

    [Option(longName: "yt-min-minutes", Required = false, HelpText = "With --yt-test/--yt-import: skip videos shorter than this many minutes.")]
    public double? YtMinMinutes { get; set; }

    [Option(longName: "yt-max-minutes", Required = false, HelpText = "With --yt-test/--yt-import: skip videos longer than this many minutes.")]
    public double? YtMaxMinutes { get; set; }

    [Option(longName: "yt-min-chars", Required = false, HelpText = "With --yt-test/--yt-import: subtitle character floor per video (default 300).")]
    public int? YtMinChars { get; set; }

    [Option(longName: "yt-staging", Required = false, HelpText = "Directory for fetched subtitles and metadata (default: <StaticFilesPath>/tmp/youtube).")]
    public string? YtStaging { get; set; }

    [Option(longName: "export-speech-boundaries", Required = false, HelpText = "Write a TSV of labelled line breaks from archived subtitle files, for training the speech sentence-boundary model. Needs --speech-boundary-roots.")]
    public string? ExportSpeechBoundaries { get; set; }

    [Option(longName: "speech-boundary-roots", Required = false, Separator = ',', HelpText = "With --export-speech-boundaries: comma-separated archive roots whose subfolders each hold one title's subtitle files.")]
    public IEnumerable<string>? SpeechBoundaryRoots { get; set; }

    [Option(longName: "speech-boundary-files-per-folder", Required = false, Default = 2, HelpText = "With --export-speech-boundaries: subtitle files sampled from each title folder.")]
    public int SpeechBoundaryFilesPerFolder { get; set; }

    [Option(longName: "speech-boundary-parity", Required = false, HelpText = "Score the <model>.parity.tsv rows written by scripts/speech_boundaries/train.py with the C# tree walker, and report the largest difference from LightGBM's own probabilities and the time per decision.")]
    public string? SpeechBoundaryParity { get; set; }

    [Option(longName: "export-name-candidates", Required = false, HelpText = "Export Sudachi-tokenized document-level name candidate features + 128d WSD context vectors to the given output directory.")]
    public string? ExportNameCandidates { get; set; }

    [Option(longName: "name-candidates-decks", Required = false, Default = 1200, HelpText = "With --export-name-candidates: number of unique-franchise decks to sample across media types.")]
    public int NameCandidatesDecks { get; set; }

    [Option(longName: "name-candidates-phonotactics", Required = false, HelpText = "With --export-name-candidates: path to phonotactics_ngram.json.")]
    public string? NameCandidatesPhonotactics { get; set; }

    [Option(longName: "name-candidates-curated", Required = false, HelpText = "With --export-name-candidates: optional prod DeckDictionaryEntries CSV (DeckId,Surface) for extra curated gold positives.")]
    public string? NameCandidatesCurated { get; set; }

    [Option(longName: "name-candidates-franchises", Required = false, HelpText = "With --export-name-candidates: optional prod FranchiseMembers CSV (FranchiseId,DeckId) for Tier-1 franchise clustering.")]
    public string? NameCandidatesFranchises { get; set; }

    [Option(longName: "name-discovery-parity", Required = false, HelpText = "Score <model>.parity.tsv with C# NameDiscoveryModel and verify <1e-6 parity against Python LightGBM.")]
    public string? NameDiscoveryParity { get; set; }

    [Option(longName: "build-franchise-df-cache", Required = false, HelpText = "Rebuild franchise_span_df.bin from live DB DeckRawTexts + 3-tier franchise clustering and save to the given path.")]
    public string? BuildFranchiseDfCache { get; set; }

    [Option(longName: "speech-preview", Required = false, HelpText = "Compare today's sentence cuts with model-based cuts for a subtitle file (prints the sentences) or a folder (prints totals over up to 300 files). Needs --speech-boundary-model.")]
    public string? SpeechPreview { get; set; }

    [Option(longName: "speech-boundary-model", Required = false, HelpText = "With --speech-preview: path to the model.json written by scripts/speech_boundaries/train.py.")]
    public string? SpeechBoundaryModel { get; set; }

    [Option(longName: "youtube-speech-preview", Required = false, HelpText = "YouTube sentence boundaries: 'all' prints per-channel counts of videos with trusted punctuation and their usable sentences; a video deck id runs the full parser on it and prints its example sentences. Read-only.")]
    public string? YouTubeSpeechPreview { get; set; }

    [Option(longName: "export-youtube-speech-boundaries", Required = false, HelpText = "Write a TSV of line breaks from YouTube videos with trusted punctuation, punctuation stripped and labelled by it, in the --export-speech-boundaries format. Read-only.")]
    public string? ExportYouTubeSpeechBoundaries { get; set; }

    [Option(longName: "youtube-videos-csv", Required = false, HelpText = "With --export-youtube-speech-boundaries or --youtube-speech-preview all: read videos from a CSV (deck_id, channel_b64, raw_b64) exported from another database instead of the configured one.")]
    public string? YouTubeVideosCsv { get; set; }

    [Option(longName: "words-for-coverage", Required = false, HelpText = "Print, per media type, the frequency rank a typical title needs known for 85-99% coverage. Read-only.")]
    public bool WordsForCoverage { get; set; }

    [Option(longName: "words-for-coverage-sample", Required = false, Default = 1, HelpText = "With --words-for-coverage: only use titles whose DeckId is divisible by this (1 = every title).")]
    public int WordsForCoverageSample { get; set; }
}
