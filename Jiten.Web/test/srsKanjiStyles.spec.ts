import { describe, expect, it } from 'vitest';
import { CardType, type KanjiCardContentDto, type StudyKanjiCardDto } from '../app/types';
import { boxResult } from '../app/utils/kanjiWriting/session';
import {
  blankedWord,
  checkKanjiMeaning,
  checkKanjiReading,
  drawingRating,
  fittingKanjiMode,
  kanjiModes,
  resolveKanjiReviewStyles,
} from '../app/utils/srsKanjiStyles';
import { displayReadings, readingSpellings, shortReadings } from '../app/utils/kanjiReadings';

function card(content: Partial<KanjiCardContentDto>): StudyKanjiCardDto {
  return {
    cardType: CardType.Kanji,
    character: '一',
    kanji: { character: '一', meanings: [], onReadings: [], kunReadings: [], knownWords: [], ...content },
  } as unknown as StudyKanjiCardDto;
}

describe('kanji review styles', () => {
  it('fills what is not stored and falls back to standard cards when nothing is on', () => {
    expect(resolveKanjiReviewStyles({ draw: true })).toEqual({ standard: true, meaning: false, reading: false, draw: true, drawMode: 'Strict', drawPrompt: 'Word', drawShowInk: false, learnNew: true });
    expect(kanjiModes(resolveKanjiReviewStyles({ standard: false }))).toEqual(['srs']);
    expect(kanjiModes(resolveKanjiReviewStyles({ standard: false, meaning: true, reading: true, draw: true }))).toEqual(['reading', 'meaning', 'draw']);
  });

  it('gives a kanji another enabled style when it lacks what the drawn one asks for', () => {
    const meaningOnly = card({ meanings: ['one'] });
    expect(fittingKanjiMode('reading', ['reading', 'draw'], meaningOnly, true)).toBe('draw');
    expect(fittingKanjiMode('reading', ['reading', 'draw'], meaningOnly, false)).toBe('srs');
    expect(fittingKanjiMode('draw', ['draw', 'meaning'], meaningOnly, false)).toBe('meaning');
    expect(fittingKanjiMode('draw', ['draw'], card({}), true)).toBe('srs');
    expect(fittingKanjiMode('meaning', ['meaning'], meaningOnly, true)).toBe('meaning');
  });
});

describe('checkKanjiReading', () => {
  const one = card({
    onReadings: ['イチ', 'イツ'],
    kunReadings: ['ひと-', 'ひと.つ'],
    knownWords: [{ reading: 'いっ', totalWords: 1, words: [] }] as unknown as KanjiCardContentDto['knownWords'],
  });

  it('accepts any listed reading in kana or romaji, with or without okurigana', () => {
    for (const typed of ['いち', 'イチ', 'ichi', 'itsu', 'ひと', 'ひとつ', 'hitotsu', ' ひと ']) expect(checkKanjiReading(typed, one).ok, typed).toBe(true);
  });

  it('accepts the reading the kanji takes in a known word', () => {
    expect(checkKanjiReading('いっ', one).ok).toBe(true);
  });

  it('rejects other readings, the kanji itself and nothing', () => {
    for (const typed of ['に', 'つ', '一', '', 'いちい']) expect(checkKanjiReading(typed, one).ok, typed).toBe(false);
  });

  it('says which readings the answer named', () => {
    expect(checkKanjiReading('hitotsu', one).matched).toEqual(['ヒトツ']);
    expect(checkKanjiReading('に', one).matched).toEqual([]);
  });

  it('lists readings without marks or duplicates, and a short list covers every stem first', () => {
    const readings = ['い.きる', 'い.かす', 'う.まれる', 'うま.れる', 'なま', 'なま-', 'お.う', '-う'];
    expect(displayReadings(readings).map((r) => `${r.stem}|${r.okurigana}`)).toEqual(['い|きる', 'い|かす', 'う|まれる', 'なま|', 'お|う', 'う|']);
    expect(shortReadings(readings, 4).map((r) => r.stem + r.okurigana)).toEqual(['いきる', 'うまれる', 'なま', 'おう']);
    expect(shortReadings(['い.きる', 'い.かす', 'なま'], 4)).toHaveLength(3);
  });

  it('reads KANJIDIC affix and okurigana marks', () => {
    expect(readingSpellings('-び')).toEqual(['び']);
    expect(readingSpellings('あきら.か')).toEqual(['あきら', 'あきらか']);
    expect(readingSpellings('ジン')).toEqual(['ジン']);
  });
});

