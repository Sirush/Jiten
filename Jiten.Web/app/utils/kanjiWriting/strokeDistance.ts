import { centroid, COMPARISON_POINTS, distance, resample, strokeLength, type Point, type Stroke } from './geometry';
import type { WritingTolerance } from './tolerance';

interface StrokeDistance {
  /** Mean distance from the drawn stroke to the reference line. */
  nearest: number;
  /** Mean of the start-to-start and end-to-end distances. */
  endpoints: number;
  /** Fréchet distance between the two curves once position and size are factored out. */
  shape: number;
  /** Mean distance from the reference line to the drawn stroke: what the ink leaves unwritten. */
  coverage: number;
  lengthRatio: number;
  total: number;
}

interface StrokeProfile {
  length: number;
  centre: Point;
  first: Point;
  last: Point;
  /** Five numbers per segment: start x, start y, x extent, y extent, squared length. */
  segments: Float64Array;
  /** COMPARISON_POINTS points evenly spaced along the stroke, as x, y pairs. */
  samples: Float64Array;
  /** The samples with position and size factored out. */
  unit: Float64Array;
}

const SHAPE_ROTATIONS = [0, Math.PI / 32, -Math.PI / 32, Math.PI / 16, -Math.PI / 16].map((angle) => ({ cos: Math.cos(angle), sin: Math.sin(angle) }));

/** Keeps an early exit from dropping a curve that sits exactly on its ceiling. */
const CEILING_SLACK = 1 + 1e-9;

/** Strokes are never mutated once drawn or sampled, so what is derived from one is computed once. */
const profiles = new WeakMap<Stroke, StrokeProfile>();

function profileOf(stroke: Stroke): StrokeProfile {
  const known = profiles.get(stroke);
  if (known) return known;

  const points = resample(stroke);
  const mean = centroid([points]);
  const samples = new Float64Array(points.length * 2);
  const unit = new Float64Array(points.length * 2);
  for (let i = 0; i < points.length; i++) {
    samples[i * 2] = points[i]!.x;
    samples[i * 2 + 1] = points[i]!.y;
    unit[i * 2] = points[i]!.x - mean.x;
    unit[i * 2 + 1] = points[i]!.y - mean.y;
  }

  const end = unit.length - 2;
  let scale = Math.sqrt((unit[0]! * unit[0]! + unit[1]! * unit[1]! + unit[end]! * unit[end]! + unit[end + 1]! * unit[end + 1]!) / 2);
  if (scale < 1e-6) {
    let spread = 0;
    for (let i = 0; i < unit.length; i += 2) spread = spread + unit[i]! * unit[i]! + unit[i + 1]! * unit[i + 1]!;
    scale = Math.sqrt(spread / points.length);
  }
  if (scale >= 1e-6) {
    for (let i = 0; i < unit.length; i++) unit[i] = unit[i]! / scale;
  }

  const segments = new Float64Array(Math.max(0, stroke.length - 1) * 5);
  for (let i = 1; i < stroke.length; i++) {
    const from = stroke[i - 1]!;
    const dx = stroke[i]!.x - from.x;
    const dy = stroke[i]!.y - from.y;
    segments.set([from.x, from.y, dx, dy, dx * dx + dy * dy], (i - 1) * 5);
  }

  const profile: StrokeProfile = {
    length: strokeLength(stroke),
    centre: centroid([stroke]),
    first: stroke[0]!,
    last: stroke[stroke.length - 1]!,
    segments,
    samples,
    unit,
  };
  profiles.set(stroke, profile);
  return profile;
}

function nearestSquared(x: number, y: number, to: StrokeProfile): number {
  const segments = to.segments;
  if (segments.length === 0) return (x - to.first.x) ** 2 + (y - to.first.y) ** 2;

  let nearest = Infinity;
  for (let s = 0; s < segments.length; s += 5) {
    const ax = segments[s]!;
    const ay = segments[s + 1]!;
    const dx = segments[s + 2]!;
    const dy = segments[s + 3]!;
    const lengthSquared = segments[s + 4]!;

    let px = x - ax;
    let py = y - ay;
    if (lengthSquared !== 0) {
      let t = (px * dx + py * dy) / lengthSquared;
      if (t < 0) t = 0;
      else if (t > 1) t = 1;
      px = x - (ax + dx * t);
      py = y - (ay + dy * t);
    }
    const d = px * px + py * py;
    if (d < nearest) nearest = d;
  }
  return nearest;
}

