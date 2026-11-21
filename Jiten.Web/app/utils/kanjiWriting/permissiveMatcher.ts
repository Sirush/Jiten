import { assignRows } from './assignment';
import { distance, joinStrokes, reverseStroke, type Stroke } from './geometry';
import { normaliseDrawing } from './normalise';
import type { ConfusableReference, WritingReference } from './reference';
import { acceptsTap, directionCosine, dotOffset, isDotInk, isTap, lineTotal, meanNearest } from './strokeDistance';
import { WRITING_TOLERANCE } from './tolerance';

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
  /** Distance summed over the covered strokes, a joined pair counting once. Noise on the strokes two look-alikes share cancels out when totals are compared. */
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
}

interface LineCost {
  cost: number;
  reversed: boolean;
}

const tolerance = WRITING_TOLERANCE.permissive;
const NO_FIT: LineCost = { cost: Infinity, reversed: false };

export function matchErrors(match: DrawingMatch): number {
  return match.missing.length + match.misplaced.length + match.extra.length;
}

/** The cheaper of the two directions; a cost above `ceiling` comes back as Infinity, since no caller tells such costs apart. */
function lineCost(input: Stroke, target: Stroke, ceiling: number): LineCost {
  if (tolerance.nearestWeight * meanNearest(input, target) > tolerance.maxStrokeDistance) return NO_FIT;
  const forwards = lineTotal(input, target, tolerance, ceiling, false);
  const backwards = lineTotal(input, target, tolerance, Math.min(ceiling, forwards), true);
  return backwards < forwards ? { cost: backwards, reversed: true } : { cost: forwards, reversed: false };
}

function strokeCost(input: Stroke, target: Stroke, dot: boolean, ceiling: number): LineCost {
  const offset = dot ? dotOffset(input, target, tolerance) : null;
  if (offset !== null) return { cost: offset, reversed: false };
  return isTap(input, tolerance) ? NO_FIT : lineCost(input, target, ceiling);
}

/** The two strokes as one line through their nearest ends; null when those ends are further apart than joinMaxGap. */
function joinNearestEnds(a: Stroke, b: Stroke): Stroke | null {
  const aFirst = a[0]!;
  const aLast = a[a.length - 1]!;
  const bFirst = b[0]!;
  const bLast = b[b.length - 1]!;
  const gaps = [distance(aLast, bFirst), distance(aLast, bLast), distance(aFirst, bFirst), distance(aFirst, bLast)];

  let nearest = -1;
  let bestGap = tolerance.joinMaxGap;
  for (let i = 0; i < gaps.length; i++) {
    if (gaps[i]! <= bestGap) {
      bestGap = gaps[i]!;
      nearest = i;
    }
  }
  if (nearest < 0) return null;
  return joinStrokes(nearest >= 2 ? reverseStroke(a) : a, nearest % 2 === 1 ? reverseStroke(b) : b);
}

const joinedTargets = new WeakMap<WritingReference, Map<number, Stroke | null>>();

/** Kept per reference: two reference strokes joined depend on nothing the learner drew. */
function joinedTarget(reference: WritingReference, partner: number, j: number): Stroke | null {
  let known = joinedTargets.get(reference);
  if (!known) joinedTargets.set(reference, (known = new Map()));

  const key = partner * reference.strokes.length + j;
  let both = known.get(key);
  if (both === undefined) known.set(key, (both = joinNearestEnds(reference.strokes[partner]!, reference.strokes[j]!)));
  return both;
}

