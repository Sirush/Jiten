import { storeToRefs } from 'pinia';
import { useJitenStore } from '~/stores/jitenStore';
import { DEFAULT_KANJI_PRACTICE_SETUP, type KanjiPracticeSetup } from '~/utils/kanjiWriting/sources';

/** The store persists a setting only when its whole value is replaced, so every field write swaps the object. */
export function useKanjiPracticeSetup() {
  const { kanjiPracticeSetup } = storeToRefs(useJitenStore());

  const setup = computed<KanjiPracticeSetup>(() => ({ ...DEFAULT_KANJI_PRACTICE_SETUP, ...kanjiPracticeSetup.value }));

  const field = <K extends keyof KanjiPracticeSetup>(key: K) =>
    computed<KanjiPracticeSetup[K]>({
      get: () => setup.value[key],
      set: (value) => {
        if (Object.is(setup.value[key], value)) return;
        kanjiPracticeSetup.value = { ...setup.value, [key]: value };
      },
    });

  return { setup, field };
}
