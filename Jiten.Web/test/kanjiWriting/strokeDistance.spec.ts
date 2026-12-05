import { describe, expect, it } from 'vitest';
import { joinStrokes, reverseStroke, translate, type Stroke } from '../../app/utils/kanjiWriting/geometry';
import { normaliseDrawing } from '../../app/utils/kanjiWriting/normalise';
import { acceptsTap, bestDirection, directionCosine, dotOffset, isTap, lineTotal, meanNearest } from '../../app/utils/kanjiWriting/strokeDistance';
import { WRITING_TOLERANCE, type WritingTolerance } from '../../app/utils/kanjiWriting/tolerance';
import { fixtureKanji, kanji, strokesOf, transformed } from './fixture';

const strict = WRITING_TOLERANCE.strict;
const permissive = WRITING_TOLERANCE.permissive;

const weighing = (weights: Partial<WritingTolerance>): WritingTolerance => ({
  ...strict,
  nearestWeight: 0,
  coverageWeight: 0,
  endpointWeight: 0,
  lengthWeight: 0,
  shapeWeight: 0,
  ...weights,
});
const shapeOnly = weighing({ shapeWeight: 1 });
const endpointsOnly = weighing({ endpointWeight: 1 });
const lengthOnly = weighing({ lengthWeight: strict.lengthWeight });

const shape = (input: Stroke, reference: Stroke, reversed = false) => lineTotal(input, reference, shapeOnly, Infinity, reversed);
const total = (drawing: Stroke[], reference: Stroke[]) => drawing.reduce((sum, stroke, i) => sum + lineTotal(stroke, reference[i]!, strict), 0);

describe('lineTotal', () => {
  it('is zero for a stroke against itself', () => {
    const [stroke] = strokesOf('一');

    expect(meanNearest(stroke!, stroke!)).toBeCloseTo(0, 6);
    expect(lineTotal(stroke!, stroke!, endpointsOnly)).toBeCloseTo(0, 6);
    expect(shape(stroke!, stroke!)).toBeCloseTo(0, 6);
    expect(lineTotal(stroke!, stroke!, lengthOnly)).toBeCloseTo(0, 6);
    expect(lineTotal(stroke!, stroke!, strict)).toBeCloseTo(0, 6);
  });

  it('charges a shifted stroke for position but not for shape', () => {
    const [stroke] = strokesOf('一');
    const shifted = translate(stroke!, 0, 6);

    expect(meanNearest(shifted, stroke!)).toBeGreaterThan(5);
    expect(meanNearest(shifted, stroke!)).toBeLessThan(6.5);
    expect(lineTotal(shifted, stroke!, endpointsOnly)).toBeCloseTo(6, 6);
    expect(shape(shifted, stroke!)).toBeCloseTo(0, 6);
  });

  it('passes every fixture stroke against itself and fails it against a different stroke of the same kanji', () => {
    for (const k of fixtureKanji) {
      const strokes = strokesOf(k.character);
      strokes.forEach((stroke) => expect(lineTotal(stroke, stroke, strict)).toBeLessThan(1e-6));
    }

    const [across, down] = strokesOf('十');
    expect(lineTotal(across!, down!, strict)).toBeGreaterThan(permissive.maxStrokeDistance);
  });

  const across = (from: number, to: number): Stroke => [
    { x: from, y: 50 },
    { x: to, y: 50 },
  ];

  it('charges a stroke more the further its length is from the model, with no sudden step', () => {
    const reference = across(10, 90);
    const totals = [0.9, 0.8, 0.65, 0.5, 0.25].map((share) => lineTotal(across(10, 10 + 80 * share), reference, strict));

    for (let i = 1; i < totals.length; i++) expect(totals[i]).toBeGreaterThan(totals[i - 1]!);
    expect(totals[0]).toBeLessThan(strict.maxStrokeDistance / 2);
    expect(totals[1]).toBeLessThan(strict.maxStrokeDistance);
    expect(totals[2]).toBeGreaterThan(strict.maxStrokeDistance);
    expect(lineTotal(across(10, 150), reference, strict)).toBeGreaterThan(strict.maxStrokeDistance);
  });

  it('counts what a short stroke leaves unwritten, not only where its ink lies', () => {
    const short = across(10, 50);
    const long = across(10, 90);

    expect(meanNearest(short, long)).toBeCloseTo(0, 6);
    expect(meanNearest(long, short)).toBeGreaterThan(5);
  });

  it('judges a short stroke on its length far less than a long one drawn at the same ratio', () => {
    const dash: [Stroke, Stroke] = [across(50, 66), across(50, 58)];
    const line: [Stroke, Stroke] = [across(10, 90), across(10, 50)];
    const placement = ([input, reference]: [Stroke, Stroke]) =>
      strict.nearestWeight * meanNearest(input, reference) +
      strict.coverageWeight * meanNearest(reference, input) +
      strict.endpointWeight * lineTotal(input, reference, endpointsOnly) +
      strict.shapeWeight * shape(input, reference);

    expect(lineTotal(...dash, strict)).toBeCloseTo(placement(dash) + lineTotal(...dash, lengthOnly), 6);
    expect(lineTotal(...line, strict)).toBeCloseTo(placement(line) + lineTotal(...line, lengthOnly), 6);
    expect(lineTotal(...dash, lengthOnly)).toBeLessThan(lineTotal(...line, lengthOnly) * 0.75);
    expect(lineTotal(...dash, strict)).toBeLessThan(strict.maxStrokeDistance);
  });

  it('gives up with Infinity once the total is certain to pass the ceiling', () => {
    const reference = across(10, 90);
    const short = across(10, 60);
    const full = lineTotal(short, reference, strict);

    expect(lineTotal(short, reference, strict, full + 1e-6)).toBeCloseTo(full, 9);
    expect(lineTotal(short, reference, strict, full / 2)).toBe(Infinity);
  });

  it('gives permissive mode more room than strict mode', () => {
    expect(permissive.maxStrokeDistance).toBeGreaterThan(strict.maxStrokeDistance);
    expect(permissive.tapMaxDistance).toBeGreaterThanOrEqual(strict.tapMaxDistance);
  });
});

