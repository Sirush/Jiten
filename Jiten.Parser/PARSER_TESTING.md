# Parser Pipeline and Testing

Reference for parser work. The `/fix-misparses`, `/add-user-dictionary` and `/scan-segmentation` commands build on it.

## Japanese Text Processing Pipeline

1. **Morphological Analysis** (`Jiten.Parser/MorphologicalAnalyser.cs`): Sudachi tokenises text → WordInfo objects (Text, DictionaryForm, PartOfSpeech, NormalizedForm)
2. **Deconjugation** (`Jiten.Parser/Deconjugator.cs`): Applies rules from `deconjugator.json` → possible base forms with conjugation history
3. **JMDict Lookup** (`Jiten.Parser/Parser.cs`): Queries Lookups table → matches by POS compatibility → priority scoring for ambiguous matches
4. **Result** (`Jiten.Core/Data/DeckWord.cs`): WordId, ReadingIndex, OriginalText, Conjugations, Occurrences

**Caching**: Redis-backed word cache by (Text, POS, DictionaryForm) tuples. JMDict cache populated in 10K batches. Failures of the resolved-word cache are non-fatal; a dictionary load that still fails after 3 attempts throws `DictionaryLoadException` and fails the parse. **You MUST flush Redis after parser changes** (`dotnet run --project Jiten.Cli -- --flush-redis`).

## Editing Tokens

Stages change tokens through the methods in `Jiten.Parser/Data/WordInfo.Edits.cs`, not with `new WordInfo { ... }`:

| Method | Use |
|---|---|
| `Recut` | Copy with a new surface that is its own lemma unless one is given; inherits flags, sections, offsets and pin |
| `WithSurface` | Copy with a new surface that keeps the lemma (a longer or shorter inflection) |
| `Fresh` | New token that inherits nothing |
| `SetText` | Change only the surface, in place |
| `Absorb` | Extend a token in place over the next one |
| `At(n)`, `FromEnd(n)` | Source offsets inside a token, -1 when it has none |
| `PinTo` | Fix the word choice, replacing any earlier pin whole; `PinTo(null)` removes it |
| `ConstrainTo` | Limit scoring to a set of words |

`PinGuards.Compounds` stops compounds from absorbing the token, `PinGuards.MisparseGates` stops the gates from overruling it. `WordPin.Source` names the stage or rewrite rule that made the choice.

The first five also record the calling stage as `ShapedBy` when the surface changes, and `PinTo`/`ConstrainTo` record it as the pin's source. A helper shared by several stages must take `source` and pass it on, or its own name shows up in the diagnostics. Never assign `Text` directly in a stage: use `SetText`.

`Recut` inherits the pin: chain `PinTo(null)` when the new surface is a different word.

## Autonomous Parser Testing

**Test commands:**
```bash
dotnet run --project Jiten.Cli -- --parse-test "飲んだから"                    # Single input diagnostics
dotnet run --project Jiten.Cli -- --parse-test "食べている" --parse-test-output diag.json
dotnet run --project Jiten.Cli -- --run-parser-tests                          # Batch segmentation tests
dotnet run --project Jiten.Cli -- --run-parser-tests --parse-test-output failures.json
dotnet run --project Jiten.Cli -- --run-form-tests                           # WordId/ReadingIndex correctness tests
dotnet run --project Jiten.Cli -- --run-form-tests --parse-test-output failures.json
dotnet run --project Jiten.Cli -- --deconjugate-test "飲んだ"                   # Show all deconjugation forms
dotnet run --project Jiten.Cli -- --deconjugate-test "食べさせられた" --parse-test-output deconj.json
```

**Database search (for diagnostics):**
```bash
dotnet run --project Jiten.Cli -- --search-word 2084700        # By WordId
dotnet run --project Jiten.Cli -- --search-word "そうする"      # By reading
dotnet run --project Jiten.Cli -- --search-lookup "そうする"    # Lookups table
```

**Diagnostic JSON output contains**: `sudachi.tokens` (raw Sudachi analysis), `sudachi.rawOutput`, `tokenStages` (processing stages with modifications), `results` (final parsed tokens), `formScoring` (per-token scoring breakdowns showing all evaluated (word, form) candidates with component scores: WordScore, FormPriorityScore, FormFlagScore, SurfaceMatchScore, ScriptScore).

**What chose a word:** each entry of `Tokens` has `ChosenBy` and `ShapedBy`. `ShapedBy` is the last stage or rewrite rule to set the surface, null when Sudachi's segmentation stands. `ChosenBy` is one of:

| Label | Meaning |
|---|---|
| `scored` | First-pass form scoring. `Refinements` in `formScoring` lists the steps that overruled the top score |
| `pin:<stage or rule>` | Fixed before scoring |
| `candidates:<stage>` | Scored among the words that stage allowed (resegmentation) |
| `context:<rules>` | Neighbouring words changed the first pick: bonuses only the winner got, penalties only the loser got. `rescored` = no single rule explains it |
| `discovered-name`, `deck-name` | Name discovery, or the deck's own dictionary |

`--parse-batch` prints the same labels after `<-`, leaving out plain `scored`.

**Corpus diff, grouped by cause:**
```bash
dotnet run --project Jiten.Cli -- --dump-tokens <folder> --parse-test-output before.tsv   # writes before.tsv.choices too
dotnet run --project Jiten.Cli -- --token-diff before.tsv,after.tsv --parse-test-output diff.txt
```
Flush Redis between the two dumps. `+label` means the rule now applies, `-label` that it stopped. The dictionary diff report has the same grouping under "Remaps by rule".

