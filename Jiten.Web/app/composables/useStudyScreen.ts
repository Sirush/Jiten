import { useSrsStore } from '~/stores/srsStore';
import { keepsDetailsInAnswer, resolveCardLayout } from '~/utils/cardLayout';
import {
  LEGACY_COMPACT_BAR_KEY,
  STUDY_SCREEN_KEY,
  defaultStudyScreen,
  isStudyTheme,
  parseStudyCardWidth,
  parseStudyScreen,
  type StudyScreenMode,
  type StudyScreenState,
  type StudyThemeId,
} from '~/utils/studyScreen';

const CARD_WIDTH_KEY = 'srs-card-width';
const THEME_KEY = 'srs-study-theme';

function readStored(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function writeStored(key: string, value: string) {
  try {
    localStorage.setItem(key, value);
  } catch {}
}

/** How the study screen looks on this device, shared by the study page and its settings. */
export function useStudyScreen() {
  const srsStore = useSrsStore();
  const saved = useState<StudyScreenState | null>('study-screen', () => null);
  const suggested = useState<StudyScreenMode>('study-screen-suggested', () => 'standard');
  const cardWidth = useState<number>('study-card-width', () => 0);
  const theme = useState<StudyThemeId>('study-theme', () => 'rainbow');

  const mode = computed(() => saved.value?.mode ?? suggested.value);
  const compact = computed(() => mode.value === 'compact');
  const noticePending = computed(() => !!saved.value?.noticePending);

  function suggest() {
    const result = defaultStudyScreen({
      width: window.innerWidth,
      height: window.innerHeight,
      mixedCardLayout: keepsDetailsInAnswer(resolveCardLayout(srsStore.studySettings)),
      compactBar: readStored(LEGACY_COMPACT_BAR_KEY) === '1',
    });
    suggested.value = result.mode;
    return result;
  }

  function load() {
    saved.value = parseStudyScreen(readStored(STUDY_SCREEN_KEY)) ?? saved.value;
    cardWidth.value = parseStudyCardWidth(readStored(CARD_WIDTH_KEY));
    const storedTheme = readStored(THEME_KEY);
    if (isStudyTheme(storedTheme)) theme.value = storedTheme;
    if (!saved.value) suggest();
  }

  function save(state: StudyScreenState) {
    saved.value = state;
    writeStored(STUDY_SCREEN_KEY, JSON.stringify(state));
  }

  /** Settles the device's mode at the start of its first session, so later resizes never change it. */
  function settle(returningUser: boolean) {
    if (saved.value) return;
    const result = suggest();
    save({ mode: result.mode, noticePending: result.mode === 'compact' && returningUser });
    trackEvent('study_screen_default', { mode: result.mode, reason: result.reason, returning: returningUser });
  }

  function setMode(next: StudyScreenMode, source: 'notice' | 'settings') {
    if (saved.value?.mode === next && !saved.value.noticePending) return;
    save({ mode: next, noticePending: false });
    trackEvent('study_screen_changed', { mode: next, source });
  }

  function keepCompact() {
    save({ mode: 'compact', noticePending: false });
    trackEvent('study_screen_kept');
  }

  function setCardWidth(index: number) {
    cardWidth.value = index;
    writeStored(CARD_WIDTH_KEY, String(index));
  }

  function setTheme(id: StudyThemeId) {
    theme.value = id;
    writeStored(THEME_KEY, id);
  }

  function onStorage(e: StorageEvent) {
    if (e.key === STUDY_SCREEN_KEY || e.key === CARD_WIDTH_KEY || e.key === THEME_KEY) load();
  }

  onMounted(() => {
    load();
    window.addEventListener('storage', onStorage);
  });
  onUnmounted(() => window.removeEventListener('storage', onStorage));

  return { mode, compact, noticePending, cardWidth, theme, settle, setMode, keepCompact, setCardWidth, setTheme };
}