describe('whole drawings', () => {
  it('scores a small off-centre copy as a match once normalised', () => {
    for (const character of ['土', '時', '食', '必']) {
      const reference = strokesOf(character);
      const drawn = normaliseDrawing(transformed(reference, 0.6, 20, 15), reference);

      drawn.forEach((stroke, i) => expect(lineTotal(stroke, reference[i]!, strict)).toBeLessThan(0.01));
    }
  });

  it('scores a look-alike worse than the kanji itself', () => {
    for (const [target, lookAlike] of [
      ['土', '士'],
      ['未', '末'],
      ['千', '干'],
      ['刀', '力'],
    ] as const) {
      const reference = strokesOf(target);
      const confused = normaliseDrawing(strokesOf(lookAlike), reference);
      const own = normaliseDrawing(transformed(reference, 1, 5, 5), reference);

      expect(total(confused, reference)).toBeGreaterThan(total(own, reference) + 5);
    }
  });

  it('sees two strokes drawn as one as close to their concatenation', () => {
    const mouth = strokesOf('口');
    const merged = joinStrokes(mouth[1]!, mouth[2]!);

    expect(lineTotal(merged, joinStrokes(mouth[1]!, mouth[2]!), strict)).toBeCloseTo(0, 6);
    expect(lineTotal(merged, mouth[1]!, strict)).toBeGreaterThan(strict.maxStrokeDistance);
  });
});

