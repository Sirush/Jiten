import type { KanjiStrokes } from '~/types';
import { createCharacterLoader } from '~/utils/kanjiWriting/characterLoader';

const diagrams = createCharacterLoader<KanjiStrokes>(40);

/** KanjiVG stroke diagrams, kept for the page's lifetime; null for a kanji without data, undefined while it is not loaded. */
export function useKanjiStrokes() {
  const { $api } = useNuxtApp();

  const fetchChunk = async (characters: string[]) => {
    const found = await $api<Record<string, KanjiStrokes>>('kanji/strokes/diagrams', { query: { characters: characters.join('') } });
    return new Map(Object.entries(found));
  };

  return {
    load: (characters: string[]) => diagrams.load(characters, fetchChunk),
    diagramOf: diagrams.get,
    hasFailed: diagrams.hasFailed,
  };
}
