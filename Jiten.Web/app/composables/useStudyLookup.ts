import { studyLookupKey, type StudyLookupTarget } from '~/utils/studyLookup';

const DEPTH_KEY = 'jitenLookupDepth';
const CLOSE_TIMEOUT_MS = 500;

/** The kanji and words opened on top of a study card. Each one owns a history entry, so the browser's back button steps through them instead of leaving the session. */
export function useStudyLookup() {
  const stack = shallowRef<StudyLookupTarget[]>([]);
  const current = computed(() => stack.value.at(-1) ?? null);
  const previous = computed(() => stack.value.at(-2) ?? null);

  let pagePosition: unknown;
  let closing = false;

  function open(target: StudyLookupTarget) {
    if (closing) return;
    const key = studyLookupKey(target);
    if (current.value && studyLookupKey(current.value) === key) return;
    if (previous.value && studyLookupKey(previous.value) === key) {
      back();
      return;
    }
    if (!current.value) pagePosition = window.history.state?.position;
    stack.value = [...stack.value, target];
    window.history.pushState({ ...window.history.state, [DEPTH_KEY]: stack.value.length }, '', window.location.href);
  }

  function back() {
    if (current.value) window.history.back();
  }

  function close() {
    const depth = stack.value.length;
    if (!depth) return;
    stack.value = [];
    closing = true;
    window.history.go(-depth);
    setTimeout(() => (closing = false), CLOSE_TIMEOUT_MS);
  }

  /** Hides the entries this owns from the router, which would run a navigation for each; a jump to another page still reaches it. */
  function onPopState(event: PopStateEvent) {
    if (!closing && !current.value) return;
    closing = false;
    if (event.state?.position !== pagePosition) {
      stack.value = [];
      return;
    }
    event.stopImmediatePropagation();
    stack.value = stack.value.slice(0, event.state?.[DEPTH_KEY] ?? 0);
  }

  onMounted(() => window.addEventListener('popstate', onPopState, true));
  onUnmounted(() => window.removeEventListener('popstate', onPopState, true));

  return { current, previous, open, back, close };
}
