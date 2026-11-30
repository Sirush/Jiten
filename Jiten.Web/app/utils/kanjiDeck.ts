import {
  KanjiDeckOrder,
  KanjiDeckSource,
  StudyDeckType,
  type DeckKanjiItemDto,
  type DeckKanjiPageDto,
  type DeckKanjiQuery,
  type KanjiDeckStatus,
  type StudyDeckDto,
  type StudySessionMode,
} from '~/types';
import { formatNumber } from '~/utils/formatNumber';
import type { KanjiScale } from '~/data/kanjiGroupings';
import { SRS_TIER_CLASSES, SRS_TIER_LABELS } from '~/utils/kanjiSrsControl';
import { practiceGroupOptions, practiceSourceOptions } from '~/utils/kanjiWriting/sources';

const SOURCE_SCALE: Partial<Record<KanjiDeckSource, KanjiScale>> = {
  [KanjiDeckSource.Jlpt]: 'jlpt',
  [KanjiDeckSource.Grade]: 'grade',
  [KanjiDeckSource.Kanken]: 'kanken',
  [KanjiDeckSource.WaniKani]: 'wanikani',
  [KanjiDeckSource.Rtk]: 'rtk',
  [KanjiDeckSource.Klc]: 'klc',
  [KanjiDeckSource.Tmw]: 'tmw',
};

/** The practice page's scale for a ranged source; null for sources without a range. */
function kanjiDeckSourceScale(source: KanjiDeckSource): KanjiScale | null {
  return SOURCE_SCALE[source] ?? null;
}

export function isRangedKanjiSource(source: KanjiDeckSource): boolean {
  return kanjiDeckSourceScale(source) !== null;
}

/** Sources with their own course sequence, so Curriculum order applies; school grade has none. */
export function hasKanjiCurriculum(source: KanjiDeckSource): boolean {
  return isRangedKanjiSource(source) && source !== KanjiDeckSource.Grade;
}

/** Values as the server stores them: JLPT 5 to 1 (N5 first), school grade 1 to 6, every other scale its group's 1-based position. */
export function kanjiDeckRangeOptions(source: KanjiDeckSource): { label: string; value: number }[] {
  const scale = kanjiDeckSourceScale(source);
  if (!scale) return [];
  return practiceGroupOptions(scale).map((option, index) => ({
    label: option.label,
    value: scale === 'jlpt' ? Number(option.value.slice(1)) : scale === 'grade' ? Number(option.value) : index + 1,
  }));
}

/** "N5" for a single group, "N5 to N3" for a span; a `to` that does not come after `from` reads as `from` alone, as the server does. */
export function kanjiDeckRangeLabel(source: KanjiDeckSource, from: number | null | undefined, to: number | null | undefined): string | null {
  const options = kanjiDeckRangeOptions(source);
  const start = options.findIndex((o) => o.value === from);
  if (start < 0) return null;
  const end = options.findIndex((o) => o.value === to);
  if (end <= start) return options[start]!.label;
  return `${options[start]!.label} to ${options[end]!.label}`;
}

const SCALE_LABELS = new Map(practiceSourceOptions.map((o) => [o.value, o.label]));

const OTHER_SOURCE_LABELS: Partial<Record<KanjiDeckSource, string>> = {
  [KanjiDeckSource.All]: 'All kanji',
  [KanjiDeckSource.Jouyou]: 'Jouyou',
  [KanjiDeckSource.Media]: 'Media',
  [KanjiDeckSource.List]: SCALE_LABELS.get('custom') ?? 'Custom list',
};

export const KANJI_DECK_SOURCES: readonly KanjiDeckSource[] = [
  KanjiDeckSource.Jlpt,
  KanjiDeckSource.Grade,
  KanjiDeckSource.Jouyou,
  KanjiDeckSource.Kanken,
  KanjiDeckSource.WaniKani,
  KanjiDeckSource.Rtk,
  KanjiDeckSource.Klc,
  KanjiDeckSource.Tmw,
  KanjiDeckSource.Media,
  KanjiDeckSource.List,
  KanjiDeckSource.All,
];

