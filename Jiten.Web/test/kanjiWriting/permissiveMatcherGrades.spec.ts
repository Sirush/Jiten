import { describe, expect, it } from 'vitest';
import type { Stroke } from '../../app/utils/kanjiWriting/geometry';
import { gradeDrawing, type PermissiveVerdict } from '../../app/utils/kanjiWriting/permissiveMatcher';
import { buildConfusables } from '../../app/utils/kanjiWriting/reference';
import { fixtureKanji, kanji, referencesOf, strokesOf, transformed } from './fixture';

const LOOK_ALIKES = ['土士', '未末', '千干', '人入', '己已巳', '刀力', '午牛', '天夫', '失矢', '日曰', '玉王', '大犬太', '白百'];

const confusablesOf = (character: string) =>
  buildConfusables(
    LOOK_ALIKES.filter((group) => group.includes(character))
      .flatMap((group) => [...group])
      .filter((c) => c !== character)
      .map((c) => ({ character: c, ...kanji(c) }))
  );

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

describe('permissive grading', () => {
  it('gives the same verdicts on the fixture drawings', () => {
    const verdicts = fixtureKanji.flatMap((k) =>
      drawingsOf(k.character).map((drawing) => summary(gradeDrawing(drawing, referencesOf(k.character), confusablesOf(k.character))))
    );
    expect(verdicts.length).toMatchInlineSnapshot(`370`);
    expect(verdicts.filter((v) => v[0]).length).toMatchInlineSnapshot(`238`);
    expect(digest(JSON.stringify(verdicts))).toMatchInlineSnapshot(`"d557b599"`);
  });
});
