import { describe, expect, it } from 'vitest';
import { leechChips } from '../app/utils/srsKanjiStats';

describe('leechChips', () => {
  it('links word leeches to the vocabulary page', () => {
    const [chip] = leechChips([{ wordId: 12, readingIndex: 1, wordText: '食べる', lapses: 9, state: 6 }]);
    expect(chip).toEqual({ key: '12-1', to: '/vocabulary/12/1', text: '食べる', lapses: 9, state: 6 });
  });

  it('links kanji leeches to the kanji page', () => {
    const [chip] = leechChips([{ character: '憂', lapses: 7, state: 1 }]);
    expect(chip?.to).toBe(`/kanji/${encodeURIComponent('憂')}`);
    expect(chip?.text).toBe('憂');
    expect(chip?.key).toBe('k-憂');
  });

  it('returns nothing without leeches', () => {
    expect(leechChips(null)).toEqual([]);
    expect(leechChips([])).toEqual([]);
  });
});
