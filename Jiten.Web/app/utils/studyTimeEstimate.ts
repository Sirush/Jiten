import { formatNumber } from '~/utils/formatNumber';
import { pluralise } from '~/utils/pluralise';

const DAYS_PER_YEAR = 365.25;
const DAYS_PER_MONTH = DAYS_PER_YEAR / 12;
const MAX_DAYS_SHOWN = 60;
const MAX_MONTHS_SHOWN = 24;

/** How long the words last at the daily new card limit; null when there is nothing to learn or no new cards are allowed. */
export function studyTimeEstimate(words: number, newCardsPerDay: number): string | null {
  if (words <= 0 || newCardsPerDay <= 0) return null;

  const days = Math.ceil(words / newCardsPerDay);
  if (days <= MAX_DAYS_SHOWN) return `${days} ${pluralise(days, 'day')}`;

  const months = Math.round(days / DAYS_PER_MONTH);
  if (months < MAX_MONTHS_SHOWN) return `${months} months`;

  const years = Math.round((days / DAYS_PER_YEAR) * 2) / 2;
  return `${formatNumber(years)} years`;
}
