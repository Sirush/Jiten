import type { Ref } from 'vue';
import { useSrsStore } from '~/stores/srsStore';
import type { StudyBatchCard } from '~/types';
import type { StudyCardMode } from '~/utils/srsWriteIn';
import { isKanjiStudyCard, studyCardKey } from '~/utils/studyCard';

const PREFETCH_TRIGGER = 3;
const PREFETCH_AHEAD = 10;
const SENTENCES_AHEAD = 3;

/** The kanji side of a study session: the drawing of the current card, with stroke data, diagrams and sentences loaded a few cards ahead. */
export function useKanjiStudySession(opts: { modeFor: (card: StudyBatchCard) => StudyCardMode; currentMode: Ref<StudyCardMode>; inputPhase: Ref<boolean> }) {
  const srsStore = useSrsStore();
  const drawReferences = useKanjiDrawReferences();
  const drawSentences = useKanjiDrawSentences();
  const kanjiStrokes = useKanjiStrokes();

  const kanjiCard = computed(() => (isKanjiStudyCard(srsStore.currentCard) ? srsStore.currentCard : null));
  const cardKey = computed(() => (srsStore.currentCard ? studyCardKey(srsStore.currentCard) : ''));
  const drawPhase = computed(() => opts.inputPhase.value && opts.currentMode.value === 'draw');

  /** The kanji among the next `count` cards, the current one first, that are drawn or, with `drawn` false, shown. */
  function kanjiAhead(count: number, drawn: boolean): string[] {
    const ahead = srsStore.currentBatch.slice(srsStore.currentCardIndex, srsStore.currentCardIndex + count);
    return ahead
      .filter(isKanjiStudyCard)
      .filter((c) => (opts.modeFor(c) === 'draw') === drawn)
      .map((c) => c.character);
  }

  watch(
    () => [cardKey.value, opts.currentMode.value, srsStore.kanjiReviewStyles.draw] as const,
    ([, , draws]) => {
      if (!draws) return;
      const missing = (c: string) => drawReferences.promptOf(c) === undefined;
      if (kanjiAhead(PREFETCH_TRIGGER, true).some(missing)) void drawReferences.load(kanjiAhead(PREFETCH_AHEAD, true));
    },
    { immediate: true }
  );

  watch(
    () => [cardKey.value, srsStore.kanjiCardLayout.showStrokeOrder] as const,
    ([, show]) => {
      if (!show) return;
      const missing = (c: string) => kanjiStrokes.diagramOf(c) === undefined;
      if (kanjiAhead(PREFETCH_TRIGGER, false).some(missing)) void kanjiStrokes.load(kanjiAhead(PREFETCH_AHEAD, false));
    },
    { immediate: true }
  );

  const learned = ref<ReadonlySet<string>>(new Set());
  const markLearned = (character: string) => {
    if (!learned.value.has(character)) learned.value = new Set([...learned.value, character]);
  };
  const awaitsLearning = (card: StudyBatchCard) => isKanjiStudyCard(card) && card.isNewCard && !learned.value.has(card.character);

  /** A kanji that was reviewed without its lesson is not taught when it comes back in the same session. */
  watch(kanjiCard, (current, previous) => {
    if (previous && previous.character !== current?.character) markLearned(previous.character);
  });

  watch(
    () => [cardKey.value, srsStore.kanjiReviewStyles.learnNew] as const,
    ([, learns]) => {
      if (!learns) return;
      const ahead = (count: number) =>
        srsStore.currentBatch
          .slice(srsStore.currentCardIndex, srsStore.currentCardIndex + count)
          .filter(isKanjiStudyCard)
          .filter(awaitsLearning)
          .map((c) => c.character);
      if (ahead(PREFETCH_TRIGGER).some((c) => drawReferences.promptOf(c) === undefined)) void drawReferences.load(ahead(PREFETCH_AHEAD));
    },
    { immediate: true }
  );

  /** The new kanji to teach before its first review; null once the answer is showing, or for a kanji without stroke data. */
  const learnKanji = computed(() => {
    const card = kanjiCard.value;
    if (!card || !srsStore.kanjiReviewStyles.learnNew || srsStore.isFlipped || !awaitsLearning(card)) return null;
    return drawReferences.referenceOf(card.character) ?? null;
  });

  function finishLearning() {
    if (!kanjiCard.value) return;
    markLearned(kanjiCard.value.character);
    srsStore.restartCardClock();
  }

  const drawsFromSentences = computed(() => srsStore.kanjiReviewStyles.draw && srsStore.kanjiReviewStyles.drawPrompt === 'Sentence');
  watch(
    () => (drawsFromSentences.value ? kanjiAhead(SENTENCES_AHEAD, true) : []),
    (characters) => {
      for (const character of characters) void drawSentences.load(character, drawReferences.promptOf(character)?.exampleWord ?? null);
    },
    { immediate: true }
  );

  const drawReference = computed(() => (kanjiCard.value ? drawReferences.referenceOf(kanjiCard.value.character) : undefined));
  const drawLoadFailed = computed(() => !!kanjiCard.value && drawReferences.hasFailed(kanjiCard.value.character));
  const drawSentence = computed(() => {
    const character = kanjiCard.value?.character;
    if (!character || !drawsFromSentences.value || drawReferences.hasFailed(character)) return null;
    return drawSentences.stateOf(character);
  });

  function rerollDrawSentence() {
    if (kanjiCard.value && drawPhase.value && drawSentence.value) void drawSentences.reroll(kanjiCard.value.character);
  }

  function retryDrawLoad() {
    if (kanjiCard.value) void drawReferences.load([kanjiCard.value.character]);
  }

  return { kanjiCard, drawPhase, drawReference, drawLoadFailed, drawSentence, rerollDrawSentence, retryDrawLoad, learnKanji, finishLearning };
}
