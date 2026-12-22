import type { Ref } from 'vue';

/** Loads a gate list each time its dialog opens; a slower earlier request never overwrites a later one. */
export function useLockedWordsGate<T>(visible: Ref<boolean>, fetchList: () => Promise<T>) {
  const list = ref(null) as Ref<T | null>;
  const loadState = ref<'idle' | 'loading' | 'loaded' | 'failed'>('idle');
  let requestId = 0;

  const load = async () => {
    const id = ++requestId;
    loadState.value = 'loading';
    try {
      const result = await fetchList();
      if (id !== requestId) return;
      list.value = result;
      loadState.value = 'loaded';
    } catch {
      if (id !== requestId) return;
      loadState.value = 'failed';
    }
  };

  watch(visible, (open) => {
    if (open) void load();
  });

  function moreWords(entry: { wordCount: number; words: unknown[] }): string {
    const more = entry.wordCount - entry.words.length;
    return more > 0 ? `and ${more} more` : '';
  }

  return { list, loadState, load, moreWords };
}
