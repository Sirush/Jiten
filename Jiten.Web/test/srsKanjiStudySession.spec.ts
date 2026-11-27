import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CardType, type DueSummaryDto, type StudyBatchCard, type StudyCardDto, type StudyKanjiCardDto } from '../app/types';
import { studyEmptyReason, studyEmptyText, studyMoreReviewBudgetHit } from '../app/utils/srsStudyEmpty';
import { isKanjiStudyCard, studyCardKey } from '../app/utils/studyCard';

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});

const settings = { newCardsPerDay: 20, maxReviewsPerDay: 200, kanjiNewCardsPerDay: 5, kanjiMaxReviewsPerDay: 100 };

function summary(overrides: Partial<DueSummaryDto> = {}): DueSummaryDto {
  return {
    reviewsDue: 0,
    newCardsAvailable: 0,
    reviewsToday: 0,
    newCardsToday: 0,
    reviewBudgetLeft: 50,
    nextReviewAt: null,
    hasStudyDecks: true,
    ...overrides,
  };
}

describe('empty study screen', () => {
  it('keeps the word wording in a word session', () => {
    const capped = summary({ reviewsDue: 3, reviewBudgetLeft: 0 });
    expect(studyEmptyText('Words', studyEmptyReason(capped, 5), capped, settings, null)).toEqual({
      title: 'Daily review limit reached',
      body: "3 reviews waiting, but you've hit your daily cap of 200. They'll be ready tomorrow or you can use Study More to push ahead.",
    });
    expect(studyEmptyText('Words', 'newLimit', summary(), settings, '2h 5m')).toEqual({
      title: 'Daily new cards done',
      body: "You've added your 20 new cards for today. Next review in 2h 5m.",
    });
    expect(studyEmptyText('Words', 'newLimit', summary(), { ...settings, newCardsPerDay: 1 }, null).body).toBe(
      "You've added your 1 new card for today. Reviews are all caught up."
    );
    expect(studyEmptyText('Words', 'caughtUp', summary(), settings, '5m').body).toBe("You're all caught up — next review in 5m.");
    expect(studyEmptyText('Words', 'caughtUp', summary(), settings, null)).toEqual({
      title: 'All caught up!',
      body: 'Every available word is tracked and no reviews are due. Add a deck or adjust your filters to learn more.',
    });
  });

  it('names kanji and the kanji limits in a kanji session', () => {
    const capped = summary({ reviewsDue: 1, reviewBudgetLeft: 0, sessionMode: 'Kanji' });
    expect(studyEmptyText('Kanji', studyEmptyReason(capped, 5), capped, settings, null).body).toBe(
      "1 kanji review waiting, but you've hit your daily kanji cap of 100. They'll be ready tomorrow or you can use Study More to push ahead."
    );
    expect(studyEmptyText('Kanji', 'newLimit', summary(), settings, null)).toEqual({
      title: 'Daily new kanji done',
      body: "You've added your 5 new kanji for today. Reviews are all caught up.",
    });
    expect(studyEmptyText('Kanji', 'caughtUp', summary(), settings, null).body).toContain('kanji deck');
  });

  it('checks each type against its own cap in a Both session', () => {
    const kanjiCapped = summary({
      reviewsDue: 4,
      reviewBudgetLeft: 150,
      sessionMode: 'Interleaved',
      words: summary({ reviewsDue: 0, reviewBudgetLeft: 150 }),
      kanji: summary({ reviewsDue: 4, reviewBudgetLeft: 0 }),
    });
    expect(studyEmptyReason(kanjiCapped, 3)).toBe('reviewCap');
    expect(studyEmptyText('Interleaved', 'reviewCap', kanjiCapped, settings, null).body).toContain('4 kanji reviews waiting');

    const bothCapped = summary({
      sessionMode: 'Interleaved',
      words: summary({ reviewsDue: 2, reviewBudgetLeft: 0 }),
      kanji: summary({ reviewsDue: 1, reviewBudgetLeft: 0 }),
    });
    expect(studyEmptyText('Interleaved', 'reviewCap', bothCapped, settings, null).body).toContain('2 word reviews and 1 kanji review waiting');

    const wordsCapped = summary({ words: summary({ reviewsDue: 2, reviewBudgetLeft: 0 }), kanji: summary() });
    expect(studyEmptyText('Interleaved', 'reviewCap', wordsCapped, settings, null).body).toContain('daily word cap of 200');

    expect(studyEmptyText('Interleaved', 'newLimit', summary(), settings, null).body).toBe(
      "You've added your 20 new words and 5 new kanji for today. Reviews are all caught up."
    );
  });

  it('offers a higher review limit by the cap of the session type', () => {
    expect(studyMoreReviewBudgetHit('Words', 200, null, settings)).toBe(true);
    expect(studyMoreReviewBudgetHit('Words', 150, null, settings)).toBe(false);
    expect(studyMoreReviewBudgetHit('Kanji', 100, null, settings)).toBe(true);
    expect(studyMoreReviewBudgetHit('Kanji', 99, null, settings)).toBe(false);
    const both = summary({ words: summary({ reviewsToday: 10 }), kanji: summary({ reviewsToday: 100 }) });
    expect(studyMoreReviewBudgetHit('Interleaved', 110, both, settings)).toBe(true);
    const neither = summary({ words: summary({ reviewsToday: 10 }), kanji: summary({ reviewsToday: 10 }) });
    expect(studyMoreReviewBudgetHit('Interleaved', 20, neither, settings)).toBe(false);
  });
});

