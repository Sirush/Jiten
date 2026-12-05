import { applyFit, fitDrawing } from './drift';
import { distance, joinStrokes, scaleAbout, translate, type Stroke } from './geometry';
import type { WritingReference } from './reference';
import { acceptsTap, centreOf, directionCosine, dotOffset, inkLength, isTap, lineTotal } from './strokeDistance';
import { WRITING_TOLERANCE } from './tolerance';

type StrokeMistake = 'backwards' | 'wrongOrder' | 'merged' | 'misplaced';

export type StrokeVerdict =
  | { accepted: true; strokeIndex: number; complete: boolean }
  | {
      accepted: false;
      mistake: StrokeMistake;
      strokeIndex: number;
      /** The stroke that was expected, as numbered on the model. */
      expectedIndex: number;
      /** For wrongOrder, the later stroke that was drawn, as numbered on the model. */
      drawnIndex: number | null;
    };

export const FAILURES_BEFORE_HINT = 3;

const tolerance = WRITING_TOLERANCE.strict;

/** The model fills about three quarters of the box, so a kanji cannot be written much larger than this share of it. */
const SMALLEST_FIRST_STROKE_SCALE = 0.75;

const modelIndex = (reference: WritingReference, index: number) => reference.modelStrokes?.[index] ?? index;

const joinedPairs = new WeakMap<WritingReference, Map<number, Stroke>>();

/** Kept per reference: a stroke joined to the next depends on nothing the learner drew. */
function joinedWithNext(reference: WritingReference, index: number): Stroke | null {
  const current = reference.strokes[index];
  const next = reference.strokes[index + 1];
  if (!current || !next) return null;

  let known = joinedPairs.get(reference);
  if (!known) joinedPairs.set(reference, (known = new Map()));
  let both = known.get(index);
  if (!both) known.set(index, (both = joinStrokes(current, next)));
  return both;
}

/** One kanji being written stroke by stroke against every accepted reference at once. */
export class StrictAttempt {
  private readonly references: WritingReference[];
  private live: WritingReference[];
  private liveHistory: WritingReference[][] = [];
  private accepted: Stroke[] = [];
  private failuresOnStroke = 0;
  private failedStrokes = new Set<number>();
  private hintedStrokes = new Set<number>();
  private hintShown = false;

  constructor(references: WritingReference[]) {
    if (references.length === 0) throw new Error('A strict attempt needs at least one reference');
    this.references = references;
    this.live = references;
  }

  /** The reference the accepted strokes are drawn from: the base file while it still explains them. */
  get shown(): WritingReference {
    return this.finished ?? this.live[0]!;
  }

  get acceptedCount(): number {
    return this.accepted.length;
  }

  get ink(): Stroke[] {
    return this.accepted;
  }

  get complete(): boolean {
    return this.finished !== undefined;
  }

  /** Strokes that needed more than one try. */
  get mistakes(): number {
    return this.failedStrokes.size;
  }

  get hintsUsed(): number {
    return this.hintedStrokes.size;
  }

  /** Indexes, in the order written, of the strokes that needed more than one try and of those that were hinted. */
  get troubledStrokes(): { retried: number[]; hinted: number[] } {
    return { retried: [...this.failedStrokes], hinted: [...this.hintedStrokes] };
  }

  get hintVisible(): boolean {
    return this.hintShown;
  }

  /** The variant the strokes followed once the base file no longer explains them. */
  get alternative(): string | null {
    return this.finished?.name ?? null;
  }

  private get finished(): WritingReference | undefined {
    return this.live.find((r) => r.strokes.length === this.accepted.length);
  }

  submit(input: Stroke): StrokeVerdict {
    const index = this.accepted.length;
    const expectedIndex = modelIndex(this.live[0]!, index);
    if (input.length === 0 || this.complete) return { accepted: false, mistake: 'misplaced', strokeIndex: index, expectedIndex, drawnIndex: null };

    const frames = this.frames(input);
    const matching = this.live.filter((reference) => this.fit(frames, reference.strokes[index], reference.strokeTypes[index]) !== null);
    if (matching.length > 0) {
      this.liveHistory.push(this.live);
      this.live = matching;
      this.accepted.push(input);
      this.failuresOnStroke = 0;
      this.hintShown = false;
      return { accepted: true, strokeIndex: index, complete: this.complete };
    }

    const { mistake, drawnIndex } = this.classify(frames, index);
    this.failuresOnStroke++;
    this.failedStrokes.add(index);
    if (this.failuresOnStroke >= FAILURES_BEFORE_HINT) this.showHint();
    return { accepted: false, mistake, strokeIndex: index, expectedIndex, drawnIndex };
  }

