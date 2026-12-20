import { assignRows } from './assignment';
import { distance, joinStrokes, reverseStroke, type Stroke } from './geometry';
import { normaliseDrawing } from './normalise';
import type { ConfusableReference, WritingReference } from './reference';
import { refitDrawing } from './refit';
import { acceptsTap, bestDirection, directionCosine, dotOffset, isDotInk, isTap, meanNearest } from './strokeDistance';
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
  /** Drawn strokes paired with a misplaced reference stroke. */
  misplacedInk: number[];
  /** Drawn strokes that were joined, split or drawn backwards. */
  imperfectInk: number[];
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
  /** The same over every stroke paired with ink, whether it passes or not. */
  pairedFit: number;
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
  return bestDirection(input, target, tolerance, ceiling);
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

function matchStrokes(inputs: Stroke[], reference: WritingReference): { match: DrawingMatch; paired: [input: number, target: number][] } {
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

  const paired = inputs.flatMap((_, i): [number, number][] => (assigned[i]! < targets.length ? [[i, assigned[i]!]] : []));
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
    const joinedInputs = new Map<number, Stroke | null>();
    const joinedWith = (other: number) => {
      let both = joinedInputs.get(other);
      if (both === undefined) joinedInputs.set(other, (both = joinNearestEnds(inputs[other]!, inputs[extraInput]!)));
      return both;
    };

    for (let j = 0; j < targets.length; j++) {
      if (dots[j]) continue;
      const cover = single(j);
      if (!cover && !openTargets.has(j)) continue;

      for (const other of cover ? cover.inputs : openInputs) {
        if (other === extraInput || dotInk[other]) continue;
        const both = joinedWith(other);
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
  const misplacedInk: number[] = [];
  for (const [input, target] of failedPairs) {
    if (!openInputs.has(input) || !openTargets.has(target)) continue;
    misplaced.push(target);
    misplacedInk.push(input);
    openInputs.delete(input);
    openTargets.delete(target);
  }

  const backwards: number[] = [];
  for (const [j, cover] of covers) {
    if (joined.has(j) || split.has(j) || dots[j]) continue;
    const input = inputs[cover.inputs[0]!]!;
    if (costs[cover.inputs[0]!]![j]!.reversed && directionCosine(input, targets[j]!) < tolerance.minDirectionCosine) backwards.push(j);
  }

  const imperfectInk = new Set([...joined, ...split, ...backwards].flatMap((j) => covers.get(j)!.inputs));

  const written = [...covers].map(([j, cover]) => ({ j, input: Math.min(...cover.inputs) })).sort((a, b) => a.input - b.input || a.j - b.j);
  const standard = written.map((w) => w.j).sort((a, b) => a - b);
  const outOfOrder = standard.filter((j, position) => written[position]!.j !== j);

  const coverCosts = [...covers.values()].map((c) => c.cost);
  const totalFit = [...covers].reduce((sum, [j, cover]) => (sharedCover.has(j) ? sum : sum + cover.cost), 0);

  const match: DrawingMatch = {
    reference,
    missing: [...openTargets].sort((a, b) => a - b),
    misplaced: misplaced.sort((a, b) => a - b),
    extra: [...openInputs].sort((a, b) => a - b),
    misplacedInk: misplacedInk.sort((a, b) => a - b),
    imperfectInk: [...imperfectInk].sort((a, b) => a - b),
    joined: [...joined].sort((a, b) => a - b),
    split: [...split].sort((a, b) => a - b),
    backwards: backwards.sort((a, b) => a - b),
    outOfOrder,
    distance: coverCosts.length === 0 ? Infinity : coverCosts.reduce((sum, c) => sum + c, 0) / coverCosts.length,
    totalFit,
    pairedFit: paired.reduce((sum, [i, j]) => sum + Math.min(costs[i]![j]!.cost, unmatched), 0),
  };
  return { match, paired };
}

type Matched = ReturnType<typeof matchStrokes>;

/** Matches one drawing against references, each reference at most once as drawn and once refitted. */
function drawingMatcher(drawing: Stroke[]) {
  const asDrawn = new Map<WritingReference, Matched & { inputs: Stroke[] }>();
  const refitted = new Map<WritingReference, DrawingMatch>();

  const matchedAsDrawn = (reference: WritingReference) => {
    let found = asDrawn.get(reference);
    if (!found) {
      const inputs = normaliseDrawing(drawing, reference.strokes);
      asDrawn.set(reference, (found = { inputs, ...matchStrokes(inputs, reference) }));
    }
    return found;
  };

  /** As drawn: only moved and scaled as a whole. */
  const plain = (reference: WritingReference): DrawingMatch => matchedAsDrawn(reference).match;

  /** A drawing that misses as drawn gets a second look with its proportions and slant taken onto the reference. */
  const refit = (reference: WritingReference): DrawingMatch => {
    let found = refitted.get(reference);
    if (!found) refitted.set(reference, (found = refitOf(reference)));
    return found;
  };

  const refitOf = (reference: WritingReference): DrawingMatch => {
    const { inputs, match, paired } = matchedAsDrawn(reference);
    if (matchErrors(match) === 0) return match;

    const reshaped = refitDrawing(inputs, reference.strokes, paired);
    if (!reshaped) return match;
    const second = matchStrokes(reshaped, reference).match;
    return matchErrors(second) < matchErrors(match) ? second : match;
  };

  return { plain, refit };
}

type DrawingMatcher = ReturnType<typeof drawingMatcher>;

function rank(match: DrawingMatch): number {
  return match.distance + tolerance.orderNoteCost * (match.outOfOrder.length + match.backwards.length);
}

/** Stroke direction is the one thing shape leaves out: 千 fits a 干 with a rising first stroke only when that stroke is read from its end. */
function needsMoreBackwards(lookAlike: DrawingMatch, target: DrawingMatch): boolean {
  return lookAlike.backwards.length > target.backwards.length;
}

/** The look-alike the drawing fits clearly better than its target, e.g. 王 for a 玉 written without its dot. */
function findConfusable(matcher: DrawingMatcher, target: DrawingMatch, confusables: ConfusableReference[]): string | null {
  const targetErrors = matchErrors(target);
  let winner: { character: string; totalFit: number } | null = null;

  for (const confusable of confusables) {
    const match = matcher.plain(confusable.reference);
    if (matchErrors(match) > 0 || needsMoreBackwards(match, target)) continue;

    if (targetErrors === 0 && target.totalFit - match.totalFit < tolerance.confusableMinGap) continue;
    if (!winner || match.totalFit < winner.totalFit) winner = { character: confusable.character, totalFit: match.totalFit };
  }

  return winner?.character ?? null;
}

/** Refitting takes away what sets a look-alike apart, so a drawing that needed it is read as a look-alike that fits it clearly better, as drawn or refitted too. */
function findConfusableOfRefitted(matcher: DrawingMatcher, plain: DrawingMatch, refitted: DrawingMatch, confusables: ConfusableReference[]): string | null {
  const closer = confusables.find(({ reference }) => {
    const asDrawn = matcher.plain(reference);
    if (matchErrors(asDrawn) === 0 && !needsMoreBackwards(asDrawn, refitted) && plain.pairedFit - asDrawn.pairedFit > tolerance.confusableMinGap) return true;
    const match = matcher.refit(reference);
    return matchErrors(match) === 0 && !needsMoreBackwards(match, refitted) && refitted.totalFit - match.totalFit > tolerance.confusableMinGap;
  });
  return closer?.character ?? null;
}

function closestMatch(references: WritingReference[], matchTo: (reference: WritingReference) => DrawingMatch): DrawingMatch {
  return references.map(matchTo).reduce((best, match) => {
    const errors = matchErrors(match) - matchErrors(best);
    return errors < 0 || (errors === 0 && rank(match) < rank(best)) ? match : best;
  });
}

/** Grades a finished drawing on its shape alone: every accepted form is tried, as drawn and then refitted, and the closest one is reported. */
export function gradeDrawing(drawing: Stroke[], references: WritingReference[], confusables: ConfusableReference[] = []): PermissiveVerdict {
  if (references.length === 0) throw new Error('Grading needs at least one reference');

  const matcher = drawingMatcher(drawing);
  const plain = closestMatch(references, matcher.plain);
  if (matchErrors(plain) === 0) return verdictOf(plain, findConfusable(matcher, plain, confusables));

  const refitted = closestMatch(references, matcher.refit);
  if (matchErrors(refitted) > 0) return verdictOf(refitted, findConfusable(matcher, plain, confusables));
  return verdictOf(refitted, findConfusableOfRefitted(matcher, matcher.plain(refitted.reference), refitted, confusables));
}

function verdictOf(match: DrawingMatch, confusable: string | null): PermissiveVerdict {
  return { match, confusable, passed: matchErrors(match) === 0 && confusable === null };
}

/** A stroke-by-stroke attempt is checked once more as a whole: accepted strokes can still add up to a look-alike. */
export function confusableOfAccepted(ink: Stroke[], reference: WritingReference, confusables: ConfusableReference[]): string | null {
  if (confusables.length === 0) return null;
  const matcher = drawingMatcher(ink);
  return findConfusable(matcher, matcher.plain(reference), confusables);
}
