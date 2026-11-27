import { describe, expect, it } from 'vitest';
import {
  boundingBox,
  centroid,
  COMPARISON_POINTS,
  distance,
  dropTremor,
  resample,
  resampleByStep,
  strokeLength,
  type Stroke,
} from '../../app/utils/kanjiWriting/geometry';
import { normaliseDrawing } from '../../app/utils/kanjiWriting/normalise';
import { meanNearest } from '../../app/utils/kanjiWriting/strokeDistance';
import { strokesOf, transformed } from './fixture';

const line = (x1: number, y1: number, x2: number, y2: number): Stroke => [
  { x: x1, y: y1 },
  { x: x2, y: y2 },
];

describe('resample', () => {
  it('returns evenly spaced points and keeps both ends', () => {
    const bent: Stroke = [
      { x: 0, y: 0 },
      { x: 30, y: 0 },
      { x: 30, y: 1 },
      { x: 30, y: 32 },
    ];
    const points = resample(bent);

    expect(points).toHaveLength(COMPARISON_POINTS);
    expect(points[0]).toEqual({ x: 0, y: 0 });
    expect(points.at(-1)).toEqual({ x: 30, y: 32 });
    expect(strokeLength(points)).toBeCloseTo(62, 0);
    for (let i = 1; i < points.length; i++) expect(distance(points[i - 1]!, points[i]!)).toBeLessThanOrEqual(2.0001);
  });

  it('turns a single point into copies of it', () => {
    expect(resample([{ x: 4, y: 5 }], 3)).toEqual([
      { x: 4, y: 5 },
      { x: 4, y: 5 },
      { x: 4, y: 5 },
    ]);
    expect(resample([])).toEqual([]);
  });

  it('samples by step without overshooting the end', () => {
    const points = resampleByStep(line(0, 0, 9, 0), 2);

    expect(points).toHaveLength(6);
    expect(points.at(-1)).toEqual({ x: 9, y: 0 });
  });
});

describe('dropTremor', () => {
  it('drops points bunched under the gap and always ends on the last one', () => {
    const jittery: Stroke = [
      { x: 0, y: 0 },
      { x: 0.1, y: 0 },
      { x: 0.2, y: 0.1 },
      { x: 1, y: 0 },
      { x: 1.2, y: 0 },
      { x: 1.3, y: 0 },
    ];

    expect(dropTremor(jittery)).toEqual([
      { x: 0, y: 0 },
      { x: 1.3, y: 0 },
    ]);
    expect(dropTremor([...jittery, { x: 3, y: 0 }])).toEqual([
      { x: 0, y: 0 },
      { x: 1, y: 0 },
      { x: 3, y: 0 },
    ]);
  });

  it('leaves a tap as it is', () => {
    expect(dropTremor([{ x: 5, y: 5 }])).toEqual([{ x: 5, y: 5 }]);
    expect(dropTremor([{ x: 5, y: 5 }, { x: 5.1, y: 5 }])).toEqual([{ x: 5, y: 5 }, { x: 5.1, y: 5 }]);
  });
});

describe('centroid and distances', () => {
  it('weights the centroid by ink length, not by point count', () => {
    const dense = resampleByStep(line(0, 0, 10, 0), 0.1);
    const sparse = line(0, 10, 10, 10);

    expect(centroid([dense, sparse]).y).toBeCloseTo(5, 6);
  });

  it('measures to the nearest part of a segment, not just its points', () => {
    expect(meanNearest([{ x: 50, y: 3 }], line(0, 0, 100, 0))).toBeCloseTo(3, 9);
    expect(meanNearest([{ x: -4, y: 3 }], line(0, 0, 100, 0))).toBeCloseTo(5, 9);
  });
});

describe('normaliseDrawing', () => {
  it('sizes a one-stroke drawing by its ink, since its bounding box says nothing about size', () => {
    const reference = strokesOf('一');
    const [stroke] = normaliseDrawing(transformed(reference, 0.6, 30, -20), reference);

    expect(strokeLength(stroke!)).toBeCloseTo(strokeLength(reference[0]!), 6);
    expect(centroid([stroke!]).x).toBeCloseTo(centroid(reference).x, 6);
    expect(centroid([stroke!]).y).toBeCloseTo(centroid(reference).y, 6);
  });

  it('never more than doubles or halves a short drawing', () => {
    const reference = strokesOf('一');
    const [tiny] = normaliseDrawing(transformed(reference, 0.2, 0, 0), reference);
    const [huge] = normaliseDrawing(transformed(reference, 3, 0, 0), reference);

    expect(strokeLength(tiny!)).toBeCloseTo(strokeLength(reference[0]!) * 0.4, 6);
    expect(strokeLength(huge!)).toBeCloseTo(strokeLength(reference[0]!) * 1.5, 6);
  });

  it('keeps the proportions of a two-stroke drawing, so a short stroke stays short', () => {
    const reference = strokesOf('人');
    const [first, second] = normaliseDrawing(transformed(reference, 0.7, 5, 5), reference);

    expect(strokeLength(first!) / strokeLength(second!)).toBeCloseTo(strokeLength(reference[0]!) / strokeLength(reference[1]!), 6);
    expect(strokeLength(first!)).toBeCloseTo(strokeLength(reference[0]!), 6);
  });

  it('leaves a two-stroke drawing of the right size where it is but for the move', () => {
    const reference = strokesOf('人');
    const drawn = transformed(reference, 1, 12, 9);
    const normalised = normaliseDrawing(drawn, reference);

    normalised.forEach((stroke, i) => stroke.forEach((p, j) => expect(distance(p, reference[i]![j]!)).toBeLessThan(1e-6)));
  });

  it('fits a small off-centre drawing of three or more strokes back onto the reference', () => {
    const reference = strokesOf('土');
    const normalised = normaliseDrawing(transformed(reference, 0.4, 50, 8), reference);

    normalised.forEach((stroke, i) => stroke.forEach((p, j) => expect(distance(p, reference[i]![j]!)).toBeLessThan(1e-6)));
  });

  it('keeps the aspect ratio of a squashed drawing', () => {
    const reference = strokesOf('日');
    const squashed = reference.map((s) => s.map((p) => ({ x: p.x * 0.5, y: p.y })));
    const before = boundingBox(squashed);
    const after = boundingBox(normaliseDrawing(squashed, reference));

    expect(after.width / after.height).toBeCloseTo(before.width / before.height, 6);
    expect(Math.max(after.width, after.height)).toBeCloseTo(Math.max(...[boundingBox(reference)].map((b) => Math.max(b.width, b.height))), 6);
  });

  it('keeps where each stroke sits, so 士 does not turn into 土', () => {
    const tsuchi = strokesOf('土');
    const samurai = normaliseDrawing(transformed(strokesOf('士'), 0.7, 10, 10), tsuchi);

    const topOf = (strokes: Stroke[]) => strokeLength(strokes[0]!);
    const bottomOf = (strokes: Stroke[]) => strokeLength(strokes[2]!);
    expect(topOf(tsuchi)).toBeLessThan(bottomOf(tsuchi));
    expect(topOf(samurai)).toBeGreaterThan(bottomOf(samurai));
  });

  it('returns an empty drawing untouched', () => {
    expect(normaliseDrawing([], strokesOf('一'))).toEqual([]);
  });
});
