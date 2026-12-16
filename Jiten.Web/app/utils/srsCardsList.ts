import { CardType, type FsrsState } from '~/types';
import type { AddToListTarget } from '~/composables/useAddToListTargets';
import type { BulkCardAction, BulkCardInfo, BulkKanjiInfo } from '~/utils/srsBulkActions';
import type { CardMenuAction } from '~/utils/srsCardActions';
import type { CardChip, CardChipCounts } from '~/utils/srsCardChips';

export interface CardListRow {
  state: FsrsState;
  stability?: number | null;
  difficulty?: number | null;
  due: string | Date | null;
  lastReview?: string | Date | null;
  lapses: number;
  createdAt: string | Date;
}

export type CardRowAction = Exclude<CardMenuAction, 'add-to-list' | 'forget'>;

export interface CardListQuery {
  chip: CardChip;
  search: string;
  sortBy: string;
  sortAsc: boolean;
  page: number;
  pageSize: number;
  leechThreshold: number;
}

export interface CardListPage<T> {
  data: T[];
  totalItems: number;
}

/** Every card is held on the client, so a selection can span pages and bulk edits apply before the server answers. */
export interface CardListLocalRows<T> {
  all: () => T[];
  matching: () => T[];
  applyBulk: (action: BulkCardAction, cards: T[]) => () => void;
}

export interface CardListAdapter<T extends CardListRow> {
  cardType: CardType;
  sortOptions: { label: string; value: string }[];
  removedLocation: string;
  keyOf: (card: T) => string;
  label: (card: T) => string;
  isDue: (card: T) => boolean;
  load: (query: CardListQuery, options: { fresh: boolean }) => Promise<CardListPage<T>>;
  count: (leechThreshold: number) => Promise<CardChipCounts>;
  setState: (card: T, action: CardRowAction) => Promise<unknown>;
  forget: (card: T) => Promise<unknown>;
  describe: (card: T) => BulkCardInfo | BulkKanjiInfo;
  addToListTarget: (cards: T[]) => AddToListTarget;
  openHistory: (card: T) => void;
  local?: CardListLocalRows<T>;
}

interface CardListView {
  searchPlaceholder: string;
  searchLabel?: string;
  searchMaxlength?: number;
  skeletonLabel: { width: string; height: string };
  loadFailed: string;
  row: { grid: string; due: string; leech: string; state: string; chevron: string };
}

export const CARD_LIST_VIEWS: Readonly<Record<CardType, CardListView>> = {
  [CardType.Word]: {
    searchPlaceholder: 'Search cards...',
    skeletonLabel: { width: '5rem', height: '1.5rem' },
    loadFailed: 'Could not load cards',
    row: {
      grid: 'gap-x-2',
      due: 'row-start-2 col-start-3 sm:order-4 sm:shrink-0',
      leech: 'row-start-1 col-start-2 sm:order-5',
      state: 'row-start-1 col-start-3 sm:order-5',
      chevron: 'sm:order-6',
    },
  },
  [CardType.Kanji]: {
    searchPlaceholder: 'Search by kanji, meaning or reading',
    searchLabel: 'Search kanji cards',
    searchMaxlength: 100,
    skeletonLabel: { width: '2rem', height: '1.75rem' },
    loadFailed: 'Could not load kanji cards',
    row: {
      grid: 'gap-x-3',
      due: 'col-start-2 row-start-2 sm:shrink-0',
      leech: 'col-start-3 row-start-2',
      state: 'col-start-3 row-start-1',
      chevron: '',
    },
  },
};
