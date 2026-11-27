import type { Point, Stroke } from './geometry';
import { confusableOfAccepted, gradeDrawing, type PermissiveVerdict } from './permissiveMatcher';
import type { ConfusableReference, WritingKanji } from './reference';
import { boxResult, permissiveOutcome, strictOutcome, type BoxResult } from './session';
import { StrictAttempt, type StrokeVerdict } from './strictMatcher';
import type { WritingMode } from './tolerance';

/** What the canvas shows of a kanji being written. */
export interface WritingView {
  /** Model paths standing in for the strokes accepted so far. */
  acceptedPaths: string[];
  hint: { path: string; start: Point } | null;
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
}

/** One kanji being written, whichever way the mode checks it. */
export interface KanjiWriter {
  /** `result` is set once the kanji is finished; `refused` says why a stroke was not taken. */
  submit(stroke: Stroke): { result: BoxResult | null; refused: string | null };
  /** False when there was nothing to take back. */
  undo(): boolean;
  clear(): void;
  /** Grades what is drawn; null when the mode grades stroke by stroke or nothing is drawn. */
  check(): BoxResult | null;
  reveal(): BoxResult;
  view(): WritingView;
}

export const EMPTY_VIEW: WritingView = { acceptedPaths: [], hint: null, freeStrokes: [], ownInk: [], strokeCount: 0 };

const NOTHING_CARRIED: CarriedMistakes = { mistakes: 0, hintsUsed: 0 };

function describeRefusal(verdict: Extract<StrokeVerdict, { accepted: false }>, hintVisible: boolean): string {
  if (hintVisible) return 'The expected stroke is shown in grey, starting at the dot.';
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
    ink: [...attempt.ink],
  });
}

function strictWriter(kanji: WritingKanji, carried: CarriedMistakes): KanjiWriter {
  const attempt = new StrictAttempt(kanji.references);
  const result = (revealed: boolean) => strictResult(attempt, kanji.prompt.character, kanji.confusables, carried, revealed);

  return {
    submit(stroke) {
      const verdict = attempt.submit(stroke);
      if (!verdict.accepted) return { result: null, refused: describeRefusal(verdict, attempt.hintVisible) };
      return { result: verdict.complete ? result(false) : null, refused: null };
    },
    undo: () => attempt.undo(),
    clear: () => attempt.clear(),
    check: () => null,
    reveal: () => result(true),
    view() {
      const count = attempt.acceptedCount;
      const shown = attempt.shown;
      const hinted = attempt.hintVisible ? shown.paths[count] : undefined;
      return {
        acceptedPaths: shown.paths.slice(0, count),
        hint: hinted ? { path: hinted, start: shown.strokes[count]![0]! } : null,
        freeStrokes: [],
        ownInk: [...attempt.ink],
        strokeCount: count,
      };
    },
  };
}

function permissiveWriter(kanji: WritingKanji): KanjiWriter {
  let strokes: Stroke[] = [];

  const result = (verdict: PermissiveVerdict | null): BoxResult => {
    if (!verdict) return boxResult(kanji.prompt.character, 'fail', { revealed: true, ink: strokes });
    const { missing, misplaced, extra, joined, split, backwards, outOfOrder, reference } = verdict.match;
    const onModel = (indexes: number[]) => (reference.modelStrokes ? indexes.map((i) => reference.modelStrokes![i]!).sort((a, b) => a - b) : indexes);
    return boxResult(kanji.prompt.character, permissiveOutcome(verdict), {
      alternative: reference.name,
      confusable: verdict.confusable,
      shape: {
        missing: onModel(missing),
        misplaced: onModel(misplaced),
        extra,
        joined: onModel(joined),
        split: onModel(split),
        backwards: onModel(backwards),
        outOfOrder: onModel(outOfOrder),
        numbered: reference.modelStrokes !== null,
      },
      ink: strokes,
    });
  };

  return {
    submit(stroke) {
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
    check: () => (strokes.length === 0 ? null : result(gradeDrawing(strokes, kanji.references, kanji.confusables))),
    reveal: () => result(null),
    view: () => ({ ...EMPTY_VIEW, freeStrokes: strokes, strokeCount: strokes.length }),
  };
}

export function createWriter(mode: WritingMode, kanji: WritingKanji, carried: CarriedMistakes = NOTHING_CARRIED): KanjiWriter {
  return mode === 'strict' ? strictWriter(kanji, carried) : permissiveWriter(kanji);
}
