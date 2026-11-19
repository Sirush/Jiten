import { applyFit, fitDrawing } from './drift';
import { joinStrokes, reverseStroke, type Stroke } from './geometry';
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
const MIN_STROKES_FOR_FIT = 2;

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
    const fitsAny = (reference: WritingReference, strokeIndex: number) => frames.some((frame) => this.fits(frame, reference, strokeIndex));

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

  private fits(input: Stroke, reference: WritingReference, index: number): boolean {
    const target = reference.strokes[index];
    if (!target) return false;
    if (isTap(input, this.tolerance)) return tapMatches(input, target, reference.strokeTypes[index] ?? '', this.tolerance);
    return this.fitsLine(input, target);
  }

  private fitsLine(input: Stroke, target: Stroke): boolean {
    return (
      directionCosine(input, target) >= this.tolerance.minDirectionCosine &&
      strokeDistance(input, target, this.tolerance).total <= this.tolerance.maxStrokeDistance
    );
  }

  private classify(frames: Stroke[], index: number): { mistake: StrokeMistake; drawnIndex: number | null } {
    const drawn = isTap(frames[0]!, this.tolerance) ? null : frames;

    if (drawn && this.live.some((r) => drawn.some((frame) => this.fits(reverseStroke(frame), r, index)))) {
      return { mistake: 'backwards', drawnIndex: null };
    }

    for (const reference of this.live) {
      for (let later = index + 1; later < reference.strokes.length; later++) {
        if (frames.some((frame) => this.fits(frame, reference, later))) return { mistake: 'wrongOrder', drawnIndex: later };
      }
    }

    if (drawn) {
      for (const reference of this.live) {
        const current = reference.strokes[index];
        const next = reference.strokes[index + 1];
        if (current && next && drawn.some((frame) => this.fitsLine(frame, joinStrokes(current, next)))) {
          return { mistake: 'merged', drawnIndex: null };
        }
      }
    }

    return { mistake: 'misplaced', drawnIndex: null };
  }
}
