import { describe, expect, it } from 'vitest';
import { CardType, type StudyCardDto, type StudyKanjiCardDto } from '../app/types';
import { cardRefOnly, kanjiRef, wordRef, type CardRef } from '../app/utils/cardTypes';
import {
  cardRefIdentity,
  cardRefKey,
  cardRefLink,
  cardRefOfRow,
  isKanjiStudyCard,
  isWordStudyCard,
  studyCardApi,
  studyCardKey,
  studyCardReading,
  studyCardText,
} from '../app/utils/studyCard';

const word = {
  wordId: 12,
  readingIndex: 1,
  wordTextPlain: '食べる',
  reading: 'たべる',
  readings: [],
} as unknown as StudyCardDto;

const kanji = { cardType: CardType.Kanji, cardId: 0, character: '食' } as unknown as StudyKanjiCardDto;

describe('study card helpers', () => {
  it('tells kanji cards from word cards by cardType', () => {
    expect(isKanjiStudyCard(kanji)).toBe(true);
    expect(isKanjiStudyCard(word)).toBe(false);
    expect(isWordStudyCard(word)).toBe(true);
    expect(isWordStudyCard(null)).toBe(false);
  });

  it('keeps the word key form and gives kanji their own namespace', () => {
    expect(studyCardKey(word)).toBe('12-1');
    expect(studyCardKey(kanji)).toBe('k:食');
  });

  it('names the card by its surface', () => {
    expect(studyCardText(word)).toBe('食べる');
    expect(studyCardText(kanji)).toBe('食');
    expect(studyCardReading(word)).toBe('たべる');
    expect(studyCardReading(kanji)).toBe('');
  });
});

describe('card refs', () => {
  const wordCard = wordRef(12, 1);
  const kanjiCard = kanjiRef('食');

  it('keys, links and names each type', () => {
    expect(cardRefKey(wordCard)).toBe('12-1');
    expect(cardRefKey(kanjiCard)).toBe('k:食');
    expect(cardRefLink(wordCard)).toBe('/vocabulary/12/1');
    expect(cardRefLink(kanjiCard)).toBe(`/kanji/${encodeURIComponent('食')}`);
    expect(cardRefIdentity(wordCard)).toEqual({ wordId: 12, readingIndex: 1 });
    expect(cardRefIdentity(kanjiCard)).toEqual({ character: '食' });
  });

  it('reads an entry saved before refs carried a type as a word', () => {
    const saved = { wordId: 12, readingIndex: 1, wordText: '食べる' } as unknown as CardRef;
    expect(cardRefKey(saved)).toBe('12-1');
    expect(cardRefOnly(saved)).toEqual({ type: CardType.Word, wordId: 12, readingIndex: 1 });
  });

  it('tells server rows apart by what names them', () => {
    expect(cardRefOfRow({ character: '食' })).toEqual(kanjiCard);
    expect(cardRefOfRow({ wordId: 12, readingIndex: 1 })).toEqual(wordCard);
  });

  it('sends each type to its own endpoints', () => {
    expect(studyCardApi(kanji)).toMatchObject({ identity: { character: '食' }, setState: 'srs/kanji/set-state' });
    expect(studyCardApi(word)).toMatchObject({ identity: { wordId: 12, readingIndex: 1 }, setState: 'srs/set-vocabulary-state' });
  });
});
