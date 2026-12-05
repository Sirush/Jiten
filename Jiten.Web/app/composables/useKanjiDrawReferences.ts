import type { KanjiWritingPrompt } from '~/types';
import type { WritingKanji } from '~/utils/kanjiWriting/reference';
import { useKanjiPrompts } from '~/composables/useKanjiPrompts';
import { recentMemo } from '~/utils/kanjiWriting/characterLoader';

/** A study session draws one kanji at a time; the few kept spare a rebuild when a card comes back. */
const KEPT_REFERENCES = 16;

const builder = shallowRef<((prompt: KanjiWritingPrompt) => WritingKanji) | null>(null);
const builderFailed = ref(false);
let builderRequest: Promise<void> | null = null;
const references = recentMemo<KanjiWritingPrompt, WritingKanji>(KEPT_REFERENCES);

function loadBuilder(): Promise<void> {
  return (builderRequest ??= import('~/utils/kanjiWriting/reference')
    .then((module) => {
      builder.value = module.writingKanji;
      builderFailed.value = false;
    })
    .catch(() => {
      builderRequest = null;
      builderFailed.value = true;
    }));
}

/** Stroke data for drawing kanji in a study session; a kanji's references are built the first time they are asked for. */
export function useKanjiDrawReferences() {
  const prompts = useKanjiPrompts();

  return {
    load: async (characters: string[]) => {
      await Promise.all([prompts.load(characters), loadBuilder()]);
    },
    promptOf: prompts.promptOf,
    /** Null once the server has no stroke data for the kanji; undefined while it is not loaded. */
    referenceOf: (character: string): WritingKanji | null | undefined => {
      const prompt = prompts.promptOf(character);
      const build = builder.value;
      if (!prompt || !build) return prompt === null ? null : undefined;
      return references(prompt, build);
    },
    hasFailed: (character: string) => prompts.hasFailed(character) || builderFailed.value,
    isDrawable: (character: string) => prompts.promptOf(character) !== null,
  };
}
