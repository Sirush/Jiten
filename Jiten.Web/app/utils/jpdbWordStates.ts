import type { JpdbStudiedCard } from '~/composables/useJpdbApi';

export interface JpdbWordStateCard {
  wordId: number;
  spelling: string;
  state: 'known' | 'blacklisted' | 'suspended';
  applyToExisting: boolean;
}

export function jpdbCardKey(wordId: number, spelling: string) {
  return `${wordId}:${spelling}`;
}

/** JPDB keeps scheduling "known" words, so they never replace the schedule built from imported reviews; the other states do. */
export function jpdbWordStateCards(cards: JpdbStudiedCard[], includeKnown: boolean, reviewedKeys: Set<string>): JpdbWordStateCard[] {
  return cards
    .filter((c) => includeKnown || c.state !== 'known')
    .map((c) => ({
      wordId: c.wordId,
      spelling: c.spelling,
      state: c.state === 'never-forget' ? 'known' : c.state,
      applyToExisting: c.state !== 'known' && reviewedKeys.has(jpdbCardKey(c.wordId, c.spelling)),
    }));
}