const nearestMeans = new WeakMap<Stroke, WeakMap<Stroke, number>>();

/** Mean distance from points spread evenly along `from` to the line of `to`; kept per pair, since both directions of a stroke share it. */
export function meanNearest(from: Stroke, to: Stroke): number {
  let known = nearestMeans.get(from);
  if (!known) nearestMeans.set(from, (known = new WeakMap()));
  let mean = known.get(to);
  if (mean !== undefined) return mean;

  const samples = profileOf(from).samples;
  const target = profileOf(to);
  let sum = 0;
  for (let i = 0; i < samples.length; i += 2) sum += Math.sqrt(nearestSquared(samples[i]!, samples[i + 1]!, target));
  mean = sum / (samples.length / 2);
  known.set(to, mean);
  return mean;
}

let previousRow = new Float64Array(COMPARISON_POINTS);
let currentRow = new Float64Array(COMPARISON_POINTS);

/** Squared Fréchet distance of `a`, turned by the given rotation, to `b`; Infinity as soon as it is certain to exceed `ceiling`. */
function frechetSquared(a: Float64Array, b: Float64Array, cos: number, sin: number, reversed: boolean, ceiling: number): number {
  const n = a.length / 2;
  const m = b.length / 2;
  if (previousRow.length < m) {
    previousRow = new Float64Array(m);
    currentRow = new Float64Array(m);
  }
  let previous = previousRow;
  let row = currentRow;

  for (let i = 0; i < n; i++) {
    const k = (reversed ? n - 1 - i : i) * 2;
    const ax = a[k]! * cos - a[k + 1]! * sin;
    const ay = a[k]! * sin + a[k + 1]! * cos;
    let lowest = Infinity;

    for (let j = 0; j < m; j++) {
      const dx = ax - b[j * 2]!;
      const dy = ay - b[j * 2 + 1]!;
      const d = dx * dx + dy * dy;

      let reach = d;
      if (i === 0) {
        if (j > 0 && row[j - 1]! > d) reach = row[j - 1]!;
      } else if (j === 0) {
        if (previous[0]! > d) reach = previous[0]!;
      } else {
        let through = previous[j]!;
        if (previous[j - 1]! < through) through = previous[j - 1]!;
        if (row[j - 1]! < through) through = row[j - 1]!;
        if (through > d) reach = through;
      }
      row[j] = reach;
      if (reach < lowest) lowest = reach;
    }

    if (lowest > ceiling) return Infinity;
    [previous, row] = [row, previous];
  }

  return previous[m - 1]!;
}

function flatten(stroke: Stroke): Float64Array {
  const flat = new Float64Array(stroke.length * 2);
  for (let i = 0; i < stroke.length; i++) {
    flat[i * 2] = stroke[i]!.x;
    flat[i * 2 + 1] = stroke[i]!.y;
  }
  return flat;
}

export function frechetDistance(a: Stroke, b: Stroke): number {
  return Math.sqrt(frechetSquared(flatten(a), flatten(b), 1, 0, false, Infinity));
}

/** Infinity when no rotation brings the shapes within `ceiling`. */
function shapeBetween(input: StrokeProfile, reference: StrokeProfile, reversed: boolean, ceiling: number): number {
  let best = ceiling * ceiling * CEILING_SLACK;
  let found = Infinity;
  for (const { cos, sin } of SHAPE_ROTATIONS) {
    const d = frechetSquared(input.unit, reference.unit, cos, sin, reversed, best);
    if (d < found) {
      found = d;
      best = d;
    }
  }
  return Math.sqrt(found);
}

/** How far the drawn curve is from the reference curve in shape alone, tolerating a slight tilt. */
export function shapeDistance(input: Stroke, reference: Stroke): number {
  return shapeBetween(profileOf(input), profileOf(reference), false, Infinity);
}

function endpointDistance(input: StrokeProfile, reference: StrokeProfile, reversed: boolean): number {
  return reversed
    ? (distance(input.last, reference.first) + distance(input.first, reference.last)) / 2
    : (distance(input.first, reference.first) + distance(input.last, reference.last)) / 2;
}

function lengthRatio(input: StrokeProfile, reference: StrokeProfile): number {
  return reference.length === 0 ? 1 : input.length / reference.length;
}

