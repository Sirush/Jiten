import { distance, resample, reverseStroke, type Point, type Stroke } from './geometry';
import { WRITING_TOLERANCE } from './tolerance';

const tolerance = WRITING_TOLERANCE.permissive;
const SAMPLES = 8;
const ROUNDS = 3;

/** Two strokes leave the proportions of a drawing undefined. */
const MIN_PAIRS = 3;

interface Fit {
  xx: number;
  xy: number;
  yx: number;
  yy: number;
  from: Point;
  to: Point;
}

interface Pair {
  drawn: Stroke;
  target: Stroke;
}

const clamp = (value: number, limit: number) => Math.min(limit, Math.max(-limit, value));
const clampScale = (value: number) => Math.min(tolerance.refitMaxScale, Math.max(1 / tolerance.refitMaxScale, value));

const fitPoint = (fit: Fit, p: Point): Point => {
  const x = p.x - fit.from.x;
  const y = p.y - fit.from.y;
  return { x: fit.xx * x + fit.xy * y + fit.to.x, y: fit.yx * x + fit.yy * y + fit.to.y };
};

function samplePair(drawn: Stroke, target: Stroke): Pair {
  const a = resample(drawn, SAMPLES);
  const b = resample(target, SAMPLES);
  const last = SAMPLES - 1;
  const forwards = distance(a[0]!, b[0]!) + distance(a[last]!, b[last]!);
  const backwards = distance(a[0]!, b[last]!) + distance(a[last]!, b[0]!);
  return { drawn: a, target: backwards < forwards ? reverseStroke(b) : b };
}

function leastSquares(pairs: Pair[], weights: number[], maxShear: number): Fit | null {
  let total = 0;
  const from = { x: 0, y: 0 };
  const to = { x: 0, y: 0 };
  const each = (visit: (p: Point, q: Point, weight: number) => void) =>
    pairs.forEach(({ drawn, target }, k) => drawn.forEach((p, i) => visit(p, target[i]!, weights[k]!)));

  each((p, q, w) => {
    total += w;
    from.x += w * p.x;
    from.y += w * p.y;
    to.x += w * q.x;
    to.y += w * q.y;
  });
  for (const mean of [from, to]) {
    mean.x /= total;
    mean.y /= total;
  }

  let sxx = 0;
  let sxy = 0;
  let syy = 0;
  let txx = 0;
  let txy = 0;
  let tyx = 0;
  let tyy = 0;
  each((p, q, w) => {
    const x = p.x - from.x;
    const y = p.y - from.y;
    const tx = q.x - to.x;
    const ty = q.y - to.y;
    sxx += w * x * x;
    sxy += w * x * y;
    syy += w * y * y;
    txx += w * tx * x;
    txy += w * tx * y;
    tyx += w * ty * x;
    tyy += w * ty * y;
  });

  const ridge = (tolerance.refitRidge * (sxx + syy)) / 2;
  sxx += ridge;
  syy += ridge;
  txx += ridge;
  tyy += ridge;
  const determinant = sxx * syy - sxy * sxy;
  if (determinant < 1e-6) return null;

  return {
    xx: clampScale((txx * syy - txy * sxy) / determinant),
    xy: clamp((txy * sxx - txx * sxy) / determinant, maxShear),
    yx: clamp((tyx * syy - tyy * sxy) / determinant, maxShear),
    yy: clampScale((tyy * sxx - tyx * sxy) / determinant),
    from,
    to,
  };
}

/** Takes the proportions and slant of the drawing as a whole onto the reference; a stroke far off its place pulls less, so it stays off. Null when too few strokes are paired. */
export function refitDrawing(drawing: Stroke[], reference: Stroke[], paired: [input: number, target: number][]): Stroke[] | null {
  if (paired.length < MIN_PAIRS) return null;

  const pairs = paired.map(([input, target]) => samplePair(drawing[input]!, reference[target]!));
  const maxShear = Math.min(tolerance.refitMaxShear, tolerance.refitShearPerStroke * (pairs.length - 1));
  let weights = pairs.map(() => 1);
  let fit: Fit | null = null;

  for (let round = 0; round < ROUNDS; round++) {
    const next = leastSquares(pairs, weights, maxShear);
    if (!next) return null;
    fit = next;
    const residuals = pairs.map(({ drawn, target }) => drawn.reduce((sum, p, i) => sum + distance(fitPoint(next, p), target[i]!), 0) / SAMPLES);
    const typical = [...residuals].sort((a, b) => a - b)[Math.floor(residuals.length / 2)]! + 1;
    weights = residuals.map((r) => 1 / (1 + (r / (2 * typical)) ** 2));
  }

  return drawing.map((stroke) => stroke.map((p) => fitPoint(fit!, p)));
}
