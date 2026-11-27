import { describe, expect, it } from 'vitest';
import { FsrsState, type CardStateDto } from '../app/types';
import { kanjiSrsTier, splitKanjiListDecks } from '../app/utils/kanjiSrsControl';

const card = (overrides: Partial<CardStateDto>): CardStateDto => ({
  state: FsrsState.Review,
  due: '2026-11-30T00:00:00Z',
  lastReview: '2026-11-20T00:00:00Z',
  createdAt: '2026-10-01T00:00:00Z',
  lapses: 0,
  ...overrides,
});

describe('kanjiSrsTier', () => {
  it('has no tier without a card', () => {
    expect(kanjiSrsTier(null)).toBeNull();
  });

  it('maps terminal states directly', () => {
    expect(kanjiSrsTier(card({ state: FsrsState.Mastered }))).toBe('mastered');
    expect(kanjiSrsTier(card({ state: FsrsState.Blacklisted }))).toBe('blacklisted');
    expect(kanjiSrsTier(card({ state: FsrsState.Suspended }))).toBe('suspended');
  });

  it('calls learning and relearning cards Learning', () => {
    expect(kanjiSrsTier(card({ state: FsrsState.Learning }))).toBe('learning');
    expect(kanjiSrsTier(card({ state: FsrsState.Relearning }))).toBe('learning');
  });

  it('splits Young and Mature on a 21 day scheduled interval', () => {
    expect(kanjiSrsTier(card({ due: '2026-12-10T00:00:00Z', lastReview: '2026-11-20T00:00:00Z' }))).toBe('young');
    expect(kanjiSrsTier(card({ due: '2026-12-11T00:00:00Z', lastReview: '2026-11-20T00:00:00Z' }))).toBe('mature');
  });

  it('treats a review card without a last review as Learning', () => {
    expect(kanjiSrsTier(card({ lastReview: null }))).toBe('learning');
  });
});

describe('splitKanjiListDecks', () => {
  it('splits by membership and keeps deck order', () => {
    const decks = [
      { userStudyDeckId: 1, name: 'A', contains: true },
      { userStudyDeckId: 2, name: 'B', contains: false },
      { userStudyDeckId: 3, name: 'C', contains: true },
    ];
    const { containing, available } = splitKanjiListDecks(decks);
    expect(containing).toEqual([
      { id: 1, name: 'A' },
      { id: 3, name: 'C' },
    ]);
    expect(available).toEqual([{ id: 2, name: 'B' }]);
  });

  it('returns two empty lists without decks', () => {
    expect(splitKanjiListDecks([])).toEqual({ containing: [], available: [] });
  });
});
