export interface WritingTolerance {
  /** Weight of the mean distance from the drawn stroke to the reference, in viewBox units. */
  nearestWeight: number;
  /** Weight of the mean start and end point distance, in viewBox units. */
  endpointWeight: number;
  /** ViewBox units charged per unit of Fréchet distance, which is measured on size-normalised curves. */
  shapeWeight: number;
  /** Added when the drawn stroke is shorter or longer than the reference beyond the two ratios. */
  lengthPenalty: number;
  minLengthRatio: number;
  maxLengthRatio: number;
  /** A stroke passes when its total distance is at or under this. */
  maxStrokeDistance: number;
  /** Start-to-end vectors must agree at least this much for the stroke to count as drawn forwards. */
  minDirectionCosine: number;
  /** Ink shorter than this is a tap. */
  tapMaxLength: number;
  /** A reference stroke shorter than this takes a tap even when KanjiVG does not class it as a dot. */
  dotMaxLength: number;
  tapMaxDistance: number;
  /** How much better a look-alike must fit than the target before the drawing is read as the look-alike. */
  confusableMargin: number;
}

export type WritingMode = 'strict' | 'permissive';

export const WRITING_TOLERANCE: Record<WritingMode, WritingTolerance> = {
  strict: {
    nearestWeight: 1,
    endpointWeight: 0.5,
    shapeWeight: 20,
    lengthPenalty: 20,
    minLengthRatio: 0.4,
    maxLengthRatio: 2.5,
    maxStrokeDistance: 22,
    minDirectionCosine: 0,
    tapMaxLength: 4,
    dotMaxLength: 12,
    tapMaxDistance: 12,
    confusableMargin: 0.15,
  },
  permissive: {
    nearestWeight: 1,
    endpointWeight: 0.5,
    shapeWeight: 20,
    lengthPenalty: 20,
    minLengthRatio: 0.4,
    maxLengthRatio: 2.5,
    maxStrokeDistance: 28,
    minDirectionCosine: 0,
    tapMaxLength: 4,
    dotMaxLength: 12,
    tapMaxDistance: 16,
    confusableMargin: 0.15,
  },
};
