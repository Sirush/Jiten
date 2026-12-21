import type { Point, Stroke } from './geometry';
import { confusableOfAccepted, gradeDrawing, type PermissiveVerdict } from './permissiveMatcher';
import type { ConfusableReference, WritingKanji } from './reference';
import { boxResult, permissiveOutcome, strictOutcome, type BoxResult, type PracticeMode, type Stumbles } from './session';
import { StrictAttempt, type StrokeVerdict } from './strictMatcher';

/** What the canvas shows of a kanji being written. */
export interface WritingView {
  /** Model paths standing in for the strokes accepted so far. */
  acceptedPaths: string[];
  hint: { path: string; start: Point } | null;
  /** The whole model, shown faintly while a kanji is traced. */
  guidePaths: string[];
  /** The printed kanji, shown faintly while one without stroke data is traced. */
  guideGlyph: string | null;
  /** Strokes kept as drawn, for a kanji that is only checked once finished. */
  freeStrokes: Stroke[];
  /** The learner's ink behind the accepted paths. */
  ownInk: Stroke[];
  strokeCount: number;
}

/** Mistakes and hints of earlier attempts at the same box, so writing it again never erases them. */
export interface CarriedMistakes {
  mistakes: number;
  hintsUsed: number;
  stumbles?: Pick<Stumbles, 'retried' | 'hinted'> | null;
}

/** One kanji being written, whichever way the mode checks it. */
export interface KanjiWriter {
  /** `result` is set once the kanji is finished; `refused` says why a stroke was not taken. */
  submit(stroke: Stroke): { result: BoxResult | null; refused: string | null };
  /** False when there was nothing to take back. */
  undo(): boolean;
  clear(): void;
  /** Shows the next stroke; false when the mode has no hints or there is nothing new to show. */
  hint(): boolean;
  /** Grades what is drawn; null when the mode grades stroke by stroke or nothing is drawn. */
  check(): BoxResult | null;
  reveal(): BoxResult;
  view(): WritingView;
}

export const EMPTY_VIEW: WritingView = { acceptedPaths: [], hint: null, guidePaths: [], guideGlyph: null, freeStrokes: [], ownInk: [], strokeCount: 0 };

const NOTHING_CARRIED: CarriedMistakes = { mistakes: 0, hintsUsed: 0 };

export const HINT_SHOWN = 'The expected stroke is shown in grey, starting at the dot.';

/** One sample in from the start: KanjiVG opens many strokes with a short brush entry that sits beside the stroke's line. */
const hintDot = (stroke: Stroke): Point => stroke[1] ?? stroke[0]!;

function describeRefusal(verdict: Extract<StrokeVerdict, { accepted: false }>, hintVisible: boolean): string {
  if (hintVisible) return HINT_SHOWN;
  switch (verdict.mistake) {
    case 'backwards':
      return 'Wrong direction. Draw this stroke the other way.';
    case 'wrongOrder':
      return `That is stroke ${(verdict.drawnIndex ?? 0) + 1}. Stroke ${verdict.expectedIndex + 1} comes first.`;
    case 'merged':
      return 'These are two strokes. Lift the pen between them.';
    default:
      return 'That stroke does not match. Try again.';
  }
}

const merged = (a: number[], b: number[] = []) => [...new Set([...a, ...b])].sort((x, y) => x - y);

/** Null when the form written has no stroke-for-stroke counterpart on the model. */
function stumblesOf(attempt: StrictAttempt, carried: CarriedMistakes): Stumbles | null {
  const onModel = attempt.shown.modelStrokes;
  if (!onModel) return null;
  const { retried, hinted } = attempt.troubledStrokes;
  const numbered = (indexes: number[]) => indexes.flatMap((i) => onModel[i] ?? []);
  const inkOf = (strokes: number[]) => attempt.ink.flatMap((_, i) => (strokes.includes(onModel[i]!) ? [i] : []));
  const all = { retried: merged(numbered(retried), carried.stumbles?.retried), hinted: merged(numbered(hinted), carried.stumbles?.hinted) };
  return { ...all, retriedInk: inkOf(all.retried), hintedInk: inkOf(all.hinted) };
}

/** Accepted strokes can still add up to a look-alike, so a finished attempt is checked once more as a whole. */
export function strictResult(
  attempt: StrictAttempt,
  character: string,
  confusables: ConfusableReference[],
  carried: CarriedMistakes = NOTHING_CARRIED,
  revealed: boolean = false
): BoxResult {
  const confusable = revealed ? null : confusableOfAccepted(attempt.ink, attempt.shown, confusables);
  const mistakes = attempt.mistakes + carried.mistakes;
  const hintsUsed = attempt.hintsUsed + carried.hintsUsed;
  return boxResult(character, strictOutcome(mistakes, hintsUsed, revealed, confusable), {
    mistakes,
    hintsUsed,
    revealed,
    alternative: revealed ? null : attempt.alternative,
    confusable,
    stumbles: stumblesOf(attempt, carried),
    ink: [...attempt.ink],
  });
}

