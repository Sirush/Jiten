import { CardArchiveReason, type FsrsState } from '~/types/enums';
import { pluralise } from '~/utils/pluralise';

export function archiveReasonText(reason: CardArchiveReason, noun: 'card' | 'kanji', covering?: string | null): string {
  switch (reason) {
    case CardArchiveReason.KanaRedundancy:
    case CardArchiveReason.FormPrune:
    case CardArchiveReason.RedundancyResolve:
      return covering ? `Replaced by ${covering}` : 'Replaced by another spelling';
    case CardArchiveReason.Forget:
      return `You clicked forget on this ${noun}`;
    case CardArchiveReason.BulkForget:
      return 'Forgotten in a bulk action';
    case CardArchiveReason.MassAction:
      return 'Deleted by a mass action';
    case CardArchiveReason.WordReplacementMerge:
      return 'Merged into another dictionary entry';
    case CardArchiveReason.ImportUndo:
      return 'Removed when you undid an import';
    default:
      return 'Removed';
  }
}

export function archiveMeta(reasonText: string, archivedOn: string, reviewCount: number, formatCount: (n: number) => string): string {
  return [reasonText, archivedOn, `${formatCount(reviewCount)} ${pluralise(reviewCount, 'review')}`].join(' · ');
}

export interface ArchivedCardRow {
  archivedAt: string;
  reason: CardArchiveReason;
  state: FsrsState;
  reviewCount: number;
  historyTruncated: boolean;
}

/** Rows to act on, or every archived card the current filter matches (including other pages). */
export type ArchiveTarget<T> = { rows: T[] } | { everything: true };

export interface ArchiveRestoreResult {
  restored: number;
  remaining: number;
  results: { error: string | null }[];
}

export interface ArchivedCardsAdapter<T extends ArchivedCardRow> {
  keyOf: (row: T) => string;
  /** Plain text naming the row in toasts, headers and labels. */
  labelOf: (row: T) => string;
  reasonText: (row: T) => string;
  load: (page: { offset: number; limit: number }) => Promise<{ data: T[]; totalItems: number }>;
  restore: (target: ArchiveTarget<T>) => Promise<ArchiveRestoreResult>;
  forget: (target: ArchiveTarget<T>) => Promise<{ removed: number }>;
}

export interface ArchiveNoun {
  one: string;
  many: string;
  titleOne: string;
  titleMany: string;
}

export const ARCHIVE_NOUNS = {
  card: { one: 'card', many: 'cards', titleOne: 'Card', titleMany: 'Cards' },
  kanji: { one: 'kanji', many: 'kanji', titleOne: 'Kanji', titleMany: 'Kanji' },
} as const satisfies Record<string, ArchiveNoun>;