/** Everything but the shape, which costs the most to measure and so is added last. */
function placement(input: StrokeProfile, reference: StrokeProfile, nearest: number, coverage: number, endpoints: number, tolerance: WritingTolerance): number {
  return (
    tolerance.nearestWeight * nearest +
    tolerance.coverageWeight * coverage +
    tolerance.endpointWeight * endpoints +
    tolerance.lengthWeight * Math.abs(Math.log((input.length + tolerance.lengthSlack) / (reference.length + tolerance.lengthSlack)))
  );
}

/** The total of strokeDistance, or Infinity once it is certain to exceed `ceiling`; `reversed` reads the input from its end. */
export function lineTotal(input: Stroke, reference: Stroke, tolerance: WritingTolerance, ceiling: number = Infinity, reversed: boolean = false): number {
  const drawn = profileOf(input);
  const target = profileOf(reference);
  const nearest = meanNearest(input, reference);
  const coverage = meanNearest(reference, input);
  const endpoints = endpointDistance(drawn, target, reversed);

  const placed = placement(drawn, target, nearest, coverage, endpoints, tolerance);
  if (placed > ceiling) return Infinity;

  const shape = shapeBetween(drawn, target, reversed, tolerance.shapeWeight > 0 ? (ceiling - placed) / tolerance.shapeWeight : Infinity);
  return shape === Infinity ? Infinity : placed + tolerance.shapeWeight * shape;
}

/** Both strokes must already share one frame: normalise the whole drawing first, never a single stroke. */
export function strokeDistance(input: Stroke, reference: Stroke, tolerance: WritingTolerance): StrokeDistance {
  const drawn = profileOf(input);
  const target = profileOf(reference);
  const nearest = meanNearest(input, reference);
  const coverage = meanNearest(reference, input);
  const endpoints = endpointDistance(drawn, target, false);
  const shape = shapeBetween(drawn, target, false, Infinity);

  return {
    nearest,
    endpoints,
    shape,
    coverage,
    lengthRatio: lengthRatio(drawn, target),
    total: placement(drawn, target, nearest, coverage, endpoints, tolerance) + tolerance.shapeWeight * shape,
  };
}

/** 1 when both strokes run the same way, -1 when one is drawn backwards. A stroke that ends where it starts has no direction and returns 1. */
export function directionCosine(input: Stroke, reference: Stroke): number {
  const ax = input[input.length - 1]!.x - input[0]!.x;
  const ay = input[input.length - 1]!.y - input[0]!.y;
  const bx = reference[reference.length - 1]!.x - reference[0]!.x;
  const by = reference[reference.length - 1]!.y - reference[0]!.y;
  const lengths = Math.sqrt(ax * ax + ay * ay) * Math.sqrt(bx * bx + by * by);
  return lengths < 1e-6 ? 1 : (ax * bx + ay * by) / lengths;
}

export function inkLength(stroke: Stroke): number {
  return profileOf(stroke).length;
}

export function isTap(input: Stroke, tolerance: WritingTolerance): boolean {
  return inkLength(input) < tolerance.tapMaxLength;
}

export function acceptsTap(reference: Stroke, strokeType: string, tolerance: WritingTolerance): boolean {
  return strokeType.startsWith('㇔') || inkLength(reference) < tolerance.dotMaxLength;
}

/** How far the middle of the ink lands from the reference line. */
export function tapOffset(input: Stroke, reference: Stroke): number {
  const centre = profileOf(input).centre;
  return Math.sqrt(nearestSquared(centre.x, centre.y, profileOf(reference)));
}

/** A tap has no shape or direction, so it is judged on where it lands. */
export function tapMatches(input: Stroke, reference: Stroke, strokeType: string, tolerance: WritingTolerance): boolean {
  return acceptsTap(reference, strokeType, tolerance) && tapOffset(input, reference) <= tolerance.tapMaxDistance;
}

export function centreOf(stroke: Stroke): Point {
  return profileOf(stroke).centre;
}

export function isDotInk(input: Stroke, tolerance: WritingTolerance): boolean {
  return inkLength(input) <= tolerance.dotMaxLength * tolerance.dotInkSlack;
}

/** How far dot-sized ink lands from a dot stroke, which is all a dot is judged on: learners tap it, flick it or pull it in any direction. Null when the ink is longer than a dot or lands too far. */
export function dotOffset(input: Stroke, dot: Stroke, tolerance: WritingTolerance): number | null {
  const tapped = isTap(input, tolerance);
  if (!tapped && !isDotInk(input, tolerance)) return null;
  const offset = tapped ? tapOffset(input, dot) : distance(centreOf(input), centreOf(dot));
  return offset <= tolerance.tapMaxDistance ? offset : null;
}
