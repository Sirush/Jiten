import type { KanjiWritingPrompt, KanjiWritingWordPage } from '~/types';
import { useKanjiPrompts } from '~/composables/useKanjiPrompts';
import { recentMemo } from '~/utils/kanjiWriting/characterLoader';
import { writingKanji, type WritingKanji } from '~/utils/kanjiWriting/reference';
import { kanjiItem, pickCharacters, withRetry, wordItem, type PracticeOrder, type WritingItem } from '~/utils/kanjiWriting/session';
import { isLocalSource, isWordSource, localSourceCharacters, practiceGroupRange } from '~/utils/kanjiWriting/sources';

const KEPT_KANJI = 16;
const WORDS_PER_REQUEST = 50;
const ITEMS_PER_LOAD = 20;
const LOAD_AHEAD = 10;
const LOAD_ERROR = 'Could not load the set. Check the connection and try again.';

/** An item whose kanji are not loaded yet; `build` gives null when one of them has no stroke data. */
interface PendingItem {
  characters: string[];
  build: () => WritingItem | null;
}

/** The kanji of a set with stroke data, built for writing when first asked for. */
export interface WritingKanjiLookup {
  get: (character: string) => WritingKanji | undefined;
  has: (character: string) => boolean;
}

/** `remaining` is how many more items the source may still give; 0 ends it. */
interface FetchedItems {
  entries: PendingItem[];
  remaining: number;
}

interface SetSource {
  entries: PendingItem[];
  deckId?: number | null;
  /** Left out when only the entries can tell, as for a set started again. */
  hasWords?: boolean;
  /** Fetches further items once the entries run low; `wanted` is how many it may give in all. */
  more?: { fetch: () => Promise<FetchedItems>; wanted: number };
}

