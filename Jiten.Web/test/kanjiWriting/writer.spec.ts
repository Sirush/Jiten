import { describe, expect, it } from 'vitest';
import type { WritingKanji } from '../../app/utils/kanjiWriting/reference';
import { createTracer, createWriter } from '../../app/utils/kanjiWriting/writer';
import { referencesOf, strokesOf } from './fixture';

const writingKanji = (character: string) => ({ prompt: { character }, references: referencesOf(character), confusables: [] }) as unknown as WritingKanji;

describe('tracer', () => {
  it('shows the whole model and the next stroke until the kanji is written', () => {
    const kanji = writingKanji('土');
    const model = kanji.references[0]!;
    const tracer = createTracer(kanji);

    expect(tracer.view().guidePaths).toEqual(model.paths);
    expect(tracer.view().hint?.path).toBe(model.paths[0]);
    expect(tracer.hint()).toBe(false);

    const strokes = strokesOf('土');
    strokes.slice(0, -1).forEach((stroke, i) => {
      expect(tracer.submit(stroke).result).toBeNull();
      expect(tracer.view().hint?.path).toBe(model.paths[i + 1]);
    });

    expect(tracer.submit(strokes.at(-1)!).result).toMatchObject({ character: '土', hintsUsed: 0 });
    expect(tracer.view().hint).toBeNull();
  });
});

describe('strict writer', () => {
  it('shows no outline, and a requested hint fails the kanji', () => {
    const writer = createWriter('strict', writingKanji('土'));

    expect(writer.view()).toMatchObject({ guidePaths: [], hint: null });
    expect(writer.hint()).toBe(true);
    expect(writer.view().hint).not.toBeNull();

    const results = strokesOf('土').map((stroke) => writer.submit(stroke).result);
    expect(results.at(-1)).toMatchObject({ outcome: 'fail', hintsUsed: 1 });
  });
});
