<script setup lang="ts">
  import { useSrsStore } from '~/stores/srsStore';
  import { CardType, FsrsRating } from '~/types';
  import type { StudyMoreParams, StudySessionMode } from '~/types';
  import { useStudyKeyboard } from '~/composables/useStudyKeyboard';
  import { useStudyTimer } from '~/composables/useStudyTimer';
  import { useSwipeGesture } from '~/composables/useSwipeGesture';
  import { useSrsSessionCache } from '~/composables/useSrsSessionCache';
  import { useToast } from 'primevue/usetoast';
  import type { WriteInMode } from '~/utils/srsWriteIn';
  import type { WritingKanji } from '~/utils/kanjiWriting/reference';
  import { CARD_TYPES } from '~/utils/cardTypes';
  import { formatNextReview } from '~/utils/nextReview';
  import { canResumeSession, parseSessionMode, summaryForMode } from '~/utils/srsSessionMode';
  import { isKanjiStudyCard, isWordStudyCard, studyCardKey, studyCardType, type StudyCardHandle } from '~/utils/studyCard';
  import { studyEmptyReason, studyEmptyText, studyMoreLockedNotes, studyMoreReviewBudgetHit } from '~/utils/srsStudyEmpty';
  import { layoutHasBlock, resolveCardLayout } from '~/utils/cardLayout';
  import { COMPACT_FILL_CLASS, STUDY_CARD_WIDTHS, STUDY_THEMES, isStudyTheme, studyCardFrameClass, studyCardWidthClass } from '~/utils/studyScreen';
  import { UNDO_TOAST_GROUP, showUndoToast } from '~/composables/useMediaListSync';
  import { studyLookupFromClick } from '~/utils/studyLookup';
  import SrsStudyCardPlaceholder from '~/components/SrsStudyCardPlaceholder.vue';

  /** Word-only sessions never load the kanji card; until it lands a placeholder of the card holds its place. */
  const loadKanjiStudyCard = () => import('~/components/SrsKanjiStudyCard.vue');
  const SrsKanjiStudyCard = defineAsyncComponent({ loader: loadKanjiStudyCard, loadingComponent: SrsStudyCardPlaceholder, delay: 0 });

  definePageMeta({ middleware: ['auth'] });
  const { mode: screenMode, compact, noticePending, cardWidth: cardWidthIndex, theme: studyTheme, settle, setMode, keepCompact, setCardWidth, setTheme } = useStudyScreen();
  const bottomBarHeight = ref(0);
  useHead({
    title: 'Study',
    htmlAttrs: {
      class: computed(() => (compact.value ? 'stable-gutter study-compact' : 'stable-gutter')),
      style: computed(() =>
        bottomBarHeight.value ? `--study-bar-height: ${bottomBarHeight.value}px; --undo-toast-bottom: ${bottomBarHeight.value + (compact.value ? 62 : 12)}px` : undefined
      ),
    },
  });

  const srsStore = useSrsStore();
  useSrsSessionCache();
  useTtsPrewarm();
  const router = useRouter();
  const route = useRoute();
  const confirm = useConfirm();
  const toast = useToast();
  const studyHeaderVisible = inject<Ref<boolean>>('studyHeaderVisible', ref(false));

  const hasActiveSession = computed(() => srsStore.sessionStats.cardsReviewed > 0 && !srsStore.isSessionComplete);

  onBeforeRouteLeave(() => {
    if (hasActiveSession.value) {
      return window.confirm('You have an active study session. Leave without finishing?');
    }
  });

  const showSettingsDialog = ref(false);
  const settingsRef = ref<{ saveState: 'idle' | 'saving' | 'saved' | 'error'; save: () => void } | null>(null);
  const showProgressTooltip = ref(false);

  function dismissProgressTooltip() {
    showProgressTooltip.value = false;
  }

  onMounted(() => {
    window.addEventListener('beforeunload', onBeforeUnload);
    window.addEventListener('click', dismissProgressTooltip);
  });
  onUnmounted(() => {
    window.removeEventListener('beforeunload', onBeforeUnload);
    window.removeEventListener('click', dismissProgressTooltip);
  });

  const reloadingForUpdate = useState('build-update-reloading', () => false);

  function onBeforeUnload(e: BeforeUnloadEvent) {
    // The session cache persists on pagehide, so an update reload resumes where the user left off.
    if (hasActiveSession.value && !reloadingForUpdate.value) {
      e.preventDefault();
    }
  }

  const swipeCardRef = ref<HTMLElement | null>(null);
  const cardEntering = ref(false);

  const swipe = useSwipeGesture({
    elementRef: swipeCardRef,
    isEnabled: computed(() => srsStore.isFlipped && srsStore.studySettings.enableSwipeGesture),
    isBusy: computed(() => srsStore.isBusy),
    hapticFeedback: computed(() => srsStore.studySettings.swipeVibration),
    onSwipeComplete: (dir) => {
      handleGrade(dir === 'right' ? FsrsRating.Good : FsrsRating.Again);
    },
  });

  const swipeStyle = computed(() => {
    if (swipe.isDismissing.value) {
      return {
        transform: `translate(${swipe.offsetX.value}px, ${swipe.offsetY.value}px) rotate(${swipe.rotation.value}deg)`,
        opacity: 0,
      };
    }
    if (!swipe.isDragging.value && !swipe.isTransitioning.value) return {};
    return {
      transform: `translate(${swipe.offsetX.value}px, ${swipe.offsetY.value}px) rotate(${swipe.rotation.value}deg)`,
      opacity: swipe.cardOpacity.value,
    };
  });

  const OVERLAY_MAX = 0.15;
  const LABEL_MAX = 0.9;
  const rightOverlayOpacity = computed(() => (swipe.swipeDirection.value === 'right' ? swipe.swipeProgress.value * OVERLAY_MAX : 0));
  const leftOverlayOpacity = computed(() => (swipe.swipeDirection.value === 'left' ? swipe.swipeProgress.value * OVERLAY_MAX : 0));
  const rightLabelOpacity = computed(() => (swipe.swipeDirection.value === 'right' ? Math.max(0, (swipe.swipeProgress.value - 0.4) / 0.6) * LABEL_MAX : 0));
  const leftLabelOpacity = computed(() => (swipe.swipeDirection.value === 'left' ? Math.max(0, (swipe.swipeProgress.value - 0.4) / 0.6) * LABEL_MAX : 0));

  const cardKey = computed(() => {
    const c = srsStore.currentCard;
    return c ? studyCardKey(c) : '';
  });
  const wordCard = computed(() => (isWordStudyCard(srsStore.currentCard) ? srsStore.currentCard : null));
  const currentCardType = computed(() => studyCardType(srsStore.currentCard));
  const kanjiHistoryOpen = ref(false);
  const practiceKanji = shallowRef<WritingKanji | null>(null);
  const lookup = useStudyLookup();
  const lookupAsSheet = useIsBelowMd();
  const lookupUsed = ref(false);

  /** Kanji and word links open over the card. Before the answer is shown they act as the card itself, since the lookup would give it away. */
  function handleCardLink(event: MouseEvent) {
    const target = studyLookupFromClick(event);
    if (!target) return;
    event.preventDefault();
    if (!srsStore.isFlipped) return;
    event.stopPropagation();
    cancelWriteInAuto();
    lookupUsed.value = true;
    lookup.open(target);
  }

  const timerSuspended = computed(
    () =>
      lookup.current.value !== null ||
      showSettingsDialog.value ||
      srsStore.isNoteEditorOpen ||
      kanjiHistoryOpen.value ||
      learnKanji.value !== null ||
      practiceKanji.value !== null
  );

  watch(cardKey, () => {
    practiceKanji.value = null;
    lookup.close();
    const wasDismissing = swipe.isDismissing.value;
    swipe.resetInstant();
    if (wasDismissing) {
      cardEntering.value = true;
      setTimeout(() => {
        cardEntering.value = false;
      }, 250);
    }
  });

  const isMono = computed(() => studyTheme.value === 'mono');
  const cardWidthClass = computed(() => studyCardWidthClass(screenMode.value, cardWidthIndex.value));
  function selectStudyTheme(id: string) {
    if (isStudyTheme(id)) setTheme(id);
  }
  const marksCardType = computed(() => compact.value && (!wordCard.value || layoutHasBlock(resolveCardLayout(srsStore.studySettings), 'cardStatus')));

  const headerButtonSize = computed(() => (compact.value ? 'h-11 w-10 md:w-11' : 'p-2'));
  const headerButtonIdle = computed(() =>
    compact.value
      ? 'text-surface-600 hover:bg-surface-100 dark:text-surface-300 dark:hover:bg-surface-800'
      : 'bg-gray-200/60 dark:bg-gray-800/60 hover:bg-gray-300 dark:hover:bg-gray-700 text-gray-500 hover:text-gray-700 dark:text-gray-400 dark:hover:text-gray-200'
  );

  const progressAsPercent = ref(false);
  onMounted(() => {
    progressAsPercent.value = localStorage.getItem('srs-progress-percent') === '1';
  });
  function toggleProgressAsPercent() {
    progressAsPercent.value = !progressAsPercent.value;
    localStorage.setItem('srs-progress-percent', progressAsPercent.value ? '1' : '0');
  }
  const progressPercent = computed(() => {
    const { remaining, total } = srsStore.progress;
    return total > 0 ? Math.round(((total - remaining) / total) * 100) : 0;
  });

  const bottomBarRef = ref<HTMLElement | null>(null);
  let barObserver: ResizeObserver | null = null;
  onMounted(() => {
    barObserver = new ResizeObserver((entries) => {
      bottomBarHeight.value = entries[0]?.target.getBoundingClientRect().height ?? 0;
    });
    if (bottomBarRef.value) {
      barObserver.observe(bottomBarRef.value);
      bottomBarHeight.value = bottomBarRef.value.offsetHeight;
    }
  });
  watch(bottomBarRef, (el, oldEl) => {
    if (oldEl) barObserver?.unobserve(oldEl);
    if (el) {
      barObserver?.observe(el);
      bottomBarHeight.value = el.offsetHeight;
    }
  });
  onUnmounted(() => barObserver?.disconnect());

  const barColors = {
    rainbow: { easy: 'bg-blue-400', good: 'bg-emerald-400', hard: 'bg-orange-300', action: 'bg-gray-400', again: 'bg-red-400', learning: 'bg-violet-300' },
    mono: {
      easy: 'bg-surface-500',
      good: 'bg-surface-400',
      hard: 'bg-surface-300',
      action: 'bg-surface-300',
      again: 'bg-surface-600 dark:bg-surface-500',
      learning: 'bg-surface-300 dark:bg-surface-600',
    },
  } as const;
  const dotColors = {
    rainbow: { again: 'bg-red-400', hard: 'bg-orange-300', good: 'bg-emerald-400', easy: 'bg-blue-400' },
    mono: { again: 'bg-surface-600', hard: 'bg-surface-400', good: 'bg-surface-400', easy: 'bg-surface-500' },
  } as const;

  const barSegments = computed(() => {
    const total = srsStore.progress.total;
    if (total === 0) return [];
    const counts = { hard: 0, good: 0, easy: 0, action: 0 };
    for (const g of srsStore.clearedGrades) counts[g]++;
    const c = barColors[studyTheme.value];
    const segments: { key: string; width: number; color: string }[] = [];
    if (counts.easy > 0) segments.push({ key: 'easy', width: (counts.easy / total) * 100, color: c.easy });
    if (counts.good > 0) segments.push({ key: 'good', width: (counts.good / total) * 100, color: c.good });
    if (counts.hard > 0) segments.push({ key: 'hard', width: (counts.hard / total) * 100, color: c.hard });
    if (counts.action > 0) segments.push({ key: 'action', width: (counts.action / total) * 100, color: c.action });
    if (srsStore.againCardsAhead > 0) segments.push({ key: 'again', width: (srsStore.againCardsAhead / total) * 100, color: c.again });
    if (srsStore.learningCardsAhead > 0) segments.push({ key: 'learning', width: (srsStore.learningCardsAhead / total) * 100, color: c.learning });
    return segments;
  });

  const studyCardRef = ref<StudyCardHandle | null>(null);

  const { pressedKey } = useStudyKeyboard({
    onGrade: handleGrade,
    onBlacklist: handleBlacklist,
    onForget: handleForget,
    onMaster: handleMaster,
    onSuspend: handleSuspend,
    onBury: handleBury,
    onUndo: handleUndo,
    onWrapUp: handleWrapUp,
    onPauseTimer: handlePauseTimer,
    onReplayAudio: () => studyCardRef.value?.replayAudio(),
    onDictPrev: () => studyCardRef.value?.cycleDictionary(-1),
    onDictNext: () => studyCardRef.value?.cycleDictionary(1),
    onContinueBatch: handleContinueBatch,
    onEndSession: handleEndSession,
    suggestedRating: () => writeInSuggested.value,
    onReveal: handleReveal,
    onCardKey: handleAnswerKey,
  });

  // Write-in review: per-card modality, input/reveal phase, suggested grade and auto-advance.
  const writeIn = useWriteInReview({
    commitGrade: handleGrade,
    reveal: handleFlip,
    isDrawable: useKanjiDrawReferences().isDrawable,
    kanjiKeyword: useKanjiKeywords().keywordOf,
  });
  const {
    currentMode: cardMode,
    modeFor: cardModeFor,
    isWriteInCard,
    isInputPhase: writeInInputPhase,
    shake: writeInShake,
    result: writeInResult,
    typedText: writeInTypedText,
    drawing: writeInDrawing,
    gaveUp: writeInGaveUp,
    message: writeInMessage,
    suggestedRating: writeInSuggested,
    autoAdvanceRating: writeInAutoRating,
    autoAdvanceFraction: writeInAutoFraction,
    submit: writeInSubmit,
    finishDrawing,
    clearMessage: clearWriteInMessage,
    giveUp: writeInGiveUp,
    cancelAutoAdvance: cancelWriteInAuto,
  } = writeIn;

  const writeInMode = computed<WriteInMode>(() => (cardMode.value === 'draw' ? 'srs' : cardMode.value));
  const { kanjiCard, drawPhase, drawReference, drawLoadFailed, drawSentence, rerollDrawSentence, retryDrawLoad, learnKanji, finishLearning } = useKanjiStudySession({
    modeFor: cardModeFor,
    currentMode: cardMode,
    inputPhase: writeInInputPhase,
  });
  const typedPhase = computed(() => writeInInputPhase.value && cardMode.value !== 'draw');

  function handleKanjiLearned() {
    if (practiceKanji.value) {
      practiceKanji.value = null;
      return;
    }
    finishLearning();
    nextTick(() => writeInInputRef.value?.focus());
  }

  function startKanjiPractice() {
    cancelWriteInAuto();
    practiceKanji.value = drawReference.value ?? null;
  }
  const kanjiTypedAnswer = computed(() => (writeInResult.value ? { ok: writeInResult.value.ok, text: writeInTypedText.value, matched: writeInResult.value.matched ?? [] } : null));

  const writeInInputRef = ref<{ focus: () => void } | null>(null);
  const writeInInputBindings = computed(() => ({
    mode: writeInMode.value,
    romajiInput: srsStore.studySettings.writeInReview.romajiInput,
    wrongBehavior: srsStore.studySettings.writeInReview.wrongBehavior,
    shake: writeInShake.value,
    message: writeInMessage.value,
    cardKey: cardKey.value,
    disabled: srsStore.isBusy,
    canUndo: srsStore.canUndo,
    onSubmit: writeInSubmit,
    onChange: clearWriteInMessage,
    onGiveUp: () => writeInGiveUp(),
    onUndo: handleUndo,
  }));

  watch(
    () => srsStore.currentBatch.some(isKanjiStudyCard),
    (hasKanji) => {
      if (hasKanji) void loadKanjiStudyCard();
    },
    { immediate: true }
  );

  function handleReveal() {
    if (writeInInputPhase.value) writeInGiveUp(studyCardRef.value?.unfinishedAnswer() ?? null);
    else handleFlip();
  }

  function handleAnswerKey(e: KeyboardEvent): boolean {
    if (writeInInputPhase.value && e.key === 'Escape') {
      handleReveal();
      e.preventDefault();
      return true;
    }
    return studyCardRef.value?.onKey(e) ?? false;
  }

  const writeInPlacement = computed(() => (srsStore.studySettings.writeInReview.inlineInput ? 'inline' : 'bar'));
  const frontFuriganaForCard = computed<'default' | 'hide' | 'show'>(() => {
    if (writeInMode.value === 'reading') return 'hide';
    if (writeInMode.value === 'meaning') return srsStore.studySettings.writeInReview.meaningShowReading ? 'show' : 'hide';
    return 'default';
  });
  const writeInOutcome = computed<'correct' | 'wrong' | null>(() => {
    // Only tint the headword reading for reading mode — in meaning mode the reading isn't what was tested.
    if (!srsStore.isFlipped || writeInMode.value !== 'reading') return null;
    if (writeInResult.value?.ok) return 'correct';
    if (writeInResult.value || writeInGaveUp.value) return 'wrong';
    return null;
  });

  // Timed review ("Speed Focus"). The stopwatch icon toggles it for the current tab session only,
  // defaulting from the saved setting; sessionStorage keeps it through a refresh but a new session resets it.
  const timedActive = ref(false);
  function toggleTimed() {
    timedActive.value = !timedActive.value;
    sessionStorage.setItem('srs-timed-active', timedActive.value ? '1' : '0');
  }
  // Timed review is suppressed on write-in cards (the question timer would auto-reveal before you can
  // type) unless the user opts to keep it on. Standard cards stay timed normally.
  const effectiveTimedActive = computed(() => timedActive.value && (!isWriteInCard.value || srsStore.studySettings.writeInReview.timed));
  const {
    phase: timerPhase,
    fraction: timerFraction,
    secondsLeft: timerSeconds,
    armed: timerArmed,
    armedLocked: timerLocked,
    paused: timerPaused,
    togglePause: toggleTimerPause,
  } = useStudyTimer({
    active: effectiveTimedActive,
    suspended: timerSuspended,
    onReveal: handleFlip,
    onGrade: handleGrade,
  });
  // Countdown bar colour: muted while paused; otherwise indigo → amber → red as it depletes (red while armed).
  const timerBarClass = computed(() => {
    if (timerPaused.value) return 'bg-surface-400 dark:bg-surface-500';
    if (timerArmed.value) return 'bg-red-500';
    const f = timerFraction.value;
    if (f > 0.5) return 'bg-indigo-400';
    if (f > 0.2) return 'bg-amber-400';
    return 'bg-red-400';
  });
  // Whether the countdown bar should render (respects the "show countdown bar" setting).
  const showTimerBar = computed(
    () => effectiveTimedActive.value && srsStore.studySettings.timedReview.showTimer && timerPhase.value !== 'idle' && !!srsStore.currentCard
  );
  function handlePauseTimer() {
    if (!timedActive.value) return;
    const nowPaused = toggleTimerPause();
    toast.add({ severity: 'info', summary: nowPaused ? 'Timer paused' : 'Timer resumed', life: 1500 });
  }

  const elapsedSeconds = ref(0);
  let elapsedTimer: ReturnType<typeof setInterval> | null = null;
  function startElapsedTimer() {
    stopElapsedTimer();
    elapsedTimer = setInterval(() => {
      elapsedSeconds.value = Math.floor(srsStore.sessionActiveMs() / 1000);
    }, 1000);
  }
  function stopElapsedTimer() {
    if (elapsedTimer) {
      clearInterval(elapsedTimer);
      elapsedTimer = null;
    }
  }
  const elapsedDisplay = computed(() => {
    const s = elapsedSeconds.value;
    const m = Math.floor(s / 60);
    const sec = s % 60;
    return m >= 60 ? `${Math.floor(m / 60)}:${String(m % 60).padStart(2, '0')}:${String(sec).padStart(2, '0')}` : `${m}:${String(sec).padStart(2, '0')}`;
  });
  watch(
    () => srsStore.isSessionComplete,
    (done) => {
      if (done) stopElapsedTimer();
      else startElapsedTimer();
    }
  );
  onUnmounted(stopElapsedTimer);

  const loading = ref(true);

  onMounted(async () => {
    loading.value = true;
    srsStore.requestedSessionMode = parseSessionMode(route.query.mode);
    await srsStore.fetchSettings();
    const restored = await srsStore.tryRestoreSession();
    if (!restored) {
      // Fresh session: drop any stale manual override from a prior session in this tab.
      sessionStorage.removeItem('srs-timed-active');
      await srsStore.fetchBatch();
    }
    // Initialise the session timer toggle AFTER the first card is loaded, so flipping timed mode on
    // starts the countdown on the card that's actually showing (not a not-yet-fetched null card).
    if (restored) {
      // Continuation (e.g. a page refresh mid-session): keep the per-session stopwatch toggle if one was set.
      const storedTimed = sessionStorage.getItem('srs-timed-active');
      timedActive.value = storedTimed != null ? storedTimed === '1' : srsStore.studySettings.timedReview.enabled;
    } else {
      timedActive.value = srsStore.studySettings.timedReview.enabled;
    }
    srsStore.fetchDueSummary();
    settle(srsStore.currentBatch.some((card) => !card.isNewCard));
    loading.value = false;
    if (!srsStore.isSessionComplete && (srsStore.currentCard || restored)) startElapsedTimer();
  });

  /** The offered undo reverts the latest action, so it goes away once anything else happens. */
  function clearActionUndo() {
    toast.removeGroup(UNDO_TOAST_GROUP);
  }
  onUnmounted(clearActionUndo);

  function offerActionUndo(summary: string) {
    if (!compact.value || !srsStore.canUndo) return;
    showUndoToast(toast, summary, handleUndo);
  }

  async function handleGrade(rating: FsrsRating) {
    cancelWriteInAuto();
    clearActionUndo();
    const ok = await srsStore.gradeCard(rating);
    const wasDismissing = swipe.isDismissing.value;
    swipe.resetInstant();
    if (wasDismissing) {
      cardEntering.value = true;
      setTimeout(() => {
        cardEntering.value = false;
      }, 250);
    }
    if (!ok) toast.add({ severity: 'error', summary: 'Review failed', detail: 'Your grade was not saved. Try again.', life: 5000 });
  }

  watch(
    () => srsStore.lastLeechEvent,
    (event) => {
      if (!event) return;
      const summary = event.suspended ? 'Card marked as leech and suspended' : 'Card marked as leech';
      toast.add({ severity: 'warn', summary, life: 3000 });
    }
  );

  watch(
    () => srsStore.lastAutoBuryEvent,
    (event) => {
      if (!event) return;
      toast.add({
        severity: 'info',
        summary: 'Buried until tomorrow',
        detail: `“${event.wordText}” hit your daily bury threshold. It will be shown again tomorrow.`,
        life: 4000,
      });
    }
  );

  watch(
    () => srsStore.lastReviewError,
    (err) => {
      if (!err) return;
      if (err.dropped) {
        toast.add({ severity: 'warn', summary: 'Card removed from this session', detail: `“${err.wordText}” is suspended or blacklisted and can no longer be reviewed.`, life: 6000 });
        return;
      }
      toast.add({ severity: 'error', summary: 'Review not saved due to an error', detail: `“${err.wordText}” will be shown again.`, life: 5000 });
    }
  );

  function handleFlip() {
    srsStore.revealCard();
  }

  async function handleBlacklist() {
    if (srsStore.isBusy) return;
    clearActionUndo();
    const ok = await srsStore.quickAction('blacklist');
    if (!ok) toast.add({ severity: 'error', summary: 'Action failed', detail: 'Could not blacklist card. Try again.', life: 5000 });
    else offerActionUndo('Blacklisted');
  }

  async function handleMaster() {
    const copy = CARD_TYPES[currentCardType.value].copy;
    if (srsStore.isBusy) return;
    clearActionUndo();
    const ok = await srsStore.quickAction('master');
    if (!ok) {
      toast.add({ severity: 'error', summary: 'Action failed', detail: 'Could not master card. Try again.', life: 5000 });
      return;
    }
    offerActionUndo('Mastered');
    if (srsStore.lastAutoRestoredCount > 0)
      toast.add({
        severity: 'info',
        summary: 'History restored',
        detail: copy.historyRestored,
        life: 5000,
      });
  }

  async function handleSuspend() {
    clearActionUndo();
    const ok = await srsStore.quickAction('suspend');
    if (!ok) toast.add({ severity: 'error', summary: 'Action failed', detail: 'Could not suspend card. Try again.', life: 5000 });
  }

  async function handleBury() {
    clearActionUndo();
    const ok = await srsStore.quickAction('bury');
    if (!ok) toast.add({ severity: 'error', summary: 'Action failed', detail: 'Could not bury card. Try again.', life: 5000 });
  }

  function handleForget() {
    confirm.require({
      message: CARD_TYPES[currentCardType.value].copy.forgetConfirm,
      header: 'Forget Card',
      acceptLabel: 'Forget',
      rejectLabel: 'Cancel',
      accept: async () => {
        clearActionUndo();
        const ok = await srsStore.quickAction('forget');
        if (!ok) toast.add({ severity: 'error', summary: 'Action failed', detail: 'Could not reset card. Try again.', life: 5000 });
      },
    });
  }

  async function handleUndo() {
    clearActionUndo();
    const ok = await srsStore.undoLastAction();
    if (ok) toast.add({ severity: 'info', summary: 'Undone', life: 2000 });
    else toast.add({ severity: 'error', summary: 'Undo failed', detail: 'Could not undo last action. Try again.', life: 5000 });
  }

  function handleWrapUp() {
    if (srsStore.isWrappingUp) srsStore.cancelWrapUp();
    else srsStore.wrapUp();
  }

  // Batch-complete checkpoint: load the next batch, or end the session (→ summary).
  async function handleContinueBatch() {
    await srsStore.continueBatch();
  }
  function handleEndSession() {
    srsStore.endSessionFromBatch();
  }

  const continueButtonRef = ref<{ $el?: HTMLElement } | null>(null);

  watch(
    () => srsStore.batchComplete,
    async (complete) => {
      if (!complete) return;
      await nextTick();
      continueButtonRef.value?.$el?.focus();
    }
  );

  async function exitStudy() {
    stopElapsedTimer();
    await router.push('/srs/decks');
    srsStore.resetSession();
  }

  const showStudyMoreDialog = ref(false);
  const studyMoreSessionMode = ref<StudySessionMode>('Words');

  function studyMore() {
    studyMoreSessionMode.value = currentMode.value;
    showStudyMoreDialog.value = true;
  }

  /** A reload resumes only a session of the mode in the URL, so a changed mode has to be written there. */
  async function keepModeInUrl(mode?: StudySessionMode) {
    if (!mode || canResumeSession(mode, parseSessionMode(route.query.mode), !!srsStore.studySettings.kanjiStudyEnabled)) return;
    await router.replace({ query: { ...route.query, mode: mode.toLowerCase() } });
  }

  async function handleStudyMoreSelect(params: StudyMoreParams) {
    showStudyMoreDialog.value = false;
    srsStore.startStudyMore(params);
    await keepModeInUrl(params.sessionMode);
    await srsStore.fetchBatch();
    if (!srsStore.isSessionComplete) startElapsedTimer();
  }

  const currentMode = computed(() => srsStore.activeSessionMode ?? srsStore.requestedSessionMode ?? srsStore.sessionMode);
  const modeSummary = computed(() => summaryForMode(srsStore.dueSummary, currentMode.value));

  const nextReviewText = computed(() => formatNextReview(modeSummary.value?.nextReviewAt));

  // Why is the queue empty? The batch returned nothing, so disambiguate the cause
  // using the due summary (raw due/budget counts) rather than just the new-card budget.
  const emptyReason = computed(() => studyEmptyReason(modeSummary.value, srsStore.newCardsRemaining));
  const emptyWaiting = computed(() => emptyReason.value === 'reviewCap' || emptyReason.value === 'locked');
  const emptyText = computed(() => studyEmptyText(currentMode.value, emptyReason.value, modeSummary.value, srsStore.studySettings, nextReviewText.value));
  const studyMoreBudgetHit = computed(() => {
    const mode = studyMoreSessionMode.value;
    const summary = summaryForMode(srsStore.dueSummary, mode);
    const reviewsToday = mode === currentMode.value ? srsStore.reviewsToday : (summary?.reviewsToday ?? 0);
    return studyMoreReviewBudgetHit(mode, reviewsToday, summary, srsStore.studySettings);
  });
  const studyMoreNotes = computed(() => studyMoreLockedNotes(studyMoreSessionMode.value, srsStore.dueSummary));
