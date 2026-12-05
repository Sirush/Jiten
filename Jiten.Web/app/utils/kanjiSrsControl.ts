import { FsrsState, type CardStateDto, type KanjiListDeckMembershipDto } from '~/types';
import { MATURE_STABILITY_DAYS } from '~/utils/leech';
import type { CardDeckMenuDeck } from '~/utils/srsCardActions';

export type SrsTier = 'learning' | 'young' | 'mature' | 'mastered' | 'suspended' | 'blacklisted';

const DAY_MS = 24 * 60 * 60 * 1000;

export const SRS_TIER_LABELS: Record<SrsTier, string> = {
  learning: 'Learning',
  young: 'Young',
  mature: 'Mature',
  mastered: 'Mastered',
  suspended: 'Suspended',
  blacklisted: 'Blacklisted',
};

export const SRS_TIER_CLASSES: Record<SrsTier, string> = {
  learning: 'text-blue-500 dark:text-blue-300',
  young: 'text-yellow-600 dark:text-yellow-300',
  mature: 'text-green-600 dark:text-green-300',
  mastered: 'text-green-600 dark:text-green-300',
  suspended: 'text-gray-600 dark:text-gray-300',
  blacklisted: 'text-gray-600 dark:text-gray-300',
};

/** Mature is measured on the scheduled interval (due minus last review), as the server does. */
export function kanjiSrsTier(card: CardStateDto | null | undefined): SrsTier | null {
  if (!card) return null;
  switch (card.state) {
    case FsrsState.Mastered:
      return 'mastered';
    case FsrsState.Blacklisted:
      return 'blacklisted';
    case FsrsState.Suspended:
      return 'suspended';
    case FsrsState.Review: {
      if (!card.lastReview) return 'learning';
      const intervalDays = (new Date(card.due).getTime() - new Date(card.lastReview).getTime()) / DAY_MS;
      return intervalDays >= MATURE_STABILITY_DAYS ? 'mature' : 'young';
    }
    default:
      return 'learning';
  }
}

export function splitKanjiListDecks(decks: KanjiListDeckMembershipDto[]): { containing: CardDeckMenuDeck[]; available: CardDeckMenuDeck[] } {
  const entry = (d: KanjiListDeckMembershipDto) => ({ id: d.userStudyDeckId, name: d.name });
  return {
    containing: decks.filter((d) => d.contains).map(entry),
    available: decks.filter((d) => !d.contains).map(entry),
  };
}
