import { FsrsState, SortOrder } from '~/types';
import type { KanjiCardFilter, KanjiCardListItemDto, KanjiCardListQuery, KanjiCardSortField, KanjiCardStatsResponseDto } from '~/types';
import { type CardChip, type CardChipCounts, cardIsDue } from '~/utils/srsCardChips';

const ACTIVE_STATES = [FsrsState.Learning, FsrsState.Review, FsrsState.Relearning];

/** The list endpoint filters due dates by calendar day, so the due chip also includes cards due later today. */
export function kanjiChipFilter(chip: CardChip, options: { leechThreshold: number; today: string }): KanjiCardFilter {
  if (chip === 'all') return {};
  if (chip === 'due') return { stateFilter: ACTIVE_STATES, dateType: 'due', dateTo: options.today };
  if (chip === 'leech') return { stateFilter: [...ACTIVE_STATES, FsrsState.Suspended], minLapses: Math.max(1, options.leechThreshold) };
  return { stateFilter: [chip] };
}

/** Matches the due chip filter: a card due later today counts as due. */
export function kanjiCardIsDue(card: Pick<KanjiCardListItemDto, 'state' | 'due'>, now: Date = new Date()): boolean {
  const endOfToday = new Date(now);
  endOfToday.setHours(23, 59, 59, 999);
  return cardIsDue(card, endOfToday);
}

export function kanjiChipCounts({ stateCounts, dueCount, leeches }: Pick<KanjiCardStatsResponseDto, 'stateCounts' | 'dueCount' | 'leeches'>): CardChipCounts {
  return {
    all: stateCounts.total - (stateCounts.new ?? 0),
    due: dueCount,
    leech: leeches.active + leeches.suspended,
    [FsrsState.Learning]: stateCounts.learning,
    [FsrsState.Review]: stateCounts.young + stateCounts.mature,
    [FsrsState.Relearning]: stateCounts.relearning,
    [FsrsState.Mastered]: stateCounts.mastered,
    [FsrsState.Suspended]: stateCounts.suspended,
    [FsrsState.Blacklisted]: stateCounts.blacklisted,
  };
}

export const KANJI_SORT_OPTIONS: { label: string; value: KanjiCardSortField }[] = [
  { label: 'Due', value: 'due' },
  { label: 'Kanji', value: 'character' },
  { label: 'State', value: 'state' },
  { label: 'Lapses', value: 'lapses' },
  { label: 'Stability', value: 'stability' },
  { label: 'Difficulty', value: 'difficulty' },
  { label: 'Created', value: 'created' },
  { label: 'Last Review', value: 'lastReview' },
];

export function kanjiCardListQuery(args: {
  chip: CardChip;
  leechThreshold: number;
  today: string;
  search: string;
  sortBy: KanjiCardSortField;
  sortAsc: boolean;
  page: number;
  pageSize: number;
}): KanjiCardListQuery {
  const search = args.search.trim();
  return {
    ...kanjiChipFilter(args.chip, { leechThreshold: args.leechThreshold, today: args.today }),
    sortBy: args.sortBy,
    sortOrder: args.sortAsc ? SortOrder.Ascending : SortOrder.Descending,
    search: search || undefined,
    offset: (args.page - 1) * args.pageSize,
    limit: args.pageSize,
  };
}
