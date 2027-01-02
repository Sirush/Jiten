import { describe, expect, it } from 'vitest';
import { jpdbCardKey, jpdbWordStateCards } from '~/utils/jpdbWordStates';
import type { JpdbStudiedCard } from '~/composables/useJpdbApi';

const cards: JpdbStudiedCard[] = [
  { wordId: 1, spelling: '猫', state: 'known' },
  { wordId: 2, spelling: '鳥', state: 'never-forget' },
  { wordId: 3, spelling: '犬', state: 'blacklisted' },
  { wordId: 4, spelling: '魚', state: 'suspended' },
];

describe('jpdbWordStateCards', () => {
  it('sends known and never-forget words as known', () => {
    expect(jpdbWordStateCards(cards, true, new Set()).map((c) => c.state)).toEqual(['known', 'known', 'blacklisted', 'suspended']);
  });

  it('drops only plain known words when they are excluded', () => {
    expect(jpdbWordStateCards(cards, false, new Set()).map((c) => c.wordId)).toEqual([2, 3, 4]);
  });

  it('applies every state but plain known to cards with imported reviews', () => {
    const reviewed = new Set(cards.map((c) => jpdbCardKey(c.wordId, c.spelling)));
    expect(jpdbWordStateCards(cards, true, reviewed).map((c) => c.applyToExisting)).toEqual([false, true, true, true]);
  });

  it('leaves cards outside the reviews file alone', () => {
    const reviewed = new Set([jpdbCardKey(2, 'とり')]);
    expect(jpdbWordStateCards(cards, true, reviewed).some((c) => c.applyToExisting)).toBe(false);
  });
});
