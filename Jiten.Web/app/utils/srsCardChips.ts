import { FsrsState } from '~/types/enums';
import { cardIsLeech } from '~/utils/leech';

export type CardChip = 'all' | 'due' | 'leech' | FsrsState;

/** A missing or null count shows the chip without a number. */
export type CardChipCounts = Partial<Record<CardChip, number | null>>;

export const CARD_STATE_CHIPS: { key: CardChip; label: string; color: string }[] = [
  { key: 'all', label: 'All', color: '' },
  { key: 'due', label: 'Due', color: 'text-red-600 dark:text-red-400' },
  { key: 'leech', label: 'Leeches', color: 'text-amber-600 dark:text-amber-400' },
  { key: FsrsState.Learning, label: 'Learning', color: 'text-yellow-600 dark:text-yellow-400' },
  { key: FsrsState.Review, label: 'Review', color: 'text-green-600 dark:text-green-400' },
  { key: FsrsState.Relearning, label: 'Relearning', color: 'text-orange-600 dark:text-orange-400' },
  { key: FsrsState.Mastered, label: 'Mastered', color: 'text-emerald-600 dark:text-emerald-400' },
  { key: FsrsState.Suspended, label: 'Suspended', color: 'text-gray-500 dark:text-gray-400' },
  { key: FsrsState.Blacklisted, label: 'Blacklisted', color: 'text-gray-500 dark:text-gray-400' },
];

export function cardChipsWithCounts(counts: CardChipCounts | null, format: (count: number) => string, options: { showLeech: boolean }) {
  return CARD_STATE_CHIPS.filter((chip) => chip.key !== 'leech' || options.showLeech).map((chip) => {
    const count = counts?.[chip.key] ?? 0;
    return { ...chip, count: count > 0 ? format(count) : null };
  });
}

const DUE_STATES = [FsrsState.Learning, FsrsState.Review, FsrsState.Relearning];

export function cardIsDue(card: { state: FsrsState; due: string | Date | null }, cutoff: Date = new Date()): boolean {
  return DUE_STATES.includes(card.state) && card.due != null && new Date(card.due) <= cutoff;
}

/** A mastered, blacklisted or suspended card keeps its last due date, which no longer schedules anything. */
export function scheduledDue<D extends string | Date>(card: { state: FsrsState; due: D | null | undefined }): D | null {
  return DUE_STATES.includes(card.state) ? (card.due ?? null) : null;
}

type ChipCard = { state: FsrsState; lapses?: number; stability?: number | null };

export function cardChips(card: ChipCard, isDue: boolean, leechThreshold: number): CardChip[] {
  const chips: CardChip[] = ['all', card.state];
  if (isDue) chips.push('due');
  if (cardIsLeech(card, leechThreshold)) chips.push('leech');
  return chips;
}

export function countCardChips<T extends ChipCard>(cards: readonly T[], isDue: (card: T) => boolean, leechThreshold: number): CardChipCounts {
  const counts: CardChipCounts = Object.fromEntries(CARD_STATE_CHIPS.map((chip) => [chip.key, 0]));
  for (const card of cards) {
    for (const chip of cardChips(card, isDue(card), leechThreshold)) counts[chip] = (counts[chip] ?? 0) + 1;
  }
  return counts;
}

/** Moves one card between chips; a chip without a count stays without one. */
export function moveChipCounts(counts: CardChipCounts, from: readonly CardChip[], to: readonly CardChip[]): CardChipCounts {
  const next = { ...counts };
  const shift = (chip: CardChip, delta: number) => {
    const count = next[chip];
    if (typeof count === 'number') next[chip] = Math.max(0, count + delta);
  };
  for (const chip of from) if (!to.includes(chip)) shift(chip, -1);
  for (const chip of to) if (!from.includes(chip)) shift(chip, 1);
  return next;
}
