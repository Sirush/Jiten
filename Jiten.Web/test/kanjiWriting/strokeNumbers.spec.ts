import { describe, expect, it } from 'vitest';
import { strokeNumberCentres } from '../../app/utils/kanjiWriting/reference';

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
