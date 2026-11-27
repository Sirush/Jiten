import { ref } from 'vue';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { KanjiCardSentence, KanjiWritingWord } from '../app/types';

const api = vi.fn();
vi.stubGlobal('ref', ref);
vi.stubGlobal('useNuxtApp', () => ({ $api: api }));

const { useKanjiDrawSentences } = await import('../app/composables/useKanjiDrawSentences');

const exampleWord: KanjiWritingWord = { wordId: 7, readingIndex: 1, text: '泳ぐ', reading: 'およぐ', kanjiStart: 0, gloss: 'to swim' };

const sentence = (sentenceId: number): KanjiCardSentence => ({
  sentenceId,
  text: `${sentenceId}泳ぐ。`,
  wordStart: 1,
  wordLength: 2,
  reading: 'およぐ',
  word: exampleWord,
  isSaved: sentenceId < 0,
});

describe('sentences for drawing a kanji', () => {
  beforeEach(() => api.mockReset());

  it('is pending until its sentences arrive, and loads a kanji once', async () => {
    api.mockResolvedValue([sentence(-4), sentence(1)]);
    const sentences = useKanjiDrawSentences();
    expect(sentences.stateOf('泳')).toMatchObject({ pending: true, sentence: null, canReroll: false });

    const loading = sentences.load('泳', exampleWord);
    void sentences.load('泳', exampleWord);
    expect(sentences.stateOf('泳').pending).toBe(true);
    await loading;

    expect(api).toHaveBeenCalledTimes(1);
    expect(api).toHaveBeenCalledWith(`srs/kanji/${encodeURIComponent('泳')}/draw-sentences`, {
      query: { wordId: 7, readingIndex: 1, exclude: undefined },
    });
    expect(sentences.stateOf('泳')).toMatchObject({ pending: false, sentence: { sentenceId: -4, isSaved: true }, canReroll: true, rerolling: false });
  });

  it('rerolls through the loaded sentences, then asks for others without the ones shown', async () => {
    api.mockResolvedValueOnce([-4, -5, 1, 2, 3].map(sentence)).mockResolvedValueOnce([sentence(9)]);
    const sentences = useKanjiDrawSentences();
    await sentences.load('泳', exampleWord);

    for (let i = 0; i < 4; i++) await sentences.reroll('泳');
    expect(api).toHaveBeenCalledTimes(1);
    expect(sentences.stateOf('泳').sentence?.sentenceId).toBe(3);

    await sentences.reroll('泳');
    expect(api).toHaveBeenLastCalledWith(expect.any(String), { query: { wordId: 7, readingIndex: 1, exclude: '-4,-5,1,2,3' } });
    expect(sentences.stateOf('泳').sentence?.sentenceId).toBe(9);

    await sentences.reroll('泳');
    expect(sentences.stateOf('泳').sentence?.sentenceId).toBe(-4);
    expect(api).toHaveBeenCalledTimes(2);
  });

  it('has no sentence when none exists or the request fails', async () => {
    api.mockResolvedValueOnce([]).mockRejectedValueOnce(new Error('offline'));
    const sentences = useKanjiDrawSentences();
    await sentences.load('一', null);
    await sentences.load('二', null);

    for (const character of ['一', '二']) expect(sentences.stateOf(character)).toMatchObject({ pending: false, sentence: null, canReroll: false });
  });
});
