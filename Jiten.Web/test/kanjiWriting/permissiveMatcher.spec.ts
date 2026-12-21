import { describe, expect, it } from 'vitest';
import { assignRows } from '../../app/utils/kanjiWriting/assignment';
import { joinStrokes, reverseStroke, type Stroke } from '../../app/utils/kanjiWriting/geometry';
import { confusableOfAccepted, gradeDrawing, matchErrors, type PermissiveVerdict } from '../../app/utils/kanjiWriting/permissiveMatcher';
import { buildConfusables, type ConfusableReference } from '../../app/utils/kanjiWriting/reference';
import { fixtureKanji, kanji, referencesOf, strokesOf, transformed } from './fixture';

const LOOK_ALIKES = ['土士', '未末', '千干', '人入', '己已巳', '刀力', '午牛', '天夫', '失矢', '日曰', '玉王', '大犬太', '白百'];

const confusablesOf = (character: string): ConfusableReference[] =>
  buildConfusables(
    LOOK_ALIKES.filter((group) => group.includes(character))
      .flatMap((group) => [...group])
      .filter((c) => c !== character)
      .map((c) => ({ character: c, ...kanji(c) }))
  );

const grade = (character: string, drawing: Stroke[]) => gradeDrawing(drawing, referencesOf(character), confusablesOf(character));

const stretched = (strokes: Stroke[], sx: number, sy: number) =>
  strokes.map((s) => s.map((p) => ({ x: 54.5 + (p.x - 54.5) * sx, y: 54.5 + (p.y - 54.5) * sy })));

function drawingsOf(character: string): Stroke[][] {
  const own = strokesOf(character);
  const lookAlikes = LOOK_ALIKES.filter((group) => group.includes(character))
    .flatMap((group) => [...group])
    .filter((c) => c !== character)
    .map(strokesOf);
  return [
    own,
    transformed(own, 0.7, 14, 9),
    stretched(own, 0.6, 1.1),
    stretched(own, 1.2, 0.7),
    own.slice(0, -1),
    own.slice(1),
    [...own].reverse(),
    ...lookAlikes,
  ];
}

const summary = (verdict: PermissiveVerdict) => {
  const { reference, distance, totalFit, pairedFit, misplacedInk: _misplacedInk, imperfectInk: _imperfectInk, ...notes } = verdict.match;
  const round = (n: number) => (Number.isFinite(n) ? Math.round(n * 1e6) / 1e6 : n);
  return [verdict.passed, verdict.confusable, reference.name, notes, round(distance), round(totalFit), round(pairedFit)];
};

function digest(text: string): string {
  let hash = 0x811c9dc5;
  for (let i = 0; i < text.length; i++) hash = Math.imul(hash ^ text.charCodeAt(i), 0x01000193) >>> 0;
  return hash.toString(16);
}

const halves = (stroke: Stroke): [Stroke, Stroke] => {
  const middle = Math.floor(stroke.length / 2);
  return [stroke.slice(0, middle + 1), stroke.slice(middle)];
};

describe('assignment', () => {
  it('finds the cheapest pairing, not the greedy one', () => {
    expect(
      assignRows([
        [1, 2, 9],
        [1, 9, 9],
        [9, 9, 3],
      ])
    ).toEqual([1, 0, 2]);
  });
});

