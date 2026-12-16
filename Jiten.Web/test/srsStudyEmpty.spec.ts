import { describe, expect, it } from 'vitest';
import type { DueSummaryDto, StudySessionMode } from '../app/types';
import {
  componentLockedText,
  lockedWordsText,
  newCardsPausedText,
  studyEmptyReason,
  studyEmptyText,
  studyMoreLockedNotes,
  studyMoreReviewBudgetHit,
} from '../app/utils/srsStudyEmpty';

function summary(reviewsDue: number, reviewBudgetLeft: number, reviewsToday = 0, extra: Partial<DueSummaryDto> = {}): DueSummaryDto {
  return { reviewsDue, reviewBudgetLeft, newCardsAvailable: 0, reviewsToday, newCardsToday: 0, nextReviewAt: null, hasStudyDecks: true, ...extra };
}

const settings = { newCardsPerDay: 20, maxReviewsPerDay: 200, kanjiNewCardsPerDay: 1, kanjiMaxReviewsPerDay: 50 };
const MODES: StudySessionMode[] = ['Words', 'Kanji', 'Interleaved'];

const wordsCapped = summary(30, 0, 200);
const kanjiCapped = summary(4, 0, 50);
const open = summary(0, 10, 3);
const both = (words: DueSummaryDto, kanji: DueSummaryDto) =>
  summary(words.reviewsDue + kanji.reviewsDue, words.reviewBudgetLeft + kanji.reviewBudgetLeft, words.reviewsToday + kanji.reviewsToday, {
    sessionMode: 'Interleaved',
    words,
    kanji,
  });