const preview = { againSeconds: 600, hardSeconds: 900, goodSeconds: 86400, easySeconds: 86400 * 4 };

function word(wordId: number): StudyCardDto {
  return {
    cardId: wordId,
    wordId,
    readingIndex: 0,
    state: 2,
    isNewCard: false,
    lapses: 0,
    isLeech: false,
    wordText: `word${wordId}`,
    wordTextPlain: `word${wordId}`,
    readings: [],
    definitions: [],
    partsOfSpeech: [],
    frequencyRank: 0,
    intervalPreview: preview,
  } as unknown as StudyCardDto;
}

function kanji(character: string, isNewCard = true): StudyKanjiCardDto {
  return {
    cardType: CardType.Kanji,
    cardId: isNewCard ? 0 : 99,
    character,
    state: isNewCard ? 0 : 2,
    isNewCard,
    due: isNewCard ? null : '2026-11-20T00:00:00Z',
    lapses: 0,
    isLeech: false,
    kanji: {
      character,
      meanings: ['one'],
      onReadings: [],
      kunReadings: [],
      strokeCount: 1,
      grade: 1,
      jlptLevel: 5,
      components: [],
      nestedRadical: null,
      knownWords: [],
    },
    intervalPreview: preview,
  };
}

let batchCards: StudyBatchCard[] = [];
let reviewResult: Record<string, unknown> = {};
type ApiOptions = { method?: string; body?: Record<string, unknown> };
const calls: { path: string; options?: ApiOptions }[] = [];

const $api = vi.fn((path: string, options?: ApiOptions) => {
  calls.push({ path, options });
  if (path.startsWith('srs/study-batch')) {
    const cards = batchCards;
    batchCards = [];
    return Promise.resolve({ sessionId: 's', cards, newCardsRemaining: 0, reviewsRemaining: 0, newCardsToday: 0, reviewsToday: 0, mode: 'Kanji' });
  }
  if (path === 'srs/review' || path === 'srs/kanji/review') return Promise.resolve({ newState: 2, intervalPreview: preview, ...reviewResult });
  if (path === 'srs/kanji/undo-review') return Promise.resolve({ success: true, cardDeleted: true });
  if (path === 'srs/card-examples') return Promise.resolve({ examples: {} });
  return Promise.resolve({});
});

vi.stubGlobal('useNuxtApp', () => ({ $api }));

const { useSrsStore } = await import('../app/stores/srsStore');

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

async function start(cards: StudyBatchCard[]) {
  const store = useSrsStore();
  store.studySettings.pauseBetweenBatches = false;
  batchCards = cards;
  await store.fetchBatch();
  store.isFlipped = true;
  return store;
}

describe('kanji cards on the study screen', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    calls.length = 0;
    reviewResult = {};
  });

  it('gives every card in a mixed batch a distinct key and the right card type', async () => {
    const store = await start([kanji('一'), word(1), kanji('二', false), word(2)]);
    expect(store.currentBatch.map(studyCardKey)).toEqual(['k:一', '1-0', 'k:二', '2-0']);
    const seen: boolean[] = [];
    while (store.currentCard) {
      seen.push(isKanjiStudyCard(store.currentCard));
      store.isFlipped = true;
      store.gradeCard(3);
      await flush();
    }
    expect(seen).toEqual([true, false, true, false]);
  });

  it('brings back the unseen candidate after undoing its first review', async () => {
    const store = await start([kanji('一'), kanji('二')]);
    store.gradeCard(3);
    await flush();
    await store.undoLastAction();

    const card = store.currentCard;
    expect(isKanjiStudyCard(card) && card.character).toBe('一');
    expect(card).toMatchObject({ cardId: 0, isNewCard: true });
    expect(store.isFlipped).toBe(true);
  });

  it('clears the undo stack when a kanji is forgotten', async () => {
    const store = await start([kanji('一', false), kanji('二', false)]);
    await store.quickAction('forget');
    expect(calls.find((c) => c.path === 'srs/kanji/set-state')?.options?.body).toEqual({ character: '一', state: 'forget-add' });
    expect(store.canUndo).toBe(false);
    expect(isKanjiStudyCard(store.currentCard) && store.currentCard.character).toBe('二');
  });

  it('lists a kanji leech by character for the session summary', async () => {
    reviewResult = { isLeech: true, leechDetected: true, lapses: 8 };
    const store = await start([kanji('三', false), word(1)]);
    store.gradeCard(1);
    await flush();
    expect(store.sessionLeeches[0]).toMatchObject({ type: CardType.Kanji, character: '三', wordText: '三' });
  });

  it('ends the session on a kanji card', async () => {
    const store = await start([word(1), kanji('一', false)]);
    store.gradeCard(3);
    await flush();
    store.isFlipped = true;
    store.gradeCard(3);
    await flush();
    await flush();
    expect(store.isSessionComplete).toBe(true);
  });
});
