import fixture from '../fixtures/kanjiWriting.json';
import { sampleStrokePath } from '../../app/utils/kanjiWriting/path';
import type { Stroke } from '../../app/utils/kanjiWriting/geometry';

export interface FixtureVariant {
  name: string;
  paths: string[];
  strokeTypes: string[];
}

export interface FixtureKanji {
  character: string;
  paths: string[];
  strokeTypes: string[];
  variants: FixtureVariant[];
}

export const fixtureKanji = fixture as FixtureKanji[];

export function kanji(character: string): FixtureKanji {
  const found = fixtureKanji.find((k) => k.character === character);
  if (!found) throw new Error(`${character} is not in the fixture`);
  return found;
}

export function strokesOf(character: string): Stroke[] {
  return kanji(character).paths.map((d) => sampleStrokePath(d));
}

export function transformed(strokes: Stroke[], scale: number, dx: number, dy: number): Stroke[] {
  return strokes.map((s) => s.map((p) => ({ x: p.x * scale + dx, y: p.y * scale + dy })));
}
