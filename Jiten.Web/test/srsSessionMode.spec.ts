import { describe, expect, it } from 'vitest';
import { CardType, type DueSummaryDto } from '../app/types';
import {
  canResumeSession,
  newCardTarget,
  offeredCards,
  offeredReviews,
  parseSessionMode,
  resolveSrsCardType,
  sessionModeCardTypes,
  sessionModeOf,
  singleTypeModes,
  summaryForMode,
} from '../app/utils/srsSessionMode';

function summary(reviewsDue: number, reviewBudgetLeft: number, newCardsAvailable: number, extra: Partial<DueSummaryDto> = {}): DueSummaryDto {
  return { reviewsDue, reviewBudgetLeft, newCardsAvailable, reviewsToday: 0, newCardsToday: 0, nextReviewAt: null, hasStudyDecks: true, ...extra };
}

describe('offered cards', () => {
  it('caps reviews by the budget', () => {
    expect(offeredReviews(summary(300, 200, 0))).toBe(200);
    expect(offeredCards(summary(10, 200, 5))).toBe(15);
  });

  it('caps each type of an interleaved summary by its own budget', () => {
    const words = summary(300, 0, 4);
    const kanji = summary(5, 100, 2);
    const both = summary(305, 100, 6, { sessionMode: 'Interleaved', words, kanji });
    expect(offeredReviews(both)).toBe(5);
    expect(offeredCards(both)).toBe(11);
  });
});

describe('session mode', () => {
  it('reads a missing mode as words', () => {
    expect(sessionModeOf(null)).toBe('Words');
    expect(sessionModeOf({ sessionMode: null })).toBe('Words');
    expect(sessionModeOf(summary(0, 0, 0))).toBe('Words');
    expect(sessionModeOf(summary(0, 0, 0, { sessionMode: 'Kanji' }))).toBe('Kanji');
  });

  it('reads the mode of a study link, any casing', () => {
    expect(parseSessionMode('kanji')).toBe('Kanji');
    expect(parseSessionMode('Words')).toBe('Words');
    expect(parseSessionMode('both')).toBeNull();
    expect(parseSessionMode(undefined)).toBeNull();
    expect(parseSessionMode(['kanji'])).toBeNull();
  });

  it('picks the part of an interleaved summary that a mode draws from', () => {
    const words = summary(3, 10, 4);
    const kanji = summary(5, 10, 2);
    const both = summary(8, 20, 6, { sessionMode: 'Interleaved', words, kanji });
    expect(summaryForMode(both, 'Words')).toBe(words);
    expect(summaryForMode(both, 'Kanji')).toBe(kanji);
    expect(summaryForMode(both, 'Interleaved')).toBe(both);
    expect(summaryForMode(words, 'Words')).toBe(words);
    expect(summaryForMode(null, 'Words')).toBeNull();
  });

  it('resumes only a session the next request allows', () => {
    expect(canResumeSession('Kanji', null, true)).toBe(false);
    expect(canResumeSession('Words', null, true)).toBe(false);
    expect(canResumeSession('Interleaved', null, true)).toBe(true);
    expect(canResumeSession('Interleaved', null, false)).toBe(false);
    expect(canResumeSession('Words', null, false)).toBe(true);
    expect(canResumeSession('Interleaved', 'Kanji', true)).toBe(false);
    expect(canResumeSession('Kanji', 'Kanji', true)).toBe(true);
  });

  it('targets the new-card limit of the types in the session', () => {
    const settings = { newCardsPerDay: 20, kanjiNewCardsPerDay: 5 };
    expect(newCardTarget('Words', settings)).toBe(20);
    expect(newCardTarget('Kanji', settings)).toBe(5);
    expect(newCardTarget('Interleaved', settings)).toBe(25);

    const part = { reviewsDue: 0, newCardsAvailable: 0, reviewsToday: 0, newCardsToday: 3, reviewBudgetLeft: 0, nextReviewAt: null, hasStudyDecks: true };
    const paused = { ...part, newCardsPaused: true };
    expect(newCardTarget('Words', settings, part)).toBe(20);
    expect(newCardTarget('Words', settings, paused)).toBe(3);
    expect(newCardTarget('Interleaved', settings, { ...part, sessionMode: 'Interleaved', words: paused, kanji: part })).toBe(8);
  });

  it('maps each mode to its card types', () => {
    expect(sessionModeCardTypes('Words')).toEqual([CardType.Word]);
    expect(sessionModeCardTypes('Kanji')).toEqual([CardType.Kanji]);
    expect(sessionModeCardTypes('Interleaved')).toEqual([CardType.Word, CardType.Kanji]);
  });

  it('splits a mode into the single-type modes it draws from', () => {
    expect(singleTypeModes('Words')).toEqual(['Words']);
    expect(singleTypeModes('Kanji')).toEqual(['Kanji']);
    expect(singleTypeModes('Interleaved')).toEqual(['Words', 'Kanji']);
  });
});

describe('resolveSrsCardType', () => {
  it('shows words to a user without kanji whatever the stored preference', () => {
    expect(resolveSrsCardType(CardType.Kanji, false)).toBe(CardType.Word);
    expect(resolveSrsCardType(CardType.Word, true)).toBe(CardType.Word);
  });

  it('keeps kanji while the user has kanji', () => {
    expect(resolveSrsCardType(CardType.Kanji, true)).toBe(CardType.Kanji);
  });
});
