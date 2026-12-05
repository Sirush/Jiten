import { useAuthStore } from '~/stores/authStore';
import { useKanjiNoteStore } from '~/stores/kanjiNoteStore';

/** The user's own keyword per kanji, which stands in for the dictionary meaning wherever a kanji is named. */
export function useKanjiKeywords() {
  const store = useKanjiNoteStore();

  const authStore = useAuthStore();

  onMounted(() =>
    watch(
      () => authStore.isAuthenticated,
      (authenticated) => {
        if (authenticated) void store.loadKeywords();
      },
      { immediate: true }
    )
  );

  const keywordOf = (character: string | null | undefined): string | null => (character ? (store.keywords[character] ?? null) : null);

  const meaningOf = (character: string | null | undefined, dictionaryMeaning: string | null | undefined): string | null =>
    keywordOf(character) ?? dictionaryMeaning ?? null;

  /** The keyword first, then the dictionary meanings it does not repeat. */
  const meaningsOf = (character: string, dictionaryMeanings: string[]): string[] => {
    const keyword = keywordOf(character);
    if (!keyword) return dictionaryMeanings;
    const lowered = keyword.toLowerCase();
    return [keyword, ...dictionaryMeanings.filter((meaning) => meaning.toLowerCase() !== lowered)];
  };

  return { keywordOf, meaningOf, meaningsOf };
}