/** Traced, only the model is accepted: a variant would leave the outline it is drawn over. */
function strictWriter(kanji: WritingKanji, carried: CarriedMistakes, traced: boolean = false): KanjiWriter {
  const attempt = new StrictAttempt(traced ? [kanji.references[0]!] : kanji.references);
  const result = (revealed: boolean) => strictResult(attempt, kanji.prompt.character, kanji.confusables, carried, revealed);

  return {
    submit(stroke) {
      const verdict = attempt.submit(stroke);
      if (!verdict.accepted) return { result: null, refused: describeRefusal(verdict, attempt.hintVisible) };
      return { result: verdict.complete ? result(false) : null, refused: null };
    },
    undo: () => attempt.undo(),
    clear: () => attempt.clear(),
    hint: () => !traced && attempt.showHint(),
    check: () => null,
    reveal: () => result(true),
    view() {
      const count = attempt.acceptedCount;
      const shown = attempt.shown;
      const hinted = traced || attempt.hintVisible ? shown.paths[count] : undefined;
      return {
        acceptedPaths: shown.paths.slice(0, count),
        hint: hinted ? { path: hinted, start: hintDot(shown.strokes[count]!) } : null,
        guidePaths: traced ? shown.paths : [],
        guideGlyph: null,
        freeStrokes: [],
        ownInk: [...attempt.ink],
        strokeCount: count,
      };
    },
  };
}

/** Keeps every stroke as drawn, for a kanji that is only looked at once it is finished. */
function freeInk() {
  let strokes: Stroke[] = [];

  return {
    strokes: () => strokes,
    submit(stroke: Stroke) {
      strokes = [...strokes, stroke];
      return { result: null, refused: null };
    },
    undo() {
      if (strokes.length === 0) return false;
      strokes = strokes.slice(0, -1);
      return true;
    },
    clear() {
      strokes = [];
    },
    hint: () => false,
    view: (): WritingView => ({ ...EMPTY_VIEW, freeStrokes: strokes, strokeCount: strokes.length }),
  };
}

function permissiveWriter(kanji: WritingKanji): KanjiWriter {
  const { strokes, ...ink } = freeInk();

  const result = (verdict: PermissiveVerdict | null): BoxResult => {
    if (!verdict) return boxResult(kanji.prompt.character, 'fail', { revealed: true, ink: strokes() });
    const { missing, misplaced, extra, misplacedInk, imperfectInk, joined, split, backwards, outOfOrder, reference } = verdict.match;
    const onModel = (indexes: number[]) => (reference.modelStrokes ? indexes.map((i) => reference.modelStrokes![i]!).sort((a, b) => a - b) : indexes);
    return boxResult(kanji.prompt.character, permissiveOutcome(verdict), {
      alternative: reference.name,
      confusable: verdict.confusable,
      shape: {
        missing: onModel(missing),
        misplaced: onModel(misplaced),
        extra,
        misplacedInk,
        imperfectInk,
        joined: onModel(joined),
        split: onModel(split),
        backwards: onModel(backwards),
        outOfOrder: onModel(outOfOrder),
        numbered: reference.modelStrokes !== null,
      },
      ink: strokes(),
    });
  };

  return {
    ...ink,
    check: () => (strokes().length === 0 ? null : result(gradeDrawing(strokes(), kanji.references, kanji.confusables))),
    reveal: () => result(null),
  };
}

/** The learner compares the drawing with the model; an empty one counts as giving up. */
function selfGradedWriter(kanji: WritingKanji, guideGlyph: string | null = null): KanjiWriter {
  const { strokes, ...ink } = freeInk();
  const { character, strokeCount } = kanji.prompt;
  const check = () => (strokes().length === 0 ? null : boxResult(character, 'pass', { ungraded: true, expectedStrokes: strokeCount, ink: strokes() }));

  return {
    ...ink,
    check,
    reveal: () => check() ?? boxResult(character, 'fail', { revealed: true }),
    view: () => ({ ...ink.view(), guideGlyph }),
  };
}

/** The mode a kanji is really written in: one without stroke data can only be graded by the learner. */
export function modeFor(mode: PracticeMode, kanji: WritingKanji | null | undefined): PracticeMode {
  return mode !== 'paper' && kanji?.references.length === 0 ? 'selfGraded' : mode;
}

/** Strict writing over the model's outline, with the next stroke always shown; over the printed kanji and unchecked without stroke data. */
export function createTracer(kanji: WritingKanji): KanjiWriter {
  return kanji.references.length === 0 ? selfGradedWriter(kanji, kanji.prompt.character) : strictWriter(kanji, NOTHING_CARRIED, true);
}

/** Null for a kanji written on paper. */
export function createWriter(mode: PracticeMode, kanji: WritingKanji, carried: CarriedMistakes = NOTHING_CARRIED): KanjiWriter | null {
  switch (modeFor(mode, kanji)) {
    case 'strict':
      return strictWriter(kanji, carried);
    case 'permissive':
      return permissiveWriter(kanji);
    case 'selfGraded':
      return selfGradedWriter(kanji);
    default:
      return null;
  }
}
