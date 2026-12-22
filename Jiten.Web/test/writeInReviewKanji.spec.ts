import { computed, nextTick, ref, shallowRef, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CardType, FsrsRating, type KanjiReviewStyles, type StudyBatchCard, type StudyCardDto, type StudyKanjiCardDto } from '../app/types';
import { boxResult } from '../app/utils/kanjiWriting/session';

vi.stubGlobal('ref', ref);
vi.stubGlobal('shallowRef', shallowRef);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('nextTick', nextTick);
vi.stubGlobal('onScopeDispose', () => {});
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});
vi.stubGlobal('useNuxtApp', () => ({ $api: () => Promise.resolve({ examples: {} }) }));

const { useSrsStore } = await import('../app/stores/srsStore');
const { useWriteInReview } = await import('../app/composables/useWriteInReview');

function kanji(character: string, isNewCard = false): StudyKanjiCardDto {
  return {
    cardType: CardType.Kanji,
    cardId: 1,
    character,
    state: 2,
    isNewCard,
    kanji: { character, meanings: ['one'], onReadings: ['イチ'], kunReadings: [], knownWords: [], components: [] },
  } as unknown as StudyKanjiCardDto;
}

function word(): StudyCardDto {
  return { cardId: 2, wordId: 1, readingIndex: 0, isNewCard: false, wordTextPlain: '一', readings: [], definitions: [] } as unknown as StudyCardDto;
}

function setUp(cards: StudyBatchCard[], styles: Partial<KanjiReviewStyles>, isDrawable: (c: string) => boolean = () => true) {
  const store = useSrsStore();
  store.currentBatch = cards;
  store.currentCardIndex = 0;
  store.studySettings.kanjiReviewStyles = { standard: false, meaning: false, reading: false, draw: false, drawMode: 'Strict', drawPrompt: 'Word', drawShowInk: false, learnNew: true, ...styles };
  const graded: FsrsRating[] = [];
  const review = useWriteInReview({ commitGrade: (r) => graded.push(r), reveal: () => store.revealCard(), isDrawable });
  return { store, review, graded };
}

