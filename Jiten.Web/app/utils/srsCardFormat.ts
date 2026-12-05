import { FsrsRating } from '~/types/enums';

export type DueSeverity = 'overdue' | 'today' | 'soon' | 'later' | 'none';

export function relativeDue(due: Date | string | null | undefined, now: Date = new Date()): { text: string; severity: DueSeverity } {
  if (!due) return { text: '-', severity: 'none' };
  const d = new Date(due);
  const diffMs = d.getTime() - now.getTime();
  const diffDays = Math.floor(diffMs / 86400000);

  if (diffDays < -1) return { text: `Overdue ${Math.abs(diffDays)}d`, severity: 'overdue' };
  if (diffDays < 0) return { text: 'Overdue 1d', severity: 'overdue' };
  if (diffMs <= 0) return { text: 'Due now', severity: 'overdue' };
  if (diffDays === 0) return { text: 'Due today', severity: 'today' };
  if (diffDays === 1) return { text: 'Tomorrow', severity: 'soon' };
  if (diffDays < 7) return { text: `In ${diffDays}d`, severity: 'soon' };
  if (diffDays < 30) return { text: `In ${Math.floor(diffDays / 7)}w`, severity: 'later' };
  if (diffDays < 365) return { text: `In ${Math.floor(diffDays / 30)}mo`, severity: 'later' };
  return { text: `In ${Math.floor(diffDays / 365)}y`, severity: 'later' };
}

export function dueClass(severity: string): string {
  switch (severity) {
    case 'overdue':
      return 'text-red-600 dark:text-red-400 font-semibold';
    case 'today':
      return 'text-orange-600 dark:text-orange-400 font-semibold';
    case 'soon':
      return 'text-blue-600 dark:text-blue-400';
    case 'later':
      return 'text-surface-500 dark:text-surface-400';
    default:
      return 'text-surface-400';
  }
}

export function formatStability(days: number | null | undefined): string {
  if (days === undefined || days === null) return '-';
  if (days < 1) return `${Math.round(days * 24)}h`;
  if (days < 30) return `${days.toFixed(1)}d`;
  if (days < 365) return `${(days / 30).toFixed(1)}mo`;
  return `${(days / 365).toFixed(1)}y`;
}

export function formatDifficulty(d: number | null | undefined): string {
  if (d === undefined || d === null) return '-';
  return `${d.toFixed(1)}/10`;
}

export function formatReviewStability(days: number | null | undefined): string {
  if (days === undefined || days === null) return '-';
  if (days < 1) return `${Math.round(days * 24)}h`;
  if (days < 30) return `${Math.round(days)}d`;
  return `${(days / 30).toFixed(1)}mo`;
}

export function formatReviewDuration(ms: number): string {
  return `${(ms / 1000).toFixed(1)}s`;
}

const RATING_LABELS: Record<FsrsRating, string> = {
  [FsrsRating.Again]: 'Again',
  [FsrsRating.Hard]: 'Hard',
  [FsrsRating.Good]: 'Good',
  [FsrsRating.Easy]: 'Easy',
};

const RATING_CLASSES: Record<FsrsRating, string> = {
  [FsrsRating.Again]: 'bg-red-100 text-red-700 dark:bg-red-900/30 dark:text-red-400',
  [FsrsRating.Hard]: 'bg-orange-100 text-orange-700 dark:bg-orange-900/30 dark:text-orange-400',
  [FsrsRating.Good]: 'bg-green-100 text-green-700 dark:bg-green-900/30 dark:text-green-400',
  [FsrsRating.Easy]: 'bg-blue-100 text-blue-700 dark:bg-blue-900/30 dark:text-blue-400',
};

export function reviewRatingLabel(rating: FsrsRating): string {
  return RATING_LABELS[rating] ?? '';
}

export function reviewRatingClass(rating: FsrsRating): string {
  return RATING_CLASSES[rating] ?? '';
}
