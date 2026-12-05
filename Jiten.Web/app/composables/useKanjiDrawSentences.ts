import type { KanjiCardSentence, KanjiWritingWord } from '~/types';
import { useSentenceRotations } from './useSentenceRotations';

/** Sentences that ask for a kanji to be drawn, one rotation per kanji for the life of the session. */
export function useKanjiDrawSentences() {
  const { $api } = useNuxtApp();
  const words = new Map<string, KanjiWritingWord | null>();

  const rotations = useSentenceRotations<KanjiCardSentence>((character, exclude) => {
    const word = words.get(character);
    return $api<KanjiCardSentence[]>(`srs/kanji/${encodeURIComponent(character)}/draw-sentences`, {
      query: { wordId: word?.wordId, readingIndex: word?.readingIndex, exclude: exclude.length ? exclude.join(',') : undefined },
    });
  });

  /** `exampleWord` is the word to find sentences for once the saved ones run out. */
  async function load(character: string, exampleWord: KanjiWritingWord | null): Promise<void> {
    if (rotations.has(character)) return;
    words.set(character, exampleWord);
    await rotations.load(character);
  }

  return { load, reroll: rotations.reroll, stateOf: rotations.stateOf };
}
