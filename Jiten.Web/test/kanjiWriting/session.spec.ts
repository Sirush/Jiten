import { describe, expect, it } from 'vitest';
import type { KanjiWritingPrompt } from '../../app/types';
import {
  blankedKanji,
  boxResult,
  countOutcomes,
  firstAttempts,
  itemOutcome,
  kanjiItem,
  kanjiToLearn,
  nextOpenBox,
  parseKanjiList,
  passedCount,
  permissiveOutcome,
  pickCharacters,
  RETRY_GAP,
  selfGraded,
  strictOutcome,
  strokeNumbers,
  withRetry,
  wordItem,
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
  strokeCount: 0,
  reference: { paths: [], strokeTypes: [], numberPositions: [] },
  variants: [],
  confusables: [],
  exampleWord: word,
});

const verdict = (match: Partial<DrawingMatch>, confusable: string | null = null): PermissiveVerdict => {
  const full: DrawingMatch = {
    reference: { name: null, paths: [], strokes: [], strokeTypes: [], modelStrokes: [] },
    missing: [],
    misplaced: [],
    extra: [],
    joined: [],
    split: [],
    backwards: [],
    outOfOrder: [],
    misplacedInk: [],
    imperfectInk: [],
    distance: 0,
    totalFit: 0,
    ...match,
  };
  return { match: full, confusable, passed: full.missing.length + full.misplaced.length + full.extra.length === 0 && confusable === null };
};

const result = (item: WritingItem, outcomes: WritingOutcome[], overridden = false): ItemResult => ({
  item,
  boxes: outcomes.map((o, i) => boxResult(item.boxes[i]?.character ?? '字', o)),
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
    const results = [result(item, ['fail'], true), result(item, ['fail']), result(item, ['perfect'])];
    expect(countOutcomes(results)).toEqual({ perfect: 1, pass: 1, fail: 1 });
    expect(passedCount(results)).toBe(2);
  });
});

describe('kanji sources', () => {
  it('keeps each kanji of pasted text once, in order, and nothing else', () => {
    expect(parseKanjiList('漢字、かんじ kanji 漢 𠮷野家 123')).toEqual(['漢', '字', '𠮷', '野', '家']);
    expect(parseKanjiList('ひらがな only')).toEqual([]);
  });

  it('takes the first kanji in source order, or a shuffled draw', () => {
    const source = ['一', '二', '三', '四', '五'];
    const picked = pickCharacters(source, 3, 'random');

    expect(pickCharacters(source, 3, 'source')).toEqual(['一', '二', '三']);
    expect(pickCharacters(source, 9, 'source')).toEqual(source);
    expect(picked).toHaveLength(3);
    expect(new Set(picked).size).toBe(3);
    expect(picked.every((c) => source.includes(c))).toBe(true);
    expect(source).toEqual(['一', '二', '三', '四', '五']);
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

  it('fails a strict attempt that adds up to a look-alike', () => {
    expect(strictOutcome(0, 0, false, '\u672b')).toBe('fail');
    expect(strictOutcome(0, 0, false, null)).toBe('perfect');
  });
});

describe('self-graded drawings', () => {
  it('takes the verdict of the learner only where a drawing waits for one', () => {
    const boxes = [boxResult('瘦', 'pass', { ungraded: true }), boxResult('身', 'perfect'), boxResult('嚙', 'fail', { revealed: true })];
    expect(selfGraded(boxes, true).map((b) => b.outcome)).toEqual(['pass', 'perfect', 'fail']);
    expect(selfGraded(boxes, false).map((b) => b.outcome)).toEqual(['fail', 'perfect', 'fail']);
    expect(selfGraded(boxes, true).some((b) => b.ungraded)).toBe(false);
  });
});

describe('stroke numbers', () => {
  it('reads as a list of one-based numbers', () => {
    expect(strokeNumbers([2])).toBe('3');
    expect(strokeNumbers([2, 3])).toBe('3 and 4');
    expect(strokeNumbers([1, 2, 3])).toBe('2, 3, and 4');
  });
});

describe('word items', () => {
  const item = wordItem({
    wordId: 7,
    readingIndex: 1,
    text: '人々の人',
    reading: 'ひとびとのひと',
    gloss: 'people',
    kanji: [
      { character: '人', index: 0 },
      { character: '人', index: 3 },
    ],
  });

  it('gives a word one box per kanji', () => {
    expect(item.key).toBe('7:1');
    expect(item.boxes).toEqual([
      { character: '人', indexInWord: 0 },
      { character: '人', indexInWord: 3 },
    ]);
    expect(wordSegments(item)).toEqual([{ box: 0 }, { text: '々の' }, { box: 1 }]);
  });

  it('lists each blanked kanji once', () => {
    expect(blankedKanji(item)).toBe('人');
  });

  it('finds the first box still to write, so a rewritten box is followed by the one left open', () => {
    const done = { character: '人' } as BoxResult;

    expect(nextOpenBox(3, [])).toBe(0);
    expect(nextOpenBox(3, [done, undefined, done])).toBe(1);
    expect(nextOpenBox(3, [done, done, done])).toBe(-1);
  });
});

describe('set flow', () => {
  const item = (key: string): WritingItem => ({ key, word: null, boxes: [{ character: key, indexInWord: -1 }] });
  const set = ['一', '二', '三', '四', '五', '六', '七'].map(item);
  const keys = (items: WritingItem[]) => items.map((i) => (i.retry ? `${i.key}*` : i.key)).join('');

  it('brings a missed item back four items later', () => {
    expect(keys(withRetry(set, 0))).toBe('一二三四五一*六七');
    expect(RETRY_GAP).toBe(4);
  });

  it('puts it at the end when fewer items remain', () => {
    expect(keys(withRetry(set, 4))).toBe('一二三四五六七五*');
    expect(keys(withRetry(set, 6))).toBe('一二三四五六七七*');
  });

  it('never brings a retry back a second time', () => {
    const once = withRetry(set, 6);

    expect(withRetry(once, 7)).toBe(once);
  });

  it('scores a set on first attempts only', () => {
    const first: ItemResult = { item: set[0]!, boxes: [boxResult('一', 'fail')], overridden: false };
    const again: ItemResult = { item: { ...set[0]!, retry: true }, boxes: [boxResult('一', 'pass')], overridden: false };

    expect(firstAttempts([first, again])).toEqual([first]);
    expect(countOutcomes(firstAttempts([first, again]))).toEqual({ perfect: 0, pass: 0, fail: 1 });
  });

  it('builds a result with nothing to note unless details say otherwise', () => {
    expect(boxResult('一', 'pass')).toEqual({
      character: '一',
      outcome: 'pass',
      mistakes: 0,
      hintsUsed: 0,
      revealed: false,
      alternative: null,
      confusable: null,
      shape: null,
      ungraded: false,
      expectedStrokes: null,
      stumbles: null,
      ink: [],
    });
    expect(boxResult('一', 'fail', { revealed: true, mistakes: 2 })).toMatchObject({ outcome: 'fail', revealed: true, mistakes: 2, hintsUsed: 0 });
  });

  it('lists the kanji of an item that were not learned yet, once each', () => {
    const word: WritingItem = {
      key: 'w',
      word: null,
      boxes: [
        { character: '人', indexInWord: 0 },
        { character: '間', indexInWord: 1 },
        { character: '人', indexInWord: 2 },
      ],
    };

    expect(kanjiToLearn(word, new Set())).toEqual(['人', '間']);
    expect(kanjiToLearn(word, new Set(['人']))).toEqual(['間']);
  });
});
