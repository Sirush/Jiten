import { assignRows } from './assignment';
import { centroid, distance, distanceToStroke, resample, reverseStroke, strokeLength, type Stroke } from './geometry';
import { normaliseDrawing } from './normalise';
import type { ConfusableReference, WritingReference } from './reference';
import { acceptsTap, directionCosine, isTap, strokeDistance } from './strokeDistance';
import { WRITING_TOLERANCE, type WritingTolerance } from './tolerance';

/** How a finished drawing lines up with one reference, whatever the order and direction of its strokes. */
export interface DrawingMatch {
  reference: WritingReference;
  /** Reference strokes with no ink. */
  missing: number[];
  /** Reference strokes whose ink has the wrong place or shape. */
  misplaced: number[];
  /** Drawn strokes that belong to no reference stroke. */
  extra: number[];
  /** Reference strokes written in one movement with a neighbour. */
  joined: number[];
  /** Reference strokes written in two movements. */
  split: number[];
  /** Reference strokes drawn from their end to their start. */
  backwards: number[];
  /** Reference strokes written at another position than the standard order gives them. */
  outOfOrder: number[];
  /** Mean distance of the covered strokes; Infinity when none is covered. */
  distance: number;
  /** Two-way distance summed over the covered strokes. Noise on the strokes two look-alikes share cancels out when totals are compared. */
  totalFit: number;
}

export interface PermissiveVerdict {
  match: DrawingMatch;
  /** The look-alike kanji the drawing fits better than the target. */
  confusable: string | null;
  passed: boolean;
}

interface Cover {
  inputs: number[];
  cost: number;
  fit: number;
}

const UNMATCHED_COST_FACTOR = 3;
const DOT_INK_SLACK = 1.5;
const ORDER_NOTE_COST = 0.5;

export function matchErrors(match: DrawingMatch): number {
  return match.missing.length + match.misplaced.length + match.extra.length;
}

function meanNearest(from: Stroke, to: Stroke): number {
  const points = resample(from);
  return points.reduce((sum, p) => sum + distanceToStroke(p, to), 0) / points.length;
}

function lineCost(input: Stroke, target: Stroke, tolerance: WritingTolerance): { cost: number; reversed: boolean } {
  if (tolerance.nearestWeight * meanNearest(input, target) > tolerance.maxStrokeDistance) return { cost: Infinity, reversed: false };
  const forwards = strokeDistance(input, target, tolerance).total;
  const backwards = strokeDistance(reverseStroke(input), target, tolerance).total;
  return backwards < forwards ? { cost: backwards, reversed: true } : { cost: forwards, reversed: false };
}

/** A dot is judged on where it lands: learners tap it, flick it or pull it in any direction. */
function strokeCost(input: Stroke, target: Stroke, strokeType: string, tolerance: WritingTolerance): { cost: number; reversed: boolean } {
  const dot = acceptsTap(target, strokeType, tolerance);
  if (isTap(input, tolerance)) {
    const offset = distanceToStroke(centroid([input]), target);
    return { cost: dot && offset <= tolerance.tapMaxDistance ? offset : Infinity, reversed: false };
  }
  if (dot && strokeLength(input) <= tolerance.dotMaxLength * DOT_INK_SLACK) {
    const offset = distance(centroid([input]), centroid([target]));
    if (offset <= tolerance.tapMaxDistance) return { cost: offset, reversed: false };
  }
  return lineCost(input, target, tolerance);
}

/** Unlike the matching cost, this counts ink the reference lacks and reference the ink lacks alike, so a stroke of the wrong length shows. */
function exactFit(input: Stroke, target: Stroke): number {
  const first = input[0]!;
  const last = input[input.length - 1]!;
  const start = target[0]!;
  const end = target[target.length - 1]!;
  const ends = Math.min(distance(first, start) + distance(last, end), distance(first, end) + distance(last, start)) / 2;
  return meanNearest(input, target) + meanNearest(target, input) + ends;
}

function joinNearestEnds(a: Stroke, b: Stroke, maxGap: number): Stroke | null {
  const candidates: [Stroke, Stroke][] = [
    [a, b],
    [a, reverseStroke(b)],
    [reverseStroke(a), b],
    [reverseStroke(a), reverseStroke(b)],
  ];
  let best: Stroke | null = null;
  let bestGap = maxGap;
  for (const [first, second] of candidates) {
    const gap = distance(first[first.length - 1]!, second[0]!);
    if (gap <= bestGap) {
      bestGap = gap;
      best = [...first, ...second];
    }
  }
  return best;
}

