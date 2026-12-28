import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { StudyCardDto } from '../app/types';

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});

function card(wordId: number, goodSeconds = 86400): StudyCardDto {
  return {
    cardId: 0,
    wordId,
    readingIndex: 0,
    state: 0,
    isNewCard: true,
    lapses: 0,
    isLeech: false,
    wordText: `word${wordId}`,
    wordTextPlain: `word${wordId}`,
    readings: [],
    definitions: [],
    partsOfSpeech: [],
    frequencyRank: 0,
    intervalPreview: { againSeconds: 60, hardSeconds: goodSeconds, goodSeconds, easySeconds: 86400 * 4 },
  } as unknown as StudyCardDto;
}

let batchCards: StudyCardDto[] = [];
let savedReviews = 0;
let releaseReviews: (() => void)[] = [];

const $api = vi.fn((path: string) => {
  if (path.startsWith('srs/study-batch')) {
    const cards = batchCards;
    batchCards = [];
    return Promise.resolve({ sessionId: 'session-1', cards, newCardsRemaining: 0, reviewsRemaining: 0, newCardsToday: 0, reviewsToday: 0 });
  }
  if (path === 'srs/review') {
    return new Promise((resolve) => {
      releaseReviews.push(() => {
        savedReviews++;
        resolve({ newState: 2, intervalPreview: { againSeconds: 60, hardSeconds: 86400, goodSeconds: 86400, easySeconds: 86400 * 4 } });
      });
    });
  }
  if (path === 'srs/session-streak') return Promise.resolve({ currentStreak: savedReviews > 0 ? 22 : 21, longestStreak: 46, isNewRecord: false });
  if (path === 'srs/review-forecast') return Promise.resolve({ dueWithinHour: 0, dueToday: 0, dueTomorrow: savedReviews, nextReviewAt: null });
  if (path === 'srs/card-examples') return Promise.resolve({ examples: {} });
  return Promise.resolve({});
});

vi.stubGlobal('useNuxtApp', () => ({ $api }));

const { useSrsStore } = await import('../app/stores/srsStore');

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
const calls = (path: string) => $api.mock.calls.filter(([called]) => called === path).length;

async function saveReviews() {
  releaseReviews.splice(0).forEach((release) => release());
  await flush();
}

async function start(cards: StudyCardDto[]) {
  const store = useSrsStore();
  store.studySettings.pauseBetweenBatches = false;
  batchCards = cards;
  await store.fetchBatch();
  return store;
}

function grade(store: ReturnType<typeof useSrsStore>) {
  store.revealCard();
  store.gradeCard(3);
}

describe('session summary figures', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    $api.mockClear();
    savedReviews = 0;
    releaseReviews = [];
  });

  it("counts the day's first session in the streak and forecast", async () => {
    const store = await start([card(1), card(2)]);
    grade(store);
    grade(store);
    await flush();
    expect(calls('srs/session-streak')).toBe(0);

    await saveReviews();

    expect(store.isSessionComplete).toBe(true);
    expect((await store.loadSessionStreak())?.currentStreak).toBe(22);
    expect((await store.loadSessionForecast())?.dueTomorrow).toBe(2);
    expect(calls('srs/session-streak')).toBe(1);
  });

  it('waits for the last review when a wrap-up ends the session before it is saved', async () => {
    const store = await start([card(1), card(2)]);
    store.wrapUp();
    grade(store);
    await flush();
    expect(store.isSessionComplete).toBe(true);

    const streak = store.loadSessionStreak();
    await saveReviews();

    expect((await streak)?.currentStreak).toBe(22);
  });

  it('refreshes the figures when the session continues after its summary', async () => {
    const store = await start([card(1), card(2)]);
    store.wrapUp();
    grade(store);
    await saveReviews();
    expect((await store.loadSessionForecast())?.dueTomorrow).toBe(1);

    store.cancelWrapUp();
    grade(store);
    await saveReviews();

    expect((await store.loadSessionForecast())?.dueTomorrow).toBe(2);
  });
});