  /** False once the kanji is complete or while the hint is already shown. */
  showHint(): boolean {
    if (this.complete || this.hintShown) return false;
    this.hintedStrokes.add(this.accepted.length);
    this.hintShown = true;
    return true;
  }

  /** Takes back the last accepted stroke. Mistakes and hints already counted stay counted. */
  undo(): boolean {
    const previous = this.liveHistory.pop();
    if (!previous) return false;
    this.live = previous;
    this.accepted.pop();
    this.failuresOnStroke = 0;
    this.hintShown = false;
    return true;
  }

  clear(): void {
    this.live = this.references;
    this.liveHistory = [];
    this.accepted = [];
    this.failuresOnStroke = 0;
    this.hintShown = false;
  }

  /** Accepted strokes are redrawn on the reference, so the next stroke may follow either that frame or the learner's own. */
  private frames(input: Stroke): Stroke[] {
    const fit = fitDrawing(this.accepted, this.live[0]!.strokes);
    return fit ? [input, applyFit(input, fit)] : [input];
  }

  /** While nothing shows where or how large the kanji is being written, a stroke is also tried moved towards the target and brought to its size. */
  private unplaced(input: Stroke, target: Stroke): Stroke[] {
    if (this.accepted.length > 0) return [];

    const from = centreOf(input);
    const to = centreOf(target);
    const gap = distance(from, to);
    const reach = gap < 1e-6 ? 0 : Math.min(1, tolerance.firstStrokeShift / gap);
    const moved = reach === 0 ? input : translate(input, (to.x - from.x) * reach, (to.y - from.y) * reach);

    const ink = inkLength(input);
    const scale = ink === 0 ? 1 : Math.min(tolerance.maxFitScale, Math.max(SMALLEST_FIRST_STROKE_SCALE, inkLength(target) / ink));
    const sized = scale === 1 ? [] : [scaleAbout(input, from, scale), scaleAbout(moved, centreOf(moved), scale)];
    return reach === 0 ? sized : [moved, ...sized];
  }

  /** The lowest distance over every frame the stroke may be read in; null when it fits the target in none. `reversed` reads it from its end. */
  private fit(frames: Stroke[], target: Stroke | undefined, strokeType: string = '', reversed: boolean = false): number | null {
    if (!target) return null;

    const dot = acceptsTap(target, strokeType, tolerance);
    let best: number | null = null;
    for (const candidate of [...frames, ...this.unplaced(frames[0]!, target)]) {
      const offset = dot ? dotOffset(candidate, target, tolerance) : null;
      const found = offset ?? (isTap(candidate, tolerance) ? null : this.lineDistance(candidate, target, reversed));
      if (found !== null && (best === null || found < best)) best = found;
    }
    return best;
  }

  private lineDistance(input: Stroke, target: Stroke, reversed: boolean): number | null {
    if (directionCosine(input, target, reversed) < tolerance.minDirectionCosine) return null;
    const total = lineTotal(input, target, tolerance, tolerance.maxStrokeDistance, reversed);
    return total <= tolerance.maxStrokeDistance ? total : null;
  }

  private classify(frames: Stroke[], index: number): { mistake: StrokeMistake; drawnIndex: number | null } {
    const drawn = !isTap(frames[0]!, tolerance);

    if (drawn && this.live.some((r) => this.fit(frames, r.strokes[index], r.strokeTypes[index], true) !== null)) {
      return { mistake: 'backwards', drawnIndex: null };
    }

    let merged: number | null = null;
    let later: { reference: WritingReference; index: number; distance: number } | null = null;

    for (const reference of this.live) {
      const joined = drawn ? joinedWithNext(reference, index) : null;
      const both = joined ? this.fit(frames, joined) : null;
      if (both !== null && (merged === null || both < merged)) merged = both;

      for (let candidate = index + 1; candidate < reference.strokes.length; candidate++) {
        const found = this.fit(frames, reference.strokes[candidate], reference.strokeTypes[candidate]);
        if (found !== null && (later === null || found < later.distance)) later = { reference, index: candidate, distance: found };
      }
    }

    if (merged !== null && (later === null || merged < later.distance)) return { mistake: 'merged', drawnIndex: null };
    if (later !== null) return { mistake: 'wrongOrder', drawnIndex: modelIndex(later.reference, later.index) };
    return { mistake: 'misplaced', drawnIndex: null };
  }
}
