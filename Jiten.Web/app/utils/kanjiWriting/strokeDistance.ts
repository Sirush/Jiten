import { centroid, distance, distanceToStroke, resample, strokeLength, type Point, type Stroke } from './geometry';
import type { WritingTolerance } from './tolerance';

export interface StrokeDistance {
  /** Mean distance from the drawn stroke to the reference line. */
  nearest: number;
  /** Mean of the start-to-start and end-to-end distances. */
  endpoints: number;
  /** Fréchet distance between the two curves once position and size are factored out. */
  shape: number;
  lengthRatio: number;
  total: number;
}

const SHAPE_ROTATIONS = [0, Math.PI / 32, -Math.PI / 32, Math.PI / 16, -Math.PI / 16];

function unitCurve(stroke: Stroke): Stroke {
  const points = resample(stroke);
  const mean = centroid([points]);
  const centred = points.map((p) => ({ x: p.x - mean.x, y: p.y - mean.y }));

  const first = centred[0]!;
  const last = centred[centred.length - 1]!;
  let scale = Math.sqrt((first.x * first.x + first.y * first.y + last.x * last.x + last.y * last.y) / 2);
  if (scale < 1e-6) scale = Math.sqrt(centred.reduce((sum, p) => sum + p.x * p.x + p.y * p.y, 0) / centred.length);
  if (scale < 1e-6) return centred;

  return centred.map((p) => ({ x: p.x / scale, y: p.y / scale }));
}

function rotate(stroke: Stroke, angle: number): Stroke {
  const cos = Math.cos(angle);
  const sin = Math.sin(angle);
  return stroke.map((p) => ({ x: p.x * cos - p.y * sin, y: p.x * sin + p.y * cos }));
}

export function frechetDistance(a: Stroke, b: Stroke): number {
  let previous = new Float64Array(b.length);
  let row = new Float64Array(b.length);

  for (let i = 0; i < a.length; i++) {
    for (let j = 0; j < b.length; j++) {
      const d = distance(a[i]!, b[j]!);
      if (i === 0 && j === 0) row[j] = d;
      else if (i === 0) row[j] = Math.max(row[j - 1]!, d);
      else if (j === 0) row[j] = Math.max(previous[j]!, d);
      else row[j] = Math.max(Math.min(previous[j]!, previous[j - 1]!, row[j - 1]!), d);
    }
    [previous, row] = [row, previous];
  }

  return previous[b.length - 1]!;
}

/** How far the drawn curve is from the reference curve in shape alone, tolerating a slight tilt. */
export function shapeDistance(input: Stroke, reference: Stroke): number {
  const a = unitCurve(input);
  const b = unitCurve(reference);
  return Math.min(...SHAPE_ROTATIONS.map((angle) => frechetDistance(rotate(a, angle), b)));
}

/** Both strokes must already share one frame: normalise the whole drawing first, never a single stroke. */
export function strokeDistance(input: Stroke, reference: Stroke, tolerance: WritingTolerance): StrokeDistance {
  const drawn = resample(input);
  const nearest = drawn.reduce((sum, p) => sum + distanceToStroke(p, reference), 0) / drawn.length;
  const endpoints = (distance(input[0]!, reference[0]!) + distance(input[input.length - 1]!, reference[reference.length - 1]!)) / 2;
  const shape = shapeDistance(input, reference);

  const referenceLength = strokeLength(reference);
  const inputLength = strokeLength(input);
  const lengthRatio = referenceLength === 0 ? 1 : inputLength / referenceLength;
  const wrongLength =
    Math.abs(inputLength - referenceLength) > tolerance.lengthSlack && (lengthRatio < tolerance.minLengthRatio || lengthRatio > tolerance.maxLengthRatio);
  const lengthPenalty = wrongLength ? tolerance.lengthPenalty : 0;

  return {
    nearest,
    endpoints,
    shape,
    lengthRatio,
    total: tolerance.nearestWeight * nearest + tolerance.endpointWeight * endpoints + tolerance.shapeWeight * shape + lengthPenalty,
  };
}

function span(stroke: Stroke): Point {
  const first = stroke[0]!;
  const last = stroke[stroke.length - 1]!;
  return { x: last.x - first.x, y: last.y - first.y };
}

/** 1 when both strokes run the same way, -1 when one is drawn backwards. A stroke that ends where it starts has no direction and returns 1. */
export function directionCosine(input: Stroke, reference: Stroke): number {
  const a = span(input);
  const b = span(reference);
  const lengths = Math.hypot(a.x, a.y) * Math.hypot(b.x, b.y);
  return lengths < 1e-6 ? 1 : (a.x * b.x + a.y * b.y) / lengths;
}

export function isTap(input: Stroke, tolerance: WritingTolerance): boolean {
  return strokeLength(input) < tolerance.tapMaxLength;
}

export function acceptsTap(reference: Stroke, strokeType: string, tolerance: WritingTolerance): boolean {
  return strokeType.startsWith('㇔') || strokeLength(reference) < tolerance.dotMaxLength;
}

/** A tap has no shape or direction, so it is judged on where it lands. */
export function tapMatches(input: Stroke, reference: Stroke, strokeType: string, tolerance: WritingTolerance): boolean {
  return acceptsTap(reference, strokeType, tolerance) && distanceToStroke(centroid([input]), reference) <= tolerance.tapMaxDistance;
}
