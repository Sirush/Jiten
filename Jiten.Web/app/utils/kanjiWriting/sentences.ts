import type { KanjiWritingSentence } from '~/types';

export const SENTENCES_PER_REQUEST = 5;
/** The server takes at most 100 excluded ids; past this the rotation only wraps. */
export const MAX_ROTATION_SENTENCES = 50;

export interface SentenceRotation<T extends KanjiWritingSentence = KanjiWritingSentence> {
  list: T[];
  index: number;
  /** The server has no sentence left that is not in the list. */
  exhausted: boolean;
  loading: boolean;
}

export function startRotation<T extends KanjiWritingSentence>(first: T[]): SentenceRotation<T> {
  return { list: [...first], index: 0, exhausted: first.length < SENTENCES_PER_REQUEST, loading: false };
}

export function pendingRotation<T extends KanjiWritingSentence>(): SentenceRotation<T> {
  return { list: [], index: 0, exhausted: true, loading: true };
}

export function currentSentence<T extends KanjiWritingSentence>(rotation: SentenceRotation<T> | undefined): T | null {
  return rotation?.list[rotation.index] ?? null;
}

export function canReroll(rotation: SentenceRotation | undefined): boolean {
  return !!rotation && rotation.list.length > 0 && (rotation.list.length > 1 || !rotation.exhausted);
}

/** Shows the next sentence already loaded; false when the list is at its end and more have to be fetched. */
export function showNextLoaded(rotation: SentenceRotation): boolean {
  if (rotation.index < rotation.list.length - 1) {
    rotation.index++;
    return true;
  }
  if (rotation.exhausted || rotation.list.length >= MAX_ROTATION_SENTENCES) {
    rotation.exhausted = true;
    rotation.index = 0;
    return true;
  }
  return false;
}

/** Appends freshly fetched sentences and shows the first of them, or wraps to the start when none came. */
export function addFetched<T extends KanjiWritingSentence>(rotation: SentenceRotation<T>, fetched: T[]): void {
  const known = new Set(rotation.list.map((s) => s.sentenceId));
  const fresh = fetched.filter((s) => !known.has(s.sentenceId));
  if (fresh.length < SENTENCES_PER_REQUEST) rotation.exhausted = true;
  if (fresh.length === 0) {
    rotation.index = 0;
    return;
  }
  rotation.index = rotation.list.length;
  rotation.list.push(...fresh);
}

/** The sentence cut around the word, which reads in kana until the answer is shown. */
export function sentenceParts(sentence: KanjiWritingSentence, answerShown: boolean): { before: string; word: string; after: string } {
  const end = sentence.wordStart + sentence.wordLength;
  return {
    before: sentence.text.slice(0, sentence.wordStart),
    word: answerShown ? sentence.text.slice(sentence.wordStart, end) : sentence.reading,
    after: sentence.text.slice(end),
  };
}

/** A saved sentence carries its UserExampleSentenceId negated, and its audio comes from another endpoint. */
export function kanjiSentenceAudioIds(sentence: KanjiWritingSentence): { sentenceId?: number; customSentenceId?: number } {
  return sentence.sentenceId < 0 ? { customSentenceId: -sentence.sentenceId } : { sentenceId: sentence.sentenceId };
}
