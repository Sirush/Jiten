export type StudyScreenMode = 'standard' | 'compact';
export type StudyScreenReason = 'phone' | 'short_window' | 'compact_bar' | 'default';

export const STUDY_SCREEN_KEY = 'srs-study-screen';
/** Stored '1' by the option compact mode replaced; read once so those devices start in compact. */
export const LEGACY_COMPACT_BAR_KEY = 'srs-compact-bar';

const PHONE_MAX_WIDTH = 768;
const SHORT_WINDOW_HEIGHT = 800;

export interface StudyScreenState {
  mode: StudyScreenMode;
  /** The switch to compact is still waiting for the user's answer. */
  noticePending: boolean;
}

export interface StudyScreenContext {
  width: number;
  height: number;
  /** The card layout puts details between the parts of the answer, so short windows gain no side column. */
  mixedCardLayout: boolean;
  compactBar: boolean;
}

export function defaultStudyScreen(ctx: StudyScreenContext): { mode: StudyScreenMode; reason: StudyScreenReason } {
  if (ctx.width < PHONE_MAX_WIDTH) return { mode: 'compact', reason: 'phone' };
  if (ctx.compactBar) return { mode: 'compact', reason: 'compact_bar' };
  if (ctx.height < SHORT_WINDOW_HEIGHT && !ctx.mixedCardLayout) return { mode: 'compact', reason: 'short_window' };
  return { mode: 'standard', reason: 'default' };
}

export function parseStudyScreen(raw: string | null): StudyScreenState | null {
  if (!raw) return null;
  try {
    const value = JSON.parse(raw) as Partial<StudyScreenState> | null;
    if (value?.mode !== 'standard' && value?.mode !== 'compact') return null;
    return { mode: value.mode, noticePending: value.mode === 'compact' && value.noticePending === true };
  } catch {
    return null;
  }
}

export const STUDY_CARD_WIDTHS = ['S', 'M', 'L'] as const;

const CARD_WIDTH_CLASSES: Record<StudyScreenMode, readonly [string, string, string]> = {
  standard: ['max-w-xl', 'max-w-3xl', 'max-w-5xl'],
  compact: ['md:max-w-[51rem]', 'md:max-w-[58rem]', 'md:max-w-5xl'],
};

export function studyCardWidthClass(mode: StudyScreenMode, index: number): string {
  return CARD_WIDTH_CLASSES[mode][index] ?? CARD_WIDTH_CLASSES[mode][0];
}

export function parseStudyCardWidth(raw: string | null): number {
  const index = Number(raw);
  return Number.isInteger(index) && index >= 0 && index < STUDY_CARD_WIDTHS.length ? index : 0;
}

export const STUDY_THEMES = [
  { id: 'rainbow', label: 'Colour', icon: 'material-symbols:palette-outline' },
  { id: 'mono', label: 'Monochrome', icon: 'material-symbols:contrast' },
] as const;
export type StudyThemeId = (typeof STUDY_THEMES)[number]['id'];

export function isStudyTheme(id: string | null): id is StudyThemeId {
  return STUDY_THEMES.some((theme) => theme.id === id);
}

export function studyCardFrameClass(compact: boolean): string {
  return compact
    ? 'border-b border-surface-200 px-4 pt-2.5 pb-3.5 dark:border-surface-700 md:rounded-xl md:border md:px-5 md:pt-3 md:pb-4'
    : 'rounded-2xl border border-surface-200 p-6 shadow-lg dark:border-surface-700 dark:shadow-none md:p-8';
}

/** On phones every box between the page and the compact card stretches, so the card reaches the bottom bar. */
export const COMPACT_FILL_CLASS = 'max-md:flex max-md:flex-1 max-md:flex-col';

/** The unrevealed card fills half the screen unless that would push it under the bottom bar. */
export function studyFrontClass(compact: boolean): string {
  return compact
    ? 'max-md:flex-1 md:min-h-[min(50vh,calc(100dvh-var(--study-bar-height,0px)-14rem))]'
    : 'min-h-[min(50vh,calc(100dvh-var(--study-bar-height,0px)-14rem))]';
}

/** Font size of a compact headword on phones: long words shrink until they fit beside the audio buttons. */
export function compactHeadwordSize(length: number, maxPx: number, audioButtons: number): string {
  const reserved = 64 + audioButtons * 44;
  return `clamp(24px, calc((100vw - ${reserved}px) / ${Math.max(1, length)}), ${maxPx}px)`;
}
