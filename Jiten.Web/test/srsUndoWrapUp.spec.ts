import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { StudyCardDto } from '../app/types';

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});

function card(wordId: number, againSeconds = 600): StudyCardDto {
  return {
    cardId: 0,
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
    intervalPreview: { againSeconds, hardSeconds: 900, goodSeconds: 86400, easySeconds: 86400 * 4 },
  } as unknown as StudyCardDto;
}

const preview = { againSeconds: 600, hardSeconds: 900, goodSeconds: 86400, easySeconds: 86400 * 4 };
let batchCards: StudyCardDto[] = [];

const $api = vi.fn((path: string) => {
  if (path.startsWith('srs/study-batch')) {
    const cards = batchCards;
    batchCards = [];
    return Promise.resolve({ sessionId: 'session-1', cards, newCardsRemaining: 0, reviewsRemaining: 0, newCardsToday: 0, reviewsToday: 0 });
  }
  if (path === 'srs/review') return Promise.resolve({ newState: 2, intervalPreview: preview });
  if (path === 'srs/card-examples') return Promise.resolve({ examples: {} });
  return Promise.resolve({});
});

vi.stubGlobal('useNuxtApp', () => ({ $api }));

const { useSrsStore } = await import('../app/stores/srsStore');

async function start() {
  const store = useSrsStore();
  store.studySettings.pauseBetweenBatches = false;
  store.studySettings.learnAheadMinutes = 20;
  batchCards = Array.from({ length: 10 }, (_, i) => card(i + 1));
  await store.fetchBatch();
  store.isFlipped = true;
  return store;
}

type Store = Awaited<ReturnType<typeof start>>;

const queuedWords = (store: Store) => store.currentBatch.map((c) => (c as StudyCardDto).wordId).sort((a, b) => a - b);
const allWords = Array.from({ length: 10 }, (_, i) => i + 1);

describe('undo around a wrap-up', () => {
  beforeEach(() => setActivePinia(createPinia()));

  it('keeps the total when wrapping up and cancelling after an undo', async () => {
    const store = await start();
    store.gradeCard(3);
    await store.undoLastAction();
    store.wrapUp();
    store.cancelWrapUp();

    expect(queuedWords(store)).toEqual(allWords);
  });

  it('does not duplicate cards when a grade made before the wrap-up is undone', async () => {
    const store = await start();
    store.gradeCard(3);
    store.wrapUp();
    await store.undoLastAction();

    expect(store.isWrappingUp).toBe(true);
    expect(store.progress.total).toBe(1);

    store.cancelWrapUp();
    expect(queuedWords(store)).toEqual(allWords);
  });

  it('does not lose cards when a grade made during a cancelled wrap-up is undone', async () => {
    const store = await start();
    store.wrapUp();
    store.gradeCard(1);
    store.cancelWrapUp();
    await store.undoLastAction();

    expect(store.isWrappingUp).toBe(false);
    expect(queuedWords(store)).toEqual(allWords);
  });

  it('restores the set-aside cards after undoing the last grade of a wrap-up', async () => {
    const store = await start();
    store.wrapUp();
    store.gradeCard(3);
    await store.undoLastAction();

    expect(store.isSessionComplete).toBe(false);
    expect(store.isWrappingUp).toBe(true);

    store.cancelWrapUp();
    expect(queuedWords(store)).toEqual(allWords);
  });

  it('does not duplicate cards when the wrap-up starts while the undo is being saved', async () => {
    const store = await start();
    store.gradeCard(3);
    const undo = store.undoLastAction();
    store.wrapUp();
    await undo;
    store.cancelWrapUp();

    expect(queuedWords(store)).toEqual(allWords);
  });
});