describe('permissive grading', () => {
  it('passes every fixture kanji written as its own reference, with nothing to note', () => {
    for (const k of fixtureKanji) {
      const verdict = grade(k.character, strokesOf(k.character));

      expect(verdict.passed, k.character).toBe(true);
      expect(verdict.match.reference.name, k.character).toBeNull();
      expect(verdict.match.outOfOrder, k.character).toEqual([]);
      expect(verdict.match.backwards, k.character).toEqual([]);
      expect(verdict.match.joined, k.character).toEqual([]);
    }
  });

  it('passes every variant written as itself and names it', () => {
    for (const k of fixtureKanji) {
      for (const variant of referencesOf(k.character).slice(1)) {
        const verdict = grade(k.character, variant.strokes);

        expect(matchErrors(verdict.match), `${k.character} ${variant.name}`).toBe(0);
        expect(verdict.match.outOfOrder, `${k.character} ${variant.name}`).toEqual([]);
      }
    }
  });

  it('passes a smaller, off-centre copy', () => {
    for (const k of fixtureKanji) {
      expect(grade(k.character, transformed(strokesOf(k.character), 0.7, 14, 9)).passed, k.character).toBe(true);
    }
  });

  describe('proportions', () => {
    const line = (x1: number, y1: number, x2: number, y2: number): Stroke =>
      Array.from({ length: 12 }, (_, i) => ({ x: x1 + ((x2 - x1) * i) / 11, y: y1 + ((y2 - y1) * i) / 11 }));
    const tallShi = [line(27, 30, 83, 30), line(55, 14, 55, 88), line(36, 88, 73, 88)];
    const tallTsuchi = [line(44, 40, 71, 40), line(57, 10, 57, 95), line(35, 95, 80, 95)];

    it('passes a kanji drawn tall and plainly', () => {
      expect(grade('士', tallShi).passed).toBe(true);
      expect(grade('土', tallTsuchi).passed).toBe(true);
    });

    it('still tells look-alikes apart', () => {
      expect(grade('土', tallShi).passed).toBe(false);
      expect(grade('士', tallTsuchi).passed).toBe(false);
    });

    it('passes a narrow or flat copy of a kanji whose width is not what sets it apart, but not with a stroke missing', () => {
      for (const k of fixtureKanji) {
        for (const [sx, sy] of [[0.85, 1.1], [1.1, 0.85]] as const) {
          const drawing = stretched(strokesOf(k.character), sx, sy);
          if (drawing.length < 3 || '日曰'.includes(k.character)) continue;
          expect(grade(k.character, drawing).passed, `${k.character} ${sx} ${sy}`).toBe(true);
          expect(grade(k.character, drawing.slice(0, -1)).passed, `${k.character} ${sx} ${sy} short`).toBe(false);
        }
      }
    });
  });

  it('passes strokes drawn backwards and notes them', () => {
    const strokes = strokesOf('時');
    const verdict = grade(
      '時',
      strokes.map((s, i) => (i === 4 || i === 6 ? reverseStroke(s) : s))
    );

    expect(verdict.passed).toBe(true);
    expect(verdict.match.backwards).toEqual([4, 6]);
  });

  it('passes another stroke order and notes where it differs', () => {
    const strokes = strokesOf('語');
    const swapped = [...strokes];
    [swapped[2], swapped[3]] = [swapped[3]!, swapped[2]!];
    const verdict = grade('語', swapped);

    expect(verdict.passed).toBe(true);
    expect(verdict.match.outOfOrder).toEqual([2, 3]);
  });

  it('fails when a stroke is missing, whichever it is', () => {
    for (const character of ['時', '語', '食', '漢', '玉', '犬', '心', '必']) {
      const strokes = strokesOf(character);
      for (let removed = 0; removed < strokes.length; removed++) {
        const verdict = grade(
          character,
          strokes.filter((_, i) => i !== removed)
        );

        expect(verdict.passed, `${character} without stroke ${removed + 1}`).toBe(false);
        expect(verdict.match.missing.length + verdict.match.misplaced.length, `${character} without stroke ${removed + 1}`).toBeGreaterThan(0);
      }
    }
  });

  it('fails when a stroke is added', () => {
    const extra: Stroke = [
      { x: 20, y: 96 },
      { x: 88, y: 99 },
    ];
    for (const character of ['時', '大', '口', '山']) {
      const verdict = grade(character, [...strokesOf(character), extra]);

      expect(verdict.passed, character).toBe(false);
      expect(verdict.match.extra, character).toHaveLength(1);
    }
  });

  it('passes two strokes written in one movement', () => {
    const mouth = strokesOf('口');
    const joinedCorner = grade('口', [mouth[0]!, joinStrokes(mouth[1]!, reverseStroke(mouth[2]!))]);
    expect(joinedCorner.passed).toBe(true);
    expect(joinedCorner.match.joined).toEqual([1, 2]);

    const firstAndLast = grade('口', [joinStrokes(mouth[0]!, mouth[2]!), mouth[1]!]);
    expect(firstAndLast.passed).toBe(true);
    expect(firstAndLast.match.joined).toEqual([0, 2]);
  });

  it('passes one stroke written in two movements', () => {
    const ten = strokesOf('十');
    const verdict = grade('十', [...halves(ten[0]!), ten[1]!]);

    expect(verdict.passed).toBe(true);
    expect(verdict.match.extra).toEqual([]);
    expect(verdict.match.split).toEqual([0]);
  });

  it('does not let a joined stroke hide a missing dot', () => {
    const jewel = strokesOf('玉');
    expect(grade('玉', jewel.slice(0, 4)).passed).toBe(false);
  });

  it('reads a look-alike as the look-alike', () => {
    for (const group of LOOK_ALIKES) {
      for (const target of group) {
        for (const drawn of group) {
          if (drawn === target) continue;
          const verdict = grade(target, strokesOf(drawn));

          expect(verdict.passed, `${drawn} for ${target}`).toBe(false);
          expect(verdict.confusable, `${drawn} for ${target}`).toBe(drawn);
        }
      }
    }
  });

  it('keeps a kanji written a little off from being read as its look-alike', () => {
    for (const group of LOOK_ALIKES) {
      for (const character of group) {
        const verdict = grade(character, transformed(strokesOf(character), 0.8, 9, 12));
        expect(verdict.confusable, character).toBeNull();
        expect(verdict.passed, character).toBe(true);
      }
    }
  });

  it('does not read a look-alike into a stroke drawn the other way', () => {
    const line = (x0: number, y0: number, x1: number, y1: number): Stroke =>
      Array.from({ length: 12 }, (_, i) => ({ x: x0 + ((x1 - x0) * i) / 11, y: y0 + ((y1 - y0) * i) / 11 }));
    const middle = line(14.3, 50.3, 95, 49.5);
    const upright = line(54.6, 24.8, 58.7, 86.7);

    const risingTop = grade('干', [line(34.4, 24.8, 74.8, 20.2), middle, upright]);
    expect(risingTop.confusable).toBeNull();
    expect(risingTop.passed).toBe(true);

    expect(grade('干', [line(74.8, 12, 34.4, 30), middle, upright]).confusable).toBe('千');
  });

  it('reads a plainly drawn look-alike as the look-alike, however rough the other strokes', () => {
    const line = (x0: number, y0: number, x1: number, y1: number): Stroke =>
      Array.from({ length: 12 }, (_, i) => ({ x: x0 + ((x1 - x0) * i) / 11, y: y0 + ((y1 - y0) * i) / 11 }));
    const end = [
      line(13.5, 25.3, 96.5, 25.3),
      line(28.8, 42.8, 81.2, 42.8),
      line(54.6, 5.7, 54.6, 103.9),
      line(52.8, 45, 15.7, 88.6),
      line(57.2, 45, 94.3, 88.6),
    ];

    expect(grade('\u672a', end).confusable).toBe('\u672b');
    expect(grade('\u672b', end).passed).toBe(true);
  });

  it('checks the accepted strokes of a strict attempt against the look-alikes', () => {
    const reference = referencesOf('未')[0]!;

    expect(confusableOfAccepted(strokesOf('末'), reference, confusablesOf('未'))).toBe('末');
    expect(confusableOfAccepted(strokesOf('未'), reference, confusablesOf('未'))).toBeNull();
  });

  it('gives the same verdicts on the fixture drawings', () => {
    const verdicts = fixtureKanji.flatMap((k) =>
      drawingsOf(k.character).map((drawing) => summary(grade(k.character, drawing)))
    );
    expect(verdicts.length).toMatchInlineSnapshot(`370`);
    expect(verdicts.filter((v) => v[0]).length).toMatchInlineSnapshot(`238`);
    expect(digest(JSON.stringify(verdicts))).toMatchInlineSnapshot(`"d557b599"`);
  });
});