/** The items of a practice set, loaded a few at a time so a long set starts as fast as a short one. */
export function useKanjiPracticeSet() {
  const { $api } = useNuxtApp();
  const { setup } = useKanjiPracticeSetup();
  const prompts = useKanjiPrompts();

  const built = recentMemo<KanjiWritingPrompt, WritingKanji>(KEPT_KANJI);
  const kanji = shallowRef<WritingKanjiLookup>({
    get: (character) => {
      const prompt = prompts.promptOf(character);
      return prompt ? built(prompt, writingKanji) : undefined;
    },
    has: (character) => !!prompts.promptOf(character),
  });
  const items = shallowRef<WritingItem[]>([]);
  const pending = shallowRef<PendingItem[]>([]);
  const unfetched = ref(0);
  const loading = ref(false);
  const error = ref<string | null>(null);
  const deckId = ref<number | null>(null);
  const hasWords = ref(false);

  let fetchMore: (() => Promise<FetchedItems>) | null = null;
  let loadingMore: Promise<void> | null = null;
  let setId = 0;

  const upcomingCount = computed(() => pending.value.length + unfetched.value);
  const hasMore = () => pending.value.length > 0 || fetchMore !== null;

  const loadKanji = async (characters: string[]) => {
    await prompts.load(characters);
    if (characters.some(prompts.hasFailed)) throw new Error('The kanji could not be loaded');
  };

  const loadNextItems = async (set: number) => {
    if (pending.value.length < ITEMS_PER_LOAD && fetchMore) {
      const fetched = await fetchMore();
      if (set !== setId) return;
      pending.value = [...pending.value, ...fetched.entries];
      unfetched.value = fetched.remaining;
      if (fetched.remaining === 0) fetchMore = null;
    }

    const batch = pending.value.slice(0, ITEMS_PER_LOAD);
    await loadKanji([...new Set(batch.flatMap((entry) => entry.characters))]);
    if (set !== setId) return;
    pending.value = pending.value.slice(batch.length);
    const built = batch.map((entry) => entry.build()).filter((candidate): candidate is WritingItem => candidate !== null);
    if (built.length > 0) items.value = [...items.value, ...built];
  };

  /** Appends the next items once their kanji are loaded; a failed load leaves them waiting for the next call. */
  const loadMore = (): Promise<void> => {
    if (loadingMore) return loadingMore;
    if (!hasMore()) return Promise.resolve();

    const load: Promise<void> = loadNextItems(setId).finally(() => {
      if (loadingMore === load) loadingMore = null;
    });
    loadingMore = load;
    return load;
  };

  const loadAheadOf = (index: number) => {
    if (items.value.length - index <= LOAD_AHEAD) loadMore().catch(() => {});
  };

  const emptySourceMessage = () => {
    switch (setup.value.source) {
      case 'known':
        return 'No known kanji yet. Kanji appear here once the words that use them are learned.';
      case 'words':
        return 'No learned words with kanji yet. Words appear here once they are learned.';
      case 'deck':
        return setup.value.includeUnknown
          ? 'This deck has no words with kanji that can be drawn.'
          : 'No learned words in this deck yet. Include the words not learned yet to practice them.';
      default:
        return 'None of these kanji have stroke data. Choose other kanji.';
    }
  };

  /** True once the first items are ready; false leaves the reason in `error`. */
  const begin = async (source: () => SetSource | Promise<SetSource>): Promise<boolean> => {
    loading.value = true;
    error.value = null;
    try {
      const { entries, deckId: fromDeck = null, hasWords: ofWords, more } = await source();
      setId++;
      loadingMore = null;
      fetchMore = more?.fetch ?? null;
      pending.value = entries;
      unfetched.value = more?.wanted ?? 0;
      items.value = [];
      deckId.value = fromDeck;
      hasWords.value = ofWords ?? entries.some((entry) => entry.characters.length > 1);

      while (items.value.length === 0 && hasMore()) await loadMore();
      if (items.value.length === 0) error.value = emptySourceMessage();
      return items.value.length > 0;
    } catch {
      error.value = LOAD_ERROR;
      return false;
    } finally {
      loading.value = false;
    }
  };

  const loadedItem = (ready: WritingItem): PendingItem => ({
    characters: ready.boxes.map((b) => b.character),
    build: () => (ready.boxes.every((b) => kanji.value.has(b.character)) ? ready : null),
  });

  /** Draws from the whole list until `count` kanji with stroke data are found, so kanji without any never shorten the set. */
  const kanjiSource = (characters: string[], count: number, order: PracticeOrder): SetSource => {
    const promptKind = setup.value.promptKind;
    const candidates = pickCharacters(characters, characters.length, order);
    let next = 0;
    let wanted = Math.min(count, candidates.length);

    const fetch = async (): Promise<FetchedItems> => {
      const group = candidates.slice(next, next + Math.min(wanted, ITEMS_PER_LOAD));
      await loadKanji(group);
      next += group.length;

      const entries = group
        .filter((character) => kanji.value.has(character))
        .map((character) => ({ characters: [character], build: () => kanjiItem(prompts.promptOf(character)!, promptKind) }));
      wanted -= entries.length;
      return { entries, remaining: Math.min(wanted, candidates.length - next) };
    };

    return { entries: [], hasWords: false, more: { fetch, wanted } };
  };

  const sourceCharacters = async (): Promise<string[]> => {
    const source = setup.value.source;
    if (isLocalSource(source)) return localSourceCharacters(setup.value) ?? [];
    if (source === 'known') return await $api<string[]>('kanji/writing/known');
    if (source === 'grade') {
      const grades = await Promise.all(practiceGroupRange(setup.value).map((grade) => $api<string[]>(`kanji/writing/grade/${grade}`)));
      return grades.flat();
    }

    const wordSourceOnly: 'words' | 'deck' = source;
    throw new Error(`The source ${wordSourceOnly} has no kanji list`);
  };

  const wordSource = (): SetSource => {
    const fromDeck = setup.value.source === 'deck';
    const deck = fromDeck ? setup.value.deckId : null;
    const query = {
      source: fromDeck ? 'deck' : 'known',
      deckId: deck ?? undefined,
      order: setup.value.order === 'source' ? 'frequency' : 'random',
      includeUnknown: fromDeck && setup.value.includeUnknown,
      seed: Math.floor(Math.random() * 2 ** 31),
    };
    const seen = new Set<string>();
    let offset = 0;
    let wanted = setup.value.count;

    const fetch = async (): Promise<FetchedItems> => {
      const page = await $api<KanjiWritingWordPage>('kanji/writing/words', {
        query: { ...query, offset, count: Math.min(wanted, WORDS_PER_REQUEST) },
      });
      const fresh = page.items
        .map(wordItem)
        .filter((word) => !seen.has(word.key))
        .slice(0, wanted);
      for (const word of fresh) seen.add(word.key);
      wanted -= fresh.length;
      const nextOffset = page.nextOffset ?? null;
      if (nextOffset !== null) offset = nextOffset;
      return { entries: fresh.map(loadedItem), remaining: nextOffset === null ? 0 : wanted };
    };

    return { entries: [], deckId: deck, hasWords: true, more: { fetch, wanted } };
  };

  /** Starts the set the setup form describes. */
  const start = () =>
    begin(async () => (isWordSource(setup.value.source) ? wordSource() : kanjiSource(await sourceCharacters(), setup.value.count, setup.value.order)));

  /** Every given kanji, in the order given. */
  const startKanji = (characters: string[]) => begin(() => kanjiSource(characters, characters.length, 'source'));

  /** The given items again, with sentences from the same deck as before. */
  const restart = (again: WritingItem[]) => begin(() => ({ entries: again.map(loadedItem), deckId: deckId.value }));

  const retryLater = (index: number) => {
    items.value = withRetry(items.value, index);
  };

  return { kanji, items, upcomingCount, loading, error, deckId, hasWords, hasMore, loadMore, loadAheadOf, start, startKanji, restart, retryLater };
}
