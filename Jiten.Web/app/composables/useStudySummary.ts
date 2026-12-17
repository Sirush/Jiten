import { useSrsStore } from '~/stores/srsStore';
import type { StudySessionMode } from '~/types';
import { formatNextReview } from '~/utils/nextReview';
import { newCardTarget, offeredCards, offeredReviews } from '~/utils/srsSessionMode';

/**
 * Shared read model over `srsStore.dueSummary`. The due count drives the header badge, the SRS
 * sub-nav and both study banners, and those must always agree, so the formula lives here only.
 */
export function useStudySummary() {
  const srsStore = useSrsStore();
  const router = useRouter();

  const loaded = computed(() => !!srsStore.dueSummary);

  // The review budget caps how many of the due reviews are actually offered today.
  const totalDue = computed(() => {
    const ds = srsStore.dueSummary;
    if (!ds) return 0;
    return offeredCards(ds);
  });

  const goalReviewsDone = computed(() => srsStore.dueSummary?.reviewsToday ?? 0);
  const goalReviewsTarget = computed(() => {
    const ds = srsStore.dueSummary;
    if (!ds) return 0;
    return ds.reviewsToday + offeredReviews(ds);
  });
  const goalNewDone = computed(() => srsStore.dueSummary?.newCardsToday ?? 0);
  const goalNewTarget = computed(() => newCardTarget(srsStore.sessionMode, srsStore.studySettings, srsStore.dueSummary));

  const nextReviewText = computed(() => formatNextReview(srsStore.dueSummary?.nextReviewAt));

  // Either source is authoritative when it says decks exist; only agreement on "none" hides the banner,
  // so a summary that lands before the deck list can't flash the "add your first deck" invitation.
  const hasStudyDecks = computed(() => srsStore.studyDecks.length > 0 || (srsStore.dueSummary?.hasStudyDecks ?? false));
  const isCaughtUp = computed(() => loaded.value && totalDue.value === 0);

  /** Without a mode the session holds everything due. */
  function startStudy(mode?: StudySessionMode) {
    srsStore.resetSession();
    router.push(mode ? { path: '/srs/study', query: { mode: mode.toLowerCase() } } : '/srs/study');
  }

  return {
    loaded,
    totalDue,
    goalReviewsDone,
    goalReviewsTarget,
    goalNewDone,
    goalNewTarget,
    nextReviewText,
    hasStudyDecks,
    isCaughtUp,
    startStudy,
  };
}
