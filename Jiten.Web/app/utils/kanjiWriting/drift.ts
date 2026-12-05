import type { Point, Stroke } from './geometry';
import { samplesOf } from './strokeDistance';
import { WRITING_TOLERANCE } from './tolerance';

interface DrawingFit {
  scale: number;
  from: Point;
  to: Point;
}

function meanOf(samples: Float64Array[]): Point {
  let x = 0;
  let y = 0;
  let count = 0;
  for (const xy of samples) {
    for (let i = 0; i < xy.length; i += 2) {
      x += xy[i]!;
      y += xy[i + 1]!;
    }
    count += xy.length / 2;
  }
  return { x: x / count, y: y / count };
}

/** Least-squares translation and uniform scale taking the strokes drawn so far onto the reference strokes they matched. */
export function fitDrawing(drawn: Stroke[], reference: Stroke[]): DrawingFit | null {
  const count = Math.min(drawn.length, reference.length);
  if (count === 0) return null;

  const from = drawn.slice(0, count).map(samplesOf);
  const to = reference.slice(0, count).map(samplesOf);
  const fromMean = meanOf(from);
  const toMean = meanOf(to);

  let cross = 0;
  let spread = 0;
  for (let k = 0; k < count; k++) {
    const a = from[k]!;
    const b = to[k]!;
    for (let i = 0; i < a.length; i += 2) {
      const fx = a[i]! - fromMean.x;
      const fy = a[i + 1]! - fromMean.y;
      cross += fx * (b[i]! - toMean.x) + fy * (b[i + 1]! - toMean.y);
      spread += fx * fx + fy * fy;
    }
  }

  const scale = spread < 1e-6 ? 1 : Math.min(WRITING_TOLERANCE.strict.maxFitScale, Math.max(WRITING_TOLERANCE.strict.minFitScale, cross / spread));
  return { scale, from: fromMean, to: toMean };
}

export function applyFit(stroke: Stroke, fit: DrawingFit): Stroke {
  return stroke.map((p) => ({ x: fit.to.x + (p.x - fit.from.x) * fit.scale, y: fit.to.y + (p.y - fit.from.y) * fit.scale }));
}
