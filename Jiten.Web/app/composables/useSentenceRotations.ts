import type { Ref } from 'vue';
import type { KanjiWritingSentence } from '~/types';
import { addFetched, canReroll, currentSentence, pendingRotation, showNextLoaded, startRotation, type SentenceRotation } from '~/utils/kanjiWriting/sentences';

/** One sentence rotation per key; `fetch` gets the ids already in the rotation, and a failed request counts as no sentences. */
export function useSentenceRotations<T extends KanjiWritingSentence>(fetch: (key: string, exclude: number[]) => Promise<T[]>) {
  const rotations = ref(new Map()) as Ref<Map<string, SentenceRotation<T>>>;

  async function fetchOrNone(key: string, exclude: number[]): Promise<T[]> {
    try {
      return await fetch(key, exclude);
    } catch {
      return [];
    }
  }

  const has = (key: string) => rotations.value.has(key);

  async function load(key: string): Promise<void> {
    if (has(key)) return;
    rotations.value.set(key, pendingRotation());
    rotations.value.set(key, startRotation(await fetchOrNone(key, [])));
  }

  async function reroll(key: string): Promise<void> {
    const rotation = rotations.value.get(key);
    if (!rotation || rotation.loading || !canReroll(rotation) || showNextLoaded(rotation)) return;

    rotation.loading = true;
    const fetched = await fetchOrNone(
      key,
      rotation.list.map((s) => s.sentenceId)
    );
    rotation.loading = false;
    addFetched(rotation, fetched);
  }

  function stateOf(key: string) {
    const rotation = rotations.value.get(key);
    return {
      sentence: currentSentence(rotation),
      pending: !rotation || (rotation.loading && rotation.list.length === 0),
      canReroll: canReroll(rotation),
      rerolling: !!rotation?.loading,
    };
  }

  function reset() {
    rotations.value = new Map();
  }

  return { has, load, reroll, stateOf, reset };
}
