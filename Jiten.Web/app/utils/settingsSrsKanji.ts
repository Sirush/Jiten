import type { KanjiCardLayoutSettings } from '~/types';
import { DEFAULT_KANJI_CARD_LAYOUT } from '~/utils/defaultStudySettings';

export interface KanjiLayoutOption {
  key: keyof KanjiCardLayoutSettings;
  label: string;
  description: string;
}

export const KANJI_LAYOUT_OPTIONS: readonly KanjiLayoutOption[] = [
  { key: 'showReadings', label: 'Readings', description: 'Show on and kun readings on the back.' },
  { key: 'showComponents', label: 'Components', description: "Show the kanji's component parts and which ones you know." },
  { key: 'showKnownWords', label: 'Known words', description: 'Show known words using this kanji, grouped by reading, or an example word when none is known.' },
  { key: 'showStrokeOrder', label: 'Stroke order', description: 'Show the stroke-order diagram on the back.' },
  { key: 'showBadges', label: 'Badges', description: 'Show grade, JLPT level, and similar badges on the back.' },
];

export function resolveKanjiLayout(stored: Partial<KanjiCardLayoutSettings> | null | undefined): KanjiCardLayoutSettings {
  return { ...DEFAULT_KANJI_CARD_LAYOUT, ...stored };
}

export function withKanjiLayoutFlag(
  stored: Partial<KanjiCardLayoutSettings> | null | undefined,
  key: keyof KanjiCardLayoutSettings,
  value: boolean
): KanjiCardLayoutSettings {
  return { ...resolveKanjiLayout(stored), [key]: value };
}