export function matchDrawing(drawing: Stroke[], reference: WritingReference, tolerance: WritingTolerance = WRITING_TOLERANCE.permissive): DrawingMatch {
  const inked = drawing.filter((s) => s.length > 0);
  const inputs = normaliseDrawing(inked, reference.strokes);
  const targets = reference.strokes;
  const limit = tolerance.maxStrokeDistance;
  const isDot = (j: number) => acceptsTap(targets[j]!, reference.strokeTypes[j] ?? '', tolerance);
  const isDotInk = (i: number) => strokeLength(inputs[i]!) <= tolerance.dotMaxLength * DOT_INK_SLACK;

  const costs = inputs.map((input) => targets.map((target, j) => strokeCost(input, target, reference.strokeTypes[j] ?? '', tolerance)));

  const size = Math.max(inputs.length, targets.length);
  const matrix = Array.from({ length: size }, (_, i) =>
    Array.from({ length: size }, (_, j) => (i < inputs.length && j < targets.length ? Math.min(costs[i]![j]!.cost, limit * UNMATCHED_COST_FACTOR) : limit))
  );
  const assigned = size > 0 ? assignRows(matrix) : [];

  const covers = new Map<number, Cover>();
  const openInputs = new Set<number>();
  const openTargets = new Set<number>(targets.map((_, j) => j));
  const failedPairs = new Map<number, number>();
  const joined = new Set<number>();
  const split = new Set<number>();

  for (let i = 0; i < inputs.length; i++) {
    const j = assigned[i]!;
    if (j < targets.length && costs[i]![j]!.cost <= limit) {
      const cost = costs[i]![j]!.cost;
      covers.set(j, { inputs: [i], cost, fit: isDot(j) ? cost : exactFit(inputs[i]!, targets[j]!) });
      openTargets.delete(j);
      continue;
    }
    openInputs.add(i);
    if (j < targets.length) failedPairs.set(i, j);
  }

  const single = (j: number) => {
    const cover = covers.get(j);
    return cover && cover.inputs.length === 1 && !joined.has(j) && !split.has(j) ? cover : undefined;
  };

  for (const j of [...openTargets]) {
    if (isDot(j)) continue;
    let best: { input: number; partner: number; cost: number; both: Stroke } | null = null;

    for (let partner = 0; partner < targets.length; partner++) {
      if (partner === j || isDot(partner)) continue;
      const partnerCover = single(partner);
      if (!partnerCover && !openTargets.has(partner)) continue;

      const both = joinNearestEnds(targets[partner]!, targets[j]!, tolerance.joinMaxGap);
      if (!both) continue;

      for (const input of partnerCover ? partnerCover.inputs : openInputs) {
        if (isDotInk(input)) continue;
        const { cost } = lineCost(inputs[input]!, both, tolerance);
        if (cost > limit || (partnerCover && cost > partnerCover.cost)) continue;
        if (meanNearest(targets[j]!, inputs[input]!) > tolerance.joinCoverDistance) continue;
        if (!best || cost < best.cost) best = { input, partner, cost, both };
      }
    }

    if (!best) continue;
    covers.set(j, { inputs: [best.input], cost: best.cost, fit: exactFit(inputs[best.input]!, best.both) });
    covers.set(best.partner, { inputs: [best.input], cost: best.cost, fit: 0 });
    joined.add(j).add(best.partner);
    openTargets.delete(j);
    openTargets.delete(best.partner);
    openInputs.delete(best.input);
  }

  for (const extraInput of [...openInputs]) {
    if (!openInputs.has(extraInput) || isDotInk(extraInput)) continue;
    let best: { target: number; inputs: number[]; cost: number; both: Stroke } | null = null;

    for (let j = 0; j < targets.length; j++) {
      if (isDot(j)) continue;
      const cover = single(j);
      if (!cover && !openTargets.has(j)) continue;

      for (const other of cover ? cover.inputs : openInputs) {
        if (other === extraInput || isDotInk(other)) continue;
        const both = joinNearestEnds(inputs[other]!, inputs[extraInput]!, tolerance.joinMaxGap);
        if (!both) continue;
        const { cost } = lineCost(both, targets[j]!, tolerance);
        if (cost > limit || (cover && cost > cover.cost)) continue;
        if (!best || cost < best.cost) best = { target: j, inputs: [other, extraInput], cost, both };
      }
    }

    if (!best) continue;
    covers.set(best.target, { inputs: best.inputs, cost: best.cost, fit: exactFit(best.both, targets[best.target]!) });
    split.add(best.target);
    openTargets.delete(best.target);
    for (const input of best.inputs) openInputs.delete(input);
  }

  const misplaced: number[] = [];
  for (const [input, target] of failedPairs) {
    if (!openInputs.has(input) || !openTargets.has(target)) continue;
    misplaced.push(target);
    openInputs.delete(input);
    openTargets.delete(target);
  }

  const backwards: number[] = [];
  for (const [j, cover] of covers) {
    if (joined.has(j) || split.has(j) || isDot(j)) continue;
    const input = inputs[cover.inputs[0]!]!;
    if (costs[cover.inputs[0]!]![j]!.reversed && directionCosine(input, targets[j]!) < tolerance.minDirectionCosine) backwards.push(j);
  }

  const written = [...covers].map(([j, cover]) => ({ j, input: Math.min(...cover.inputs) })).sort((a, b) => a.input - b.input || a.j - b.j);
  const standard = written.map((w) => w.j).sort((a, b) => a - b);
  const outOfOrder = standard.filter((j, position) => written[position]!.j !== j);

  const coverCosts = [...covers.values()].map((c) => c.cost);
  const totalFit = [...covers.values()].reduce((sum, c) => sum + c.fit, 0);

  return {
    reference,
    missing: [...openTargets].sort((a, b) => a - b),
    misplaced: misplaced.sort((a, b) => a - b),
    extra: [...openInputs].sort((a, b) => a - b),
    joined: [...joined].sort((a, b) => a - b),
    split: [...split].sort((a, b) => a - b),
    backwards: backwards.sort((a, b) => a - b),
    outOfOrder,
    distance: coverCosts.length === 0 ? Infinity : coverCosts.reduce((sum, c) => sum + c, 0) / coverCosts.length,
    totalFit,
  };
}

