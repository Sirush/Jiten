import { describe, expect, it } from 'vitest';
import { joinStrokes, reverseStroke, translate, type Stroke } from '../../app/utils/kanjiWriting/geometry';
import { normaliseDrawing } from '../../app/utils/kanjiWriting/normalise';
import { acceptsTap, directionCosine, frechetDistance, isTap, shapeDistance, strokeDistance, tapMatches } from '../../app/utils/kanjiWriting/strokeDistance';
import { WRITING_TOLERANCE } from '../../app/utils/kanjiWriting/tolerance';
import { fixtureKanji, kanji, strokesOf, transformed } from './fixture';

const strict = WRITING_TOLERANCE.strict;
const permissive = WRITING_TOLERANCE.permissive;

const total = (drawing: Stroke[], reference: Stroke[]) => drawing.reduce((sum, stroke, i) => sum + strokeDistance(stroke, reference[i]!, strict).total, 0);

describe('strokeDistance', () => {
  it('is zero for a stroke against itself', () => {
    const [stroke] = strokesOf('一');
    const d = strokeDistance(stroke!, stroke!, strict);

    expect(d.nearest).toBeCloseTo(0, 6);
    expect(d.endpoints).toBeCloseTo(0, 6);
    expect(d.shape).toBeCloseTo(0, 6);
    expect(d.lengthRatio).toBeCloseTo(1, 6);
    expect(d.total).toBeCloseTo(0, 6);
  });

  it('charges a shifted stroke for position but not for shape', () => {
    const [stroke] = strokesOf('一');
    const d = strokeDistance(translate(stroke!, 0, 6), stroke!, strict);

    expect(d.nearest).toBeGreaterThan(5);
    expect(d.nearest).toBeLessThan(6.5);
    expect(d.endpoints).toBeCloseTo(6, 6);
    expect(d.shape).toBeCloseTo(0, 6);
  });

  it('passes every fixture stroke against itself and fails it against a different stroke of the same kanji', () => {
    for (const k of fixtureKanji) {
      const strokes = strokesOf(k.character);
      strokes.forEach((stroke) => expect(strokeDistance(stroke, stroke, strict).total).toBeLessThan(1e-6));
    }

    const [across, down] = strokesOf('十');
    expect(strokeDistance(across!, down!, strict).total).toBeGreaterThan(permissive.maxStrokeDistance);
  });

  it('adds the length penalty outside the allowed ratio only', () => {
    const reference: Stroke = [
      { x: 10, y: 50 },
      { x: 90, y: 50 },
    ];
    const stub: Stroke = [
      { x: 10, y: 50 },
      { x: 30, y: 50 },
    ];
    const most: Stroke = [
      { x: 10, y: 50 },
      { x: 70, y: 50 },
    ];

    const short = strokeDistance(stub, reference, strict);
    const fine = strokeDistance(most, reference, strict);
    expect(short.lengthRatio).toBeCloseTo(0.25, 6);
    expect(short.total - (short.nearest + short.endpoints * strict.endpointWeight + short.shape * strict.shapeWeight)).toBeCloseTo(strict.lengthPenalty, 6);
    expect(fine.total - (fine.nearest + fine.endpoints * strict.endpointWeight + fine.shape * strict.shapeWeight)).toBeCloseTo(0, 6);
  });

  it('never judges a short stroke on its length ratio alone', () => {
    const dash: Stroke = [
      { x: 50, y: 50 },
      { x: 58, y: 50 },
    ];
    const longerDash: Stroke = [
      { x: 50, y: 50 },
      { x: 66, y: 50 },
    ];

    const d = strokeDistance(longerDash, dash, strict);
    expect(d.lengthRatio).toBeCloseTo(2, 6);
    expect(d.total - (d.nearest + d.endpoints * strict.endpointWeight + d.shape * strict.shapeWeight)).toBeCloseTo(0, 6);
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

      drawn.forEach((stroke, i) => expect(strokeDistance(stroke, reference[i]!, strict).total).toBeLessThan(0.01));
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

    expect(strokeDistance(merged, joinStrokes(mouth[1]!, mouth[2]!), strict).total).toBeCloseTo(0, 6);
    expect(strokeDistance(merged, mouth[1]!, strict).total).toBeGreaterThan(strict.maxStrokeDistance);
  });
});

describe('shape and direction', () => {
  it('ignores position and size when comparing shapes', () => {
    const [stroke] = strokesOf('乙');
    const moved = transformed([stroke!], 0.3, 40, 40)[0]!;

    expect(shapeDistance(moved, stroke!)).toBeCloseTo(0, 6);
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

    expect(shapeDistance(tilted, across)).toBeLessThan(0.05);
    expect(shapeDistance(down, across)).toBeGreaterThan(1);
  });

  it('computes the Fréchet distance of offset parallel lines as their gap', () => {
    const a: Stroke = [0, 1, 2, 3].map((x) => ({ x, y: 0 }));
    const b: Stroke = [0, 1, 2, 3].map((x) => ({ x, y: 2 }));

    expect(frechetDistance(a, b)).toBeCloseTo(2, 9);
    expect(frechetDistance(a, [...b].reverse())).toBeGreaterThan(3);
  });

  it('flags a stroke drawn backwards while its position still matches', () => {
    const [stroke] = strokesOf('一');
    const backwards = reverseStroke(stroke!);

    expect(directionCosine(stroke!, stroke!)).toBeCloseTo(1, 6);
    expect(directionCosine(backwards, stroke!)).toBeCloseTo(-1, 6);
    expect(directionCosine(backwards, stroke!)).toBeLessThan(strict.minDirectionCosine);
    expect(strokeDistance(backwards, stroke!, strict).nearest).toBeCloseTo(0, 6);
    expect(strokeDistance(reverseStroke(backwards), stroke!, strict).total).toBeCloseTo(0, 6);
  });

  it('treats a stroke with no extent as having no direction', () => {
    const [stroke] = strokesOf('一');

    expect(directionCosine([{ x: 5, y: 5 }], stroke!)).toBe(1);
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
    expect(tapMatches(tapAt(middle.x + 3, middle.y - 3), dot, jewel.strokeTypes[4]!, strict)).toBe(true);
    expect(tapMatches(tapAt(middle.x - 45, middle.y - 45), dot, jewel.strokeTypes[4]!, strict)).toBe(false);
  });

  it('never lets a tap stand for a long stroke', () => {
    const [across] = strokesOf('一');
    const middle = across![Math.floor(across!.length / 2)]!;

    expect(acceptsTap(across!, kanji('一').strokeTypes[0]!, strict)).toBe(false);
    expect(tapMatches(tapAt(middle.x, middle.y), across!, kanji('一').strokeTypes[0]!, strict)).toBe(false);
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