**Failure types:**
1. **OverSegmentation** - Tokens split that should be combined → check `sudachi.tokens` and `tokenStages` → fix: add to `SpecialCases2`/`SpecialCases3`
2. **UnderSegmentation** - Tokens merged that should be separate → check for `"type": "merge"` in modifications → fix: add exclusion in Combine* method or `PreprocessText()`
3. **TokenMismatch** - Content differs → usually POS misclassification or wrong dictionary form

**Key files for parser fixes:**

- `MorphologicalAnalyser` is a partial class: `SpecialCases2`/`SpecialCases3` (hardcoded token combinations) in `Jiten.Parser/Helpers/MorphologicalAnalyser.RuleData.cs`, `Combine*` methods (merging logic) in `Stages/MorphologicalAnalyser.CombineStages.cs`, `RepairNTokenisation()` (ん-form fixes) in `Stages/MorphologicalAnalyser.RepairStages.cs`, `PreprocessText()` (forced splits) in `Helpers/MorphologicalAnalyser.TextProcessing.cs`. `MisparsesRemove` (tokens to filter) is in `Jiten.Parser/Parsing/Parser.MisparseFilter.cs`
- `Parser` is a partial class too. `Jiten.Parser/Parser.cs` holds the public entry points, start-up and shared state; `Jiten.Parser/Parsing/Parser.*.cs` holds the rest, in pipeline order: `Preprocessing` (stage list, token splits and clean-up), `LongVowels`, `Compounds`, `Expressions`, `Names`, `WordResolution` (first pass, cache, noun against verb), `Deconjugation`, `AdjacentScoring` (second pass), `MisparseFilter`. `Lookups` and `DirectLookup` are shared dictionary queries. A static field whose initialiser reads another static field must be in the same file, after it: order across files is not defined.
- `Jiten.Parser/Stages/MorphologicalAnalyser.RewriteRules.cs`: declarative token-rewrite table + engine. **A new single-surface lexical fix (pin a WordId, or split/merge a specific surface into fixed tokens) should be a `RewriteRule` row here, not a hand-rolled `if`-block.** The engine owns offsets, readings-from-templates, cloning, and pin/conjugation recovery. Phases, in pipeline order: `Early` (before `ProcessSpecialCases`), `Late` (mora-theft position), `Cleanup`, `Context` (right after `Cleanup`, so neighbour conditions see what it retagged, and before `ApplyContextPins`), `Reading` (before `FixReadingAmbiguity`). One rule fires per token and phase, first match in table order, and its output is not matched again in that phase. A rule pin is soft by default (lookup-time compound matching may absorb the token into a longer attested span); set `HardPin` when the pin is a final word decision that compound matching must not swallow. A rule pin also exempts the token from the misparse gates; set `KeepGates` for short kana words (し, や, くれ) that the gates may still drop. A template without a `Pin` clears an earlier pin unless it sets `KeepPin`, `Fresh` drops the matched token's sections and flags, and `ConjugationSurface`/`ConjugationBase` help `RecoverConjugations` when the surface or lemma is not what the deconjugator expects. Two alternatives ("after を or at the start") are two rules. Add a new pipeline **stage** only for a pattern-general mechanism, never a single lexical pattern. Context-heavy logic (wider/dynamic window scans, dynamic readings, POS-section edits, multi-token mutation, order-dependent-on-another-block) legitimately stays as code.
- `Shared/resources/deconjugator.json`: Rule-based deconjugation (~1500 rules). Types: `stdrule`, `rewriterule`, `onlyfinalrule`, `neverfinalrule`, `contextrule`. Fields: `dec_end`/`con_end` (endings), `dec_tag`/`con_tag` (grammar tags). Search for specific endings or `"detail": "past"` etc.
- `Shared/resources/user_dic.xml`: Custom Sudachi dictionary entries. Format: `surface,leftId,rightId,cost,display,pos1,pos2,pos3,pos4,conjType,conjForm,reading,normalised,dictFormId,splitType,splitA,splitB,unused`. Regenerate after editing: `sudachi ubuild "Y:\CODE\Jiten\Shared\resources\user_dic.xml" -s "S:\Jiten\sudachi.rs\resources\system_full.dic" -o "Y:\CODE\Jiten\Shared\resources\user_dic.dic"`

**Autonomous fix workflow:**
1. `--run-parser-tests` → identify failures
2. `--parse-test "input"` → full diagnostics per failure
3. Analyse `sudachi` and `tokenStages` to identify cause
4. Apply fix: Sudachi issue → `user_dic.xml`/`PreprocessText()`; missing combination → `SpecialCases2/3`; wrong merge → Combine* method; deconjugation → `deconjugator.json`; word matching → `TryLookupUsableCompound` in `Parser.Lookups.cs` or `GetBestReadingIndex` in `Parser.DirectLookup.cs`
5. **Flush Redis** with `--flush-redis`
6. Re-run failing test, then full suite for regressions

**Reader parse version:** saved reader chapters carry `ParseVersion` (`Jiten.Parser/ParseVersion.cs`). Bump `ParserRevision` only for segmentation changes readers should pick up, since every bump re-parses each chapter a reader opens. JMdict/JMnedict syncs and moved-form migrations bump the data epoch themselves; the API picks it up on restart after the Redis flush.

