import { variantKind } from './reference';
import { strokeNumbers, type BoxResult } from './session';

const plural = (n: number, one: string, many: string) => (n === 1 ? `1 ${one}` : `${n} ${many}`);

/** "Stroke 3 is missing", "Strokes 3 and 4 are missing". */
const strokes = (indexes: number[], one: string, many: string) =>
  `${indexes.length === 1 ? 'Stroke' : 'Strokes'} ${strokeNumbers(indexes)} ${indexes.length === 1 ? one : many}`;

const strokesWere = (indexes: number[], what: string) => strokes(indexes, `was ${what}`, `were ${what}`);

/** Stroke numbers only make sense against the model, which always shows the standard form. */
function shapeNotes(box: BoxResult): string[] {
  const shape = box.shape;
  if (!shape) return [];
  const numbered = shape.numbered;
  const lines: string[] = [];

  if (shape.missing.length) {
    lines.push(numbered ? strokes(shape.missing, 'is missing', 'are missing') : plural(shape.missing.length, 'stroke is missing', 'strokes are missing'));
  }
  if (shape.misplaced.length) {
    lines.push(
      numbered
        ? strokes(shape.misplaced, 'is out of place', 'are out of place')
        : plural(shape.misplaced.length, 'stroke is out of place', 'strokes are out of place')
    );
  }
  if (shape.extra.length) lines.push(plural(shape.extra.length, 'extra stroke', 'extra strokes'));
  if (shape.joined.length) lines.push(numbered ? strokesWere(shape.joined, 'written as one') : 'Some strokes were written as one');
  if (shape.split.length) lines.push(numbered ? strokesWere(shape.split, 'written in two parts') : 'A stroke was written in two parts');
  if (shape.backwards.length) {
    lines.push(
      numbered ? strokesWere(shape.backwards, 'drawn backwards') : plural(shape.backwards.length, 'stroke was drawn backwards', 'strokes were drawn backwards')
    );
  }
  if (shape.outOfOrder.length) {
    lines.push(numbered ? `Stroke order differs from the standard at strokes ${strokeNumbers(shape.outOfOrder)}` : 'Stroke order differs from the standard');
  }
  return lines;
}

function stumbleNotes(box: BoxResult): string[] {
  const { retried = [], hinted = [] } = box.stumbles ?? {};
  const lines: string[] = [];
  if (retried.length) lines.push(strokes(retried, 'needed a retry', 'needed a retry'));
  else if (box.mistakes > 0) lines.push(plural(box.mistakes, 'stroke needed a retry', 'strokes needed a retry'));
  if (hinted.length) lines.push(`${hinted.length === 1 ? 'Hint used on stroke' : 'Hints used on strokes'} ${strokeNumbers(hinted)}`);
  else if (box.hintsUsed > 0) lines.push(plural(box.hintsUsed, 'hint used', 'hints used'));
  return lines;
}

/** The one thing that can be checked on a drawing the learner grades. */
function strokeCountNote(box: BoxResult): string[] {
  if (!box.expectedStrokes || box.ink.length === 0) return [];
  const drawn = `${plural(box.ink.length, 'stroke', 'strokes')} drawn`;
  return [box.ink.length === box.expectedStrokes ? `${drawn}, the right number` : `${drawn}, but this kanji has ${box.expectedStrokes}`];
}

/** What a finished drawing got right and wrong, one line per point. */
export function boxNotes(box: BoxResult): string[] {
  const lines: string[] = [];
  if (box.revealed) lines.push('Answer shown');
  if (box.confusable) lines.push(`This looks like ${box.confusable}`);
  lines.push(...shapeNotes(box));
  lines.push(...stumbleNotes(box));
  lines.push(...strokeCountNote(box));
  if (box.alternative && box.outcome !== 'fail') {
    lines.push(
      variantKind(box.alternative) === 'order'
        ? 'Accepted alternative stroke order. The model shows the standard order.'
        : 'Accepted alternative form. The model shows the standard form.'
    );
  }
  return lines;
}

/** Names the kind of mistake that fails a shape and never the stroke, so a retry stays recall. */
export function retryNote(box: BoxResult): string {
  if (box.confusable) return `This looks like ${box.confusable}.`;
  const { missing = [], misplaced = [], extra = [] } = box.shape ?? {};
  const parts = [
    missing.length ? plural(missing.length, 'stroke missing', 'strokes missing') : null,
    misplaced.length ? plural(misplaced.length, 'stroke out of place', 'strokes out of place') : null,
    extra.length ? plural(extra.length, 'extra stroke', 'extra strokes') : null,
  ].filter((part) => part !== null);
  return parts.length ? `Not a match: ${parts.join(', ')}.` : 'Not a match. Fix the drawing and check again.';
}

/** Model strokes to single out; undefined when the drawing does not line up with the model stroke for stroke. */
export function emphasisedStrokes(box: BoxResult): number[] | undefined {
  const { shape, stumbles } = box;
  if (shape) return shape.numbered ? [...shape.missing, ...shape.misplaced, ...shape.joined, ...shape.split, ...shape.backwards, ...shape.outOfOrder] : undefined;
  return stumbles ? [...stumbles.retried, ...stumbles.hinted] : undefined;
}

/** Drawn strokes to colour: `wrong` fail the kanji, `imperfect` only keep it from being perfect. */
export function markedInk(box: BoxResult): { wrong: number[]; imperfect: number[] } {
  const { shape, stumbles } = box;
  if (shape) return { wrong: [...shape.extra, ...shape.misplacedInk], imperfect: shape.imperfectInk };
  return { wrong: stumbles?.hintedInk ?? [], imperfect: stumbles?.retriedInk.filter((i) => !stumbles.hintedInk.includes(i)) ?? [] };
}
