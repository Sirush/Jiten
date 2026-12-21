import { describe, expect, it } from 'vitest';
import type { KanjiWritingPrompt } from '../../app/types';
import { boxNotes } from '../../app/utils/kanjiWriting/notes';
import { writingKanji } from '../../app/utils/kanjiWriting/reference';
import { createTracer, createWriter, modeFor } from '../../app/utils/kanjiWriting/writer';
import { kanji, strokesOf } from './fixture';

const prompt = (character: string, strokeCount: number, reference: KanjiWritingPrompt['reference']): KanjiWritingPrompt => ({
  character,
  meanings: [],
  onReadings: [],
  kunReadings: [],
  strokeCount,
  reference,
  variants: [],
  confusables: [],
  exampleWord: null,
});

const withoutStrokes = writingKanji(prompt('瘦', 2, null));
const withStrokes = writingKanji(prompt('一', 1, { ...kanji('一'), numberPositions: [] }));
const stroke = strokesOf('一')[0]!;

describe('writing a kanji without stroke data', () => {
  it('leaves the grade to the learner in every mode but paper', () => {
    expect(modeFor('strict', withoutStrokes)).toBe('selfGraded');
    expect(modeFor('permissive', withoutStrokes)).toBe('selfGraded');
    expect(modeFor('paper', withoutStrokes)).toBe('paper');
    expect(modeFor('strict', withStrokes)).toBe('strict');
    expect(modeFor('strict', undefined)).toBe('strict');
    expect(createWriter('paper', withoutStrokes)).toBeNull();
  });

  it('keeps the strokes as drawn and hands them over ungraded', () => {
    const writer = createWriter('strict', withoutStrokes)!;
    expect(writer.check()).toBeNull();
    expect(writer.submit(stroke)).toEqual({ result: null, refused: null });
    writer.submit(stroke);
    writer.submit(stroke);
    writer.undo();
    expect(writer.view().freeStrokes).toEqual([stroke, stroke]);

    const drawn = writer.reveal();
    expect(drawn).toMatchObject({ ungraded: true, revealed: false, expectedStrokes: 2 });
    expect(boxNotes(drawn)).toEqual(['2 strokes drawn, the right number']);

    writer.undo();
    expect(boxNotes(writer.check()!)).toEqual(['1 stroke drawn, but this kanji has 2']);
  });

  it('counts an empty drawing as given up', () => {
    const revealed = createWriter('selfGraded', withoutStrokes)!.reveal();
    expect(revealed).toMatchObject({ outcome: 'fail', revealed: true, ungraded: false });
    expect(boxNotes(revealed)).toEqual(['Answer shown']);
  });

  it('is traced over the printed kanji, and over the model when there is one', () => {
    expect(createTracer(withoutStrokes).view()).toMatchObject({ guideGlyph: '瘦', guidePaths: [] });
    expect(createTracer(withStrokes).view()).toMatchObject({ guideGlyph: null, guidePaths: kanji('一').paths });
  });

  it('can be chosen for a kanji that has stroke data', () => {
    const writer = createWriter('selfGraded', withStrokes)!;
    writer.submit(stroke);
    expect(writer.reveal()).toMatchObject({ ungraded: true, expectedStrokes: 1 });
  });
});
