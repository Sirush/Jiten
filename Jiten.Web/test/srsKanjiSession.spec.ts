import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CardType, type StudyBatchCard, type StudyCardDto, type StudyKanjiCardDto } from '../app/types';
import { isKanjiStudyCard } from '../app/utils/studyCard';

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});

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
let batchMode: string | undefined;
let reviewResult: Record<string, unknown> = {};
type ApiOptions = { method?: string; body?: Record<string, unknown>; query?: Record<string, unknown> };
const calls: { path: string; options?: ApiOptions }[] = [];

const $api = vi.fn((path: string, options?: ApiOptions) => {
  calls.push({ path, options });
  if (path.startsWith('srs/study-batch')) {
    const cards = batchCards;
    batchCards = [];
    return Promise.resolve({ sessionId: 'session-1', cards, newCardsRemaining: 0, reviewsRemaining: 0, newCardsToday: 0, reviewsToday: 0, mode: batchMode });
  }
  if (path === 'srs/review' || path === 'srs/kanji/review') return Promise.resolve({ newState: 1, intervalPreview: preview, ...reviewResult });
  if (path === 'srs/due-summary')
    return Promise.resolve({
      reviewsDue: 0,
      newCardsAvailable: 0,
      reviewsToday: 0,
      newCardsToday: 0,
      reviewBudgetLeft: 0,
      nextReviewAt: null,
      hasStudyDecks: true,
      hasKanji: true,
    });
  if (path === 'srs/card-examples') return Promise.resolve({ examples: {} });
  if (path === 'srs/review-forecast')
    return Promise.resolve({ dueWithinHour: 1, dueToday: 2, dueTomorrow: 3, nextReviewAt: null, dayBoundaryScheduling: false });
  return Promise.resolve({});
});

vi.stubGlobal('useNuxtApp', () => ({ $api }));

const { useSrsStore } = await import('../app/stores/srsStore');

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));
const callsTo = (path: string) => calls.filter((c) => c.path === path);

async function start(cards: StudyBatchCard[], mode?: string) {
  const store = useSrsStore();
  store.studySettings.pauseBetweenBatches = false;
  batchCards = cards;
  batchMode = mode;
  await store.fetchBatch();
  store.isFlipped = true;
  return store;
}

