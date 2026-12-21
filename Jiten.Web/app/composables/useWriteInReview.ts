import { useSrsStore } from '~/stores/srsStore';
import { FsrsRating } from '~/types';
import type { StudyBatchCard, StudyKanjiCardDto } from '~/types';
import { retryNote } from '~/utils/kanjiWriting/notes';
import type { BoxResult } from '~/utils/kanjiWriting/session';
import { checkKanjiMeaning, checkKanjiReading, drawingRating, fittingKanjiMode, kanjiModes as kanjiModesOf } from '~/utils/srsKanjiStyles';
import {
  checkMeaning,
  checkReading,
  hasKanji,
  playWriteInChime,
  type StudyCardMode,
  type WriteInMode,
  type WriteInResult,
} from '~/utils/srsWriteIn';
import { createModeBag } from '~/utils/modeBag';
import { isKanjiStudyCard, studyCardKey } from '~/utils/studyCard';

/**
 * Write-in review session logic: per-card modality assignment (equal-split shuffled bag), the
 * input → reveal phase, answer checking, the suggested grade, and the optional auto-advance.
 * Behaviour is entirely client-side — grading still goes through the normal optimistic flow via
 * the `commitGrade` callback.
 */
export function useWriteInReview(opts: {
  commitGrade: (rating: FsrsRating) => void;
  reveal: () => void;
  /** False once the server does not know a kanji, so it is never asked to be drawn. */
  isDrawable?: (character: string) => boolean;
  kanjiKeyword?: (character: string) => string | null;
}) {
  const srsStore = useSrsStore();
  const settings = computed(() => srsStore.studySettings.writeInReview);

  const enabledModes = computed<WriteInMode[]>(() => {
    const modes: WriteInMode[] = [];
    if (settings.value.modalitySrs) modes.push('srs');
    if (settings.value.modalityReading) modes.push('reading');
    if (settings.value.modalityMeaning) modes.push('meaning');
    return modes.length ? modes : ['srs'];
  });

  const enabledKanjiModes = computed<StudyCardMode[]>(() => kanjiModesOf(srsStore.kanjiReviewStyles));

  // Any write-in modality on at all? When only standard cards are enabled the feature is fully inert.
  const writeInActive = computed(() => enabledModes.value.some((m) => m !== 'srs'));

  const wordModes = createModeBag(() => enabledModes.value);
  const kanjiModes = createModeBag(() => enabledKanjiModes.value);

  function kanjiModeFor(card: StudyKanjiCardDto): StudyCardMode {
    const enabled = enabledKanjiModes.value;
    if (enabled.length === 1 && enabled[0] === 'srs') return 'srs';
    if (card.isNewCard && settings.value.skipNewCards) return 'srs';
    return fittingKanjiMode(kanjiModes.modeOf(card.character), enabled, card, opts.isDrawable?.(card.character) ?? true);
  }

  function modeFor(card: StudyBatchCard): StudyCardMode {
    if (isKanjiStudyCard(card)) return kanjiModeFor(card);
    const key = studyCardKey(card);
    const assigned = wordModes.assigned(key);
    if (assigned) return assigned;
    if (!writeInActive.value) return 'srs';
    // Not cached: once the card is graded it comes back as a review and must draw a real mode.
    if (card.isNewCard && settings.value.skipNewCards) return 'srs';
    // Reading mode is pointless for words with no kanji (the shown surface already is the reading).
    // Re-route to meaning if enabled, else fall back to a standard card.
    return wordModes.modeOf(key, (mode) => (mode === 'reading' && !hasKanji(card.wordTextPlain) ? (settings.value.modalityMeaning ? 'meaning' : 'srs') : mode));
  }

  // Re-roll everything if the modality set changes mid-session (e.g. the user edits settings).
  watch([() => enabledModes.value.join(), () => enabledKanjiModes.value.join()], () => {
    wordModes.reset();
    kanjiModes.reset();
  });

  const currentMode = computed<StudyCardMode>(() => (srsStore.currentCard ? modeFor(srsStore.currentCard) : 'srs'));
  const isWriteInCard = computed(() => currentMode.value !== 'srs');
  // Input phase: a write-in card that hasn't been revealed yet.
  const isInputPhase = computed(() => isWriteInCard.value && !srsStore.isFlipped);
  /** A kanji written on paper is graded by the learner, so showing its answer is not giving up. */
  const isPaperDraw = computed(() => currentMode.value === 'draw' && srsStore.kanjiReviewStyles.drawMode === 'Paper');

  const result = ref<WriteInResult | null>(null);
  const typedText = ref('');
  const drawing = shallowRef<BoxResult | null>(null);
  const shake = ref(false);
  const gaveUp = ref(false);
  /** A wrong attempt kept open by Shake & retry; a later right answer still counts as a lapse. */
  const missed = ref(false);
  // A transient prompt shown under the field (e.g. when a meaning answer was only filler words).
  const message = ref<string | null>(null);
  let shakeTimer: ReturnType<typeof setTimeout> | null = null;

  // Suggested grade shown on reveal: Good when the answer was correct, Again otherwise; a drawing suggests its own.
  const suggestedRating = computed<FsrsRating | null>(() => {
    if (!srsStore.isFlipped || !isWriteInCard.value) return null;
    if (missed.value) return FsrsRating.Again;
    if (drawing.value) return drawing.value.ungraded ? null : drawingRating(drawing.value, srsStore.studySettings.gradingButtons);
    if (result.value?.ok) return FsrsRating.Good;
    if (result.value || gaveUp.value) return FsrsRating.Again;
    return null;
  });

  // --- Auto-advance -----------------------------------------------------------------------------
  const autoAdvanceRating = ref<FsrsRating | null>(null);
  const autoAdvanceFraction = ref(0);
  let rafId: number | null = null;
  let autoStart = 0;

  function cancelAutoAdvance() {
    if (rafId !== null) {
      cancelAnimationFrame(rafId);
      rafId = null;
    }
    autoAdvanceRating.value = null;
    autoAdvanceFraction.value = 0;
  }

  function armAutoAdvance(rating: FsrsRating) {
    cancelAutoAdvance();
    const seconds = Math.max(0, settings.value.autoAdvanceSeconds);
    autoAdvanceRating.value = rating;
    if (seconds === 0) {
      autoAdvanceFraction.value = 1;
      // Defer one tick so the reveal renders before we advance.
      setTimeout(() => commit(rating), 0);
      return;
    }
    autoStart = performance.now();
    const tick = (t: number) => {
      const elapsed = (t - autoStart) / 1000;
      autoAdvanceFraction.value = Math.min(1, elapsed / seconds);
      if (autoAdvanceFraction.value >= 1) {
        rafId = null;
        commit(rating);
      } else {
        rafId = requestAnimationFrame(tick);
      }
    };
    rafId = requestAnimationFrame(tick);
  }

  function commit(rating: FsrsRating) {
    cancelAutoAdvance();
    opts.commitGrade(rating);
  }

  // --- Actions ----------------------------------------------------------------------------------
  function triggerShake() {
    shake.value = false;
    void nextTick(() => {
      shake.value = true;
      if (shakeTimer) clearTimeout(shakeTimer);
      shakeTimer = setTimeout(() => {
        shake.value = false;
      }, 500);
    });
  }

  function submit(value: string) {
    const card = srsStore.currentCard;
    if (!card || !isInputPhase.value || currentMode.value === 'draw') return;
    const meaning = currentMode.value === 'meaning';
    const res = isKanjiStudyCard(card)
      ? meaning
        ? checkKanjiMeaning(value, card, opts.kanjiKeyword?.(card.character))
        : checkKanjiReading(value, card)
      : (meaning ? checkMeaning : checkReading)(value, card);

    // Filler-only meaning answer (e.g. "to"): not a real attempt — prompt for a content word and
    // let them retry, without revealing or grading. Same behaviour regardless of the wrong setting.
    if (res.invalid) {
      message.value = 'Type a key word from the meaning. Small words like "to" do not count.';
      triggerShake();
      return;
    }

    message.value = null;
    result.value = res;
    typedText.value = value.trim();
    if (settings.value.sound) playWriteInChime(res.ok);

    if (res.ok) {
      opts.reveal();
      if (settings.value.autoAdvance && (!missed.value || settings.value.autoAdvanceWrong)) armAutoAdvance(suggestedRating.value ?? FsrsRating.Good);
      return;
    }

    if (settings.value.wrongBehavior === 'Retry') {
      missed.value = true;
      message.value = 'Not a match. Try again.';
      triggerShake();
      return;
    }
    // Reveal-on-wrong: flip to the answer, suggest Again.
    opts.reveal();
    if (settings.value.autoAdvance && settings.value.autoAdvanceWrong) armAutoAdvance(FsrsRating.Again);
  }

  /** The learner grades this drawing, so nothing is suggested and nothing advances on its own. */
  function showForGrading(drawn: BoxResult) {
    message.value = null;
    drawing.value = drawn;
    opts.reveal();
  }

  function finishDrawing(drawn: BoxResult) {
    if (!isInputPhase.value || currentMode.value !== 'draw') return;
    if (drawn.ungraded) {
      showForGrading(drawn);
      return;
    }
    const failed = drawn.outcome === 'fail';
    if (settings.value.sound) playWriteInChime(!failed);

    if (failed && settings.value.wrongBehavior === 'Retry' && srsStore.kanjiReviewStyles.drawMode === 'Permissive') {
      missed.value = true;
      message.value = retryNote(drawn);
      triggerShake();
      return;
    }

    message.value = null;
    drawing.value = drawn;
    opts.reveal();
    if (settings.value.autoAdvance && ((!failed && !missed.value) || settings.value.autoAdvanceWrong)) {
      armAutoAdvance(suggestedRating.value ?? drawingRating(drawn, srsStore.studySettings.gradingButtons));
    }
  }

  function clearMessage() {
    message.value = null;
  }

  // The user bailed out of guessing (Reveal button / Esc) — treat it like a wrong answer: reveal,
  // suggest Again, and auto-advance if the user enabled it for wrong answers.
  function giveUp(unfinished: BoxResult | null = null) {
    if (!isInputPhase.value) return;
    if (isPaperDraw.value) {
      opts.reveal();
      return;
    }
    if (unfinished?.ungraded) {
      showForGrading(unfinished);
      return;
    }
    result.value = null;
    gaveUp.value = true;
    drawing.value = unfinished;
    if (settings.value.sound) playWriteInChime(false);
    opts.reveal();
    if (settings.value.autoAdvance && settings.value.autoAdvanceWrong) armAutoAdvance(FsrsRating.Again);
  }

  function resetCard() {
    cancelAutoAdvance();
    result.value = null;
    drawing.value = null;
    gaveUp.value = false;
    missed.value = false;
    shake.value = false;
    message.value = null;
    if (shakeTimer) {
      clearTimeout(shakeTimer);
      shakeTimer = null;
    }
  }

  // New card, or the same card asked again → clear transient per-card state.
  watch([() => srsStore.currentCard && studyCardKey(srsStore.currentCard), () => srsStore.isFlipped], ([key, flipped], [previousKey]) => {
    if (key !== previousKey || !flipped) resetCard();
  });

  onScopeDispose(() => {
    cancelAutoAdvance();
    if (shakeTimer) clearTimeout(shakeTimer);
  });

  return {
    settings,
    enabledModes,
    writeInActive,
    modeFor,
    currentMode,
    isWriteInCard,
    isInputPhase,
    result,
    typedText,
    drawing,
    shake,
    gaveUp,
    message,
    suggestedRating,
    autoAdvanceRating,
    autoAdvanceFraction,
    submit,
    finishDrawing,
    clearMessage,
    giveUp,
    cancelAutoAdvance,
    resetCard,
  };
}
