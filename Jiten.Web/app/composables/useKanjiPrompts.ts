import type { KanjiWritingPrompt } from '~/types';
import { createCharacterLoader } from '~/utils/kanjiWriting/characterLoader';

const prompts = createCharacterLoader<KanjiWritingPrompt>(40);

/** Writing prompts per kanji, kept for the page's lifetime and shared by every caller; null once the server does not know a kanji. */
export function useKanjiPrompts() {
  const { $api } = useNuxtApp();

  const fetchChunk = async (characters: string[]) => {
    const found = await $api<KanjiWritingPrompt[]>('kanji/writing/prompts', { query: { characters: characters.join(''), includeWithoutStrokes: true } });
    return new Map(found.map((prompt) => [prompt.character, prompt]));
  };

  return {
    load: (characters: string[]) => prompts.load(characters, fetchChunk),
    promptOf: prompts.get,
    hasFailed: prompts.hasFailed,
  };
}
