import { describe, expect, it } from 'vitest';
import type { KanjiWritingPrompt } from '../../app/types';
import {
  chunk,
  countOutcomes,
  itemOutcome,
  kanjiItem,
  parseKanjiList,
  permissiveErrorKinds,
  permissiveOutcome,
  pickCharacters,
  strictOutcome,
  strokeNumbers,
  wordSegments,
  worstOutcome,
  type BoxResult,
  type ItemResult,
  type WritingItem,
  type WritingOutcome,
} from '../../app/utils/kanjiWriting/session';
import type { DrawingMatch, PermissiveVerdict } from '../../app/utils/kanjiWriting/permissiveMatcher';

const prompt = (character: string, word: KanjiWritingPrompt['exampleWord']): KanjiWritingPrompt => ({
  character,
  meanings: ['meaning'],
  onReadings: [],
  kunReadings: [],
  reference: { paths: [], strokeTypes: [], numberPositions: [] },
  variants: [],
  confusables: [],
  exampleWord: word,
});

const verdict = (match: Partial<DrawingMatch>, confusable: string | null = null): PermissiveVerdict => {
  const full: DrawingMatch = {
    reference: { name: null, paths: [], strokes: [], strokeTypes: [] },
    missing: [],
    misplaced: [],
    extra: [],
    joined: [],
    split: [],
    backwards: [],
    outOfOrder: [],
    distance: 0,
    totalFit: 0,
    ...match,
  };
  return { match: full, confusable, passed: full.missing.length + full.misplaced.length + full.extra.length === 0 && confusable === null };
};

const box = (character: string, outcome: WritingOutcome): BoxResult => ({
  character,
  mode: 'strict',
  outcome,
  mistakes: 0,
  hintsUsed: 0,
  errorKinds: [],
  revealed: false,
  alternative: null,
  confusable: null,
  shape: null,
  ink: [],
});

const result = (item: WritingItem, outcomes: WritingOutcome[], overridden = false): ItemResult => ({
  item,
  boxes: outcomes.map((o, i) => box(item.boxes[i]?.character ?? '字', o)),
  overridden,
});

const teaWord = { wordId: 1, readingIndex: 0, text: 'お茶', reading: 'おちゃ', kanjiStart: 1, gloss: 'tea' };

describe('writing items', () => {
  it('blanks only the target kanji of a word prompt', () => {
    const item = kanjiItem(prompt('茶', teaWord), 'word');

    expect(item.boxes).toEqual([{ character: '茶', indexInWord: 1 }]);
    expect(item.word?.reading).toBe('おちゃ');
    expect(wordSegments(item)).toEqual([{ text: 'お' }, { box: 0 }]);
  });

  it('falls back to a lone box when the kanji has no word or the prompt is its meanings', () => {
    expect(kanjiItem(prompt('鬱', null), 'word').word).toBeNull();

    const item = kanjiItem(prompt('茶', teaWord), 'meaning');
    expect(item.word).toBeNull();
    expect(item.boxes).toEqual([{ character: '茶', indexInWord: -1 }]);
    expect(wordSegments(item)).toEqual([{ box: 0 }]);
  });

  it('cuts a word around several boxes whatever order they are written in', () => {
    const item: WritingItem = {
      key: 'w',
      word: { wordId: 2, readingIndex: 0, text: '食べ物', reading: 'たべもの', gloss: 'food' },
      boxes: [
        { character: '物', indexInWord: 2 },
        { character: '食', indexInWord: 0 },
      ],
    };

    expect(wordSegments(item)).toEqual([{ box: 1 }, { text: 'べ' }, { box: 0 }]);
  });
});

