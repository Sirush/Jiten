import { defineStore } from 'pinia';
import { toRaw } from 'vue';
import type {
  StudyDeckDto,
  StudyBatchResponse,
  StudyCardDto,
  StudySettingsDto,
  AddStudyDeckRequest,
  UpdateStudyDeckRequest,
  BatchAddStudyDecksRequest,
  BatchAddStudyDecksResult,
  DueSummaryDto,
  DeckStreakDto,
  StudyMoreParams,
  CardExamplesResponse,
  StudyExampleSentenceDto,
  SessionStreakDto,
  ReviewForecastDto,
  StudyBatchCard,
  StudySessionMode,
  UserCustomMeaningDto,
  KanjiCardLayoutSettings,
  BatchAddDeckKanjiResult,
} from '~/types';
import { FsrsRating, FsrsState, StudyDeckType } from '~/types';
import { DEFAULT_KEYBINDS } from '~/composables/useStudyKeyboard';
import { DEFAULT_STUDY_SETTINGS } from '~/utils/defaultStudySettings';
import { assertImportFileSize } from '~/utils/importErrors';
import { readFileForUpload } from '~/utils/readFileForUpload';
import { useAuthStore } from '~/stores/authStore';
import { useSrsCardTypeStore } from '~/stores/srsCardTypeStore';
import { CARD_TYPES, cardRefOnly, type CardRef } from '~/utils/cardTypes';
import {
  cardRefIdentity,
  cardRefKey,
  cardRefOf,
  isKanjiStudyCard,
  isWordStudyCard,
  studyCardApi,
  studyCardKey,
  studyCardReading,
  studyCardText,
} from '~/utils/studyCard';
import { resolveKanjiLayout } from '~/utils/settingsSrsKanji';
import { resolveKanjiReviewStyles } from '~/utils/srsKanjiStyles';
import { canResumeSession, sessionModeOf, type ReviewForecastDay } from '~/utils/srsSessionMode';
import {
  type CachedStudyDecks,
  HIDDEN_STUDY_DECKS_HEADER,
  OVERVIEW_VERSION_HEADER,
  UNVERIFIED_VERSION,
  canSkipRefetch,
  countStudyDeckUsage,
  mayStillBeFresh,
  parseHiddenDeckCount,
  parseOverviewVersion,
  readStudyDecksCache,
  removeStudyDecksCache,
  tokenSubject,
  writeStudyDecksCache,
} from '~/utils/studyDecksCache';

/** A card as the session summary lists it; kanji entries use the character as wordText. */
type SessionEntry = CardRef & { wordText: string; reading: string };

type SessionReview = SessionEntry & {
  rating: FsrsRating;
  duration: number | undefined;
};

const DAY_MS = 24 * 60 * 60 * 1000;

// In-progress session cache (localStorage) so a mobile tab killed in the background can resume
// where it left off. Bumped if the persisted shape changes.
const SESSION_CACHE_VERSION = 2;
const SESSION_CACHE_TTL_MS = 2 * 60 * 60 * 1000; // 2h, matches the server srs:session TTL

interface PersistedSession {
  version: number;
  savedAt: number;
  sessionId: string | null;
  sessionMode?: StudySessionMode | null;
  currentBatch: StudyBatchCard[];
  currentCardIndex: number;
  againCardKeys: string[];
  learningCardKeys: string[];
  clearedGrades: ('hard' | 'good' | 'easy' | 'action')[];
  sessionReviews: SessionReview[];
  sessionLeeches: LeechCard[];
  sessionBuried?: BuriedCard[];
  sessionStats: {
    cardsReviewed: number;
    newCardsLearned: number;
    kanjiReviewed?: number;
    newKanjiLearned?: number;
    correctCount: number;
    startTime: number | null;
    activeMs?: number;
    gradeCounts: { again: number; hard: number; good: number; easy: number };
    retention?: { total: number; passed: number };
  };
  newCardsRemaining: number;
  reviewsRemaining: number;
  newCardsToday: number;
  reviewsToday: number;
  studyMoreParams: StudyMoreParams | null;
  isWrappingUp: boolean;
  preWrapUpBatch: StudyBatchCard[];
  moreCardsLikely?: boolean;
}

interface PrefetchedBatch {
  response: StudyBatchResponse;
  effectiveLimit: number;
}

export type LeechCard = SessionEntry & { suspended: boolean };

export type BuriedCard = SessionEntry;

export type HardestCard = SessionEntry & {
  againCount: number;
  reviewCount: number;
  avgDuration: number;
};

interface PendingReview {
  cardKey: string;
  card: StudyBatchCard;
  rating: FsrsRating;
  reviewEntry: SessionReview;
  reinsertedAgainCard: StudyBatchCard | null;
  reinsertedLearningCard: StudyBatchCard | null;
  epoch: number;
  deltas: {
    counted: boolean;
    wasNew: boolean;
    correct: boolean;
    gradeKey: 'again' | 'hard' | 'good' | 'easy';
    clearedGrade: 'hard' | 'good' | 'easy' | null;
    retentionTest: boolean;
  };
}

interface UndoSnapshot {
  card: StudyBatchCard;
  type: 'grade' | 'blacklist' | 'master' | 'forget' | 'suspend' | 'bury';
  rating?: FsrsRating;
  /** A card can be suspended before its answer shows, and undoing that must not give the answer away. */
  wasFlipped: boolean;
  batch: StudyBatchCard[];
  wrappingUp: boolean;
  setAside: StudyBatchCard[];
  cardIndex: number;
  againKeys: Set<string>;
  learningKeys: Set<string>;
  grades: ('hard' | 'good' | 'easy' | 'action')[];
  reviews: SessionReview[];
  leeches: LeechCard[];
  buried: BuriedCard[];
  stats: {
    cardsReviewed: number;
    newCardsLearned: number;
    kanjiReviewed: number;
    newKanjiLearned: number;
    correctCount: number;
    startTime: Date | null;
    activeMs: number;
    gradeCounts: { again: number; hard: number; good: number; easy: number };
    retention: { total: number; passed: number };
  };
}

