import { describe, expect, it } from 'vitest';
import { distance, strokeLength, WRITING_BOX } from '../../app/utils/kanjiWriting/geometry';
import { PATH_SAMPLE_STEP, sampleStrokePath } from '../../app/utils/kanjiWriting/path';
import { strokeNumberCentres } from '../../app/utils/kanjiWriting/reference';
import { fixtureKanji } from './fixture';

describe('sampleStrokePath', () => {
  it('samples a straight relative curve at its true length', () => {
    const stroke = sampleStrokePath('M10,10c10,0,20,0,30,0');

    expect(stroke[0]).toEqual({ x: 10, y: 10 });
    expect(stroke.at(-1)!.x).toBeCloseTo(40, 6);
    expect(stroke.at(-1)!.y).toBeCloseTo(10, 6);
    expect(strokeLength(stroke)).toBeCloseTo(30, 4);
    expect(stroke).toHaveLength(16);
  });

  it('follows a quarter circle within half a percent', () => {
    const k = 55.2285;
    const stroke = sampleStrokePath(`M100,0C100,${k},${k},100,0,100`);

    expect(strokeLength(stroke)).toBeGreaterThan(Math.PI * 50 * 0.995);
    expect(strokeLength(stroke)).toBeLessThan(Math.PI * 50 * 1.005);
    for (const p of stroke) expect(Math.hypot(p.x, p.y)).toBeCloseTo(100, 0);
  });

  it('reads absolute and relative commands to the same points', () => {
    const relative = sampleStrokePath('M20,30c5,10,15,10,20,0s15-10,20,0');
    const absolute = sampleStrokePath('M20,30C25,40,35,40,40,30S55,20,60,30');

    expect(relative).toHaveLength(absolute.length);
    relative.forEach((p, i) => expect(distance(p, absolute[i]!)).toBeLessThan(1e-9));
  });

  it('mirrors the previous control point for a smooth curve', () => {
    const stroke = sampleStrokePath('M0,50c0,20,20,20,20,0s20-20,20,0');
    const firstHalf = sampleStrokePath('M0,50c0,20,20,20,20,0');

    expect(stroke.at(-1)!.x).toBeCloseTo(40, 6);
    expect(stroke.at(-1)!.y).toBeCloseTo(50, 6);
    expect(strokeLength(stroke)).toBeCloseTo(strokeLength(firstHalf) * 2, 1);
  });

  it('splits numbers that run together and repeats the command for extra coordinates', () => {
    const packed = sampleStrokePath('M11,54.25c3.19,0.62,6.25,0.75,9.73,0.5c20.64-1.5,50.39-5.12,68.58-5.24');
    const repeated = sampleStrokePath('M11,54.25c3.19,0.62,6.25,0.75,9.73,0.5,20.64-1.5,50.39-5.12,68.58-5.24');
    const dotted = sampleStrokePath('M1.5.5c1-.5.5.5,2,2');

    expect(packed.at(-1)!.x).toBeCloseTo(11 + 9.73 + 68.58, 6);
    expect(packed.at(-1)!.y).toBeCloseTo(54.25 + 0.5 - 5.24, 6);
    expect(repeated).toEqual(packed);
    expect(dotted[0]).toEqual({ x: 1.5, y: 0.5 });
    expect(dotted.at(-1)!.x).toBeCloseTo(3.5, 6);
    expect(dotted.at(-1)!.y).toBeCloseTo(2.5, 6);
  });

  it('rejects commands KanjiVG does not use and truncated paths', () => {
    expect(() => sampleStrokePath('M0,0L10,10')).toThrow();
    expect(() => sampleStrokePath('M0,0c1,2,3')).toThrow();
    expect(() => sampleStrokePath('')).toThrow();
  });

  it('samples every fixture stroke inside the box with no gap over the step', () => {
    const all = fixtureKanji.flatMap((k) => [k.paths, ...k.variants.map((v) => v.paths)]).flat();
    expect(all.length).toBeGreaterThan(250);

    for (const d of all) {
      const stroke = sampleStrokePath(d);
      expect(stroke.length).toBeGreaterThanOrEqual(2);
      for (let i = 0; i < stroke.length; i++) {
        const p = stroke[i]!;
        expect(p.x).toBeGreaterThanOrEqual(0);
        expect(p.x).toBeLessThanOrEqual(WRITING_BOX);
        expect(p.y).toBeGreaterThanOrEqual(0);
        expect(p.y).toBeLessThanOrEqual(WRITING_BOX);
        if (i > 0) expect(distance(stroke[i - 1]!, p)).toBeLessThanOrEqual(PATH_SAMPLE_STEP + 1e-6);
      }
    }
  });
});

describe('strokeNumberCentres', () => {
  it('centres a number on the glyph KanjiVG anchors at its baseline-left', () => {
    const paths = Array.from({ length: 10 }, () => 'M0,0c1,0,2,0,3,0');
    const numberPositions = paths.flatMap((_, i) => [10 * i, 50]);

    const centres = strokeNumberCentres({ paths, numberPositions });

    expect(centres[0]).toEqual({ index: 0, x: 2.2, y: 47.1 });
    expect(centres[9]!.x).toBeCloseTo(94.4, 6);
  });

  it('leaves out a stroke KanjiVG gives no number position', () => {
    const centres = strokeNumberCentres({ paths: ['M0,0c1,0,2,0,3,0', 'M0,0c1,0,2,0,3,0'], numberPositions: [5, 5] });

    expect(centres.map((c) => c.index)).toEqual([0]);
  });
});