function rank(match: DrawingMatch): number {
  return match.distance + ORDER_NOTE_COST * (match.outOfOrder.length + match.backwards.length);
}

/** The look-alike the drawing fits clearly better than its target, e.g. 王 for a 玉 written without its dot. */
export function findConfusable(
  drawing: Stroke[],
  target: DrawingMatch,
  confusables: ConfusableReference[],
  tolerance: WritingTolerance = WRITING_TOLERANCE.permissive
): string | null {
  const targetErrors = matchErrors(target);
  let winner: { character: string; totalFit: number } | null = null;

  for (const confusable of confusables) {
    const match = matchDrawing(drawing, confusable.reference, tolerance);
    if (matchErrors(match) > 0) continue;

    if (targetErrors === 0 && target.totalFit - match.totalFit < tolerance.confusableMinGap) continue;
    if (!winner || match.totalFit < winner.totalFit) winner = { character: confusable.character, totalFit: match.totalFit };
  }

  return winner?.character ?? null;
}

/** Grades a finished drawing on its shape alone: every accepted form is tried and the closest one is reported. */
export function gradeDrawing(
  drawing: Stroke[],
  references: WritingReference[],
  confusables: ConfusableReference[] = [],
  tolerance: WritingTolerance = WRITING_TOLERANCE.permissive
): PermissiveVerdict {
  if (references.length === 0) throw new Error('Grading needs at least one reference');

  let best = matchDrawing(drawing, references[0]!, tolerance);
  for (const reference of references.slice(1)) {
    const match = matchDrawing(drawing, reference, tolerance);
    const errors = matchErrors(match) - matchErrors(best);
    if (errors < 0 || (errors === 0 && rank(match) < rank(best))) best = match;
  }

  const confusable = findConfusable(drawing, best, confusables, tolerance);
  return { match: best, confusable, passed: matchErrors(best) === 0 && confusable === null };
}

/** A stroke-by-stroke attempt is checked once more as a whole: accepted strokes can still add up to a look-alike. */
export function confusableOfAccepted(
  ink: Stroke[],
  reference: WritingReference,
  confusables: ConfusableReference[],
  tolerance: WritingTolerance = WRITING_TOLERANCE.permissive
): string | null {
  if (confusables.length === 0) return null;
  const target = matchDrawing(ink, reference, tolerance);
  return matchErrors(target) === 0 ? findConfusable(ink, target, confusables, tolerance) : null;
}