describe('empty study screen', () => {
  it('names the reason the queue is empty', () => {
    expect(studyEmptyReason(wordsCapped, 5)).toBe('reviewCap');
    expect(studyEmptyReason(both(open, kanjiCapped), 5)).toBe('reviewCap');
    expect(studyEmptyReason(both(open, open), 0)).toBe('newLimit');
    expect(studyEmptyReason(open, 3)).toBe('caughtUp');
    expect(studyEmptyReason(null, 3)).toBe('caughtUp');
  });

  it('says words are locked by the kanji gate when new cards are left but none can be served', () => {
    const locked = summary(0, 10, 3, { lockedWords: 17, lockedBehindKanji: 9 });
    expect(studyEmptyReason(locked, 5)).toBe('locked');
    expect(studyEmptyReason(both(locked, open), 5)).toBe('locked');
    expect(studyEmptyReason(locked, 0)).toBe('newLimit');
    expect(studyEmptyReason(both(summary(30, 0, 200, { lockedWords: 17 }), open), 5)).toBe('reviewCap');
    expect(studyEmptyText('Words', 'locked', locked, settings, null)).toEqual({
      title: 'Words Locked Behind Kanji',
      body: '17 new words are locked behind 9 kanji. Each one unlocks once its kanji are learned.',
    });
    expect(lockedWordsText(summary(0, 10, 3, { lockedWords: 1, lockedBehindKanji: 2 }))).toBe('1 new word is locked behind 2 kanji.');
    expect(lockedWordsText(open)).toBeNull();
  });

  it('says words are locked by the component gate, alone or with the kanji gate', () => {
    const byComponents = summary(0, 10, 3, { componentLockedWords: 4, lockedBehindWords: 1 });
    expect(studyEmptyReason(byComponents, 5)).toBe('locked');
    expect(componentLockedText(byComponents)).toBe('4 new words are locked behind 1 component word.');
    expect(componentLockedText(open)).toBeNull();
    expect(lockedWordsText(byComponents)).toBeNull();
    expect(studyEmptyText('Words', 'locked', byComponents, settings, null)).toEqual({
      title: 'Words Locked Behind Component Words',
      body: '4 new words are locked behind 1 component word. Each one unlocks once its component words are learned.',
    });

    const byBoth = summary(0, 10, 3, { lockedWords: 17, lockedBehindKanji: 9, componentLockedWords: 1, lockedBehindWords: 2 });
    expect(studyEmptyText('Words', 'locked', byBoth, settings, null)).toEqual({
      title: 'New Words Locked',
      body: '17 new words are locked behind 9 kanji. 1 new word is locked behind 2 component words. Each one unlocks once what it is built from is learned.',
    });
  });

  it('keeps the wording of every mode', () => {
    const texts = MODES.flatMap((mode) => [
      studyEmptyText(mode, 'reviewCap', mode === 'Kanji' ? kanjiCapped : wordsCapped, settings, null),
      studyEmptyText(mode, 'newLimit', open, settings, '3h'),
      studyEmptyText(mode, 'newLimit', open, settings, null),
      studyEmptyText(mode, 'caughtUp', open, settings, '3h'),
      studyEmptyText(mode, 'caughtUp', open, settings, null),
    ]);
    texts.push(
      studyEmptyText('Interleaved', 'reviewCap', both(wordsCapped, kanjiCapped), settings, null),
      studyEmptyText('Interleaved', 'reviewCap', both(open, kanjiCapped), settings, null),
      studyEmptyText('Interleaved', 'reviewCap', both(wordsCapped, open), settings, null),
      studyEmptyText('Interleaved', 'newLimit', open, { ...settings, newCardsPerDay: 1 }, null),
      studyEmptyText('Words', 'newLimit', open, { ...settings, newCardsPerDay: 1 }, null),
      studyEmptyText('Words', 'reviewCap', summary(1, 0), settings, null),
      studyEmptyText('Kanji', 'reviewCap', summary(1, 0), settings, null)
    );
    expect(texts).toMatchSnapshot();
  });

  it('says which new cards are paused by the review limit', () => {
    const pausedWords = { ...wordsCapped, newCardsPaused: true };
    const pausedKanji = { ...kanjiCapped, newCardsPaused: true };
    expect(newCardsPausedText(null)).toBeNull();
    expect(newCardsPausedText(wordsCapped)).toBeNull();
    expect(newCardsPausedText(both(wordsCapped, kanjiCapped))).toBeNull();
    expect(newCardsPausedText(pausedWords)).toBe('New cards are paused until due reviews fit within the daily limit.');
    expect(newCardsPausedText(both(pausedWords, open))).toBe('New words are paused until due word reviews fit within their daily limit.');
    expect(newCardsPausedText(both(open, pausedKanji))).toBe('New kanji are paused until due kanji reviews fit within their daily limit.');
    expect(newCardsPausedText(both(pausedWords, pausedKanji))).toBe('New words and kanji are paused until due reviews fit within their daily limits.');

    const body = (words: DueSummaryDto) => studyEmptyText('Words', 'reviewCap', words, settings, null).body;
    expect(body(pausedWords)).toBe(`${body(wordsCapped)} New cards are paused until due reviews fit within the daily limit.`);
  });

  it('explains locked words in Study More, except for a kanji session', () => {
    const locked = both(summary(0, 10, 3, { lockedWords: 17, lockedBehindKanji: 9, componentLockedWords: 4, lockedBehindWords: 1 }), open);
    const components = '4 new words are locked behind 1 component word. Each one unlocks once its component words are learned.';
    expect(studyMoreLockedNotes('Words', locked)).toEqual(['17 new words are locked behind 9 kanji. Choose Kanji above to learn them first.', components]);
    expect(studyMoreLockedNotes('Interleaved', locked)).toEqual([
      '17 new words are locked behind 9 kanji. Each one unlocks once its kanji are learned.',
      components,
    ]);
    expect(studyMoreLockedNotes('Kanji', locked)).toEqual([]);
    expect(studyMoreLockedNotes('Words', both(open, open))).toEqual([]);
    expect(studyMoreLockedNotes('Words', null)).toEqual([]);
  });

  it('offers more reviews once each type has reached its own cap', () => {
    expect(studyMoreReviewBudgetHit('Words', 200, null, settings)).toBe(true);
    expect(studyMoreReviewBudgetHit('Words', 199, null, settings)).toBe(false);
    expect(studyMoreReviewBudgetHit('Kanji', 50, null, settings)).toBe(true);
    expect(studyMoreReviewBudgetHit('Kanji', 49, null, settings)).toBe(false);
    expect(studyMoreReviewBudgetHit('Interleaved', 0, both(open, kanjiCapped), settings)).toBe(true);
    expect(studyMoreReviewBudgetHit('Interleaved', 0, both(open, open), settings)).toBe(false);
    expect(studyMoreReviewBudgetHit('Interleaved', 250, null, settings)).toBe(true);
    expect(studyMoreReviewBudgetHit('Interleaved', 249, open, settings)).toBe(false);
  });
});
