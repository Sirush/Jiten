import { describe, expect, it } from 'vitest';
import type { KanjiWritingSentence } from '../../app/types';
import {
  addFetched,
  canReroll,
  currentSentence,
  MAX_ROTATION_SENTENCES,
  kanjiSentenceAudioIds,
  sentenceParts,
  SENTENCES_PER_REQUEST,
  showNextLoaded,
  startRotation,
} from '../../app/utils/kanjiWriting/sentences';

const sentence = (sentenceId: number): KanjiWritingSentence => ({
  sentenceId,
  text: '昨日はパンを食べた。',
  wordStart: 6,
  wordLength: 3,
  reading: 'たべた',
});

const batch = (from: number, count: number) => Array.from({ length: count }, (_, i) => sentence(from + i));

describe('sentence prompts', () => {
  it('shows the word in kana until the answer is shown', () => {
    expect(sentenceParts(sentence(1), false)).toEqual({ before: '昨日はパンを', word: 'たべた', after: '。' });
    expect(sentenceParts(sentence(1), true)).toEqual({ before: '昨日はパンを', word: '食べた', after: '。' });
  });

  it('has nothing to reroll with no sentence, or with a single one and no more to fetch', () => {
    expect(canReroll(undefined)).toBe(false);
    expect(canReroll(startRotation([]))).toBe(false);
    expect(canReroll(startRotation(batch(1, 1)))).toBe(false);
    expect(canReroll(startRotation(batch(1, 2)))).toBe(true);
    expect(canReroll(startRotation(batch(1, SENTENCES_PER_REQUEST)))).toBe(true);
    expect(currentSentence(startRotation([]))).toBeNull();
  });

  it('walks the loaded sentences and wraps when the server has no more', () => {
    const rotation = startRotation(batch(1, 3));

    expect(rotation.exhausted).toBe(true);
    expect(showNextLoaded(rotation)).toBe(true);
    expect(showNextLoaded(rotation)).toBe(true);
    expect(currentSentence(rotation)?.sentenceId).toBe(3);
    expect(showNextLoaded(rotation)).toBe(true);
    expect(currentSentence(rotation)?.sentenceId).toBe(1);
  });

  it('asks for more at the end of a full batch, then shows the first new sentence', () => {
    const rotation = startRotation(batch(1, SENTENCES_PER_REQUEST));
    for (let i = 1; i < SENTENCES_PER_REQUEST; i++) showNextLoaded(rotation);

    expect(showNextLoaded(rotation)).toBe(false);

    addFetched(rotation, [sentence(2), ...batch(10, 2)]);
    expect(currentSentence(rotation)?.sentenceId).toBe(10);
    expect(rotation.list).toHaveLength(SENTENCES_PER_REQUEST + 2);
    expect(rotation.exhausted).toBe(true);
  });

  it('wraps to the first sentence when a fetch brings nothing new', () => {
    const rotation = startRotation(batch(1, SENTENCES_PER_REQUEST));
    rotation.index = SENTENCES_PER_REQUEST - 1;

    addFetched(rotation, []);

    expect(rotation.index).toBe(0);
    expect(rotation.exhausted).toBe(true);
  });

  it('stops fetching once the rotation is full', () => {
    const rotation = startRotation(batch(1, MAX_ROTATION_SENTENCES));
    rotation.exhausted = false;
    rotation.index = MAX_ROTATION_SENTENCES - 1;

    expect(showNextLoaded(rotation)).toBe(true);
    expect(rotation.index).toBe(0);
  });

  it('routes a saved sentence to its own audio id', () => {
    expect(kanjiSentenceAudioIds(sentence(12))).toEqual({ sentenceId: 12 });
    expect(kanjiSentenceAudioIds(sentence(-7))).toEqual({ customSentenceId: 7 });
  });
});