export function kanjiDeckSourceLabel(source: KanjiDeckSource): string {
  const scale = kanjiDeckSourceScale(source);
  return (scale && SCALE_LABELS.get(scale)) || OTHER_SOURCE_LABELS[source] || '';
}

export const KANJI_DECK_ORDER_LABELS: Record<KanjiDeckOrder, string> = {
  [KanjiDeckOrder.ComponentOrder]: 'Components first',
  [KanjiDeckOrder.Grade]: 'School grade',
  [KanjiDeckOrder.FrequencyRank]: 'Most common first',
  [KanjiDeckOrder.Jlpt]: 'JLPT level',
  [KanjiDeckOrder.ListOrder]: 'List order',
  [KanjiDeckOrder.Occurrences]: 'Most used in the media first',
  [KanjiDeckOrder.Curriculum]: 'Course order',
  [KanjiDeckOrder.StrokeCount]: 'Fewest strokes first',
};

/** Orders the server accepts for a source; the others answer 400. */
export function kanjiDeckOrders(source: KanjiDeckSource): KanjiDeckOrder[] {
  const orders: KanjiDeckOrder[] = [];
  if (source === KanjiDeckSource.List) orders.push(KanjiDeckOrder.ListOrder);
  if (source === KanjiDeckSource.Media) orders.push(KanjiDeckOrder.Occurrences);
  if (hasKanjiCurriculum(source)) orders.push(KanjiDeckOrder.Curriculum);
  orders.push(KanjiDeckOrder.ComponentOrder, KanjiDeckOrder.StrokeCount, KanjiDeckOrder.FrequencyRank, KanjiDeckOrder.Grade, KanjiDeckOrder.Jlpt);
  return orders;
}

/** What the server picks when a deck is created without an order, or its source changes. */
export function defaultKanjiDeckOrder(source: KanjiDeckSource): KanjiDeckOrder {
  return source === KanjiDeckSource.List ? KanjiDeckOrder.ListOrder : KanjiDeckOrder.ComponentOrder;
}

/** "JLPT N5 to N3"; school grade labels already name their scale ("Grade 1 to Grade 3"). */
export function kanjiDeckRangeText(source: KanjiDeckSource, from: number | null | undefined, to: number | null | undefined): string | null {
  const label = kanjiDeckRangeLabel(source, from, to);
  if (!label) return null;
  return source === KanjiDeckSource.Grade ? label : `${kanjiDeckSourceLabel(source)} ${label}`;
}

export function kanjiDeckTypeLabel(deck: StudyDeckDto): string {
  const source = deck.kanjiSource;
  if (source === undefined) return 'Kanji deck';
  if (isRangedKanjiSource(source)) {
    const range = kanjiDeckRangeLabel(source, deck.kanjiRangeFrom, deck.kanjiRangeTo);
    return range ? `${kanjiDeckSourceLabel(source)}: ${range}` : kanjiDeckSourceLabel(source);
  }
  if (source === KanjiDeckSource.Media) return 'Media';
  if (source === KanjiDeckSource.All) return deck.kanjiIncludeRare ? 'All kanji, with rare' : 'All kanji';
  if (source === KanjiDeckSource.Jouyou) return 'Jouyou kanji';
  return kanjiDeckSourceLabel(source);
}

export function deckFeedsMode(deck: Pick<StudyDeckDto, 'deckType'>, mode: StudySessionMode): boolean {
  return mode !== (deck.deckType === StudyDeckType.KanjiDynamic ? 'Words' : 'Kanji');
}