describe('checkKanjiMeaning', () => {
  it('accepts a whole meaning or most of its content words, and says which meanings were named', () => {
    const kanji = card({ meanings: ['not yet', 'hitherto', 'eighth sign of Chinese zodiac'] });
    expect(checkKanjiMeaning('Not yet', kanji)).toMatchObject({ ok: true, matched: ['not yet'] });
    expect(checkKanjiMeaning('the eighth Chinese zodiac', kanji)).toMatchObject({ ok: true, matched: ['eighth sign of Chinese zodiac'] });
    for (const typed of ['chinese', 'yet', 'zodiac sign', 'young']) expect(checkKanjiMeaning(typed, kanji).ok, typed).toBe(false);
    expect(checkKanjiMeaning('to eat', card({ meanings: ['eat', 'food'] })).matched).toEqual(['eat']);
  });

  it("accepts the user's keyword beside the dictionary meanings", () => {
    const kanji = card({ meanings: ['inspection', 'regard as'] });
    expect(checkKanjiMeaning('Watchtower', kanji, 'watchtower')).toMatchObject({ ok: true, matched: ['watchtower'], expected: 'watchtower' });
    expect(checkKanjiMeaning('inspection', kanji, 'watchtower')).toMatchObject({ ok: true, matched: ['inspection'] });
    expect(checkKanjiMeaning('watchtower', kanji).ok).toBe(false);
  });

  it('allows one typo in a word of six letters or more', () => {
    const kanji = card({ meanings: ['powder', 'mouth', 'mountain pass'] });
    for (const typed of ['powdr', 'powdder', 'powter', 'pwoder', 'mountan pass']) expect(checkKanjiMeaning(typed, kanji).ok, typed).toBe(true);
    for (const typed of ['pwodr', 'month', 'powd', 'mountan', 'mountain past']) expect(checkKanjiMeaning(typed, kanji).ok, typed).toBe(false);
  });

  it('matches one-letter, numeric and function-word meanings only as a whole', () => {
    expect(checkKanjiMeaning('i', card({ meanings: ['ego', 'I'] })).ok).toBe(true);
    expect(checkKanjiMeaning('10,000', card({ meanings: ['ten thousand', '10,000'] })).ok).toBe(true);
    expect(checkKanjiMeaning('100', card({ meanings: ['ten thousand', '10,000'] }))).toMatchObject({ ok: false });
    expect(checkKanjiMeaning('100', card({ meanings: ['10,000'] })).invalid).toBeUndefined();
    expect(checkKanjiMeaning('at', card({ meanings: ['at', 'in'] })).ok).toBe(true);
  });

  it('asks for another answer when only filler was typed', () => {
    expect(checkKanjiMeaning('to', card({ meanings: ['eat'] }))).toMatchObject({ ok: false, invalid: true });
  });
});

describe('drawingRating', () => {
  it('maps the outcome to a grade', () => {
    expect(drawingRating(boxResult('一', 'perfect'), 4)).toBe(3);
    expect(drawingRating(boxResult('一', 'pass'), 4)).toBe(2);
    expect(drawingRating(boxResult('一', 'fail'), 4)).toBe(1);
  });

  it('counts a pass as Good when there is no Hard button', () => {
    expect(drawingRating(boxResult('一', 'pass'), 2)).toBe(3);
    expect(drawingRating(boxResult('一', 'fail'), 2)).toBe(1);
  });
});

describe('blankedWord', () => {
  it('blanks every occurrence of the kanji', () => {
    expect(blankedWord('日曜日', '日')).toEqual([
      { text: '日', blank: true },
      { text: '曜', blank: false },
      { text: '日', blank: true },
    ]);
    expect(blankedWord('お金', '金')).toEqual([
      { text: 'お', blank: false },
      { text: '金', blank: true },
    ]);
  });
});