describe('kanji styles in a study session', () => {
  beforeEach(() => setActivePinia(createPinia()));

  it('keeps word cards on their own styles', () => {
    const { review } = setUp([word()], { draw: true });
    expect(review.currentMode.value).toBe('srs');
  });

  it('keeps kanji cards standard when only words have write-in styles', () => {
    const { store, review } = setUp([kanji('一')], { standard: true });
    store.studySettings.writeInReview = { ...store.studySettings.writeInReview, modalitySrs: false, modalityReading: true };
    expect(review.currentMode.value).toBe('srs');
  });

  it('gives every enabled style before repeating one, and keeps the style of a card shown again', () => {
    const cards = ['一', '二', '三'].map((c) => kanji(c));
    const { review } = setUp(cards, { meaning: true, reading: true, draw: true });
    const modes = cards.map((c) => review.modeFor(c));
    expect([...modes].sort()).toEqual(['draw', 'meaning', 'reading']);
    expect(cards.map((c) => review.modeFor(c))).toEqual(modes);
  });

  it('shows a new kanji as a standard card, then draws a style once it comes back', () => {
    const { store, review } = setUp([kanji('一', true)], { draw: true });
    expect(review.currentMode.value).toBe('srs');
    store.currentBatch = [kanji('一')];
    expect(review.currentMode.value).toBe('draw');
  });

  it('never asks to draw a kanji the server does not know', () => {
    const { review } = setUp([kanji('一')], { draw: true, meaning: true }, () => false);
    expect(review.currentMode.value).toBe('meaning');
  });

  it('checks a typed answer and suggests a grade', () => {
    const { store, review } = setUp([kanji('一')], { meaning: true });
    review.submit('two');
    expect(store.isFlipped).toBe(true);
    expect(review.suggestedRating.value).toBe(FsrsRating.Again);
    expect(review.typedText.value).toBe('two');
  });

  it('suggests the grade of a finished drawing', () => {
    const { store, review } = setUp([kanji('一')], { draw: true });
    review.finishDrawing(boxResult('一', 'pass', { mistakes: 1 }));
    expect(store.isFlipped).toBe(true);
    expect(review.suggestedRating.value).toBe(FsrsRating.Hard);
    store.studySettings.gradingButtons = 2;
    expect(review.suggestedRating.value).toBe(FsrsRating.Good);
  });

  it('keeps a failed permissive drawing open when wrong answers are retried', () => {
    const { store, review } = setUp([kanji('一')], { draw: true, drawMode: 'Permissive' });
    store.studySettings.writeInReview = { ...store.studySettings.writeInReview, wrongBehavior: 'Retry' };
    review.finishDrawing(boxResult('一', 'fail'));
    expect(store.isFlipped).toBe(false);
    expect(review.message.value).not.toBeNull();
    review.finishDrawing(boxResult('一', 'perfect'));
    expect(store.isFlipped).toBe(true);
    expect(review.suggestedRating.value).toBe(FsrsRating.Again);
  });

  it('shows the answer of a kanji written on paper without counting it as given up', () => {
    const { store, review } = setUp([kanji('一')], { draw: true, drawMode: 'Paper' });
    review.giveUp();
    expect(store.isFlipped).toBe(true);
    expect(review.gaveUp.value).toBe(false);
    expect(review.suggestedRating.value).toBeNull();
  });

  it('shows a self-graded drawing without suggesting a grade or advancing', () => {
    vi.useFakeTimers();
    const { store, review, graded } = setUp([kanji('一')], { draw: true, drawMode: 'SelfGraded' });
    store.studySettings.writeInReview = { ...store.studySettings.writeInReview, wrongBehavior: 'Retry', autoAdvance: true, autoAdvanceSeconds: 0, autoAdvanceWrong: true };
    const drawn = boxResult('一', 'pass', { ungraded: true, expectedStrokes: 1, ink: [[{ x: 1, y: 1 }]] });
    review.giveUp(drawn);
    vi.runAllTimers();
    expect(store.isFlipped).toBe(true);
    expect(review.drawing.value).toEqual(drawn);
    expect(review.gaveUp.value).toBe(false);
    expect(review.suggestedRating.value).toBeNull();
    expect(graded).toEqual([]);
    vi.useRealTimers();
  });

  it('counts an empty self-graded drawing as given up', () => {
    const { review } = setUp([kanji('一')], { draw: true, drawMode: 'SelfGraded' });
    review.giveUp(boxResult('一', 'fail', { revealed: true }));
    expect(review.suggestedRating.value).toBe(FsrsRating.Again);
  });

  it('suggests Again for a typed answer that was right only after a retry', () => {
    const { store, review } = setUp([kanji('一')], { meaning: true });
    store.studySettings.writeInReview = { ...store.studySettings.writeInReview, wrongBehavior: 'Retry' };
    review.submit('two');
    expect(store.isFlipped).toBe(false);
    review.submit('one');
    expect(store.isFlipped).toBe(true);
    expect(review.result.value?.ok).toBe(true);
    expect(review.suggestedRating.value).toBe(FsrsRating.Again);
  });

  it('auto-advances a retried answer only when wrong answers auto-advance, and grades it Again', () => {
    vi.useFakeTimers();
    const { store, review, graded } = setUp([kanji('一')], { meaning: true });
    const retry = { wrongBehavior: 'Retry' as const, autoAdvance: true, autoAdvanceSeconds: 0 };
    store.studySettings.writeInReview = { ...store.studySettings.writeInReview, ...retry, autoAdvanceWrong: false };
    review.submit('two');
    review.submit('one');
    vi.runAllTimers();
    expect(graded).toEqual([]);

    store.isFlipped = false;
    review.resetCard();
    store.studySettings.writeInReview = { ...store.studySettings.writeInReview, autoAdvanceWrong: true };
    review.submit('two');
    review.submit('one');
    vi.runAllTimers();
    expect(graded).toEqual([FsrsRating.Again]);
    vi.useRealTimers();
  });

  it('suggests Good for a typed answer right the first time', () => {
    const { store, review } = setUp([kanji('一')], { meaning: true });
    store.studySettings.writeInReview = { ...store.studySettings.writeInReview, wrongBehavior: 'Retry' };
    review.submit('one');
    expect(review.suggestedRating.value).toBe(FsrsRating.Good);
  });

  it('reveals a failed strict drawing even when wrong answers are retried', () => {
    const { store, review } = setUp([kanji('一')], { draw: true });
    store.studySettings.writeInReview = { ...store.studySettings.writeInReview, wrongBehavior: 'Retry' };
    review.finishDrawing(boxResult('一', 'fail', { hintsUsed: 1 }));
    expect(store.isFlipped).toBe(true);
    expect(review.suggestedRating.value).toBe(FsrsRating.Again);
  });

  it('suggests Again after giving up, with or without ink', () => {
    const { review } = setUp([kanji('一')], { draw: true });
    review.giveUp(boxResult('一', 'fail', { revealed: true, ink: [[{ x: 1, y: 1 }]] }));
    expect(review.drawing.value?.revealed).toBe(true);
    expect(review.suggestedRating.value).toBe(FsrsRating.Again);
  });

  it('starts over when the same card is asked again', async () => {
    const { store, review } = setUp([kanji('一')], { draw: true });
    review.finishDrawing(boxResult('一', 'perfect'));
    await nextTick();
    expect(review.drawing.value).not.toBeNull();
    store.isFlipped = false;
    await nextTick();
    expect(review.drawing.value).toBeNull();
    review.giveUp();
    expect(review.suggestedRating.value).toBe(FsrsRating.Again);
  });
});
