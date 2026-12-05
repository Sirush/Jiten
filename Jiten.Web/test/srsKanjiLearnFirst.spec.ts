import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CardType, type StudyBatchCard, type StudyKanjiCardDto } from '../app/types';
import type { WritingKanji } from '../app/utils/kanjiWriting/reference';

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});

const preview = { againSeconds: 600, hardSeconds: 900, goodSeconds: 86400, easySeconds: 86400 * 4 };

function kanji(character: string, isNewCard = true): StudyKanjiCardDto {
  return {
    cardType: CardType.Kanji,
    cardId: isNewCard ? 0 : 99,
    character,
    state: isNewCard ? 0 : 2,
    isNewCard,
    lapses: 0,
    isLeech: false,
    kanji: { character, meanings: ['one'], onReadings: [], kunReadings: [], strokeCount: 1, grade: 1, jlptLevel: 5, components: [], nestedRadical: null, knownWords: [] },
    intervalPreview: preview,
  };
}

let batchCards: StudyBatchCard[] = [];
const $api = vi.fn((path: string) => {
  if (path.startsWith('srs/study-batch')) {
    const cards = batchCards;
    batchCards = [];
    return Promise.resolve({ sessionId: 'session-1', cards, newCardsRemaining: 0, reviewsRemaining: 0, newCardsToday: 0, reviewsToday: 0, mode: 'Kanji' });
  }
  if (path === 'srs/kanji/review') return Promise.resolve({ newState: 1, intervalPreview: preview });
  return Promise.resolve({});
});
vi.stubGlobal('useNuxtApp', () => ({ $api }));

/** Undefined until loaded; null for a kanji without stroke data. */
const references = ref(new Map<string, WritingKanji | null>());
const loaded: string[][] = [];
const reference = (character: string) => ({ prompt: { character } }) as unknown as WritingKanji;

vi.stubGlobal('useKanjiDrawReferences', () => ({
  load: (characters: string[]) => {
    loaded.push(characters);
    return Promise.resolve();
  },
  promptOf: (character: string) => references.value.get(character),
  referenceOf: (character: string) => references.value.get(character),
  hasFailed: () => false,
  isDrawable: () => true,
}));
vi.stubGlobal('useKanjiDrawSentences', () => ({ load: () => Promise.resolve(), stateOf: () => null, reroll: () => Promise.resolve() }));
vi.stubGlobal('useKanjiStrokes', () => ({ load: () => Promise.resolve(), diagramOf: () => null, hasFailed: () => false }));

const { useSrsStore } = await import('../app/stores/srsStore');
const { useKanjiStudySession } = await import('../app/composables/useKanjiStudySession');

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

async function start(cards: StudyBatchCard[], learnNew = true) {
  const store = useSrsStore();
  store.studySettings.pauseBetweenBatches = false;
  store.studySettings.kanjiReviewStyles = { ...store.kanjiReviewStyles, learnNew };
  batchCards = cards;
  await store.fetchBatch();
  const session = useKanjiStudySession({ modeFor: () => 'srs', currentMode: ref('srs'), inputPhase: ref(false) });
  return { store, session };
}

describe('learning a new kanji before its first review', () => {
  beforeEach(() => {
    setActivePinia(createPinia());
    references.value = new Map();
    loaded.length = 0;
  });

  it('teaches a new kanji once its stroke data is loaded, and only once', async () => {
    const { session } = await start([kanji('一'), kanji('二', false)]);
    expect(loaded[0]).toEqual(['一']);
    expect(session.learnKanji.value).toBeNull();

    references.value = new Map([['一', reference('一')]]);
    expect(session.learnKanji.value?.prompt.character).toBe('一');

    session.finishLearning();
    expect(session.learnKanji.value).toBeNull();
  });

  it('teaches nothing for a review, a kanji without stroke data, or with the setting off', async () => {
    references.value = new Map<string, WritingKanji | null>([
      ['一', reference('一')],
      ['二', null],
    ]);
    expect((await start([kanji('一', false)])).session.learnKanji.value).toBeNull();

    setActivePinia(createPinia());
    expect((await start([kanji('二')])).session.learnKanji.value).toBeNull();

    setActivePinia(createPinia());
    expect((await start([kanji('一')], false)).session.learnKanji.value).toBeNull();
  });

  it('does not teach a kanji that was already answered when it comes back', async () => {
    references.value = new Map([['二', reference('二')]]);
    const { store, session } = await start([kanji('一'), kanji('二')]);

    store.isFlipped = true;
    expect(session.learnKanji.value).toBeNull();
    store.gradeCard(3);
    await flush();
    expect(session.learnKanji.value?.prompt.character).toBe('二');

    references.value = new Map([
      ['一', reference('一')],
      ['二', reference('二')],
    ]);
    await store.undoLastAction();
    await flush();
    expect(store.currentCardIndex).toBe(0);
    expect(session.learnKanji.value).toBeNull();
  });
});