describe('kanji cards in a study session', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    calls.length = 0;
    batchMode = undefined;
    reviewResult = {};
  });

  it('grades a kanji through the kanji endpoint, keyed by its character', async () => {
    const store = await start([kanji('一'), word(1)], 'Interleaved');
    store.gradeCard(3);
    await flush();

    const review = callsTo('srs/kanji/review')[0]!;
    expect(review.options?.body).toMatchObject({ character: '一', rating: 3, sessionId: 'session-1' });
    expect(review.options?.body).not.toHaveProperty('wordId');
    expect(callsTo('srs/review')).toHaveLength(0);
    expect(store.sessionStats.newCardsLearned).toBe(1);

    store.isFlipped = true;
    store.gradeCard(3);
    await flush();
    expect(callsTo('srs/review')[0]!.options?.body).toMatchObject({ wordId: 1, readingIndex: 0 });
  });

  it('keeps an Again kanji in the session under its own key', async () => {
    const store = await start([kanji('一', false), ...[1, 2, 3, 4, 5, 6].map(word)], 'Interleaved');
    store.gradeCard(1);
    await flush();

    expect(store.againCardKeys.has('k:一')).toBe(true);
    const copies = store.currentBatch.map((c, i) => ('character' in c && c.character === '一' ? i : -1)).filter((i) => i >= 0);
    expect(copies).toHaveLength(1);
    expect(copies[0]).toBeGreaterThan(store.currentCardIndex - 1);
    expect(store.currentCard && 'wordId' in store.currentCard ? store.currentCard.wordId : null).toBe(1);
    expect(store.hardestCards[0]).toMatchObject({ character: '一', wordText: '一', againCount: 1 });
  });

  it('asks for examples and card media of word cards only', async () => {
    await start([kanji('一'), word(7)], 'Interleaved');
    const pairs = callsTo('srs/card-examples').flatMap((c) => (c.options?.body as { pairs: unknown[] }).pairs);
    expect(pairs).toEqual([{ wordId: 7, readingIndex: 0 }]);
  });

  it('undoes a kanji grade through the kanji undo endpoint', async () => {
    const store = await start([kanji('一'), word(1)], 'Kanji');
    store.gradeCard(3);
    await flush();
    await store.undoLastAction();

    expect(callsTo('srs/kanji/undo-review')[0]!.options?.body).toEqual({ character: '一' });
    expect(store.currentCardIndex).toBe(0);
  });

  it('sends kanji quick actions and their undo to the kanji state endpoint', async () => {
    const store = await start([kanji('二', false), word(1)], 'Kanji');
    await store.quickAction('bury');
    await store.undoLastAction();

    expect(callsTo('srs/kanji/set-state').map((c) => c.options?.body)).toEqual([
      { character: '二', state: 'bury-add' },
      { character: '二', state: 'bury-remove', restoreDue: '2026-11-20T00:00:00Z' },
    ]);
    expect(callsTo('srs/set-vocabulary-state')).toHaveLength(0);
  });

  it('undoes a suspension without showing an answer that was still hidden', async () => {
    const store = await start([kanji('二', false), word(1)], 'Kanji');
    store.isFlipped = false;
    await store.quickAction('suspend');
    await store.undoLastAction();
    expect(store.currentCardIndex).toBe(0);
    expect(store.isFlipped).toBe(false);

    store.isFlipped = true;
    await store.quickAction('suspend');
    await store.undoLastAction();
    expect(store.isFlipped).toBe(true);
  });

  it('suspends a kanji leech by character', async () => {
    const store = await start([kanji('三', false), word(1)], 'Kanji');
    await store.suspendLeech({ type: CardType.Kanji, character: '三' });
    expect(callsTo('srs/kanji/set-state')[0]!.options?.body).toEqual({ character: '三', state: 'suspend-add' });
  });

  it('asks later batches for the mode the session started in, and words sessions name no mode', async () => {
    const store = await start([kanji('一')], 'Kanji');
    expect(store.activeSessionMode).toBe('Kanji');
    store.gradeCard(3);
    await flush();
    await flush();
    const batchRequests = calls.filter((c) => c.path.startsWith('srs/study-batch'));
    expect(batchRequests[0]!.path).not.toContain('mode=');
    expect(batchRequests[1]!.path).toContain('mode=Kanji');

    setActivePinia(createPinia());
    calls.length = 0;
    await start([word(1)]);
    expect(calls.filter((c) => c.path.startsWith('srs/study-batch'))[0]!.path).not.toContain('mode=');
    expect(useSrsStore().activeSessionMode).toBe('Words');
  });

  it('loads the kanji forecast for the summary of a kanji session', async () => {
    const store = await start([kanji('一'), kanji('二')], 'Kanji');
    store.gradeCard(3);
    await store.loadSessionForecast();
    expect(callsTo('srs/review-forecast')[0]!.options).toEqual({ query: { mode: 'Kanji' } });
  });

  it('asks for the requested mode, and keeps it for Study More', async () => {
    const store = useSrsStore();
    store.studySettings.pauseBetweenBatches = false;
    store.requestedSessionMode = 'Kanji';
    batchCards = [kanji('一')];
    batchMode = 'Kanji';
    await store.fetchBatch();
    store.startStudyMore({ mode: 'extraNew', extraNewCards: 5 });
    await store.fetchBatch();

    const batchRequests = calls.filter((c) => c.path.startsWith('srs/study-batch'));
    expect(batchRequests).toHaveLength(2);
    for (const request of batchRequests) expect(request.path).toContain('mode=Kanji');

    store.resetSession();
    expect(store.requestedSessionMode).toBeNull();
  });

  it.each(['Words', 'Kanji'] as const)('switches a mixed session to %s when Study More asks for it', async (sessionMode) => {
    const store = useSrsStore();
    batchCards = [word(1), kanji('一')];
    batchMode = 'Interleaved';
    await store.fetchBatch();

    batchMode = sessionMode;
    store.startStudyMore({ mode: 'extraNew', sessionMode, extraNewCards: 5 });
    await store.fetchBatch();

    const batchRequests = calls.filter((c) => c.path.startsWith('srs/study-batch'));
    expect(batchRequests[1]!.path).toContain(`mode=${sessionMode}`);
    expect(batchRequests[1]!.path).toContain('extraNewCards=5');
    expect(store.activeSessionMode).toBe(sessionMode);
  });

  it('spends the extra new cards of a mixed session per card type', async () => {
    const store = useSrsStore();
    store.studySettings.pauseBetweenBatches = false;
    batchCards = [{ ...word(1), isNewCard: true }, kanji('一'), kanji('二')];
    batchMode = 'Interleaved';
    store.startStudyMore({ mode: 'extraNew', sessionMode: 'Interleaved', extraNewCards: 2 });
    await store.fetchBatch();
    for (let i = 0; i < 3; i++) {
      store.isFlipped = true;
      store.gradeCard(4);
      await flush();
    }

    const extras = calls
      .filter((c) => c.path.startsWith('srs/study-batch'))
      .map((c) => new URLSearchParams(c.path.split('?')[1]))
      .map((p) => [p.get('extraNewCards'), p.get('extraNewKanji')]);
    expect(extras).toEqual([
      ['2', '2'],
      ['1', '0'],
    ]);
  });

  it('clears the undo stack when a kanji is forgotten', async () => {
    const store = await start([kanji('一', false), kanji('二', false)], 'Kanji');
    await store.quickAction('forget');
    expect(callsTo('srs/kanji/set-state')[0]?.options?.body).toEqual({ character: '一', state: 'forget-add' });
    expect(store.canUndo).toBe(false);
    expect(isKanjiStudyCard(store.currentCard) && store.currentCard.character).toBe('二');
  });

  it('lists a kanji leech by character for the session summary', async () => {
    reviewResult = { newState: 2, isLeech: true, leechDetected: true, lapses: 8 };
    const store = await start([kanji('三', false), word(1)], 'Kanji');
    store.gradeCard(1);
    await flush();
    expect(store.sessionLeeches[0]).toMatchObject({ type: CardType.Kanji, character: '三', wordText: '三' });
  });

  it('ends the session on a kanji card', async () => {
    reviewResult = { newState: 2 };
    const store = await start([word(1), kanji('一', false)], 'Kanji');
    store.gradeCard(3);
    await flush();
    store.isFlipped = true;
    store.gradeCard(3);
    await flush();
    await flush();
    expect(store.isSessionComplete).toBe(true);
  });
});
