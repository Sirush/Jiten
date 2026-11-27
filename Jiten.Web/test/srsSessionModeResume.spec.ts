import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CardType, type StudyBatchCard, type StudyCardDto, type StudyKanjiCardDto } from '../app/types';

const storage = new Map<string, string>();

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});
vi.stubGlobal('window', {});
vi.stubGlobal('localStorage', {
  getItem: (key: string) => storage.get(key) ?? null,
  setItem: (key: string, value: string) => storage.set(key, value),
  removeItem: (key: string) => storage.delete(key),
});
vi.stubGlobal('useCookie', () => ref(null));
vi.stubGlobal('useState', () => ref(null));

const preview = { againSeconds: 600, hardSeconds: 900, goodSeconds: 86400, easySeconds: 86400 * 4 };

const word = (wordId: number) =>
  ({
    cardId: 0,
    wordId,
    readingIndex: 0,
    state: 0,
    isNewCard: true,
    lapses: 0,
    isLeech: false,
    wordTextPlain: `w${wordId}`,
    readings: [],
    intervalPreview: preview,
  }) as unknown as StudyCardDto;
const kanji = (character: string) =>
  ({
    cardType: CardType.Kanji,
    cardId: 0,
    character,
    state: 0,
    isNewCard: true,
    lapses: 0,
    isLeech: false,
    intervalPreview: preview,
  }) as unknown as StudyKanjiCardDto;

let batchCalls = 0;
const $api = vi.fn((path: string) => {
  if (path.startsWith('srs/study-batch')) {
    batchCalls++;
    return Promise.resolve({ sessionId: 'fresh', cards: [word(9)], newCardsRemaining: 0, reviewsRemaining: 0, newCardsToday: 0, reviewsToday: 0 });
  }
  if (path === 'srs/due-summary')
    return Promise.resolve({
      reviewsDue: 0,
      newCardsAvailable: 0,
      reviewsToday: 0,
      newCardsToday: 0,
      reviewBudgetLeft: 0,
      nextReviewAt: null,
      hasStudyDecks: true,
    });
  if (path === 'srs/card-examples') return Promise.resolve({ examples: {} });
  return Promise.resolve({});
});
vi.stubGlobal('useNuxtApp', () => ({ $api }));

const { useSrsStore } = await import('../app/stores/srsStore');

const KEY = 'srs-session:v2:anon';

function save(cards: StudyBatchCard[], sessionMode?: string) {
  storage.set(
    KEY,
    JSON.stringify({
      version: 2,
      savedAt: Date.now(),
      sessionId: 'saved',
      ...(sessionMode ? { sessionMode } : {}),
      currentBatch: cards,
      currentCardIndex: 1,
      againCardKeys: [],
      learningCardKeys: [],
      clearedGrades: ['good'],
      sessionReviews: [],
      sessionLeeches: [],
      sessionStats: { cardsReviewed: 1, newCardsLearned: 1, correctCount: 1, startTime: Date.now(), gradeCounts: { again: 0, hard: 0, good: 1, easy: 0 } },
      newCardsRemaining: 0,
      reviewsRemaining: 0,
      newCardsToday: 1,
      reviewsToday: 0,
      studyMoreParams: null,
      isWrappingUp: false,
      preWrapUpBatch: [],
    })
  );
}

function storeWith(kanjiStudyEnabled: boolean, requested: 'Words' | 'Kanji' | null = null) {
  const store = useSrsStore();
  store.studySettings = { ...store.studySettings, kanjiStudyEnabled };
  store.requestedSessionMode = requested;
  return store;
}

describe('resuming a saved session', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    storage.clear();
    batchCalls = 0;
    $api.mockClear();
  });

  it('resumes only a mixed session when no mode is requested', async () => {
    const store = storeWith(true);
    save([kanji('寸'), word(1), kanji('乙')], 'Interleaved');

    expect(await store.tryRestoreSession()).toBe(true);
    expect(store.currentBatch[0]).toMatchObject({ character: '寸' });
    expect(store.activeSessionMode).toBe('Interleaved');
    expect(store.currentCardIndex).toBe(1);

    setActivePinia(createPinia());
    save([kanji('寸'), kanji('丁'), kanji('乙')], 'Kanji');
    expect(await storeWith(true).tryRestoreSession()).toBe(false);
    expect(storage.has(KEY)).toBe(false);
  });

  it('discards a saved kanji session once kanji study is off', async () => {
    const store = storeWith(false);
    save([kanji('寸'), kanji('丁'), kanji('乙')], 'Kanji');

    expect(await store.tryRestoreSession()).toBe(false);
    expect(storage.has(KEY)).toBe(false);
    await store.fetchBatch();
    expect(store.currentBatch).toEqual([word(9)]);
    expect(store.activeSessionMode).toBe('Words');
    expect(batchCalls).toBe(1);
  });

  it('resumes a saved session of the requested mode and discards any other', async () => {
    save([kanji('寸'), kanji('丁')], 'Kanji');
    expect(await storeWith(true, 'Kanji').tryRestoreSession()).toBe(true);

    setActivePinia(createPinia());
    save([kanji('寸'), word(1)], 'Interleaved');
    expect(await storeWith(true, 'Kanji').tryRestoreSession()).toBe(false);
    expect(storage.has(KEY)).toBe(false);
  });

  it('reads a save without a mode as words', async () => {
    const words = storeWith(false);
    save([word(1), word(2), word(3)]);
    expect(await words.tryRestoreSession()).toBe(true);
    expect(words.currentCardIndex).toBe(1);
    expect(words.activeSessionMode).toBeNull();

    setActivePinia(createPinia());
    save([word(1), word(2), word(3)]);
    expect(await storeWith(true, 'Kanji').tryRestoreSession()).toBe(false);
  });

  it('drops a live session of another mode than the requested one', async () => {
    const store = storeWith(true);
    await store.fetchBatch();
    store.requestedSessionMode = 'Kanji';

    expect(await store.tryRestoreSession()).toBe(false);
    expect(store.sessionDirty).toBe(true);
  });
});
