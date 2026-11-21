export interface Point {
  x: number;
  y: number;
}

export type Stroke = Point[];

export interface Box {
  minX: number;
  minY: number;
  maxX: number;
  maxY: number;
  width: number;
  height: number;
}

/** Side of the KanjiVG viewBox; every coordinate in this module is in these units. */
export const WRITING_BOX = 109;

export const COMPARISON_POINTS = 32;

export function distance(a: Point, b: Point): number {
  const dx = a.x - b.x;
  const dy = a.y - b.y;
  return Math.sqrt(dx * dx + dy * dy);
}

const pointStrings = new WeakMap<Stroke, string>();

export function formatPoint(point: Point): string {
  return `${point.x.toFixed(2)},${point.y.toFixed(2)}`;
}

/** The `points` attribute of an SVG polyline; kept per stroke, since a finished stroke never changes. */
export function toPoints(stroke: Stroke): string {
  let points = pointStrings.get(stroke);
  if (points === undefined) pointStrings.set(stroke, (points = stroke.map(formatPoint).join(" ")));
  return points;
}

export function strokeLength(stroke: Stroke): number {
  let length = 0;
  for (let i = 1; i < stroke.length; i++) length += distance(stroke[i - 1]!, stroke[i]!);
  return length;
}

function pointsAlong(stroke: Stroke, count: number): Stroke {
  const travelled = [0];
  for (let i = 1; i < stroke.length; i++) travelled.push(travelled[i - 1]! + distance(stroke[i - 1]!, stroke[i]!));

  const total = travelled[travelled.length - 1]!;
  if (total === 0 || count === 1) return Array.from({ length: count }, () => ({ ...stroke[0]! }));

  const points: Stroke = [];
  let segment = 1;
  for (let i = 0; i < count; i++) {
    const target = (total * i) / (count - 1);
    while (segment < stroke.length - 1 && travelled[segment]! < target) segment++;

    const from = stroke[segment - 1]!;
    const to = stroke[segment]!;
    const span = travelled[segment]! - travelled[segment - 1]!;
    const t = span === 0 ? 0 : Math.min(1, (target - travelled[segment - 1]!) / span);
    points.push({ x: from.x + (to.x - from.x) * t, y: from.y + (to.y - from.y) * t });
  }
  return points;
}

export function resample(stroke: Stroke, count: number = COMPARISON_POINTS): Stroke {
  if (stroke.length === 0) return [];
  return pointsAlong(stroke, count);
}

/** Points no further apart than `step`, always keeping both ends. */
export function resampleByStep(stroke: Stroke, step: number): Stroke {
  if (stroke.length === 0) return [];
  return pointsAlong(stroke, Math.max(2, Math.ceil(strokeLength(stroke) / step) + 1));
}

export function boundingBox(strokes: Stroke[]): Box {
  let minX = Infinity;
  let minY = Infinity;
  let maxX = -Infinity;
  let maxY = -Infinity;
  for (const stroke of strokes) {
    for (const point of stroke) {
      if (point.x < minX) minX = point.x;
      if (point.y < minY) minY = point.y;
      if (point.x > maxX) maxX = point.x;
      if (point.y > maxY) maxY = point.y;
    }
  }
  return { minX, minY, maxX, maxY, width: maxX - minX, height: maxY - minY };
}

/** Weighted by ink length, so a densely sampled stroke pulls no harder than a sparse one. */
export function centroid(strokes: Stroke[]): Point {
  let x = 0;
  let y = 0;
  let weight = 0;
  let pointCount = 0;
  let plainX = 0;
  let plainY = 0;

  for (const stroke of strokes) {
    for (let i = 0; i < stroke.length; i++) {
      const point = stroke[i]!;
      plainX += point.x;
      plainY += point.y;
      pointCount++;
      if (i === 0) continue;
      const previous = stroke[i - 1]!;
      const length = distance(previous, point);
      x += ((previous.x + point.x) / 2) * length;
      y += ((previous.y + point.y) / 2) * length;
      weight += length;
    }
  }

  if (weight > 0) return { x: x / weight, y: y / weight };
  return pointCount === 0 ? { x: 0, y: 0 } : { x: plainX / pointCount, y: plainY / pointCount };
}

export function translate(stroke: Stroke, dx: number, dy: number): Stroke {
  return stroke.map((p) => ({ x: p.x + dx, y: p.y + dy }));
}

export function scaleAbout(stroke: Stroke, origin: Point, factor: number): Stroke {
  return stroke.map((p) => ({ x: origin.x + (p.x - origin.x) * factor, y: origin.y + (p.y - origin.y) * factor }));
}

export function reverseStroke(stroke: Stroke): Stroke {
  return [...stroke].reverse();
}

export function joinStrokes(first: Stroke, second: Stroke): Stroke {
  return [...first, ...second];
}

/** Drops touch tremor: points closer than `minGap` to the last kept one. The final point always stays. */
export function dropTremor(points: Stroke, minGap = 0.5): Stroke {
  if (points.length < 2) return [...points];

  const kept: Stroke = [points[0]!];
  for (let i = 1; i < points.length - 1; i++) {
    if (distance(kept[kept.length - 1]!, points[i]!) >= minGap) kept.push(points[i]!);
  }

  const last = points[points.length - 1]!;
  if (kept.length > 1 && distance(kept[kept.length - 1]!, last) < minGap) kept.pop();
  kept.push(last);
  return kept;
}

function distanceToSegment(point: Point, a: Point, b: Point): number {
  const dx = b.x - a.x;
  const dy = b.y - a.y;
  const lengthSquared = dx * dx + dy * dy;
  if (lengthSquared === 0) return distance(point, a);

  const t = Math.max(0, Math.min(1, ((point.x - a.x) * dx + (point.y - a.y) * dy) / lengthSquared));
  const px = point.x - (a.x + dx * t);
  const py = point.y - (a.y + dy * t);
  return Math.sqrt(px * px + py * py);
}

export function distanceToStroke(point: Point, stroke: Stroke): number {
  if (stroke.length === 1) return distance(point, stroke[0]!);

  let nearest = Infinity;
  for (let i = 1; i < stroke.length; i++) {
    const d = distanceToSegment(point, stroke[i - 1]!, stroke[i]!);
    if (d < nearest) nearest = d;
  }
  return nearest;
}
