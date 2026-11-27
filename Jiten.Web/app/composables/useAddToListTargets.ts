import { useSrsStore } from '~/stores/srsStore';
import { DeckDownloadType, DeckOrder, KanjiDeckSource, StudyDeckType, type StudyDeckDto } from '~/types';

export interface AddToListResult {
  added: number;
  skipped: number;
}

export interface AddToListTarget {
  count: number;
  noun: string;
  nounPlural: string;
  listName: string;
  deckFilter: (deck: StudyDeckDto) => boolean;
  add: (deckId: number) => Promise<AddToListResult>;
  create: (name: string) => Promise<AddToListResult>;
}

const NEW_LIST_DEFAULTS = {
  downloadType: DeckDownloadType.Full,
  order: DeckOrder.ImportOrder,
  minFrequency: 0,
  maxFrequency: 0,
  excludeKana: false,
};

export function useAddToListTargets() {
  const srsStore = useSrsStore();
  const kanjiApi = useKanjiSrsApi();

  function wordList(cards: { wordId: number; readingIndex: number }[], noun: 'card' | 'word' = 'card'): AddToListTarget {
    const add = async (deckId: number): Promise<AddToListResult> => {
      if (cards.length === 1) {
        await srsStore.addDeckWord(deckId, cards[0]!.wordId, cards[0]!.readingIndex, 1);
        return { added: 1, skipped: 0 };
      }
      const result = await srsStore.addDeckWordsBatch(deckId, cards);
      return { added: result?.added ?? cards.length, skipped: 0 };
    };
    return {
      count: cards.length,
      noun,
      nounPlural: `${noun}s`,
      listName: 'word list',
      deckFilter: (deck) => deck.deckType === StudyDeckType.StaticWordList,
      add,
      create: async (name) => {
        const { userStudyDeckId } = await srsStore.addStudyDeck({ deckType: StudyDeckType.StaticWordList, name, ...NEW_LIST_DEFAULTS });
        return add(userStudyDeckId);
      },
    };
  }

  function kanjiList(characters: string[]): AddToListTarget {
    return {
      count: characters.length,
      noun: 'kanji',
      nounPlural: 'kanji',
      listName: 'kanji list',
      deckFilter: (deck) => deck.deckType === StudyDeckType.KanjiDynamic && deck.kanjiSource === KanjiDeckSource.List,
      add: async (deckId) => {
        const result = await kanjiApi.addDeckKanjiBatch(deckId, { characters });
        void srsStore.fetchStudyDecks();
        return { added: result.added, skipped: result.skipped + result.unknown };
      },
      create: async (name) => {
        await srsStore.addStudyDeck({
          deckType: StudyDeckType.KanjiDynamic,
          name,
          ...NEW_LIST_DEFAULTS,
          kanjiSource: KanjiDeckSource.List,
          kanjiCharacters: characters,
        });
        return { added: characters.length, skipped: 0 };
      },
    };
  }

  return { wordList, kanjiList };
}