describe('shape and direction', () => {
  it('ignores position and size when comparing shapes', () => {
    const [stroke] = strokesOf('乙');
    const moved = transformed([stroke!], 0.3, 40, 40)[0]!;

    expect(shape(moved, stroke!)).toBeCloseTo(0, 6);
  });

  it('forgives a slight tilt but not a different stroke', () => {
    const across: Stroke = [
      { x: 10, y: 50 },
      { x: 90, y: 50 },
    ];
    const tilted: Stroke = [
      { x: 10, y: 54 },
      { x: 90, y: 46 },
    ];
    const down: Stroke = [
      { x: 50, y: 10 },
      { x: 50, y: 90 },
    ];

    expect(shape(tilted, across)).toBeLessThan(0.05);
    expect(shape(down, across)).toBeGreaterThan(1);
  });

  it('reads the input from its end when asked to', () => {
    const [stroke] = strokesOf('乙');
    const backwards = reverseStroke(stroke!);

    expect(shape(backwards, stroke!)).toBeGreaterThan(1);
    expect(shape(backwards, stroke!, true)).toBeCloseTo(0, 6);
    expect(lineTotal(backwards, stroke!, endpointsOnly, Infinity, true)).toBeCloseTo(0, 6);
    expect(lineTotal(backwards, stroke!, strict, Infinity, true)).toBeCloseTo(0, 6);
  });

  it('picks the cheaper direction and says which one it was', () => {
    const [stroke] = strokesOf('乙');
    const forwards = bestDirection(stroke!, stroke!, strict, Infinity);
    const backwards = bestDirection(reverseStroke(stroke!), stroke!, strict, Infinity);

    expect(forwards.reversed).toBe(false);
    expect(forwards.cost).toBeCloseTo(0, 6);
    expect(backwards.reversed).toBe(true);
    expect(backwards.cost).toBeCloseTo(0, 6);
    expect(bestDirection(strokesOf('一')[0]!, stroke!, strict, 1).cost).toBe(Infinity);
  });

  it('flags a stroke drawn backwards while its position still matches', () => {
    const [stroke] = strokesOf('一');
    const backwards = reverseStroke(stroke!);

    expect(directionCosine(stroke!, stroke!)).toBeCloseTo(1, 6);
    expect(directionCosine(backwards, stroke!)).toBeCloseTo(-1, 6);
    expect(directionCosine(backwards, stroke!)).toBeLessThan(strict.minDirectionCosine);
    expect(directionCosine(backwards, stroke!, true)).toBeCloseTo(1, 6);
    expect(meanNearest(backwards, stroke!)).toBeCloseTo(0, 6);
    expect(lineTotal(reverseStroke(backwards), stroke!, strict)).toBeCloseTo(0, 6);
  });

  it('treats a stroke with no extent as having no direction, whichever end it is read from', () => {
    const [stroke] = strokesOf('一');

    expect(directionCosine([{ x: 5, y: 5 }], stroke!)).toBe(1);
    expect(directionCosine([{ x: 5, y: 5 }], stroke!, true)).toBe(1);
  });
});

describe('taps', () => {
  const jewel = kanji('玉');
  const dot = strokesOf('玉')[4]!;
  const tapAt = (x: number, y: number): Stroke => [
    { x, y },
    { x: x + 0.6, y: y + 0.4 },
  ];

  it('tells a tap from a short stroke by ink length', () => {
    expect(isTap(tapAt(50, 50), strict)).toBe(true);
    expect(isTap([{ x: 50, y: 50 }], strict)).toBe(true);
    expect(isTap(dot, strict)).toBe(false);
  });

  it('lets a tap stand for a dot it lands on', () => {
    const middle = dot[Math.floor(dot.length / 2)]!;

    expect(jewel.strokeTypes[4]).toBe('㇔');
    expect(acceptsTap(dot, jewel.strokeTypes[4]!, strict)).toBe(true);
    expect(dotOffset(tapAt(middle.x + 3, middle.y - 3), dot, strict)).not.toBeNull();
    expect(dotOffset(tapAt(middle.x - 45, middle.y - 45), dot, strict)).toBeNull();
  });

  it('never lets a tap stand for a long stroke', () => {
    const [across] = strokesOf('一');
    const middle = across![Math.floor(across!.length / 2)]!;

    expect(acceptsTap(across!, kanji('一').strokeTypes[0]!, strict)).toBe(false);
    expect(lineTotal(tapAt(middle.x, middle.y), across!, strict)).toBeGreaterThan(strict.maxStrokeDistance);
  });

  it('accepts a tap on a very short stroke KanjiVG does not class as a dot', () => {
    const tick: Stroke = [
      { x: 40, y: 40 },
      { x: 46, y: 46 },
    ];

    expect(acceptsTap(tick, '㇒', strict)).toBe(true);
    expect(acceptsTap(tick, '', strict)).toBe(true);
  });

  it('classes every 丶-type stroke of the fixture as tappable', () => {
    for (const k of fixtureKanji) {
      const strokes = strokesOf(k.character);
      k.strokeTypes.forEach((type, i) => {
        if (type.startsWith('㇔')) expect(acceptsTap(strokes[i]!, type, strict)).toBe(true);
      });
    }
  });
});
