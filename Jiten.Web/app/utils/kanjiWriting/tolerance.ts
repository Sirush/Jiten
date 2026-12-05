export interface WritingTolerance {
  /** Weight of the mean distance from the drawn stroke to the reference, in viewBox units. */
  nearestWeight: number;
  /** Weight of the mean start and end point distance, in viewBox units. */
  endpointWeight: number;
  /** ViewBox units charged per unit of Fréchet distance, which is measured on size-normalised curves. */
  shapeWeight: number;
  /** Weight of the mean distance from the reference to the drawn stroke, in viewBox units: what a stroke drawn too short leaves unwritten. */
  coverageWeight: number;
  /** ViewBox units charged per natural-log unit of length ratio, so half and double the model's length cost the same. */
  lengthWeight: number;
  /** ViewBox units added to both lengths before they are compared, so a short stroke is not judged on its ratio alone. */
  lengthSlack: number;
  /** A stroke passes when its total distance is at or under this. */
  maxStrokeDistance: number;
  /** Start-to-end vectors must agree at least this much for the stroke to count as drawn forwards. */
  minDirectionCosine: number;
  /** How far, in viewBox units, the first stroke of a kanji may sit from its place: nothing yet shows where the kanji is being written. */
  firstStrokeShift: number;
  /** Ink shorter than this is a tap. */
  tapMaxLength: number;
  /** A reference stroke shorter than this takes a tap even when KanjiVG does not class it as a dot. */
  dotMaxLength: number;
  tapMaxDistance: number;
  /** ViewBox units, summed over the strokes, by which a look-alike must fit better than the target to be read in its place. */
  confusableMinGap: number;
  /** Two strokes whose nearest ends are within this many viewBox units can have been written as one. */
  joinMaxGap: number;
  /** A stroke only counts as written inside a joined one when the ink runs within this of it, on average. */
  joinCoverDistance: number;
  /** Cost of pairing ink with a stroke it does not fit, as a multiple of maxStrokeDistance; leaving both unpaired costs twice maxStrokeDistance. */
  unmatchedCostFactor: number;
  /** Ink up to this multiple of dotMaxLength is still read as a dot. */
  dotInkSlack: number;
  /** ViewBox units charged per stroke out of order or backwards when choosing between accepted forms. */
  orderNoteCost: number;
  /** Bounds on how much the strokes drawn so far may rescale the next one. */
  minFitScale: number;
  maxFitScale: number;
  /** Pull towards leaving a finished drawing as it is, as a share of its spread. */
  refitRidge: number;
  /** Most a finished drawing may be widened or narrowed, per axis, to fit the model. */
  refitMaxScale: number;
  refitMaxShear: number;
  /** Shear allowed per paired stroke beyond the first: three strokes say less about the slant of a kanji than ten. */
  refitShearPerStroke: number;
}

export type WritingMode = 'strict' | 'permissive';

const strict: WritingTolerance = {
  nearestWeight: 1,
  endpointWeight: 0.5,
  shapeWeight: 20,
  coverageWeight: 1,
  lengthWeight: 45,
  lengthSlack: 10,
  maxStrokeDistance: 28,
  minDirectionCosine: 0,
  firstStrokeShift: 14,
  tapMaxLength: 4,
  dotMaxLength: 12,
  tapMaxDistance: 12,
  confusableMinGap: 8,
  joinMaxGap: 10,
  joinCoverDistance: 6,
  unmatchedCostFactor: 3,
  dotInkSlack: 1.5,
  orderNoteCost: 0.5,
  minFitScale: 0.6,
  maxFitScale: 1.7,
  refitRidge: 0.05,
  refitMaxScale: 1.45,
  refitMaxShear: 0.3,
  refitShearPerStroke: 0.05,
};

export const WRITING_TOLERANCE: Record<WritingMode, WritingTolerance> = {
  strict,
  permissive: { ...strict, lengthWeight: 55, lengthSlack: 15, maxStrokeDistance: 32, tapMaxDistance: 16 },
};