export function withoutDeckKanji(page: DeckKanjiPageDto, removed: ReadonlySet<string>): DeckKanjiPageDto {
  const kept = page.kanji.filter((item) => !removed.has(item.character));
  const dropped = page.kanji.length - kept.length;
  return { ...page, kanji: kept, total: Math.max(0, page.total - dropped), deckTotal: Math.max(0, page.deckTotal - dropped) };
}

const STATUS_LABELS: Record<KanjiDeckStatus, string> = { new: 'New', ...SRS_TIER_LABELS };
const STATUS_CLASSES: Record<KanjiDeckStatus, string> = { new: 'text-surface-500 dark:text-surface-400', ...SRS_TIER_CLASSES };

export const KANJI_DECK_STATUS_OPTIONS: readonly { label: string; value: KanjiDeckStatus }[] = (
  ['new', 'learning', 'young', 'mature', 'mastered', 'suspended', 'blacklisted'] as const
).map((value) => ({ label: STATUS_LABELS[value], value }));

export function kanjiDeckStatusLabel(status: KanjiDeckStatus): string {
  return STATUS_LABELS[status] ?? STATUS_LABELS.new;
}

export function kanjiDeckStatusClass(status: KanjiDeckStatus): string {
  return STATUS_CLASSES[status] ?? STATUS_CLASSES.new;
}

export const KANJI_DECK_JLPT_OPTIONS: readonly { label: string; value: string }[] = [5, 4, 3, 2, 1].map((level) => ({
  label: `N${level}`,
  value: String(level),
}));

/** The `status` query for the chosen statuses; undefined when none narrows the list. */
export function kanjiDeckStatusQuery(statuses: readonly string[]): string | undefined {
  const known = KANJI_DECK_STATUS_OPTIONS.filter((o) => statuses.includes(o.value)).map((o) => o.value);
  return known.length > 0 ? known.join(',') : undefined;
}

export type KanjiJouyouFilter = '' | NonNullable<DeckKanjiQuery['jouyou']>;

export const KANJI_DECK_JOUYOU_OPTIONS: readonly { label: string; value: KanjiJouyouFilter }[] = [
  { label: 'Show', value: '' },
  { label: 'Only', value: 'only' },
  { label: 'Hide', value: 'exclude' },
];

export function parseKanjiJouyouFilter(value: unknown): KanjiJouyouFilter {
  return value === 'only' || value === 'exclude' ? value : '';
}

export function kanjiDeckJlptQuery(levels: readonly string[]): string | undefined {
  const known = KANJI_DECK_JLPT_OPTIONS.filter((o) => levels.includes(o.value)).map((o) => o.value);
  return known.length > 0 ? known.join(',') : undefined;
}

/** Sorts the list endpoint accepts; occurrences exist for media decks only. */
export function kanjiDeckSortOptions(source: KanjiDeckSource | undefined): { label: string; value: string }[] {
  return [
    { label: 'Deck Order', value: 'deck' },
    ...(source === KanjiDeckSource.Media ? [{ label: 'Occurrences', value: 'occurrences' }] : []),
    { label: 'Frequency', value: 'frequency' },
    { label: 'JLPT Level', value: 'jlpt' },
    { label: 'School Grade', value: 'grade' },
    { label: 'Kanken Level', value: 'kanken' },
  ];
}

/** "x2,340 | Rank #109", either part alone, or null when the kanji has neither. */
export function kanjiDeckRowMeta(item: Pick<DeckKanjiItemDto, 'occurrences' | 'frequencyRank'>): string | null {
  const parts = [
    item.occurrences != null ? `x${formatNumber(item.occurrences)}` : null,
    item.frequencyRank ? `Rank #${formatNumber(item.frequencyRank)}` : null,
  ].filter((part) => part !== null);
  return parts.length > 0 ? parts.join(' | ') : null;
}

export function clampKanjiPageSize(value: unknown, fallback = 200): number {
  const n = Number(value);
  return Number.isFinite(n) && n >= 1 ? Math.min(1000, Math.floor(n)) : fallback;
}
