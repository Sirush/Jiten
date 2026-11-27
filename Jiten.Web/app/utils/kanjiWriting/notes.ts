import { variantKind } from './reference';
import { strokeNumbers, type BoxResult } from './session';

const plural = (n: number, one: string, many: string) => (n === 1 ? `1 ${one}` : `${n} ${many}`);

/** "Stroke 3 was drawn backwards", "Strokes 3 and 4 were drawn backwards". */
const strokesWere = (indexes: number[], what: string) =>
  `${indexes.length === 1 ? 'Stroke' : 'Strokes'} ${strokeNumbers(indexes)} ${indexes.length === 1 ? 'was' : 'were'} ${what}`;

/** Stroke numbers only make sense against the model, which always shows the standard form. */
function shapeNotes(box: BoxResult): string[] {
  const shape = box.shape;
  if (!shape) return [];
  const numbered = shape.numbered;
  const lines: string[] = [];

  if (shape.missing.length) lines.push(plural(shape.missing.length, 'stroke is missing', 'strokes are missing'));
  if (shape.misplaced.length) lines.push(plural(shape.misplaced.length, 'stroke is out of place', 'strokes are out of place'));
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

/** What a finished drawing got right and wrong, one line per point. */
export function boxNotes(box: BoxResult): string[] {
  const lines: string[] = [];
  if (box.revealed) lines.push('Answer shown');
  if (box.confusable) lines.push(`This looks like ${box.confusable}`);
  lines.push(...shapeNotes(box));
  if (box.mistakes > 0) lines.push(plural(box.mistakes, 'stroke needed a retry', 'strokes needed a retry'));
  if (box.hintsUsed > 0) lines.push(plural(box.hintsUsed, 'hint used', 'hints used'));
  if (box.alternative && box.outcome !== 'fail') {
    lines.push(
      variantKind(box.alternative) === 'order'
        ? 'Accepted alternative stroke order. The model shows the standard order.'
        : 'Accepted alternative form. The model shows the standard form.'
    );
  }
  return lines;
}

/** Model strokes to single out; undefined when the drawing does not line up with the model stroke for stroke. */
export function emphasisedStrokes(box: BoxResult): number[] | undefined {
  return box.shape?.numbered ? [...box.shape.missing, ...box.shape.misplaced] : undefined;
}