export const useSrsStore = defineStore('srs', () => {
  const { $api } = useNuxtApp();

  const studyDecks = ref<StudyDeckDto[]>([]);
  const overviewVersion = ref<number>(0);
  const hiddenStudyDeckCount = ref<number>(0);
  /** Moves once the server holds a changed deck list, so totals computed there can be refetched. */
  const studyDecksRevision = ref(0);
  const sessionId = ref<string | null>(null);
  const currentBatch = ref<StudyBatchCard[]>([]);
  /** The mode of the running session, from its first batch; later batches ask for the same one. */
  const activeSessionMode = ref<StudySessionMode | null>(null);
  /** Null leaves the next session's mode to the server, which serves everything due. */
  const requestedSessionMode = ref<StudySessionMode | null>(null);
  const currentCardIndex = ref(0);
  const isFlipped = ref(false);
  const openNoteEditors = ref(new Set<string>());
  const isNoteEditorOpen = computed(() => openNoteEditors.value.size > 0);

  /** Register editors through useNoteEditorOpen(), which also releases them on unmount. */
  function setNoteEditorOpen(editorId: string, open: boolean) {
    if (open) openNoteEditors.value.add(editorId);
    else openNoteEditors.value.delete(editorId);
  }

  const isLoading = ref(false);
  const isSessionComplete = ref(false);
  watch(isSessionComplete, (complete) => {
    if (!complete || sessionStats.value.cardsReviewed === 0) return;
    trackEvent('srs_session_finished', {
      cards: sessionStats.value.cardsReviewed,
      new: sessionStats.value.newCardsLearned,
      minutes: Math.round(sessionStats.value.activeMs / 60000),
    });
  });
  const isWrappingUp = ref(false);
  const preWrapUpBatch = ref<StudyBatchCard[]>([]);
  // Drives the "batch complete" checkpoint popup: set when a full batch is exhausted and the
  // pause-between-batches setting is on, instead of transparently fetching the next batch.
  const batchComplete = ref(false);
  // Whether the last fetch looked like there are more cards to pull after it: a full batch AND the
  // server still reporting reviews/new cards beyond it. A short batch, or one that drained the queue,
  // means the boundary should complete the session rather than offer a checkpoint.
  const moreCardsLikely = ref(false);
  const settingsLoaded = ref(false);
  const studySettings = ref<StudySettingsDto>({
    ...structuredClone(DEFAULT_STUDY_SETTINGS),
    keybinds: { ...DEFAULT_KEYBINDS },
  });
  const lastLeechEvent = ref<{ detected: boolean; suspended: boolean } | null>(null);
  const sessionStats = ref({
    cardsReviewed: 0,
    newCardsLearned: 0,
    /** The kanji among cardsReviewed and newCardsLearned. */
    kanjiReviewed: 0,
    newKanjiLearned: 0,
    correctCount: 0,
    startTime: null as Date | null,
    activeMs: 0,
    gradeCounts: { again: 0, hard: 0, good: 0, easy: 0 },
    retention: { total: 0, passed: 0 },
  });
  const newCardsRemaining = ref(0);
  const reviewsRemaining = ref(0);
  const newCardsToday = ref(0);
  const reviewsToday = ref(0);
  const againCardKeys = ref(new Set<string>());
  // Cards re-queued because their learning step ends inside the learn-ahead window; drives the "Learning" chip.
  const learningCardKeys = ref(new Set<string>());
  const clearedGrades = ref<('hard' | 'good' | 'easy' | 'action')[]>([]);

  const MAX_UNDO_DEPTH = 100;
  const undoStack = ref<UndoSnapshot[]>([]);
  const sessionReviews = ref<SessionReview[]>([]);
  const sessionLeeches = ref<LeechCard[]>([]);
  const sessionBuried = ref<BuriedCard[]>([]);
  const lastAutoBuryEvent = ref<{ wordText: string } | null>(null);
  const cardShownAt = ref<number | null>(null);
  const thinkingDuration = ref<number | undefined>(undefined);
  // Wall-clock seconds the last few cards were on screen; breaks over a minute are left out as AFK.
  const recentCardSeconds = ref<number[]>([]);
  const isBusy = ref(false);
  // Reviews recovered from the archive by the last quickAction
  const lastAutoRestoredCount = ref(0);
  // Set by the timed-review "fail & learn" absorption window: blocks all grading (mouse + keyboard)
  // while the answer is shown for study, until the timer auto-fails the card.
  const gradeLock = ref(false);
  const fetchError = ref<string | null>(null);
  // Surfaced to the study page so it can toast when an optimistic review failed to persist.
  const lastReviewError = ref<{ wordText: string; dropped: boolean } | null>(null);
  // In-flight background review requests, keyed by card. Lets undo wait for the right one.
  const inFlightReviews = new Map<string, Promise<void>>();
  // Bumped whenever the session is reset, so late background results from an old session are ignored.
  let sessionEpoch = 0;
  // Next batch primed in the background while parked at the batch checkpoint, so Continue is instant.
  // Tagged with the session epoch it was fetched under; a stale tag means the session was reset.
  let prefetchedBatch: { epoch: number; promise: Promise<PrefetchedBatch | null> } | null = null;
  const dueSummary = ref<DueSummaryDto | null>(null);
  const deckStreak = ref<DeckStreakDto | null>(null);
  const reviewForecast30d = ref<{ days: ReviewForecastDay[] } | null>(null);
  const studyMoreParams = ref<StudyMoreParams | null>(null);
  const exampleCache = ref(new Map<string, StudyExampleSentenceDto | null>());
  const inFlightExampleKeys = ref(new Set<string>());
  const EXAMPLE_PREFETCH_AHEAD = 4;
  const MEDIA_WARM_AHEAD = 3;
  const sessionDirty = ref(false);
  let sessionStreakRequest: Promise<SessionStreakDto | null> | null = null;
  let sessionForecastRequest: Promise<ReviewForecastDto | null> | null = null;

  function discardSessionSummary() {
    sessionStreakRequest = null;
    sessionForecastRequest = null;
  }

  function prefetchSessionSummary() {
    discardSessionSummary();
    void loadSessionStreak();
    void loadSessionForecast();
  }

  /** Waits for pending reviews, since the day's first one extends the streak; a failed request is tried again on the next call. */
  function loadSessionStreak(): Promise<SessionStreakDto | null> {
    return (sessionStreakRequest ??= Promise.allSettled([...inFlightReviews.values()])
      .then(() => $api<SessionStreakDto>('srs/session-streak'))
      .catch(() => {
        sessionStreakRequest = null;
        return null;
      }));
  }

  /** The forecast of the session's own mode, once pending reviews are saved; a failed request is tried again on the next call. */
  function loadSessionForecast(): Promise<ReviewForecastDto | null> {
    return (sessionForecastRequest ??= Promise.allSettled([...inFlightReviews.values()])
      .then(() => $api<ReviewForecastDto>('srs/review-forecast', { query: { mode: activeSessionMode.value ?? 'Words' } }))
      .catch(() => {
        sessionForecastRequest = null;
        return null;
      }));
  }

  function invalidateSession() {
    sessionDirty.value = true;
  }

  const canUndo = computed(() => undoStack.value.length > 0);

  const currentCard = computed(() => (currentCardIndex.value < currentBatch.value.length ? currentBatch.value[currentCardIndex.value] : null));

  const hasCards = computed(() => currentBatch.value.length > 0 && currentCardIndex.value < currentBatch.value.length);

  const progress = computed(() => ({
    current: Math.min(currentCardIndex.value + 1, currentBatch.value.length),
    total: currentBatch.value.length,
    reviewed: sessionStats.value.cardsReviewed,
    remaining: currentBatch.value.length - currentCardIndex.value,
  }));

  const remainingByType = computed(() => {
    let newCount = 0;
    let reviewCount = 0;
    for (let i = currentCardIndex.value; i < currentBatch.value.length; i++) {
      if (currentBatch.value[i].isNewCard) newCount++;
      else reviewCount++;
    }
    return { new: newCount, review: reviewCount };
  });

  const againCardsAhead = computed(() => {
    let count = 0;
    for (let i = currentCardIndex.value; i < currentBatch.value.length; i++) {
      const c = currentBatch.value[i];
      if (againCardKeys.value.has(studyCardKey(c!))) count++;
    }
    return count;
  });

  const learningCardsAhead = computed(() => {
    let count = 0;
    for (let i = currentCardIndex.value; i < currentBatch.value.length; i++) {
      const key = studyCardKey(currentBatch.value[i]!);
      if (learningCardKeys.value.has(key) && !againCardKeys.value.has(key)) count++;
    }
    return count;
  });

  const hardestCards = computed<HardestCard[]>(() => {
    const grouped = new Map<string, HardestCard>();
    for (const r of sessionReviews.value) {
      const key = cardRefKey(r);
      const existing = grouped.get(key);
      if (existing) {
        if (r.rating === FsrsRating.Again) existing.againCount++;
        if (r.duration) existing.avgDuration += r.duration;
        existing.reviewCount++;
      } else {
        grouped.set(key, {
          ...cardRefOnly(r),
          wordText: r.wordText,
          reading: r.reading,
          againCount: r.rating === FsrsRating.Again ? 1 : 0,
          reviewCount: 1,
          avgDuration: r.duration ?? 0,
        });
      }
    }
    for (const card of grouped.values()) {
      if (card.reviewCount > 0) card.avgDuration = Math.round(card.avgDuration / card.reviewCount);
    }
    return [...grouped.values()]
      .filter((c) => c.againCount > 0)
      .sort((a, b) => b.againCount - a.againCount || b.avgDuration - a.avgDuration)
      .slice(0, 5);
  });

  function takeSnapshot(card: StudyBatchCard, type: UndoSnapshot['type'], rating?: FsrsRating) {
    const snapshot: UndoSnapshot = {
      card,
      type,
      rating,
      wasFlipped: isFlipped.value,
      batch: [...currentBatch.value],
      wrappingUp: isWrappingUp.value,
      setAside: [...preWrapUpBatch.value],
      cardIndex: currentCardIndex.value,
      againKeys: new Set(againCardKeys.value),
      learningKeys: new Set(learningCardKeys.value),
      grades: [...clearedGrades.value],
      reviews: [...sessionReviews.value],
      leeches: [...sessionLeeches.value],
      buried: [...sessionBuried.value],
      stats: JSON.parse(JSON.stringify(sessionStats.value)),
    };
    const stack = [...undoStack.value, snapshot];
    if (stack.length > MAX_UNDO_DEPTH) stack.shift();
    undoStack.value = stack;
  }

  let fetchStudyDecksPromise: Promise<void> | null = null;
  let studyDecksFetchedThisLoad = false;

  function studyDecksCacheOwner() {
    return import.meta.client ? tokenSubject(useAuthStore().accessToken) : null;
  }

  async function fetchStudyDecks() {
    if (fetchStudyDecksPromise) return fetchStudyDecksPromise;
    fetchStudyDecksPromise = (async () => {
      try {
        let version: number | null = null;
        let hiddenDeckCount = 0;
        const decks = await $api<StudyDeckDto[]>('srs/study-decks', {
          onResponse({ response }) {
            version = parseOverviewVersion(response.headers.get(OVERVIEW_VERSION_HEADER));
            hiddenDeckCount = parseHiddenDeckCount(response.headers.get(HIDDEN_STUDY_DECKS_HEADER));
          },
        });
        studyDecks.value = decks;
        hiddenStudyDeckCount.value = hiddenDeckCount;
        fetchError.value = null;
        studyDecksFetchedThisLoad = true;
        studyDecksRevision.value++;

        const owner = studyDecksCacheOwner();
        if (owner) writeStudyDecksCache(owner, { version: version ?? UNVERIFIED_VERSION, savedAt: Date.now(), decks, hiddenDeckCount });
      } catch (error) {
        console.error('Failed to fetch study decks:', error);
        fetchError.value = 'Failed to load study decks. Please try again.';
      } finally {
        fetchStudyDecksPromise = null;
      }
    })();
    return fetchStudyDecksPromise;
  }

  /** Shows the list saved by the last page load at once; the caller decides whether it needs revalidating. */
  function hydrateStudyDecksFromCache(): CachedStudyDecks | null {
    if (studyDecks.value.length > 0) return null;
    const owner = studyDecksCacheOwner();
    if (!owner) return null;
    const cached = readStudyDecksCache(owner);
    if (cached) {
      studyDecks.value = cached.decks;
      hiddenStudyDeckCount.value = cached.hiddenDeckCount ?? 0;
    }
    return cached;
  }

  /** Refetches unless the saved copy is recent and still carries the server's overview version, or a page already fetched. */
  async function revalidateStudyDecks(cached: CachedStudyDecks) {
    if (studyDecksFetchedThisLoad || fetchStudyDecksPromise) return;

    if (mayStillBeFresh(cached, Date.now())) {
      const current = await $api<{ version: number }>('srs/overview-version').catch(() => null);
      if (studyDecksFetchedThisLoad || fetchStudyDecksPromise) return;
      if (current && canSkipRefetch(cached, current.version, Date.now())) {
        overviewVersion.value = current.version;
        return;
      }
    }

    await fetchStudyDecks();
  }

  /** Local edits change the list without a refetch, so the saved copy would show the pre-edit list on the next load. */
  function forgetCachedStudyDecks() {
    const owner = studyDecksCacheOwner();
    if (owner) removeStudyDecksCache(owner);
  }

  let fetchDueSummaryPromise: Promise<void> | null = null;

  /** Also remembers whether the user has kanji, so the next page load knows before the summary arrives. */
  function setDueSummary(summary: DueSummaryDto) {
    dueSummary.value = summary;
    const cardTypes = useSrsCardTypeStore();
    const hasKanji = !!summary.hasKanji;
    if (cardTypes.hasKanjiHint !== hasKanji) cardTypes.hasKanjiHint = hasKanji;
  }

  async function fetchDueSummary() {
    if (fetchDueSummaryPromise) return fetchDueSummaryPromise;
    fetchDueSummaryPromise = (async () => {
      try {
        setDueSummary(await $api<DueSummaryDto>('srs/due-summary'));
      } catch {
        dueSummary.value = null;
      } finally {
        fetchDueSummaryPromise = null;
      }
    })();
    return fetchDueSummaryPromise;
  }

  /** What the due summary counts and Study starts; Words for a user without kanji. */
  const sessionMode = computed<StudySessionMode>(() => sessionModeOf(dueSummary.value));
  const kanjiCardLayout = computed<KanjiCardLayoutSettings>(() => resolveKanjiLayout(studySettings.value.kanjiCardLayout));
  const kanjiReviewStyles = computed(() => resolveKanjiReviewStyles(studySettings.value.kanjiReviewStyles));

  let fetchDeckStreakPromise: Promise<void> | null = null;

  async function fetchDeckStreak() {
    if (fetchDeckStreakPromise) return fetchDeckStreakPromise;
    fetchDeckStreakPromise = (async () => {
      try {
        deckStreak.value = await $api<DeckStreakDto>('srs/deck-streak');
      } catch {
        deckStreak.value = null;
      } finally {
        fetchDeckStreakPromise = null;
      }
    })();
    return fetchDeckStreakPromise;
  }

  async function fetchReviewForecast30d(withKanji: boolean) {
    const forecast = await $api<{ days: ReviewForecastDay[] }>('srs/review-forecast-30d', {
      query: { mode: withKanji ? 'Interleaved' : 'Words' },
    }).catch(() => null);
    if (forecast) reviewForecast30d.value = forecast;
  }

  let refreshOverviewPromise: Promise<void> | null = null;

  async function refreshStudySummary() {
    await Promise.all([fetchDueSummary(), fetchDeckStreak(), fetchSettings(true)]);
  }

  async function refreshOverview(force = false) {
    if (refreshOverviewPromise) return refreshOverviewPromise;
    refreshOverviewPromise = (async () => {
      try {
        const versionRequest = $api<{ version: number }>('srs/overview-version').catch(() => null);

        if (!force && overviewVersion.value > 0) {
          const current = await versionRequest;
          if (current && current.version === overviewVersion.value) return;
        }

        const [version] = await Promise.all([versionRequest, fetchStudyDecks(), fetchDueSummary(), fetchDeckStreak(), fetchSettings(true)]);
        overviewVersion.value = version?.version ?? 0;
      } finally {
        refreshOverviewPromise = null;
      }
    })();
    return refreshOverviewPromise;
  }

  /** The server turns kanji study on with a kanji deck; a later settings save would send the stale off value back. */
  function markKanjiStudyEnabled() {
    studySettings.value = { ...studySettings.value, kanjiStudyEnabled: true };
    if (dueSummary.value) setDueSummary({ ...dueSummary.value, hasKanji: true });
  }

  async function addStudyDeck(request: AddStudyDeckRequest) {
    const result = await $api<{ userStudyDeckId: number } & Partial<BatchAddDeckKanjiResult>>('srs/study-decks', {
      method: 'POST',
      body: request,
    });
    forgetCachedStudyDecks();
    studyDecks.value.push({
      userStudyDeckId: result.userStudyDeckId,
      deckType: request.deckType,
      name: request.name ?? '',
      deckId: request.deckId,
      title: '',
      mediaType: 0 as any,
      sortOrder: studyDecks.value.length,
      isActive: true,
      downloadType: request.downloadType,
      order: request.order,
      minFrequency: request.minFrequency,
      maxFrequency: request.maxFrequency,
      targetPercentage: request.targetPercentage,
      startFromKnown: request.startFromKnown ?? false,
      minOccurrences: request.minOccurrences,
      maxOccurrences: request.maxOccurrences,
      excludeKana: request.excludeKana,
      minGlobalFrequency: request.minGlobalFrequency,
      maxGlobalFrequency: request.maxGlobalFrequency,
      posFilter: request.posFilter,
      frequencyMediaType: request.frequencyMediaType,
      frequencyListId: request.frequencyListId,
      groupKind: request.groupKind,
      groupId: request.groupId,
      groupMediaTypes: request.groupMediaTypes?.length ? request.groupMediaTypes : null,
      groupExcludedDeckIds: request.groupExcludedDeckIds?.length ? request.groupExcludedDeckIds : null,
      kanjiOrder: request.kanjiOrder,
      kanjiSource: request.kanjiSource,
      kanjiRangeFrom: request.kanjiRangeFrom,
      kanjiRangeTo: request.kanjiRangeTo,
      kanjiIncludeRare: request.kanjiIncludeRare,
      kanjiIncludeComponents: request.kanjiIncludeComponents,
      kanjiSourceDeckIds: request.kanjiSourceDeckIds,
      totalWords: 0,
      unseenCount: 0,
      learningCount: 0,
      reviewCount: 0,
      youngCount: 0,
      matureCount: 0,
      masteredCount: 0,
      blacklistedCount: 0,
      suspendedCount: 0,
      dueReviewCount: 0,
    });
    if (request.deckType === StudyDeckType.KanjiDynamic) markKanjiStudyEnabled();
    refreshOverview();
    invalidateSession();
    return result;
  }

  async function addStudyDecksBatch(request: BatchAddStudyDecksRequest) {
    const result = await $api<BatchAddStudyDecksResult>('srs/study-decks/batch', {
      method: 'POST',
      body: request,
    });
    await refreshOverview(true);
    invalidateSession();
    return result;
  }

  async function updateStudyDeck(id: number, request: UpdateStudyDeckRequest) {
    await $api(`srs/study-decks/${id}`, {
      method: 'PUT',
      body: request,
    });
    forgetCachedStudyDecks();
    const deck = studyDecks.value.find((d) => d.userStudyDeckId === id);
    if (deck) {
      if (request.name != null) deck.name = request.name;
      if (request.description != null) deck.description = request.description;
      deck.downloadType = request.downloadType;
      deck.order = request.order;
      deck.minFrequency = request.minFrequency;
      deck.maxFrequency = request.maxFrequency;
      deck.targetPercentage = request.targetPercentage;
      deck.minOccurrences = request.minOccurrences;
      deck.maxOccurrences = request.maxOccurrences;
      deck.excludeKana = request.excludeKana;
      deck.minGlobalFrequency = request.minGlobalFrequency;
      deck.maxGlobalFrequency = request.maxGlobalFrequency;
      deck.posFilter = request.posFilter;
      deck.frequencyMediaType = request.frequencyMediaType;
      deck.frequencyListId = request.frequencyListId;
      if (deck.deckType === StudyDeckType.MediaGroup) {
        deck.groupMediaTypes = request.groupMediaTypes?.length ? request.groupMediaTypes : null;
        deck.groupExcludedDeckIds = request.groupExcludedDeckIds?.length ? request.groupExcludedDeckIds : null;
      }
      if (deck.deckType === StudyDeckType.KanjiDynamic) {
        deck.kanjiOrder = request.kanjiOrder ?? deck.kanjiOrder;
        deck.kanjiSource = request.kanjiSource ?? deck.kanjiSource;
        deck.kanjiRangeFrom = request.kanjiRangeFrom ?? deck.kanjiRangeFrom;
        deck.kanjiRangeTo = request.kanjiRangeTo ?? deck.kanjiRangeTo;
        deck.kanjiIncludeRare = request.kanjiIncludeRare ?? deck.kanjiIncludeRare;
        deck.kanjiIncludeComponents = request.kanjiIncludeComponents ?? deck.kanjiIncludeComponents;
        deck.kanjiSourceDeckIds = request.kanjiSourceDeckIds ?? deck.kanjiSourceDeckIds;
      }
    }
    refreshOverview();
    invalidateSession();
  }

  async function removeStudyDeck(id: number) {
    await $api(`srs/study-decks/${id}`, { method: 'DELETE' });
    forgetCachedStudyDecks();
    studyDecks.value = studyDecks.value.filter((d) => d.userStudyDeckId !== id);
    invalidateSession();
    refreshOverview();
  }

  async function addDeckWord(deckId: number, wordId: number, readingIndex: number, occurrences = 1) {
    await $api(`srs/study-decks/${deckId}/words`, {
      method: 'POST',
      body: { wordId, readingIndex, occurrences },
    });
    refreshOverview();
  }

  async function addDeckWordsBatch(deckId: number, words: { wordId: number; readingIndex: number; occurrences?: number }[]) {
    const result = await $api<{ added: number; updated: number }>(`srs/study-decks/${deckId}/words/batch`, {
      method: 'POST',
      body: { words: words.map((w) => ({ wordId: w.wordId, readingIndex: w.readingIndex, occurrences: w.occurrences ?? 1 })) },
    });
    refreshOverview();
    return result;
  }

  async function removeDeckWord(deckId: number, wordId: number, readingIndex: number) {
    await $api(`srs/study-decks/${deckId}/words/${wordId}/${readingIndex}`, { method: 'DELETE' });
    refreshOverview();
  }

  async function removeDeckWordsBatch(deckId: number, words: { wordId: number; readingIndex: number }[]) {
    const result = await $api<{ removed: number }>(`srs/study-decks/${deckId}/words/batch-delete`, {
      method: 'POST',
      body: { words },
    });
    refreshOverview();
    return result;
  }

  async function updateDeckWordOccurrences(deckId: number, wordId: number, readingIndex: number, occurrences: number) {
    await $api(`srs/study-decks/${deckId}/words/${wordId}/${readingIndex}`, {
      method: 'PATCH',
      body: { occurrences },
    });
    refreshOverview();
  }

  async function importPreview(file: File, parseFullText = false) {
    const isEpub = file.name.toLowerCase().endsWith('.epub');
    if (!isEpub) assertImportFileSize(file);
    file = await readFileForUpload(file);
    if (isEpub) {
      const { stripEpubImages } = await import('~/utils/epubStripper');
      file = await stripEpubImages(file);
      assertImportFileSize(file);
    }
    const formData = new FormData();
    formData.append('file', file);
    if (parseFullText) formData.append('parseFullText', 'true');
    return await $api<{ matched: any[]; unmatched: string[]; totalLines: number; previewToken: string; truncatedAt: number | null }>('srs/study-decks/import/preview', {
      method: 'POST',
      body: formData,
    });
  }

  async function importCommit(previewToken: string, name: string, description?: string, excludeWordIds?: number[]) {
    const result = await $api<{ userStudyDeckId: number }>('srs/study-decks/import', {
      method: 'POST',
      body: { previewToken, name, description, excludeWordIds },
    });
    refreshOverview();
    invalidateSession();
    return result;
  }

  async function importPreviewText(lines: string[], parseFullText = false) {
    return await $api<{ matched: any[]; unmatched: string[]; totalLines: number; previewToken: string; truncatedAt: number | null }>('srs/study-decks/import/preview-text', {
      method: 'POST',
      body: { lines, parseFullText },
    });
  }

  async function importJpdbDecks(decks: { jpdbDeckId: number; name: string; words: { wordId: number; spelling: string; occurrences: number }[] }[]) {
    const result = await $api<{
      decks: {
        jpdbDeckId: number;
        userStudyDeckId: number;
        name: string;
        matched: number;
        unmatched: number;
        replaced: boolean;
        unmatchedWords: { wordId: number; spelling: string }[];
      }[];
    }>(
      'srs/study-decks/import/jpdb',
      { method: 'POST', body: { decks } },
    );
    refreshOverview();
    invalidateSession();
    return result;
  }

  async function importToExistingDeck(deckId: number, previewToken: string, excludeWordIds?: number[]) {
    const result = await $api<{ added: boolean }>(`srs/study-decks/${deckId}/import`, {
      method: 'POST',
      body: { previewToken, excludeWordIds },
    });
    refreshOverview();
    invalidateSession();
    return result;
  }

  const activeDecks = computed(() => studyDecks.value.filter((d) => d.isActive));
  const studyDeckUsage = computed(() => countStudyDeckUsage(studyDecks.value, hiddenStudyDeckCount.value));
  const inactiveDecks = computed(() => studyDecks.value.filter((d) => !d.isActive));

  const REORDER_DEBOUNCE_MS = 400;
  let reorderTimer: ReturnType<typeof setTimeout> | null = null;
  let pendingReorderItems: { userStudyDeckId: number; sortOrder: number; isActive: boolean }[] | null = null;

  function buildReorderItems(decks: StudyDeckDto[]) {
    const active = decks.filter((d) => d.isActive);
    const inactive = decks.filter((d) => !d.isActive);
    return [
      ...active.map((d, i) => ({ userStudyDeckId: d.userStudyDeckId, sortOrder: i, isActive: true })),
      ...inactive.map((d, i) => ({ userStudyDeckId: d.userStudyDeckId, sortOrder: i, isActive: false })),
    ];
  }

  function clearPendingReorder() {
    if (reorderTimer) clearTimeout(reorderTimer);
    reorderTimer = null;
    const items = pendingReorderItems;
    pendingReorderItems = null;
    return items;
  }

  async function sendReorder(items: { userStudyDeckId: number; sortOrder: number; isActive: boolean }[]) {
    const response = await $api<{ items?: { userStudyDeckId: number; isActive: boolean }[] }>('srs/study-decks/reorder', {
      method: 'PUT',
      body: { items },
    });
    
    forgetCachedStudyDecks();
    for (const saved of response?.items ?? []) {
      const deck = studyDecks.value.find((d) => d.userStudyDeckId === saved.userStudyDeckId);
      if (deck && deck.isActive !== saved.isActive) deck.isActive = saved.isActive;
    }
    invalidateSession();
  }

  /// Persists any reorder still waiting on the debounce; call before leaving the deck list.
  async function flushStudyDeckReorder() {
    const items = clearPendingReorder();
    if (items) await sendReorder(items);
  }

  async function reorderStudyDecks(reorderedDecks: StudyDeckDto[], options?: { debounce?: boolean }) {
    forgetCachedStudyDecks();
    studyDecks.value = reorderedDecks;
    const items = buildReorderItems(reorderedDecks);

    if (!options?.debounce) {
      clearPendingReorder();
      await sendReorder(items);
      return;
    }

    if (reorderTimer) clearTimeout(reorderTimer);
    pendingReorderItems = items;
    reorderTimer = setTimeout(() => {
      reorderTimer = null;
      void flushStudyDeckReorder();
    }, REORDER_DEBOUNCE_MS);
  }

  async function toggleDeckActive(deckId: number) {
    const deck = studyDecks.value.find((d) => d.userStudyDeckId === deckId);
    if (!deck) return;
    deck.isActive = !deck.isActive;
    await reorderStudyDecks([...studyDecks.value]);
    studyDecksRevision.value++;
    await fetchDueSummary();
    invalidateSession();
  }

  async function fetchBatch(limit?: number) {
    if (isWrappingUp.value) return;

    if (sessionDirty.value) {
      sessionId.value = null;
      activeSessionMode.value = null;
      currentBatch.value = [];
      currentCardIndex.value = 0;
      isFlipped.value = false;
      isSessionComplete.value = false;
      isWrappingUp.value = false;
      preWrapUpBatch.value = [];
      batchComplete.value = false;
      moreCardsLikely.value = false;
      againCardKeys.value = new Set();
      learningCardKeys.value = new Set();
      clearedGrades.value = [];
      undoStack.value = [];
      inFlightReviews.clear();
      recentCardSeconds.value = [];
      sessionEpoch++;
      exampleCache.value = new Map();
      inFlightExampleKeys.value.clear();
      sessionDirty.value = false;
    }

    isLoading.value = true;
    try {
      const effectiveLimit = limit ?? studySettings.value.batchSize;
      const response = await requestBatch(effectiveLimit);
      applyBatchResponse(response, effectiveLimit);
      fetchError.value = null;

      void prefetchExamples(currentCardIndex.value, EXAMPLE_PREFETCH_AHEAD);
      prefetchCardMedia();
    } catch (error) {
      console.error('Failed to fetch study batch:', error);
      fetchError.value = 'Failed to load cards. Please try again.';
    } finally {
      isLoading.value = false;
    }
  }

  /** Study More grants the extra amount to each card type, so a mixed session has to spend it per type; one type used up is sent as 0. */
  function appendExtra(params: URLSearchParams, mixed: boolean, [name, kanjiName]: [string, string], extra: number, done: number, kanjiDone: number) {
    const remaining = Math.max(0, extra - (mixed ? done - kanjiDone : done));
    const kanjiRemaining = mixed ? Math.max(0, extra - kanjiDone) : 0;
    if (remaining + kanjiRemaining === 0) return;
    params.append(name, String(remaining));
    if (mixed) params.append(kanjiName, String(kanjiRemaining));
  }

  // Build and send the study-batch request from current session state, without mutating anything.
  // Shared by fetchBatch and the checkpoint background prefetch.
  function requestBatch(effectiveLimit: number): Promise<StudyBatchResponse> {
    const params = new URLSearchParams({ limit: String(effectiveLimit) });
    if (sessionId.value) params.append('sessionId', sessionId.value);
    const mode = sessionId.value && activeSessionMode.value ? activeSessionMode.value : requestedSessionMode.value;
    if (mode) params.append('mode', mode);
    const sm = studyMoreParams.value;
    if (sm) {
      const { newCardsLearned, newKanjiLearned, cardsReviewed, kanjiReviewed } = sessionStats.value;
      const mixed = mode === 'Interleaved';
      if (sm.extraNewCards) appendExtra(params, mixed, ['extraNewCards', 'extraNewKanji'], sm.extraNewCards, newCardsLearned, newKanjiLearned);
      if (sm.extraReviews) appendExtra(params, mixed, ['extraReviews', 'extraKanjiReviews'], sm.extraReviews, cardsReviewed, kanjiReviewed);
      if (sm.aheadMinutes) params.append('aheadMinutes', String(sm.aheadMinutes));
      if (sm.mistakeDays) params.append('mistakeDays', String(sm.mistakeDays));
      if (sm.reviewedBefore) params.append('reviewedBefore', sm.reviewedBefore);
    }
    return $api<StudyBatchResponse>(`srs/study-batch?${params}`);
  }

  // Fold a fetched batch into session state (append on refetch, else replace). Pure of network I/O so
  // it can be reused to apply a response that was prefetched in the background.
  function applyBatchResponse(response: StudyBatchResponse, effectiveLimit: number) {
    const isRefetch = sessionStats.value.cardsReviewed > 0;
    const sm = studyMoreParams.value;
    if (sm?.mistakeDays && !sm.reviewedBefore) studyMoreParams.value = { ...sm, reviewedBefore: response.serverTime };
    sessionId.value = response.sessionId;
    if (!isRefetch || !activeSessionMode.value) activeSessionMode.value = response.mode ?? 'Words';
    if (isRefetch && response.cards.length > 0) {
      currentBatch.value = [...currentBatch.value, ...response.cards];
    } else if (isRefetch && response.cards.length === 0) {
      isSessionComplete.value = true;
    } else {
      currentBatch.value = response.cards;
      currentCardIndex.value = 0;
      isSessionComplete.value = false;
    }
    // A full batch alone can't tell "more batches remain" from "this was the last full batch", so
    // also require the server to report cards still waiting beyond it. Avoids a checkpoint whose
    // "Continue" immediately dead-ends into the session summary.
    moreCardsLikely.value = response.cards.length >= effectiveLimit && (response.reviewsRemaining > 0 || response.newCardsRemaining > 0);
    isFlipped.value = false;
    cardShownAt.value = Date.now();
    newCardsRemaining.value = response.newCardsRemaining;
    reviewsRemaining.value = response.reviewsRemaining;
    newCardsToday.value = response.newCardsToday;
    reviewsToday.value = response.reviewsToday;
    if (!sessionStats.value.startTime) {
      sessionStats.value.startTime = new Date();
    }
  }

  // Decide what happens when the loaded queue runs out: finish a wrap-up, pause at a full-batch
  // checkpoint (when the setting is on), or transparently fetch the next batch as before.
  async function onBatchExhausted() {
    prefetchSessionSummary();

    if (isWrappingUp.value) {
      isSessionComplete.value = true;
      return;
    }

    if (inFlightReviews.size > 0) {
      const epoch = sessionEpoch;
      isLoading.value = true;
      await Promise.allSettled([...inFlightReviews.values()]);
      isLoading.value = false;
      if (epoch !== sessionEpoch) return;
      // A review that failed to persist re-queues its card, so the batch may no longer be exhausted.
      if (currentCardIndex.value < currentBatch.value.length) return;
    }

    if (studySettings.value.pauseBetweenBatches && moreCardsLikely.value) {
      batchComplete.value = true;
      prefetchNextBatch();
    } else {
      fetchBatch();
    }
  }

  // While parked at the checkpoint, fetch the next batch in the background so Continue is instant.
  // study-batch is stateless server-side (it doesn't consume cards), so discarding this on End Session
  // costs only one request. Tagged with the session epoch so a reset invalidates it.
  function prefetchNextBatch() {
    const epoch = sessionEpoch;
    const effectiveLimit = studySettings.value.batchSize;
    const promise = requestBatch(effectiveLimit)
      .then((response): PrefetchedBatch => ({ response, effectiveLimit }))
      .catch(() => null);
    prefetchedBatch = { epoch, promise };
  }

  // "Continue" from the batch-complete checkpoint: apply the background-prefetched batch if it's still
  // valid for this session, otherwise fetch normally. An empty result falls through to isSessionComplete
  // via the refetch branch, so an over-optimistic moreCardsLikely is safe.
  async function continueBatch() {
    batchComplete.value = false;
    const buffered = prefetchedBatch;
    prefetchedBatch = null;

    if (buffered && buffered.epoch === sessionEpoch) {
      isLoading.value = true;
      let result: PrefetchedBatch | null = null;
      try {
        result = await buffered.promise;
      } finally {
        isLoading.value = false;
      }
      if (result) {
        applyBatchResponse(result.response, result.effectiveLimit);
        fetchError.value = null;
        void prefetchExamples(currentCardIndex.value, EXAMPLE_PREFETCH_AHEAD);
        prefetchCardMedia();
        return;
      }
    }

    await fetchBatch();
  }

  // "End Session" from the batch-complete checkpoint: go straight to the session summary.
  function endSessionFromBatch() {
    batchComplete.value = false;
    prefetchedBatch = null;
    isSessionComplete.value = true;
  }

  function cardExampleKey(c: StudyCardDto) {
    return `${c.wordId}-${c.readingIndex}`;
  }

  function getCardExample(wordId: number, readingIndex: number): StudyExampleSentenceDto | null | undefined {
    return exampleCache.value.get(`${wordId}-${readingIndex}`);
  }

  function isCardExampleLoading(wordId: number, readingIndex: number): boolean {
    const key = `${wordId}-${readingIndex}`;
    return inFlightExampleKeys.value.has(key) && !exampleCache.value.has(key);
  }

  // In Random mode the server rerolls per request, so a card coming back this session must not
  // redisplay its cached sentence — drop the key and let the prefetch window fetch a fresh one.
  function evictCardExampleForReroll(cardKey: string) {
    if (studySettings.value.exampleSentenceSource !== 'Random') return;
    if (!exampleCache.value.has(cardKey)) return;
    const newCache = new Map(exampleCache.value);
    newCache.delete(cardKey);
    exampleCache.value = newCache;
  }

  // Overwrite the cached example for a card (used after favouriting/editing a sentence in-session).
  function setCardExample(wordId: number, readingIndex: number, example: StudyExampleSentenceDto | null) {
    const newCache = new Map(exampleCache.value);
    newCache.set(`${wordId}-${readingIndex}`, example);
    exampleCache.value = newCache;
  }

  // Re-fetch a single card's example from the server (used after deleting a custom sentence so the
  // corpus fallback reappears). Independent of the prefetch window so it works for any visible card.
  async function refreshCardExample(wordId: number, readingIndex: number) {
    const key = `${wordId}-${readingIndex}`;
    try {
      const response = await $api<CardExamplesResponse>('srs/card-examples', {
        method: 'POST',
        body: { pairs: [{ wordId, readingIndex }] },
      });
      setCardExample(wordId, readingIndex, response.examples[key] ?? null);
    } catch {
      // Keep the stale entry on failure.
    }
  }

  async function prefetchExamples(fromIndex: number, count: number) {
    const start = Math.max(0, fromIndex);
    const end = Math.min(start + count, currentBatch.value.length);
    const pairs: { wordId: number; readingIndex: number }[] = [];

    for (let i = start; i < end; i++) {
      const c = currentBatch.value[i];
      if (!isWordStudyCard(c)) continue;
      const key = cardExampleKey(c);
      if (!exampleCache.value.has(key) && !inFlightExampleKeys.value.has(key)) pairs.push({ wordId: c.wordId, readingIndex: c.readingIndex });
    }

    if (pairs.length === 0) return;

    const keys = pairs.map((p) => `${p.wordId}-${p.readingIndex}`);
    keys.forEach((k) => inFlightExampleKeys.value.add(k));
    try {
      let response: CardExamplesResponse | null = null;
      for (let attempt = 0; attempt < 3 && !response; attempt++) {
        try {
          response = await $api<CardExamplesResponse>('srs/card-examples', {
            method: 'POST',
            body: { pairs },
          });
        } catch {
          if (attempt < 2) await new Promise((r) => setTimeout(r, 400 * (attempt + 1)));
        }
      }
      if (!response) return;

      const newCache = new Map(exampleCache.value);
      for (const key of keys) {
        newCache.set(key, response.examples[key] ?? null);
      }
      exampleCache.value = newCache;
    } finally {
      keys.forEach((k) => inFlightExampleKeys.value.delete(k));
    }
  }

  function ensurePrefetched() {
    prefetchExamples(currentCardIndex.value, EXAMPLE_PREFETCH_AHEAD);
    warmCardMedia(currentCardIndex.value);
  }

  // Prefetch card media (image + audio) URLs for the whole loaded batch via the batch endpoint,
  // then start byte downloads for the first few cards once the URLs are cached.
  function prefetchCardMedia() {
    if (!import.meta.client || currentBatch.value.length === 0) return;
    const pairs = currentBatch.value.filter(isWordStudyCard).map((c) => ({ wordId: c.wordId, readingIndex: c.readingIndex }));
    if (pairs.length === 0) return;
    useCardMedia()
      .prefetch(pairs)
      .then(() => warmCardMedia(currentCardIndex.value));
  }

  // Download media bytes for the current card and the next few. The current card is included because
  // its back-position image and audio clip aren't mounted until flip/play.
  function warmCardMedia(fromIndex: number) {
    if (!import.meta.client) return;
    const media = useCardMedia();
    const start = Math.max(0, fromIndex);
    const end = Math.min(start + MEDIA_WARM_AHEAD + 1, currentBatch.value.length);
    for (let i = start; i < end; i++) {
      const c = currentBatch.value[i];
      if (isWordStudyCard(c)) media.warm(c.wordId, c.readingIndex);
    }
  }

  watch(currentCard, (card) => {
    if (card) ensurePrefetched();
  });

  function revealCard() {
    isFlipped.value = true;
    thinkingDuration.value = cardShownAt.value ? Date.now() - cardShownAt.value : undefined;
  }

  // The interval the server will schedule for this grade when it is a learning step inside the
  // learn-ahead window, else null. FSRS-7 review intervals can be minutes, so the step flag, not the
  // window, keeps a graduated card from repeating at near-full recall.
  function learningStepSeconds(card: StudyBatchCard, rating: FsrsRating): number | null {
    const preview = card.intervalPreview;
    if (!preview || rating === FsrsRating.Again) return null;
    const isStep = rating === FsrsRating.Hard ? preview.hardIsStep : rating === FsrsRating.Easy ? preview.easyIsStep : preview.goodIsStep;
    if (isStep === false) return null;
    const seconds = rating === FsrsRating.Hard ? preview.hardSeconds : rating === FsrsRating.Easy ? preview.easySeconds : preview.goodSeconds;
    const windowSeconds = (studySettings.value.learnAheadMinutes ?? 0) * 60;
    if (seconds <= 0 || windowSeconds <= 0 || seconds > windowSeconds) return null;
    return seconds;
  }

  // A failed card only comes back this session when its first (re)learning step ends inside the
  // learn-ahead window, matching Anki. Without a preview the step is unknown, so it comes back.
  function againRepeatsInSession(card: StudyBatchCard): boolean {
    const seconds = card.intervalPreview?.againSeconds;
    if (!seconds || seconds <= 0) return true;
    return seconds <= (studySettings.value.learnAheadMinutes ?? 0) * 60;
  }

  const PACE_SAMPLE_COUNT = 10;
  const AFK_SECONDS = 60;

  function recordCardPace(): void {
    if (!cardShownAt.value) return;
    const seconds = (Date.now() - cardShownAt.value) / 1000;
    if (seconds > AFK_SECONDS) return;
    recentCardSeconds.value = [...recentCardSeconds.value, seconds].slice(-PACE_SAMPLE_COUNT);
  }

  const SESSION_CARD_CAP_MS = 120_000;

  function accrueCardTime(): void {
    if (!cardShownAt.value) return;
    sessionStats.value.activeMs += Math.min(Date.now() - cardShownAt.value, SESSION_CARD_CAP_MS);
  }

  /** Time spent away from the card, in a lesson shown over it, is not thinking time. */
  function restartCardClock(): void {
    if (cardShownAt.value) cardShownAt.value = Date.now();
  }

  function currentCardActiveMs(): number {
    if (!cardShownAt.value || isSessionComplete.value || !currentCard.value) return 0;
    return Math.min(Date.now() - cardShownAt.value, SESSION_CARD_CAP_MS);
  }

  function sessionActiveMs(): number {
    return sessionStats.value.activeMs + currentCardActiveMs();
  }

  function secondsPerCard(): number {
    const samples = [...recentCardSeconds.value].sort((a, b) => a - b);
    if (samples.length < 3) return 10;
    return Math.max(2, samples[Math.floor(samples.length / 2)]!);
  }

  // Queue distance that lands the card roughly when its step ends, at this session's pace.
  function learningStepOffset(stepSeconds: number): number {
    return Math.max(1, Math.round(stepSeconds / secondsPerCard()));
  }

  function settleCurrentCard(): void {
    const deferred = new Set<StudyBatchCard>();
    for (;;) {
      const card = currentBatch.value[currentCardIndex.value];
      if (!card?.dueAt || card.dueAt <= Date.now() || deferred.has(card)) return;
      const batch = [...currentBatch.value];
      const remaining = batch.length - currentCardIndex.value - 1;
      if (remaining <= 0) return;
      deferred.add(card);
      batch.splice(currentCardIndex.value, 1);
      const offset = Math.min(learningStepOffset((card.dueAt - Date.now()) / 1000), remaining);
      batch.splice(currentCardIndex.value + offset, 0, card);
      currentBatch.value = batch;
    }
  }

  // Optimistic grading: the UI advances synchronously and the /srs/review request is sent in the
  // background. isFlipped flips to false immediately, which also acts as the per-card guard against a
  // double grade (every grade trigger requires isFlipped). isBusy is only consulted (not set) so that
  // a slower serialized action — quickAction/undo — can still block grading, but consecutive grades
  // never block each other on the network.
  function gradeCard(rating: FsrsRating): boolean {
    const card = currentCard.value;
    if (!card || isBusy.value || !isFlipped.value || gradeLock.value) return true;

    takeSnapshot(card, 'grade', rating);
    recordCardPace();
    accrueCardTime();

    const AFK_THRESHOLD = 60_000;
    const reviewDuration = thinkingDuration.value !== undefined ? Math.min(thinkingDuration.value, AFK_THRESHOLD) : undefined;

    const cardKey = studyCardKey(card);
    const isRepeat = againCardKeys.value.has(cardKey);
    const reviewEntry: SessionReview = {
      ...cardRefOf(card),
      wordText: studyCardText(card),
      reading: studyCardReading(card),
      rating,
      duration: reviewDuration,
    };
    sessionReviews.value = [...sessionReviews.value, reviewEntry];
    trackActivation('review');

    // Stats — record the exact deltas so a failed background sync can revert just this card.
    const counted = studySettings.value.countFailedReviews || !isRepeat;
    const wasNew = card.isNewCard && !isRepeat;
    const correct = rating >= FsrsRating.Good;
    // Same rule as RetentionCalculator. Re-queued copies keep the served card's lastReview, so repeats and in-session steps are excluded here.
    const isStep = card.state === FsrsState.Learning || card.state === FsrsState.Relearning;
    const retentionTest =
      !isRepeat &&
      !learningCardKeys.value.has(cardKey) &&
      card.lastReview != null &&
      (card.state === FsrsState.Review || (isStep && Date.now() - new Date(card.lastReview).getTime() >= DAY_MS));
    const gradeKey: 'again' | 'hard' | 'good' | 'easy' =
      rating === FsrsRating.Again ? 'again' : rating === FsrsRating.Hard ? 'hard' : rating === FsrsRating.Easy ? 'easy' : 'good';
    const isKanji = isKanjiStudyCard(card);
    if (counted) sessionStats.value.cardsReviewed++;
    if (counted && isKanji) sessionStats.value.kanjiReviewed++;
    if (wasNew) sessionStats.value.newCardsLearned++;
    if (wasNew && isKanji) sessionStats.value.newKanjiLearned++;
    if (correct) sessionStats.value.correctCount++;
    sessionStats.value.gradeCounts[gradeKey]++;
    if (retentionTest) {
      sessionStats.value.retention.total++;
      if (rating !== FsrsRating.Again) sessionStats.value.retention.passed++;
    }

    discardSessionSummary();

    // Optimistic queue mutation — assume the review succeeds and the card is not a fresh leech.
    // Leech suspension and the freshly-computed interval preview are reconciled when the request lands.
    let reinsertedAgainCard: StudyBatchCard | null = null;
    let reinsertedLearningCard: StudyBatchCard | null = null;
    let clearedGrade: 'hard' | 'good' | 'easy' | null = null;
    if (learningCardKeys.value.has(cardKey)) {
      const newSet = new Set(learningCardKeys.value);
      newSet.delete(cardKey);
      learningCardKeys.value = newSet;
    }
    if (rating === FsrsRating.Again && !againRepeatsInSession(card)) {
      if (isRepeat) {
        const newSet = new Set(againCardKeys.value);
        newSet.delete(cardKey);
        againCardKeys.value = newSet;
      }
      currentCardIndex.value++;
    } else if (rating === FsrsRating.Again) {
      const newSet = new Set(againCardKeys.value);
      newSet.add(cardKey);
      againCardKeys.value = newSet;

      const batch = [...currentBatch.value];
      batch.splice(currentCardIndex.value, 1);
      const remaining = batch.length - currentCardIndex.value;
      const againSeconds = card.intervalPreview?.againSeconds ?? 0;
      const wanted = againSeconds > 0 ? learningStepOffset(againSeconds) : Math.floor(Math.random() * 6) + 5;
      const offset = remaining <= 0 ? 0 : Math.min(wanted, remaining);
      const reinsertedCard = { ...card, dueAt: againSeconds > 0 ? Date.now() + againSeconds * 1000 : undefined };
      batch.splice(currentCardIndex.value + offset, 0, reinsertedCard);
      reinsertedAgainCard = reinsertedCard;
      currentBatch.value = batch;
      evictCardExampleForReroll(cardKey);
    } else {
      if (isRepeat) {
        const newSet = new Set(againCardKeys.value);
        newSet.delete(cardKey);
        againCardKeys.value = newSet;
      }
      clearedGrade = rating === FsrsRating.Hard ? 'hard' : rating === FsrsRating.Easy ? 'easy' : 'good';
      clearedGrades.value = [...clearedGrades.value, clearedGrade];
      currentCardIndex.value++;

      const stepSeconds = learningStepSeconds(card, rating);
      if (stepSeconds !== null) {
        const batch = [...currentBatch.value];
        const remaining = batch.length - currentCardIndex.value;
        const offset = Math.min(learningStepOffset(stepSeconds), remaining);
        reinsertedLearningCard = {
          ...card,
          isNewCard: false,
          state: card.state === FsrsState.Relearning ? FsrsState.Relearning : FsrsState.Learning,
          intervalPreview: undefined,
          dueAt: Date.now() + stepSeconds * 1000,
        };
        batch.splice(currentCardIndex.value + offset, 0, reinsertedLearningCard);
        currentBatch.value = batch;
        const newSet = new Set(learningCardKeys.value);
        newSet.add(cardKey);
        learningCardKeys.value = newSet;
      }
    }

    settleCurrentCard();
    ensurePrefetched();
    isFlipped.value = false;
    cardShownAt.value = Date.now();

    const body = {
      ...studyCardApi(card).identity,
      rating,
      reviewDuration,
      sessionId: sessionId.value,
      clientRequestId: crypto.randomUUID(),
    };
    const ctx: PendingReview = {
      cardKey,
      card,
      rating,
      reviewEntry,
      reinsertedAgainCard,
      reinsertedLearningCard,
      epoch: sessionEpoch,
      deltas: { counted, wasNew, correct, gradeKey, clearedGrade, retentionTest },
    };
    const promise = submitReview(body, ctx);
    inFlightReviews.set(cardKey, promise);
    promise.finally(() => {
      if (inFlightReviews.get(cardKey) === promise) inFlightReviews.delete(cardKey);
    });

    if (currentCardIndex.value >= currentBatch.value.length) void onBatchExhausted();
    return true;
  }

  async function submitReview(body: any, ctx: PendingReview): Promise<void> {
    let reviewResult: any;
    let failure: { status?: number } | null = null;
    try {
      reviewResult = await $api(studyCardApi(ctx.card).review, { method: 'POST', body });
    } catch (firstError: any) {
      const status = firstError?.status;
      if (status === 400) {
        failure = firstError;
      } else {
        if (status === 409 || status === 429) await new Promise((r) => setTimeout(r, 1100));
        try {
          reviewResult = await $api(studyCardApi(ctx.card).review, { method: 'POST', body });
        } catch (secondError) {
          failure = secondError as { status?: number };
        }
      }
    }

    if (ctx.epoch !== sessionEpoch) return; // session was reset; drop this late result

    if (failure) {
      console.error('Failed to persist review for', ctx.cardKey, failure);
      if (failure.status === 400) dropRejectedCard(ctx);
      else handleReviewFailure(ctx);
    } else {
      applyReviewResult(reviewResult, ctx);
    }
  }

  // Copies behind the cursor are graded history and stay, so indices ahead of them are untouched.
  function purgeQueuedCopies(cardKey: string, keepUndoThrough?: UndoSnapshot): boolean {
    const isCopy = (c: StudyBatchCard) => studyCardKey(c) === cardKey;
    const batch = currentBatch.value;
    const kept = batch.filter((c, i) => i < currentCardIndex.value || !isCopy(c));
    const removed = kept.length !== batch.length;
    if (removed) currentBatch.value = kept;
    if (preWrapUpBatch.value.some(isCopy)) preWrapUpBatch.value = preWrapUpBatch.value.filter((c) => !isCopy(c));

    if (againCardKeys.value.has(cardKey)) {
      const newSet = new Set(againCardKeys.value);
      newSet.delete(cardKey);
      againCardKeys.value = newSet;
    }
    if (learningCardKeys.value.has(cardKey)) {
      const newSet = new Set(learningCardKeys.value);
      newSet.delete(cardKey);
      learningCardKeys.value = newSet;
    }
    // Snapshots taken while the copy was queued would put it back on undo; the one taken before the grade is sound.
    const keep = keepUndoThrough ? undoStack.value.indexOf(keepUndoThrough) : -1;
    undoStack.value = keep >= 0 ? undoStack.value.slice(0, keep + 1) : [];
    return removed;
  }

  // Reconcile the server response with the optimistic state once the review lands.
  function applyReviewResult(reviewResult: any, ctx: PendingReview): void {
    if (typeof reviewResult?.isLeech === 'boolean') {
      for (const queued of currentBatch.value) {
        if (studyCardKey(queued) !== ctx.cardKey) continue;
        queued.isLeech = reviewResult.isLeech;
        if (typeof reviewResult.lapses === 'number') queued.lapses = reviewResult.lapses;
      }
    }

    if (reviewResult?.leechDetected || reviewResult?.leechSuspended) {
      lastLeechEvent.value = { detected: true, suspended: !!reviewResult.leechSuspended };
      if (!sessionLeeches.value.some((l) => cardRefKey(l) === ctx.cardKey)) {
        sessionLeeches.value = [
          ...sessionLeeches.value,
          {
            ...cardRefOnly(ctx.reviewEntry),
            wordText: ctx.reviewEntry.wordText,
            reading: ctx.reviewEntry.reading,
            suspended: !!reviewResult.leechSuspended,
          },
        ];
      }
    }

    if (reviewResult?.autoBuried) {
      lastAutoBuryEvent.value = { wordText: ctx.reviewEntry.wordText };
      if (!sessionBuried.value.some((b) => cardRefKey(b) === ctx.cardKey)) {
        sessionBuried.value = [
          ...sessionBuried.value,
          {
            ...cardRefOnly(ctx.reviewEntry),
            wordText: ctx.reviewEntry.wordText,
            reading: ctx.reviewEntry.reading,
          },
        ];
      }
    }

    if (ctx.rating === FsrsRating.Again && ctx.reinsertedAgainCard) {
      if (reviewResult?.leechSuspended || reviewResult?.autoBuried) {
        // The card left the queue server-side, so pull the optimistically re-queued copy back out.
        const gradeSnapshot = undoStack.value.find((s) => s.type === 'grade' && s.card === ctx.card);
        purgeQueuedCopies(ctx.cardKey, gradeSnapshot);
        clearedGrades.value = [...clearedGrades.value, 'action'];

        if (currentCardIndex.value >= currentBatch.value.length) void onBatchExhausted();
      } else if (reviewResult?.intervalPreview) {
        // Patch the freshly-scheduled interval onto the re-queued card (deep-reactive via the ref).
        ctx.reinsertedAgainCard.intervalPreview = reviewResult.intervalPreview;
      }
    } else if (ctx.reinsertedLearningCard && reviewResult?.intervalPreview) {
      ctx.reinsertedLearningCard.intervalPreview = reviewResult.intervalPreview;
    }
  }

  function revertOptimisticGrade(ctx: PendingReview): void {
    const s = sessionStats.value;
    const isKanji = isKanjiStudyCard(ctx.card);
    if (ctx.deltas.counted) s.cardsReviewed = Math.max(0, s.cardsReviewed - 1);
    if (ctx.deltas.counted && isKanji) s.kanjiReviewed = Math.max(0, s.kanjiReviewed - 1);
    if (ctx.deltas.wasNew) s.newCardsLearned = Math.max(0, s.newCardsLearned - 1);
    if (ctx.deltas.wasNew && isKanji) s.newKanjiLearned = Math.max(0, s.newKanjiLearned - 1);
    if (ctx.deltas.correct) s.correctCount = Math.max(0, s.correctCount - 1);
    s.gradeCounts[ctx.deltas.gradeKey] = Math.max(0, s.gradeCounts[ctx.deltas.gradeKey] - 1);
    if (ctx.deltas.retentionTest) {
      s.retention.total = Math.max(0, s.retention.total - 1);
      if (ctx.deltas.gradeKey !== 'again') s.retention.passed = Math.max(0, s.retention.passed - 1);
    }

    sessionReviews.value = sessionReviews.value.filter((r) => toRaw(r) !== ctx.reviewEntry);

    if (ctx.deltas.clearedGrade) {
      const i = clearedGrades.value.indexOf(ctx.deltas.clearedGrade);
      if (i >= 0) {
        const arr = [...clearedGrades.value];
        arr.splice(i, 1);
        clearedGrades.value = arr;
      }
    }
  }

  // The server refused the grade outright (card suspended or blacklisted); re-queuing would loop forever.
  function dropRejectedCard(ctx: PendingReview): void {
    revertOptimisticGrade(ctx);
    purgeQueuedCopies(ctx.cardKey);
    lastReviewError.value = { wordText: ctx.reviewEntry.wordText, dropped: true };
    if (currentCardIndex.value >= currentBatch.value.length) void onBatchExhausted();
  }

  // A review failed to persist (after one retry). Revert just this card's optimistic effects and
  // re-queue it so the user grades it again, without disturbing later cards already graded.
  function handleReviewFailure(ctx: PendingReview): void {
    revertOptimisticGrade(ctx);

    // An "Again" card that was re-queued is already back in the queue.
    if (!ctx.reinsertedAgainCard) {
      const batch = [...currentBatch.value];
      if (ctx.reinsertedLearningCard) {
        // The queue hands back reactive proxies, so identity has to be checked on the raw object.
        const idx = batch.findIndex((c) => toRaw(c) === ctx.reinsertedLearningCard);
        if (idx >= 0) batch.splice(idx, 1);
        const newSet = new Set(learningCardKeys.value);
        newSet.delete(ctx.cardKey);
        learningCardKeys.value = newSet;
      }
      const remaining = batch.length - currentCardIndex.value;
      const offset = remaining <= 0 ? 0 : Math.min(Math.floor(Math.random() * 6) + 5, remaining);
      batch.splice(currentCardIndex.value + offset, 0, { ...ctx.card, dueAt: undefined });
      currentBatch.value = batch;
      evictCardExampleForReroll(ctx.cardKey);
      isSessionComplete.value = false;
    }

    // The re-queue shifts indices, so snapshots taken after this card can no longer be trusted.
    undoStack.value = [];

    lastReviewError.value = { wordText: ctx.reviewEntry.wordText, dropped: false };
  }

  async function quickAction(action: 'blacklist' | 'master' | 'forget' | 'suspend' | 'bury'): Promise<boolean> {
    const card = currentCard.value;
    if (!card || isBusy.value) return true;
    // An unseen card has no scheduling row to push back, so burying it would silently do nothing.
    if (action === 'bury' && card.isNewCard) return true;
    isBusy.value = true;

    const stateMap: Record<string, string> = {
      blacklist: 'blacklist-add',
      master: 'neverForget-add',
      forget: 'forget-add',
      suspend: 'suspend-add',
      bury: 'bury-add',
    };

    try {
      // Forget removes the card server-side. Its history survives under Recently Removed, but the
      // in-session undo can't put the card back, so clear the stack rather than offer a misleading undo.
      if (action !== 'forget') takeSnapshot(card, action);
      else undoStack.value = [];

      const api = studyCardApi(card);
      const result = await $api<{ autoRestored?: number }>(api.setState, { method: 'POST', body: { ...api.identity, state: stateMap[action] } });

      lastAutoRestoredCount.value = result?.autoRestored ?? 0;

      accrueCardTime();
      sessionStats.value.cardsReviewed++;
      if (isKanjiStudyCard(card)) sessionStats.value.kanjiReviewed++;
      clearedGrades.value = [...clearedGrades.value, 'action'];
      currentCardIndex.value++;
      settleCurrentCard();
      isFlipped.value = false;
      cardShownAt.value = Date.now();

      ensurePrefetched();

      if (currentCardIndex.value >= currentBatch.value.length) void onBatchExhausted();
    } catch (error) {
      // The action failed before mutating local state — drop the snapshot we optimistically pushed.
      undoStack.value = undoStack.value.slice(0, -1);
      console.error('Failed to set vocabulary state:', error);
      return false;
    } finally {
      isBusy.value = false;
    }
    return true;
  }

  async function suspendLeech(leech: CardRef): Promise<boolean> {
    const card = cardRefOnly(leech);
    try {
      await $api(CARD_TYPES[card.type].endpoints.setState, { method: 'POST', body: { ...cardRefIdentity(card), state: 'suspend-add' } });
      const key = cardRefKey(card);
      sessionLeeches.value = sessionLeeches.value.map((l) => (cardRefKey(l) === key ? { ...l, suspended: true } : l));
      if (purgeQueuedCopies(key) && currentCardIndex.value >= currentBatch.value.length) void onBatchExhausted();
      return true;
    } catch {
      return false;
    }
  }

  async function undoLastAction(): Promise<boolean> {
    const snap = undoStack.value[undoStack.value.length - 1];
    if (!snap || isBusy.value) return true;
    isBusy.value = true;

    try {
      const api = studyCardApi(snap.card);
      if (snap.type === 'grade') {
        // Make sure the (possibly still in-flight) review for this card has landed before undoing it.
        const key = studyCardKey(snap.card);
        await inFlightReviews.get(key)?.catch(() => {});
        // If that review failed, it already reverted itself and cleared the stack — nothing to undo.
        if (undoStack.value[undoStack.value.length - 1] !== snap) return true;
        await $api(api.undoReview, { method: 'POST', body: api.identity });
      } else {
        const revertMap: Record<string, string> = {
          blacklist: 'blacklist-remove',
          suspend: 'suspend-remove',
          bury: 'bury-remove',
          master: 'neverForget-remove',
        };
        const revertState = revertMap[snap.type] ?? 'neverForget-remove';
        const dueBeforeBury = snap.type === 'bury' ? snap.card.due : undefined;
        await $api(api.setState, { method: 'POST', body: { ...api.identity, state: revertState, restoreDue: dueBeforeBury } });
      }

      const wasWrappingUp = isWrappingUp.value;
      currentBatch.value = snap.batch;
      isWrappingUp.value = snap.wrappingUp;
      preWrapUpBatch.value = [...snap.setAside];
      currentCardIndex.value = snap.cardIndex;
      againCardKeys.value = new Set(snap.againKeys);
      learningCardKeys.value = new Set(snap.learningKeys);
      clearedGrades.value = [...snap.grades];
      sessionReviews.value = [...snap.reviews];
      sessionLeeches.value = [...snap.leeches];
      sessionBuried.value = [...snap.buried];
      sessionStats.value = {
        ...JSON.parse(JSON.stringify(snap.stats)),
        startTime: snap.stats.startTime ? new Date(snap.stats.startTime) : null,
      };
      isFlipped.value = snap.wasFlipped;
      cardShownAt.value = Date.now();
      discardSessionSummary();
      isSessionComplete.value = false;
      undoStack.value = undoStack.value.slice(0, -1);
      if (wasWrappingUp) wrapUp();
      else cancelWrapUp();
      return true;
    } catch (error) {
      console.error('Failed to undo:', error);
      return false;
    } finally {
      isBusy.value = false;
    }
  }

  function wrapUp() {
    if (isWrappingUp.value) return;
    isWrappingUp.value = true;

    // Keep the current card + any "again" cards and learning-step repeats still in the queue
    const upcoming = currentBatch.value.slice(currentCardIndex.value + 1);
    const isKept = (c: StudyBatchCard) => {
      const key = studyCardKey(c);
      return againCardKeys.value.has(key) || learningCardKeys.value.has(key);
    };
    const keptAgain = upcoming.filter(isKept);
    preWrapUpBatch.value = upcoming.filter((c) => !isKept(c));

    const current = currentBatch.value[currentCardIndex.value];
    currentBatch.value = [...currentBatch.value.slice(0, currentCardIndex.value), ...(current ? [current] : []), ...keptAgain];

    if (currentCardIndex.value >= currentBatch.value.length) {
      isSessionComplete.value = true;
    }
  }

  // Grades made during the wrap-up stay behind the cursor; the set-aside cards return behind any pending copies.
  function cancelWrapUp() {
    if (!isWrappingUp.value) return;
    isWrappingUp.value = false;
    currentBatch.value = [...currentBatch.value, ...preWrapUpBatch.value];
    preWrapUpBatch.value = [];
    if (currentCardIndex.value < currentBatch.value.length) {
      if (isSessionComplete.value) cardShownAt.value = Date.now();
      isSessionComplete.value = false;
      batchComplete.value = false;
    }
  }

  async function fetchSettings(force = false) {
    if (!force && settingsLoaded.value) return;
    try {
      studySettings.value = await $api<StudySettingsDto>('srs/study-settings');
      settingsLoaded.value = true;
    } catch {
      // Use defaults
      return;
    }
    await persistDetectedTimezone();
  }

  let timezoneDetectionAttempted = false;

  async function persistDetectedTimezone() {
    if (!import.meta.client || timezoneDetectionAttempted || studySettings.value.timezone) return;
    timezoneDetectionAttempted = true;
    let zone: string | undefined;
    try {
      zone = Intl.DateTimeFormat().resolvedOptions().timeZone;
    } catch {
      return;
    }
    if (!zone) return;
    try {
      studySettings.value = await $api<StudySettingsDto>('srs/study-settings', {
        method: 'PUT',
        body: { ...studySettings.value, timezone: zone },
      });
    } catch {
      timezoneDetectionAttempted = false;
    }
  }

  async function updateSettings(settings: StudySettingsDto) {
    studySettings.value = await $api<StudySettingsDto>('srs/study-settings', {
      method: 'PUT',
      body: settings,
    });
    invalidateSession();
    refreshOverview();
  }

  function applyCardNote(matches: (card: StudyBatchCard) => boolean, cardNote: string | null) {
    const apply = (cards: StudyBatchCard[]) => {
      for (const c of cards) if (matches(c)) c.cardNote = cardNote;
    };
    apply(currentBatch.value);
    apply(preWrapUpBatch.value);
    for (const snapshot of undoStack.value) {
      apply(snapshot.batch);
      apply(snapshot.setAside);
    }
    void prefetchedBatch?.promise.then((prefetched) => apply(prefetched?.response.cards ?? []));
    persistSession();
  }

  /** Saves the word's notes; an omitted one is left unchanged, an empty one is deleted. Queued cards of the word follow. */
  async function saveWordNotes(wordId: number, notes: { text?: string; cardNote?: string }): Promise<UserCustomMeaningDto> {
    const saved = await $api<UserCustomMeaningDto>(`user/custom-meanings/${wordId}`, { method: 'PUT', body: notes });
    if (notes.cardNote !== undefined) applyCardNote((c) => isWordStudyCard(c) && c.wordId === wordId, saved.cardNote);
    return saved;
  }

  /** Brings queued cards of the kanji in line with its saved note, so a resumed session shows the same one. */
  function syncKanjiCardNote(character: string, cardNote: string | null) {
    const matches = (c: StudyBatchCard) => isKanjiStudyCard(c) && c.character === character;
    if (currentBatch.value.some((c) => matches(c) && (c.cardNote ?? null) !== cardNote)) applyCardNote(matches, cardNote);
  }

  /** import.meta.client is fixed at build time; a window check is the same in the app and lets unit tests stub the storage. */
  function hasBrowserStorage(): boolean {
    return typeof window !== 'undefined';
  }

  function readPersistedSession(): PersistedSession | null {
    if (!hasBrowserStorage()) return null;
    try {
      const raw = localStorage.getItem(sessionCacheKey());
      return raw ? (JSON.parse(raw) as PersistedSession) : null;
    } catch {
      return null;
    }
  }

  function isResumable(blob: PersistedSession): boolean {
    return (
      blob.version === SESSION_CACHE_VERSION &&
      typeof blob.savedAt === 'number' &&
      Date.now() - blob.savedAt <= SESSION_CACHE_TTL_MS &&
      Array.isArray(blob.currentBatch) &&
      blob.currentBatch.length > 0 &&
      // `<=` (not `<`) so a session parked at the batch checkpoint — cursor exactly past the end —
      // still restores; onBatchExhausted() re-derives the checkpoint instead of losing progress.
      blob.currentCardIndex <= blob.currentBatch.length
    );
  }

  function peekResumableSession(): { mode: StudySessionMode; savedAt: number } | null {
    const blob = readPersistedSession();
    return blob && isResumable(blob) ? { mode: sessionModeOf(blob), savedAt: blob.savedAt } : null;
  }

  function sessionCacheKey(): string {
    const auth = useAuthStore();
    const uid = auth.user?.id ?? auth.user?.email ?? 'anon';
    return `srs-session:v${SESSION_CACHE_VERSION}:${uid}`;
  }

  // Snapshot the in-memory working set to localStorage. Grades are already persisted server-side
  // per-card, so this only needs to restore the ungraded queue, cursor and session display state.
  // Excludes undoStack (each snapshot copies the whole batch → huge), in-flight promises and the
  // example cache (re-prefetched on restore).
  function persistSession() {
    if (!hasBrowserStorage()) return;
    if (currentBatch.value.length === 0 || isSessionComplete.value) return;
    try {
      const blob = {
        version: SESSION_CACHE_VERSION,
        savedAt: Date.now(),
        sessionId: sessionId.value,
        sessionMode: activeSessionMode.value,
        currentBatch: currentBatch.value,
        currentCardIndex: currentCardIndex.value,
        againCardKeys: Array.from(againCardKeys.value),
        learningCardKeys: Array.from(learningCardKeys.value),
        clearedGrades: clearedGrades.value,
        sessionReviews: sessionReviews.value,
        sessionLeeches: sessionLeeches.value,
        sessionBuried: sessionBuried.value,
        sessionStats: {
          ...sessionStats.value,
          startTime: sessionStats.value.startTime ? sessionStats.value.startTime.getTime() : null,
        },
        newCardsRemaining: newCardsRemaining.value,
        reviewsRemaining: reviewsRemaining.value,
        newCardsToday: newCardsToday.value,
        reviewsToday: reviewsToday.value,
        studyMoreParams: studyMoreParams.value,
        isWrappingUp: isWrappingUp.value,
        preWrapUpBatch: preWrapUpBatch.value,
        moreCardsLikely: moreCardsLikely.value,
      };
      localStorage.setItem(sessionCacheKey(), JSON.stringify(blob));
    } catch {
      // Quota / private-mode failures are non-fatal — the session just won't be resumable.
    }
  }

  function clearPersistedSession() {
    if (!hasBrowserStorage()) return;
    try {
      localStorage.removeItem(sessionCacheKey());
    } catch {
      /* ignore */
    }
  }

  // Restore a cached session if one is present, fresh and still has ungraded cards. Returns true
  // if the session was restored (caller should skip the initial fetchBatch).
  async function tryRestoreSession(): Promise<boolean> {
    if (sessionDirty.value) return false;
    const canResume = (mode: StudySessionMode) => canResumeSession(mode, requestedSessionMode.value, !!studySettings.value.kanjiStudyEnabled);
    if (currentBatch.value.length > 0 && !isSessionComplete.value) {
      if (!canResume(activeSessionMode.value ?? 'Words')) {
        clearPersistedSession();
        invalidateSession();
        return false;
      }
      isFlipped.value = false;
      cardShownAt.value = Date.now();
      return true;
    }
    const blob = readPersistedSession();
    if (!blob) return false;

    if (!isResumable(blob) || !canResume(sessionModeOf(blob))) {
      clearPersistedSession();
      return false;
    }

    sessionId.value = blob.sessionId ?? null;
    activeSessionMode.value = blob.sessionMode ?? null;
    currentBatch.value = blob.currentBatch;
    currentCardIndex.value = blob.currentCardIndex;
    againCardKeys.value = new Set(blob.againCardKeys ?? []);
    learningCardKeys.value = new Set(blob.learningCardKeys ?? []);
    clearedGrades.value = blob.clearedGrades ?? [];
    sessionReviews.value = blob.sessionReviews ?? [];
    sessionLeeches.value = blob.sessionLeeches ?? [];
    sessionBuried.value = blob.sessionBuried ?? [];
    sessionStats.value = {
      cardsReviewed: blob.sessionStats?.cardsReviewed ?? 0,
      newCardsLearned: blob.sessionStats?.newCardsLearned ?? 0,
      kanjiReviewed: blob.sessionStats?.kanjiReviewed ?? 0,
      newKanjiLearned: blob.sessionStats?.newKanjiLearned ?? 0,
      correctCount: blob.sessionStats?.correctCount ?? 0,
      startTime: blob.sessionStats?.startTime ? new Date(blob.sessionStats.startTime) : new Date(),
      activeMs: blob.sessionStats?.activeMs ?? 0,
      gradeCounts: blob.sessionStats?.gradeCounts ?? { again: 0, hard: 0, good: 0, easy: 0 },
      retention: blob.sessionStats?.retention ?? { total: 0, passed: 0 },
    };
    newCardsRemaining.value = blob.newCardsRemaining ?? 0;
    reviewsRemaining.value = blob.reviewsRemaining ?? 0;
    newCardsToday.value = blob.newCardsToday ?? 0;
    reviewsToday.value = blob.reviewsToday ?? 0;
    studyMoreParams.value = blob.studyMoreParams ?? null;
    isWrappingUp.value = blob.isWrappingUp ?? false;
    preWrapUpBatch.value = blob.preWrapUpBatch ?? [];

    isSessionComplete.value = false;
    batchComplete.value = false;
    moreCardsLikely.value = blob.moreCardsLikely ?? false;
    isFlipped.value = false;
    isLoading.value = false;
    undoStack.value = [];
    inFlightReviews.clear();
    cardShownAt.value = Date.now();
    sessionEpoch++;

    // A blob saved while parked at the batch checkpoint persists an exhausted batch (cursor past the
    // end). Re-derive the boundary so the checkpoint (or transparent fetch) comes back, instead of
    // falling through to the terminal "all caught up" screen with no way to pull the next batch.
    if (currentBatch.value.length > 0 && currentCardIndex.value >= currentBatch.value.length) {
      void onBatchExhausted();
    } else {
      void prefetchExamples(currentCardIndex.value, EXAMPLE_PREFETCH_AHEAD);
    }
    prefetchCardMedia();
    return true;
  }

  function clearSessionState() {
    clearPersistedSession();
    sessionId.value = null;
    activeSessionMode.value = null;
    currentBatch.value = [];
    currentCardIndex.value = 0;
    isFlipped.value = false;
    isSessionComplete.value = false;
    isWrappingUp.value = false;
    preWrapUpBatch.value = [];
    batchComplete.value = false;
    moreCardsLikely.value = false;
    againCardKeys.value = new Set();
    learningCardKeys.value = new Set();
    clearedGrades.value = [];
    sessionReviews.value = [];
    sessionLeeches.value = [];
    sessionBuried.value = [];
    lastAutoBuryEvent.value = null;
    sessionStats.value = { cardsReviewed: 0, newCardsLearned: 0, kanjiReviewed: 0, newKanjiLearned: 0, correctCount: 0, startTime: null, activeMs: 0, gradeCounts: { again: 0, hard: 0, good: 0, easy: 0 }, retention: { total: 0, passed: 0 } };
    undoStack.value = [];
    isBusy.value = false;
    fetchError.value = null;
    lastReviewError.value = null;
    inFlightReviews.clear();
    sessionEpoch++;
    exampleCache.value = new Map();
    inFlightExampleKeys.value.clear();
    sessionDirty.value = false;
    discardSessionSummary();
  }

  function startStudyMore(params: StudyMoreParams) {
    studyMoreParams.value = params;
    requestedSessionMode.value = params.sessionMode ?? activeSessionMode.value ?? requestedSessionMode.value;
    clearSessionState();
  }

  function resetSession() {
    studyMoreParams.value = null;
    requestedSessionMode.value = null;
    clearSessionState();
  }

  return {
    studyDecks,
    studyDecksRevision,
    activeDecks,
    studyDeckUsage,
    inactiveDecks,
    currentBatch,
    currentCardIndex,
    isFlipped,
    isNoteEditorOpen,
    setNoteEditorOpen,
    cardShownAt,
    isLoading,
    isSessionComplete,
    isWrappingUp,
    batchComplete,
    continueBatch,
    endSessionFromBatch,
    studySettings,
    sessionStats,
    sessionActiveMs,
    restartCardClock,
    newCardsRemaining,
    reviewsRemaining,
    newCardsToday,
    reviewsToday,
    againCardsAhead,
    remainingByType,
    clearedGrades,
    hardestCards,
    isBusy,
    gradeLock,
    fetchError,
    lastReviewError,
    dueSummary,
    deckStreak,
    reviewForecast30d,
    fetchReviewForecast30d,
    canUndo,
    currentCard,
    hasCards,
    progress,
    refreshOverview,
    hydrateStudyDecksFromCache,
    revalidateStudyDecks,
    refreshStudySummary,
    fetchStudyDecks,
    fetchDueSummary,
    fetchDeckStreak,
    addStudyDeck,
    addStudyDecksBatch,
    updateStudyDeck,
    removeStudyDeck,
    addDeckWord,
    addDeckWordsBatch,
    removeDeckWord,
    removeDeckWordsBatch,
    updateDeckWordOccurrences,
    importPreview,
    importCommit,
    importPreviewText,
    importToExistingDeck,
    importJpdbDecks,
    reorderStudyDecks,
    flushStudyDeckReorder,
    toggleDeckActive,
    studyMoreParams,
    getCardExample,
    isCardExampleLoading,
    setCardExample,
    refreshCardExample,
    fetchBatch,
    revealCard,
    gradeCard,
    quickAction,
    lastAutoRestoredCount,
    undoLastAction,
    startStudyMore,
    wrapUp,
    againCardKeys,
    learningCardKeys,
    learningCardsAhead,
    lastLeechEvent,
    sessionLeeches,
    sessionBuried,
    lastAutoBuryEvent,
    suspendLeech,
    cancelWrapUp,
    fetchSettings,
    updateSettings,
    saveWordNotes,
    syncKanjiCardNote,
    resetSession,
    loadSessionStreak,
    loadSessionForecast,
    persistSession,
    peekResumableSession,
    tryRestoreSession,
    invalidateSession,
    sessionDirty,
    clearPersistedSession,
    activeSessionMode,
    requestedSessionMode,
    sessionMode,
    kanjiCardLayout,
    kanjiReviewStyles,
  };
});