</script>

<template>
  <div class="flex-1 min-h-0 flex flex-col">
    <!-- Loading (card-front skeleton) -->
    <div v-if="loading" class="flex-1 overflow-y-auto min-h-0 flex flex-col items-center" :class="compact ? 'md:px-4' : 'px-2 pt-4 md:pt-8'">
      <!-- Progress row placeholder -->
      <div
        class="w-full grid grid-cols-[1fr_auto_1fr] items-center"
        :class="[cardWidthClass, compact ? 'mb-[3px] h-12 px-2 md:mb-[15px] md:px-0' : 'mb-5']"
      >
        <div class="flex items-center gap-2">
          <div class="h-5 w-14 rounded bg-surface-200 dark:bg-surface-700 animate-pulse" />
          <div class="h-5 w-16 rounded bg-surface-200 dark:bg-surface-700 animate-pulse" />
        </div>
        <div class="h-6 w-16 rounded bg-surface-200 dark:bg-surface-700 animate-pulse justify-self-center" />
        <div />
      </div>
      <!-- Card front placeholder -->
      <div class="w-full" :class="cardWidthClass">
        <div class="flex flex-col items-center" :class="studyCardFrameClass(compact)">
          <div v-if="!compact" class="h-4 w-16 rounded bg-surface-200 dark:bg-surface-700 animate-pulse mb-6" />
          <div class="h-12 md:h-14 w-48 md:w-56 rounded-lg bg-surface-200 dark:bg-surface-700 animate-pulse" />
          <div class="h-4 w-40 rounded bg-surface-200 dark:bg-surface-700 animate-pulse mt-10" />
        </div>
      </div>
    </div>

    <!-- Error state -->
    <div v-else-if="srsStore.fetchError" class="flex-1 flex items-center justify-center px-2">
      <div class="text-center py-16">
        <div class="text-red-400 text-lg mb-4">{{ srsStore.fetchError }}</div>
        <div class="flex justify-center gap-3">
          <Button label="Retry" icon="pi pi-refresh" @click="srsStore.fetchBatch()" />
          <Button label="Back to Decks" severity="secondary" @click="exitStudy" />
        </div>
      </div>
    </div>

    <!-- Session complete -->
    <div v-else-if="srsStore.isSessionComplete" class="flex-1 flex items-center justify-center px-2">
      <SrsSessionSummary
        :cards-reviewed="srsStore.sessionStats.cardsReviewed"
        :new-cards-learned="srsStore.sessionStats.newCardsLearned"
        :correct-count="srsStore.sessionStats.correctCount"
        :active-ms="srsStore.sessionStats.activeMs"
        :hardest-cards="srsStore.hardestCards"
        :grade-counts="srsStore.sessionStats.gradeCounts"
        :retention="srsStore.sessionStats.retention"
        :leeches="srsStore.sessionLeeches"
        :buried="srsStore.sessionBuried"
        @close="exitStudy"
        @study-more="studyMore"
        @suspend-leech="srsStore.suspendLeech"
      />
    </div>

    <!-- Study mode -->
    <template v-else-if="srsStore.currentCard || srsStore.isLoading">
      <!-- Scrollable content area -->
      <div
        class="flex-1 overflow-y-auto min-h-0 flex flex-col items-center"
        :class="compact ? 'md:px-4 md:after:h-4 md:after:shrink-0' : 'px-2 pt-4 md:pt-8'"
        :style="{ paddingBottom: `${bottomBarHeight + (compact ? 0 : 16)}px`, minHeight: `${bottomBarHeight + 200}px` }"
      >
        <!-- Progress info -->
        <div
          class="w-full grid grid-cols-[auto_minmax(0,1fr)_auto] items-center gap-x-1 md:grid-cols-[1fr_auto_1fr]"
          :class="[cardWidthClass, compact ? 'min-h-12 px-2 md:px-0' : 'mb-2']"
        >
          <div class="flex items-center gap-1.5 whitespace-nowrap">
            <span
              class="text-xs px-1.5 py-0.5 rounded bg-blue-100 dark:bg-blue-900/40 text-blue-700 dark:text-blue-300 tabular-nums"
              :class="{ 'font-bold': marksCardType && srsStore.currentCard?.isNewCard }"
            >
              {{ srsStore.remainingByType.new }} new
            </span>
            <span
              class="text-xs px-1.5 py-0.5 rounded bg-emerald-100 dark:bg-emerald-900/40 text-emerald-800 dark:text-emerald-300 tabular-nums"
              :class="{ 'font-bold': marksCardType && srsStore.currentCard && !srsStore.currentCard.isNewCard }"
            >
              {{ srsStore.remainingByType.review }} review
            </span>
            <span
              v-if="srsStore.isWrappingUp"
              class="text-xs px-1.5 py-0.5 rounded bg-amber-100 dark:bg-amber-900/40 text-amber-600 dark:text-amber-300 tabular-nums"
            >
              {{ srsStore.progress.remaining }} left
            </span>
          </div>
          <div class="flex flex-wrap items-baseline justify-center gap-x-2">
            <Tooltip :content="progressAsPercent ? 'Show card count' : 'Show percentage'">
              <button
                type="button"
                class="text-base md:text-lg font-semibold tabular-nums whitespace-nowrap text-surface-700 dark:text-surface-200 cursor-pointer rounded focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500"
                @click="toggleProgressAsPercent"
              >
                <template v-if="progressAsPercent">{{ progressPercent }}%</template>
                <template v-else>
                  {{ srsStore.progress.current }}
                  <span class="text-surface-400 dark:text-surface-400 font-normal">/ {{ srsStore.progress.total }}</span>
                </template>
              </button>
            </Tooltip>
            <div v-if="srsStore.studySettings.showElapsedTime" class="text-xs tabular-nums text-surface-600 dark:text-surface-400">
              {{ elapsedDisplay }}
            </div>
          </div>
          <div class="flex items-center justify-end" :class="{ 'gap-1': !compact }">
            <Tooltip
              :content="
                !timedActive
                  ? 'Timed review off — click to turn on'
                  : timerPaused
                    ? 'Timed review paused — press P to resume'
                    : 'Timed review on — click to turn off'
              "
            >
              <button
                class="inline-flex items-center justify-center rounded-lg transition-colors"
                :class="[
                  headerButtonSize,
                  !timedActive
                    ? headerButtonIdle
                    : timerPaused
                      ? 'bg-amber-500 text-white hover:bg-amber-600'
                      : 'bg-indigo-500 text-white hover:bg-indigo-600',
                ]"
                :aria-label="timedActive ? 'Turn off timed review' : 'Turn on timed review'"
                @click="toggleTimed()"
              >
                <Icon :name="!timedActive ? 'material-symbols:timer-outline' : timerPaused ? 'material-symbols:pause' : 'material-symbols:timer'" size="18" />
              </button>
            </Tooltip>
            <Tooltip :content="srsStore.isWrappingUp ? 'Cancel wrap-up' : 'Finish learning cards then end'">
              <button
                class="inline-flex items-center justify-center rounded-lg transition-colors"
                :class="[headerButtonSize, srsStore.isWrappingUp ? 'bg-amber-500 text-white hover:bg-amber-600' : headerButtonIdle]"
                :aria-label="srsStore.isWrappingUp ? 'Cancel wrap-up' : 'Wrap up session'"
                @click="handleWrapUp()"
              >
                <Icon :name="srsStore.isWrappingUp ? 'material-symbols:undo' : 'material-symbols:exit-to-app'" size="18" />
              </button>
            </Tooltip>
            <button
              class="inline-flex items-center justify-center rounded-lg transition-colors"
              :class="[headerButtonSize, headerButtonIdle]"
              aria-label="Toggle navigation"
              @click="studyHeaderVisible = !studyHeaderVisible"
            >
              <Icon :name="studyHeaderVisible ? 'material-symbols:close' : 'material-symbols:menu'" size="18" />
            </button>
          </div>
        </div>

        <!-- Progress indicator -->
        <div class="relative z-10 w-full" :class="[cardWidthClass, { 'mb-4': !compact }]">
          <div class="group relative" @click.stop="showProgressTooltip = !showProgressTooltip">
            <div
              class="flex cursor-pointer overflow-hidden bg-surface-200 dark:bg-surface-700"
              :class="compact ? 'h-[3px] md:rounded-full' : 'h-1 rounded-full'"
            >
              <div
                v-for="seg in barSegments"
                :key="seg.key"
                class="h-full transition-all duration-300"
                :class="seg.color"
                :style="{ width: `${seg.width}%` }"
              />
            </div>
            <!-- Hover/tap tooltip -->
            <div
              class="absolute left-1/2 -translate-x-1/2 top-full mt-2 px-3 py-2 bg-gray-800 dark:bg-gray-100 text-white dark:text-gray-900 text-xs rounded-lg transition-opacity pointer-events-none z-10 whitespace-nowrap"
              :class="showProgressTooltip ? 'opacity-100' : 'opacity-0 group-hover:opacity-100'"
            >
              <div class="flex items-center gap-3">
                <span class="flex items-center gap-1">
                  <span class="inline-block w-2 h-2 rounded-full" :class="dotColors[studyTheme].again" />
                  Again {{ srsStore.sessionStats.gradeCounts.again }}
                </span>
                <span v-if="srsStore.studySettings.gradingButtons === 4" class="flex items-center gap-1">
                  <span class="inline-block w-2 h-2 rounded-full" :class="dotColors[studyTheme].hard" />
                  Hard {{ srsStore.sessionStats.gradeCounts.hard }}
                </span>
                <span class="flex items-center gap-1">
                  <span class="inline-block w-2 h-2 rounded-full" :class="dotColors[studyTheme].good" />
                  Good {{ srsStore.sessionStats.gradeCounts.good }}
                </span>
                <span class="flex items-center gap-1">
                  <span class="inline-block w-2 h-2 rounded-full" :class="dotColors[studyTheme].easy" />
                  Easy {{ srsStore.sessionStats.gradeCounts.easy }}
                </span>
              </div>
              <div class="mt-1 text-gray-300 dark:text-gray-400 text-center">
                {{ srsStore.progress.current }}/{{ srsStore.progress.total }} completed
                <template v-if="srsStore.againCardsAhead > 0">· {{ srsStore.againCardsAhead }} again pending</template>
                <template v-if="srsStore.learningCardsAhead > 0">· {{ srsStore.learningCardsAhead }} learning pending</template>
              </div>
              <div class="absolute bottom-full left-1/2 -translate-x-1/2 border-4 border-transparent border-b-gray-800 dark:border-b-gray-100" />
            </div>
          </div>
        </div>

        <SrsCompactNotice v-if="compact && noticePending" :class="cardWidthClass" @keep="keepCompact" @switch-back="setMode('standard', 'notice')" />

        <!-- Card -->
        <div class="w-full" :class="[cardWidthClass, compact && ['md:mt-3', COMPACT_FILL_CLASS]]">
          <!-- Timed-review countdown bar (sits on top of the card while a timer runs) -->
          <div
            v-if="showTimerBar"
            class="h-1 bg-surface-200 dark:bg-surface-700 overflow-hidden"
            :class="compact ? 'md:mb-2 md:rounded-full' : 'mb-2 rounded-full'"
            role="progressbar"
            aria-label="Timed review countdown"
          >
            <div
              class="h-full rounded-full ease-linear"
              :class="[timerBarClass, timerArmed ? 'transition-none' : 'transition-[width] duration-100']"
              :style="{ width: `${timerFraction * 100}%` }"
            />
          </div>
          <div
            v-if="srsStore.currentCard"
            ref="swipeCardRef"
            class="relative touch-pan-y touch-pinch-zoom"
            :class="{
              [COMPACT_FILL_CLASS]: compact,
              'swipe-transitioning': swipe.isTransitioning.value,
              'swipe-snap': swipe.isTransitioning.value && !swipe.isDismissing.value,
              'swipe-dismiss': swipe.isTransitioning.value && swipe.isDismissing.value,
              'select-none': swipe.isDragging.value,
              'will-change-transform': swipe.isDragging.value,
              'card-entering': cardEntering,
            }"
            :style="swipeStyle"
            @click.capture="handleCardLink"
          >
            <!-- Green overlay (right swipe = Good) -->
            <div
              class="absolute inset-0 pointer-events-none z-10"
              :class="[compact ? 'md:rounded-xl' : 'rounded-2xl', isMono ? 'bg-surface-500' : 'bg-green-500']"
              :style="{ opacity: rightOverlayOpacity }"
            />
            <!-- Red overlay (left swipe = Again) -->
            <div
              class="absolute inset-0 pointer-events-none z-10"
              :class="[compact ? 'md:rounded-xl' : 'rounded-2xl', isMono ? 'bg-surface-600' : 'bg-red-500']"
              :style="{ opacity: leftOverlayOpacity }"
            />
            <!-- Direction labels (Tinder-style at edges) -->
            <div
              class="absolute top-6 right-4 font-black text-2xl uppercase tracking-widest pointer-events-none z-20 border-3 rounded-lg px-3 py-1 -rotate-12"
              :class="isMono ? 'text-surface-500 dark:text-surface-400 border-surface-500' : 'text-green-500 border-green-500'"
              :style="{ opacity: rightLabelOpacity }"
            >
              Good
            </div>
            <div
              class="absolute top-6 left-4 font-black text-2xl uppercase tracking-widest pointer-events-none z-20 border-3 rounded-lg px-3 py-1 rotate-12"
              :class="isMono ? 'text-surface-600 dark:text-surface-400 border-surface-600' : 'text-red-500 border-red-500'"
              :style="{ opacity: leftLabelOpacity }"
            >
              Again
            </div>

            <SrsKanjiStudyCard
              v-if="kanjiCard"
              ref="studyCardRef"
              v-model:history-visible="kanjiHistoryOpen"
              :card="kanjiCard"
              :is-flipped="srsStore.isFlipped"
              :mode="cardMode"
              :draw-phase="drawPhase"
              :typed-answer="kanjiTypedAnswer"
              :drawing="writeInDrawing"
              :draw-reference="drawReference"
              :draw-load-failed="drawLoadFailed"
              :draw-sentence="drawSentence"
              :shake="writeInShake"
              :message="writeInMessage"
              :disabled="srsStore.isBusy"
              :compact="compact"
              @reroll-sentence="rerollDrawSentence"
              @finish-drawing="finishDrawing"
              @input-change="clearWriteInMessage"
              @retry-draw="retryDrawLoad"
              @practice="startKanjiPractice"
              @suspend="handleSuspend"
              @flip="handleReveal"
            >
              <template v-if="typedPhase && writeInPlacement === 'inline'" #input>
                <SrsWriteInInput ref="writeInInputRef" v-bind="writeInInputBindings" :card-type="CardType.Kanji" placement="inline" />
              </template>
            </SrsKanjiStudyCard>
            <SrsStudyCard
              v-else-if="wordCard"
              ref="studyCardRef"
              :card="wordCard"
              :is-flipped="srsStore.isFlipped"
              :write-in-active="isWriteInCard"
              :front-furigana="frontFuriganaForCard"
              :write-in-mode="writeInMode"
              :write-in-outcome="writeInOutcome"
              :compact="compact"
              @flip="handleFlip"
            >
              <template v-if="writeInPlacement === 'inline'" #writeInput>
                <SrsWriteInInput ref="writeInInputRef" v-bind="writeInInputBindings" placement="inline" />
              </template>
            </SrsStudyCard>
          </div>
          <div v-else class="flex justify-center py-8">
            <ProgressSpinner style="width: 32px; height: 32px" />
          </div>
        </div>
      </div>

      <!-- Fixed bottom buttons -->
      <div
        ref="bottomBarRef"
        class="border-t border-surface-200 dark:border-surface-800 bg-surface-0 dark:bg-surface-900 fixed bottom-0 left-0 right-0 z-40 isolate touch-manipulation"
        :class="[
          compact
            ? [typedPhase ? 'pb-[max(0.5rem,env(safe-area-inset-bottom))]' : 'pb-[max(0.125rem,env(safe-area-inset-bottom))]', 'px-2 pt-2 lg:px-4 lg:pb-[max(0.5rem,env(safe-area-inset-bottom))]']
            : 'px-4 pt-4 pb-[max(1rem,env(safe-area-inset-bottom))]',
          { 'max-md:hidden': srsStore.isNoteEditorOpen },
        ]"
      >
        <div class="w-full mx-auto" :class="compact ? (typedPhase ? cardWidthClass : 'max-w-xl lg:max-w-none') : cardWidthClass">
          <SrsWriteInInput
            v-if="typedPhase && writeInPlacement === 'bar'"
            ref="writeInInputRef"
            v-bind="writeInInputBindings"
            :card-type="currentCardType"
            placement="bar"
          />
          <!-- Inline placement: the input lives in the card, so the bar just guides the user. -->
          <div
            v-else-if="typedPhase"
            class="flex items-center justify-center gap-1 text-sm text-surface-400 dark:text-surface-400"
            :class="compact ? 'min-h-13' : 'min-h-[44px] md:min-h-[72px]'"
          >
            Type your answer in the card
            <span class="hidden md:inline">· press Enter to check</span>
          </div>
          <SrsGradeButtons
            v-else
            :grading-buttons="srsStore.studySettings.gradingButtons"
            :is-flipped="srsStore.isFlipped"
            :can-undo="srsStore.canUndo"
            :keybinds="srsStore.studySettings.keybinds"
            :monochrome="isMono"
            :interval-preview="srsStore.studySettings.showNextInterval ? srsStore.currentCard?.intervalPreview : undefined"
            :show-keybinds="srsStore.studySettings.showKeybinds"
            :show-swipe-hints="srsStore.studySettings.enableSwipeGesture"
            :disabled="srsStore.isBusy || timerLocked"
            :is-new-card="srsStore.currentCard?.isNewCard"
            :armed-again="timerArmed"
            :armed-seconds="timerSeconds"
            :suggested-rating="writeInSuggested ?? undefined"
            :auto-advance-rating="writeInAutoRating ?? undefined"
            :auto-advance-fraction="writeInAutoFraction"
            :compact="compact"
            :edit-items="studyCardRef?.editItems"
            :link-items="studyCardRef?.linkItems"
            :pressed-key="pressedKey"
            :themes="STUDY_THEMES"
            :active-theme="studyTheme"
            @grade="handleGrade"
            @flip="handleReveal"
            @blacklist="handleBlacklist"
            @master="handleMaster"
            @suspend="handleSuspend"
            @bury="handleBury"
            @forget="handleForget"
            @undo="handleUndo"
            @settings="showSettingsDialog = true"
            @set-theme="selectStudyTheme"
          />
          <div v-if="!compact" class="mt-1 hidden md:flex items-center justify-center gap-2 text-xs text-gray-400">
            <div class="flex gap-0.5">
              <button
                v-for="(label, i) in STUDY_CARD_WIDTHS"
                :key="label"
                class="px-1.5 py-0.5 rounded text-[10px] font-medium transition-colors cursor-pointer"
                :class="
                  cardWidthIndex === i
                    ? 'bg-indigo-500 text-white'
                    : 'bg-gray-200 dark:bg-gray-700 text-gray-500 dark:text-gray-400 hover:bg-gray-300 dark:hover:bg-gray-600'
                "
                @click="setCardWidth(i)"
              >
                {{ label }}
              </button>
            </div>
            <div class="flex gap-0.5">
              <button
                v-for="theme in STUDY_THEMES"
                :key="theme.id"
                class="p-1 rounded transition-colors cursor-pointer"
                :class="
                  studyTheme === theme.id
                    ? 'bg-indigo-500 text-white'
                    : 'bg-gray-200 dark:bg-gray-700 text-gray-500 dark:text-gray-400 hover:bg-gray-300 dark:hover:bg-gray-600'
                "
                :aria-label="theme.id + ' theme'"
                @click="setTheme(theme.id)"
              >
                <Icon :name="theme.icon" size="14" />
              </button>
            </div>
            <button
              class="p-1 rounded text-gray-400 hover:text-gray-600 dark:hover:text-gray-200 transition-colors cursor-pointer"
              aria-label="SRS Settings"
              @click="showSettingsDialog = true"
            >
              <Icon name="material-symbols:settings-outline" size="14" />
            </button>
          </div>
        </div>
      </div>
    </template>

    <!-- Batch-complete checkpoint  -->
    <div
      v-else-if="srsStore.batchComplete"
      class="flex-1 flex flex-col items-center justify-end sm:justify-center px-2 pb-[max(1.5rem,env(safe-area-inset-bottom))] sm:pb-0"
    >
      <div class="flex flex-col items-center text-center p-6 bg-white dark:bg-gray-800 rounded-2xl shadow-lg max-w-md mx-auto w-full">
        <div class="text-2xl font-bold mb-2">Batch complete</div>
        <p class="text-gray-500 dark:text-gray-400 mb-6">You have completed the current batch! Would you like to stop here?</p>
        <!-- Continue is the emphasised default action (right); End Session is the quieter escape. -->
        <div class="flex flex-col sm:flex-row gap-3 w-full">
          <Button label="End Session" severity="secondary" size="large" class="flex-1" @click="handleEndSession">
            <template #default>
              <span class="inline-flex items-center justify-center gap-2 w-full whitespace-nowrap">
                <span>End Session</span>
                <span v-if="srsStore.studySettings.showKeybinds" class="text-xs opacity-80 hidden md:inline">Esc</span>
              </span>
            </template>
          </Button>
          <Button ref="continueButtonRef" label="Continue" size="large" class="flex-1" @click="handleContinueBatch">
            <template #default>
              <span class="inline-flex items-center justify-center gap-2 w-full whitespace-nowrap">
                <span>Continue</span>
                <span v-if="srsStore.studySettings.showKeybinds" class="text-xs opacity-80 hidden md:inline">Enter</span>
                <i class="pi pi-arrow-right" />
              </span>
            </template>
          </Button>
        </div>
      </div>
    </div>

    <!-- No cards available -->
    <div v-else class="flex-1 flex items-center justify-center px-2">
      <div class="text-center py-16">
        <Icon
          :name="emptyWaiting ? 'material-symbols:hourglass-top' : 'material-symbols:check-circle'"
          size="3rem"
          class="mb-4"
          :class="emptyWaiting ? 'text-amber-400 dark:text-amber-500' : 'text-gray-300 dark:text-gray-400'"
        />
        <div class="text-gray-400 text-lg mb-4">{{ emptyText.title }}</div>
        <p class="text-gray-500 dark:text-gray-400 mb-6">{{ emptyText.body }}</p>
        <div class="flex justify-center gap-6 text-xs text-gray-400 mb-6">
          <span>New today: {{ srsStore.newCardsToday }}</span>
          <span>Reviews today: {{ srsStore.reviewsToday }}</span>
        </div>
        <div class="flex justify-center gap-3">
          <Button label="Study More" icon="pi pi-plus" @click="studyMore" />
          <Button label="Back to Decks" severity="secondary" @click="exitStudy" />
        </div>
      </div>
    </div>

    <LazySrsKanjiLearnDialog
      v-if="srsStore.kanjiReviewStyles.learnNew || srsStore.kanjiReviewStyles.draw"
      :kanji="practiceKanji ?? learnKanji"
      :practice="practiceKanji !== null"
      :with-writing="srsStore.kanjiReviewStyles.draw && srsStore.kanjiReviewStyles.drawMode !== 'Paper'"
      @done="handleKanjiLearned"
    />

    <LazySrsLookupDialog
      v-if="lookupUsed"
      :target="lookup.current.value"
      :previous="lookup.previous.value"
      :sheet="lookupAsSheet"
      @open="lookup.open"
      @back="lookup.back"
      @close="lookup.close"
    />

    <Dialog v-model:visible="showSettingsDialog" header="Study Settings" :modal="true" class="w-full md:w-[36rem]" @after-hide="writeInInputRef?.focus()">
      <SettingsSrsStudy v-if="showSettingsDialog" ref="settingsRef" inline :kanji-first="!!kanjiCard" />
      <template #footer>
        <div class="flex items-center justify-end w-full gap-2">
          <NuxtLink to="/settings/srs" target="_blank" class="text-sm underline">All SRS Settings</NuxtLink>
          <SrsSaveStatus class="mr-auto" :state="settingsRef?.saveState ?? 'idle'" @retry="() => settingsRef?.save()" />
          <Button label="Close" severity="secondary" @click="showSettingsDialog = false" />
        </div>
      </template>
    </Dialog>

    <SrsStudyMoreDialog
      v-model:visible="showStudyMoreDialog"
      v-model:session-mode="studyMoreSessionMode"
      :review-budget-hit="studyMoreBudgetHit"
      :kanji-enabled="!!srsStore.studySettings.kanjiStudyEnabled"
      :locked-notes="studyMoreNotes"
      @select="handleStudyMoreSelect"
    />
  </div>
</template>

<style scoped>
  .swipe-snap {
    transition:
      transform 0.4s cubic-bezier(0.175, 0.885, 0.32, 1.275),
      opacity 0.4s ease;
  }
  .swipe-dismiss {
    transition:
      transform 0.15s ease-in,
      opacity 0.15s ease-in;
  }
  @keyframes card-enter {
    from {
      opacity: 0;
      transform: scale(0.95) translateY(8px);
    }
    to {
      opacity: 1;
      transform: scale(1) translateY(0);
    }
  }
  .card-entering {
    animation: card-enter 0.2s ease-out;
  }
  @media (prefers-reduced-motion: reduce) {
    .swipe-snap,
    .swipe-dismiss {
      transition: none;
    }
    .card-entering {
      animation: none;
    }
  }
</style>
