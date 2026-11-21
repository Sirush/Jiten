import { resample, type Point, type Stroke } from './geometry';
import { WRITING_TOLERANCE } from './tolerance';

interface DrawingFit {
  scale: number;
  from: Point;
  to: Point;
}

/** Least-squares translation and uniform scale taking the strokes drawn so far onto the reference strokes they matched. */
export function fitDrawing(drawn: Stroke[], reference: Stroke[]): DrawingFit | null {
  const count = Math.min(drawn.length, reference.length);
  if (count === 0) return null;

  const from: Point[] = [];
  const to: Point[] = [];
  for (let i = 0; i < count; i++) {
    from.push(...resample(drawn[i]!));
    to.push(...resample(reference[i]!));
  }

  const mean = (points: Point[]): Point => ({
    x: points.reduce((sum, p) => sum + p.x, 0) / points.length,
    y: points.reduce((sum, p) => sum + p.y, 0) / points.length,
  });
  const fromMean = mean(from);
  const toMean = mean(to);

  let cross = 0;
  let spread = 0;
  for (let i = 0; i < from.length; i++) {
    const fx = from[i]!.x - fromMean.x;
    const fy = from[i]!.y - fromMean.y;
    cross += fx * (to[i]!.x - toMean.x) + fy * (to[i]!.y - toMean.y);
    spread += fx * fx + fy * fy;
  }

  const scale = spread < 1e-6 ? 1 : Math.min(WRITING_TOLERANCE.strict.maxFitScale, Math.max(WRITING_TOLERANCE.strict.minFitScale, cross / spread));
  return { scale, from: fromMean, to: toMean };
}

export function applyFit(stroke: Stroke, fit: DrawingFit): Stroke {
  return stroke.map((p) => ({ x: fit.to.x + (p.x - fit.from.x) * fit.scale, y: fit.to.y + (p.y - fit.from.y) * fit.scale }));
}
