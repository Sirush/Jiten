import { applyFit, fitDrawing } from './drift';
import { centroid, joinStrokes, reverseStroke, translate, type Stroke } from './geometry';
import type { WritingReference } from './reference';
import { directionCosine, isTap, strokeDistance, tapMatches } from './strokeDistance';
import { WRITING_TOLERANCE, type WritingTolerance } from './tolerance';

export type StrokeMistake = 'backwards' | 'wrongOrder' | 'merged' | 'misplaced';

export type StrokeVerdict =
  | { accepted: true; strokeIndex: number; complete: boolean }
  | {
      accepted: false;
      mistake: StrokeMistake;
      /** The stroke that was expected. */
      strokeIndex: number;
      /** For wrongOrder, the later stroke that was drawn. */
      drawnIndex: number | null;
    };

export const FAILURES_BEFORE_HINT = 3;
const MIN_STROKES_FOR_FIT = 1;

/** One kanji being written stroke by stroke against every accepted reference at once. */
export class StrictAttempt {
  private readonly references: WritingReference[];
  private readonly tolerance: WritingTolerance;
  private live: WritingReference[];
  private liveHistory: WritingReference[][] = [];
  private accepted: Stroke[] = [];
  private failuresOnStroke = 0;
  private failedStrokes = new Set<number>();
  private hintedStrokes = new Set<number>();
  private kinds = new Set<StrokeMistake>();

  constructor(references: WritingReference[], tolerance: WritingTolerance = WRITING_TOLERANCE.strict) {
    if (references.length === 0) throw new Error('A strict attempt needs at least one reference');
    this.references = references;
    this.tolerance = tolerance;
    this.live = references;
  }

  /** The reference the accepted strokes are drawn from: the base file while it still explains them. */
  get shown(): WritingReference {
    return this.finished ?? this.live[0]!;
  }

  get acceptedCount(): number {
    return this.accepted.length;
  }

  /** The learner's own ink for the accepted strokes. */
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

  get errorKinds(): StrokeMistake[] {
    return [...this.kinds];
  }

  get hintVisible(): boolean {
    return this.hintedStrokes.has(this.accepted.length) && this.failuresOnStroke >= FAILURES_BEFORE_HINT;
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
    if (input.length === 0 || this.complete) return { accepted: false, mistake: 'misplaced', strokeIndex: index, drawnIndex: null };

    const frames = this.frames(input);
    const fitsAny = (reference: WritingReference, strokeIndex: number) =>
      [...frames, ...this.placedOnFirstStroke(input, reference)].some((frame) => this.fits(frame, reference, strokeIndex));

    const matching = this.live.filter((reference) => fitsAny(reference, index));
    if (matching.length > 0) {
      this.liveHistory.push(this.live);
      this.live = matching;
      this.accepted.push(input);
      this.failuresOnStroke = 0;
      return { accepted: true, strokeIndex: index, complete: this.complete };
    }

    const { mistake, drawnIndex } = this.classify(frames, index);
    this.failuresOnStroke++;
    this.failedStrokes.add(index);
    this.kinds.add(mistake);
    if (this.failuresOnStroke >= FAILURES_BEFORE_HINT) this.hintedStrokes.add(index);
    return { accepted: false, mistake, strokeIndex: index, drawnIndex };
  }

  /** Takes back the last accepted stroke. Mistakes and hints already counted stay counted. */
  undo(): boolean {
    const previous = this.liveHistory.pop();
    if (!previous) return false;
    this.live = previous;
    this.accepted.pop();
    this.failuresOnStroke = 0;
    return true;
  }

  clear(): void {
    this.live = this.references;
    this.liveHistory = [];
    this.accepted = [];
    this.failuresOnStroke = 0;
  }

  /** Accepted strokes are redrawn on the reference, so the next stroke may follow either that frame or the learner's own. */
  private frames(input: Stroke): Stroke[] {
    if (this.accepted.length < MIN_STROKES_FOR_FIT) return [input];
    const fit = fitDrawing(this.accepted, this.live[0]!.strokes);
    return fit ? [input, applyFit(input, fit)] : [input];
  }

  /** Nothing is drawn yet to show where the learner is placing the kanji, so the first stroke is also tried moved towards its place. */
  private placedOnFirstStroke(input: Stroke, reference: WritingReference): Stroke[] {
    const target = reference.strokes[0];
    if (this.accepted.length > 0 || !target) return [];

    const from = centroid([input]);
    const to = centroid([target]);
    const gap = Math.hypot(to.x - from.x, to.y - from.y);
    if (gap < 1e-6) return [];

    const reach = Math.min(1, this.tolerance.firstStrokeShift / gap);
    return [translate(input, (to.x - from.x) * reach, (to.y - from.y) * reach)];
  }

  private fits(input: Stroke, reference: WritingReference, index: number): boolean {
    return this.fitDistance(input, reference, index) !== null;
  }

  /** Null when the stroke does not fit. */
  private fitDistance(input: Stroke, reference: WritingReference, index: number): number | null {
    const target = reference.strokes[index];
    if (!target) return null;
    if (isTap(input, this.tolerance)) return tapMatches(input, target, reference.strokeTypes[index] ?? '', this.tolerance) ? 0 : null;
    return this.lineDistance(input, target);
  }

  private lineDistance(input: Stroke, target: Stroke): number | null {
    if (directionCosine(input, target) < this.tolerance.minDirectionCosine) return null;
    const total = strokeDistance(input, target, this.tolerance).total;
    return total <= this.tolerance.maxStrokeDistance ? total : null;
  }

  private classify(frames: Stroke[], index: number): { mistake: StrokeMistake; drawnIndex: number | null } {
    const drawn = isTap(frames[0]!, this.tolerance) ? null : frames;

    if (drawn && this.live.some((r) => drawn.some((frame) => this.fits(reverseStroke(frame), r, index)))) {
      return { mistake: 'backwards', drawnIndex: null };
    }

    let merged: number | null = null;
    let later: { index: number; distance: number } | null = null;

    for (const reference of this.live) {
      const current = reference.strokes[index];
      const next = reference.strokes[index + 1];
      for (const frame of current && next && drawn ? drawn : []) {
        const distance = this.lineDistance(frame, joinStrokes(current!, next!));
        if (distance !== null && (merged === null || distance < merged)) merged = distance;
      }

      for (let candidate = index + 1; candidate < reference.strokes.length; candidate++) {
        for (const frame of frames) {
          const distance = this.fitDistance(frame, reference, candidate);
          if (distance !== null && (later === null || distance < later.distance)) later = { index: candidate, distance };
        }
      }
    }

    if (merged !== null && (later === null || merged < later.distance)) return { mistake: 'merged', drawnIndex: null };
    if (later !== null) return { mistake: 'wrongOrder', drawnIndex: later.index };
    return { mistake: 'misplaced', drawnIndex: null };
  }
}