describe('outcomes', () => {
  it('grades a strict attempt from its mistakes, hints and reveal', () => {
    expect(strictOutcome(0, 0, false)).toBe('perfect');
    expect(strictOutcome(2, 0, false)).toBe('pass');
    expect(strictOutcome(1, 1, false)).toBe('fail');
    expect(strictOutcome(0, 0, true)).toBe('fail');
  });

  it('gives a word the outcome of its worst box', () => {
    const item = kanjiItem(prompt('茶', teaWord), 'word');

    expect(worstOutcome(['perfect', 'pass', 'perfect'])).toBe('pass');
    expect(worstOutcome([])).toBe('perfect');
    expect(itemOutcome(result(item, ['perfect', 'fail']))).toBe('fail');
  });

  it('turns an overridden fail into a pass and leaves other outcomes alone', () => {
    const item = kanjiItem(prompt('茶', teaWord), 'word');

    expect(itemOutcome(result(item, ['fail'], true))).toBe('pass');
    expect(itemOutcome(result(item, ['perfect'], true))).toBe('perfect');
    expect(countOutcomes([result(item, ['fail'], true), result(item, ['fail']), result(item, ['perfect'])])).toEqual({
      perfect: 1,
      pass: 1,
      fail: 1,
    });
  });
});

describe('kanji sources', () => {
  it('keeps each kanji of pasted text once, in order, and nothing else', () => {
    expect(parseKanjiList('漢字、かんじ kanji 漢 𠮷野家 123')).toEqual(['漢', '字', '𠮷', '野', '家']);
    expect(parseKanjiList('ひらがな only')).toEqual([]);
  });

  it('takes the first kanji in source order, or a shuffled draw', () => {
    const source = ['一', '二', '三', '四', '五'];
    const cycle = [0.9, 0.1, 0.5, 0.3];
    let call = 0;
    const picked = pickCharacters(source, 3, 'random', () => cycle[call++ % cycle.length]!);

    expect(pickCharacters(source, 3, 'source')).toEqual(['一', '二', '三']);
    expect(pickCharacters(source, 9, 'source')).toEqual(source);
    expect(picked).toHaveLength(3);
    expect(new Set(picked).size).toBe(3);
    expect(picked.every((c) => source.includes(c))).toBe(true);
    expect(source).toEqual(['一', '二', '三', '四', '五']);
  });

  it('splits a list into chunks no longer than the cap', () => {
    expect(chunk([1, 2, 3, 4, 5], 2)).toEqual([[1, 2], [3, 4], [5]]);
    expect(chunk([], 2)).toEqual([]);
  });
});

describe('permissive outcome', () => {
  it('is perfect only when nothing is noted', () => {
    expect(permissiveOutcome(verdict({}))).toBe('perfect');
    expect(permissiveOutcome(verdict({ outOfOrder: [2, 3] }))).toBe('pass');
    expect(permissiveOutcome(verdict({ backwards: [0] }))).toBe('pass');
    expect(permissiveOutcome(verdict({ joined: [1, 2] }))).toBe('pass');
    expect(permissiveOutcome(verdict({ split: [1] }))).toBe('pass');
  });

  it('fails on a missing, extra or misplaced stroke and on a look-alike', () => {
    expect(permissiveOutcome(verdict({ missing: [4] }))).toBe('fail');
    expect(permissiveOutcome(verdict({ extra: [5] }))).toBe('fail');
    expect(permissiveOutcome(verdict({ misplaced: [1] }))).toBe('fail');
    expect(permissiveOutcome(verdict({}, '\u672b'))).toBe('fail');
  });

  it('lists every kind of error found', () => {
    expect(permissiveErrorKinds(verdict({ missing: [4], outOfOrder: [1, 2], joined: [0, 1] }, '\u738b'))).toEqual([
      'missing',
      'merged',
      'wrongOrder',
      'confusable',
    ]);
    expect(permissiveErrorKinds(verdict({}))).toEqual([]);
  });

  it('fails a strict attempt that adds up to a look-alike', () => {
    expect(strictOutcome(0, 0, false, '\u672b')).toBe('fail');
    expect(strictOutcome(0, 0, false, null)).toBe('perfect');
  });
});

describe('stroke numbers', () => {
  it('reads as a list of one-based numbers', () => {
    expect(strokeNumbers([2])).toBe('3');
    expect(strokeNumbers([2, 3])).toBe('3 and 4');
    expect(strokeNumbers([1, 2, 3])).toBe('2, 3, and 4');
  });
});
