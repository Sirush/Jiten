import { describe, expect, it } from 'vitest';
import { joinStrokes, reverseStroke, type Stroke } from '../../app/utils/kanjiWriting/geometry';
import { boxNotes, emphasisedStrokes, markedInk, retryNote } from '../../app/utils/kanjiWriting/notes';
import { gradeDrawing } from '../../app/utils/kanjiWriting/permissiveMatcher';
import type { WritingKanji } from '../../app/utils/kanjiWriting/reference';
import { boxResult, type BoxResult } from '../../app/utils/kanjiWriting/session';
import { createTracer, createWriter } from '../../app/utils/kanjiWriting/writer';
import { referencesOf, strokesOf } from './fixture';

const writingKanji = (character: string) => ({ prompt: { character }, references: referencesOf(character), confusables: [] }) as unknown as WritingKanji;

const shape = (details: Partial<NonNullable<BoxResult['shape']>>): NonNullable<BoxResult['shape']> => ({
  missing: [],
  misplaced: [],
  extra: [],
  misplacedInk: [],
  imperfectInk: [],
  joined: [],
  split: [],
  backwards: [],
  outOfOrder: [],
  numbered: true,
  ...details,
});

const farAway: Stroke = [
  { x: 100, y: 4 },
  { x: 104, y: 30 },
];

describe('notes on a finished shape', () => {
  it('names missing and misplaced strokes when the drawing lines up with the model', () => {
    const box = boxResult('時', 'fail', { shape: shape({ missing: [14, 15], misplaced: [2] }) });
    expect(boxNotes(box)).toEqual(['Strokes 15 and 16 are missing', 'Stroke 3 is out of place']);
  });

  it('only counts them otherwise, and singles nothing out', () => {
    const box = boxResult('時', 'fail', { shape: shape({ missing: [14, 15], misplaced: [2], numbered: false }) });
    expect(boxNotes(box)).toEqual(['2 strokes are missing', '1 stroke is out of place']);
    expect(emphasisedStrokes(box)).toBeUndefined();
  });

  it('singles out every model stroke with a note', () => {
    const box = boxResult('時', 'pass', { shape: shape({ missing: [9], joined: [1, 2], split: [5], backwards: [4], outOfOrder: [6, 7] }) });
    expect(emphasisedStrokes(box)).toEqual([9, 1, 2, 5, 4, 6, 7]);
  });

  it('marks extra and misplaced ink as wrong, and joined, split or backwards ink as imperfect', () => {
    const box = boxResult('時', 'fail', { shape: shape({ extra: [3], misplacedInk: [0], imperfectInk: [1, 2] }) });
    expect(markedInk(box)).toEqual({ wrong: [3, 0], imperfect: [1, 2] });
    expect(markedInk(boxResult('時', 'perfect'))).toEqual({ wrong: [], imperfect: [] });
  });
});

describe('note on a failed shape that is tried again', () => {
  it('counts the mistakes without naming a stroke', () => {
    const box = boxResult('露', 'fail', { shape: shape({ numbered: true, missing: [14, 15], misplaced: [2], extra: [4] }) });
    expect(retryNote(box)).toBe('Not a match: 2 strokes missing, 1 stroke out of place, 1 extra stroke.');
  });

  it('names the look-alike the drawing was read as', () => {
    expect(retryNote(boxResult('未', 'fail', { confusable: '末' }))).toBe('This looks like 末.');
  });

  it('falls back to a plain note when the shape says nothing', () => {
    expect(retryNote(boxResult('一', 'fail'))).toBe('Not a match. Fix the drawing and check again.');
  });
});

describe('ink behind the notes of a graded drawing', () => {
  const grade = (character: string, drawing: Stroke[]) => gradeDrawing(drawing, referencesOf(character), []);

  it('reports the drawn strokes that were backwards', () => {
    const strokes = strokesOf('時');
    const { match } = grade(
      '時',
      strokes.map((s, i) => (i === 4 || i === 6 ? reverseStroke(s) : s))
    );
    expect(match.imperfectInk).toEqual([4, 6]);
    expect(match.misplacedInk).toEqual([]);
  });

  it('reports the one drawn stroke that joined two', () => {
    const mouth = strokesOf('口');
    const { match } = grade('口', [mouth[0]!, joinStrokes(mouth[1]!, reverseStroke(mouth[2]!))]);
    expect(match.joined).toEqual([1, 2]);
    expect(match.imperfectInk).toEqual([1]);
  });

  it('reports the drawn stroke paired with a misplaced one', () => {
    const earth = strokesOf('土');
    const { match } = grade('土', [earth[0]!, farAway, earth[2]!]);
    expect(match.misplaced).toEqual([1]);
    expect(match.misplacedInk).toEqual([1]);
  });
});

describe('notes on a kanji written stroke by stroke', () => {
  it('names the strokes that needed a retry or a hint, and singles them out', () => {
    const writer = createWriter('strict', writingKanji('土'));
    const earth = strokesOf('土');

    writer.submit(earth[0]!);
    writer.submit(farAway);
    writer.submit(earth[1]!);
    writer.hint();
    const result = writer.submit(earth[2]!).result!;

    expect(result.stumbles).toEqual({ retried: [1], hinted: [2], retriedInk: [1], hintedInk: [2] });
    expect(markedInk(result)).toEqual({ wrong: [2], imperfect: [1] });
    expect(boxNotes(result)).toEqual(['Stroke 2 needed a retry', 'Hint used on stroke 3']);
    expect(emphasisedStrokes(result)).toEqual([1, 2]);
  });

  it('keeps the strokes of an earlier attempt at the same box', () => {
    const writer = createWriter('strict', writingKanji('土'), { mistakes: 1, hintsUsed: 0, stumbles: { retried: [0], hinted: [] } });
    const earth = strokesOf('土');

    writer.submit(earth[0]!);
    writer.submit(farAway);
    writer.submit(earth[1]!);
    const result = writer.submit(earth[2]!).result!;

    expect(result.stumbles).toMatchObject({ retried: [0, 1], hinted: [], retriedInk: [0, 1] });
  });

  it('falls back to counts when no strokes are known', () => {
    expect(boxNotes(boxResult('土', 'fail', { mistakes: 2, hintsUsed: 1 }))).toEqual(['2 strokes needed a retry', '1 hint used']);
  });
});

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
