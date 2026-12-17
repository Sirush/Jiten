import { useSrsStore } from '~/stores/srsStore';
import { isStandaloneApp } from '~/utils/standaloneApp';

const DISMISSED_KEY = 'srs-back-to-review-dismissed';

function readDismissed(): string | null {
  try {
    return localStorage.getItem(DISMISSED_KEY);
  } catch {
    return null;
  }
}

export function useBackToReview() {
  const srsStore = useSrsStore();
  const session = ref<ReturnType<typeof srsStore.peekResumableSession>>(null);

  function refresh() {
    const found = isStandaloneApp() ? srsStore.peekResumableSession() : null;
    session.value = found && readDismissed() !== String(found.savedAt) ? found : null;
  }

  /** Keyed on the save time, so the button returns once the session is opened and left again. */
  function dismiss() {
    if (!session.value) return;
    try {
      localStorage.setItem(DISMISSED_KEY, String(session.value.savedAt));
    } catch {
      /* ignore */
    }
    session.value = null;
  }

  const target = computed(() => (session.value ? { path: '/srs/study', query: { mode: session.value.mode.toLowerCase() } } : null));

  return { target, refresh, dismiss };
}