function matchDrawing(drawing: Stroke[], reference: WritingReference): DrawingMatch {
  const inputs = normaliseDrawing(drawing, reference.strokes);
  const targets = reference.strokes;
  const limit = tolerance.maxStrokeDistance;
  const unmatched = limit * tolerance.unmatchedCostFactor;
  const dots = targets.map((target, j) => acceptsTap(target, reference.strokeTypes[j] ?? '', tolerance));
  const dotInk = inputs.map((input) => isDotInk(input, tolerance));

  const costs = inputs.map((input) => targets.map((target, j) => strokeCost(input, target, dots[j]!, unmatched)));

  const size = Math.max(inputs.length, targets.length);
  const matrix = Array.from({ length: size }, (_, i) =>
    Array.from({ length: size }, (_, j) => (i < inputs.length && j < targets.length ? Math.min(costs[i]![j]!.cost, unmatched) : limit))
  );
  const assigned = size > 0 ? assignRows(matrix) : [];

  const covers = new Map<number, Cover>();
  const openInputs = new Set<number>();
  const openTargets = new Set<number>(targets.map((_, j) => j));
  const failedPairs = new Map<number, number>();
  const joined = new Set<number>();
  const split = new Set<number>();
  const sharedCover = new Set<number>();

  for (let i = 0; i < inputs.length; i++) {
    const j = assigned[i]!;
    if (j < targets.length && costs[i]![j]!.cost <= limit) {
      covers.set(j, { inputs: [i], cost: costs[i]![j]!.cost });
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
    if (dots[j]) continue;
    let best: { input: number; partner: number; cost: number } | null = null;

    for (let partner = 0; partner < targets.length; partner++) {
      if (partner === j || dots[partner]) continue;
      const partnerCover = single(partner);
      if (!partnerCover && !openTargets.has(partner)) continue;

      const both = joinedTarget(reference, partner, j);
      if (!both) continue;

      for (const input of partnerCover ? partnerCover.inputs : openInputs) {
        if (dotInk[input]) continue;
        const { cost } = lineCost(inputs[input]!, both, Math.min(limit, partnerCover?.cost ?? Infinity, best?.cost ?? Infinity));
        if (cost > limit || (partnerCover && cost > partnerCover.cost)) continue;
        if (meanNearest(targets[j]!, inputs[input]!) > tolerance.joinCoverDistance) continue;
        if (!best || cost < best.cost) best = { input, partner, cost };
      }
    }

    if (!best) continue;
    covers.set(j, { inputs: [best.input], cost: best.cost });
    covers.set(best.partner, { inputs: [best.input], cost: best.cost });
    joined.add(j).add(best.partner);
    sharedCover.add(best.partner);
    openTargets.delete(j);
    openTargets.delete(best.partner);
    openInputs.delete(best.input);
  }

  for (const extraInput of [...openInputs]) {
    if (!openInputs.has(extraInput) || dotInk[extraInput]) continue;
    let best: { target: number; inputs: number[]; cost: number } | null = null;

    for (let j = 0; j < targets.length; j++) {
      if (dots[j]) continue;
      const cover = single(j);
      if (!cover && !openTargets.has(j)) continue;

      for (const other of cover ? cover.inputs : openInputs) {
        if (other === extraInput || dotInk[other]) continue;
        const both = joinNearestEnds(inputs[other]!, inputs[extraInput]!);
        if (!both) continue;
        const { cost } = lineCost(both, targets[j]!, Math.min(limit, cover?.cost ?? Infinity, best?.cost ?? Infinity));
        if (cost > limit || (cover && cost > cover.cost)) continue;
        if (!best || cost < best.cost) best = { target: j, inputs: [other, extraInput], cost };
      }
    }

    if (!best) continue;
    covers.set(best.target, { inputs: best.inputs, cost: best.cost });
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
    if (joined.has(j) || split.has(j) || dots[j]) continue;
    const input = inputs[cover.inputs[0]!]!;
    if (costs[cover.inputs[0]!]![j]!.reversed && directionCosine(input, targets[j]!) < tolerance.minDirectionCosine) backwards.push(j);
  }

  const written = [...covers].map(([j, cover]) => ({ j, input: Math.min(...cover.inputs) })).sort((a, b) => a.input - b.input || a.j - b.j);
  const standard = written.map((w) => w.j).sort((a, b) => a - b);
  const outOfOrder = standard.filter((j, position) => written[position]!.j !== j);

  const coverCosts = [...covers.values()].map((c) => c.cost);
  const totalFit = [...covers].reduce((sum, [j, cover]) => (sharedCover.has(j) ? sum : sum + cover.cost), 0);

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
  return match.distance + tolerance.orderNoteCost * (match.outOfOrder.length + match.backwards.length);
}

/** The look-alike the drawing fits clearly better than its target, e.g. 王 for a 玉 written without its dot. */
function findConfusable(drawing: Stroke[], target: DrawingMatch, confusables: ConfusableReference[]): string | null {
  const targetErrors = matchErrors(target);
  let winner: { character: string; totalFit: number } | null = null;

  for (const confusable of confusables) {
    const match = matchDrawing(drawing, confusable.reference);
    if (matchErrors(match) > 0) continue;

    if (targetErrors === 0 && target.totalFit - match.totalFit < tolerance.confusableMinGap) continue;
    if (!winner || match.totalFit < winner.totalFit) winner = { character: confusable.character, totalFit: match.totalFit };
  }

  return winner?.character ?? null;
}

/** Grades a finished drawing on its shape alone: every accepted form is tried and the closest one is reported. */
export function gradeDrawing(drawing: Stroke[], references: WritingReference[], confusables: ConfusableReference[] = []): PermissiveVerdict {
  if (references.length === 0) throw new Error('Grading needs at least one reference');

  let best = matchDrawing(drawing, references[0]!);
  for (const reference of references.slice(1)) {
    const match = matchDrawing(drawing, reference);
    const errors = matchErrors(match) - matchErrors(best);
    if (errors < 0 || (errors === 0 && rank(match) < rank(best))) best = match;
  }

  const confusable = findConfusable(drawing, best, confusables);
  return { match: best, confusable, passed: matchErrors(best) === 0 && confusable === null };
}

/** A stroke-by-stroke attempt is checked once more as a whole: accepted strokes can still add up to a look-alike. */
export function confusableOfAccepted(ink: Stroke[], reference: WritingReference, confusables: ConfusableReference[]): string | null {
  if (confusables.length === 0) return null;
  return findConfusable(ink, matchDrawing(ink, reference), confusables);
}
