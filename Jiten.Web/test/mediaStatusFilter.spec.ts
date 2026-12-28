import { describe, expect, it } from 'vitest';
import { isNotCompletedFilter, NOT_COMPLETED_TOKENS, normaliseStatusTokens, parseStatusFilter, serialiseStatusFilter, statusFilterHasFav } from '../app/utils/mediaStatusFilter';

describe('media status filter tokens', () => {
  it('reads an empty or absent value as no status filter', () => {
    expect(parseStatusFilter('')).toEqual([]);
    expect(parseStatusFilter(null)).toEqual([]);
    expect(parseStatusFilter(undefined)).toEqual([]);
  });

  it('reads an old single-value URL as a one-element list', () => {
    expect(parseStatusFilter('completed')).toEqual(['completed']);
    expect(parseStatusFilter('ignore')).toEqual(['ignore']);
  });

  it('reads a comma list in canonical order whatever order it arrives in', () => {
    expect(parseStatusFilter('nostatus,planning')).toEqual(['planning', 'nostatus']);
    expect(parseStatusFilter(' Planning , NOSTATUS ')).toEqual(['planning', 'nostatus']);
    expect(parseStatusFilter('completed,paused,ongoing')).toEqual(['ongoing', 'paused', 'completed']);
  });

  it('drops legacy and unknown tokens', () => {
    expect(parseStatusFilter('none')).toEqual([]);
    expect(parseStatusFilter('fav')).toEqual([]);
    expect(parseStatusFilter('planning,bogus,planning')).toEqual(['planning']);
  });

  it('detects the legacy fav token so it can become the favourite flag', () => {
    expect(statusFilterHasFav('fav')).toBe(true);
    expect(statusFilterHasFav('planning')).toBe(false);
    expect(statusFilterHasFav(null)).toBe(false);
  });

  it('serialises to a stable comma list, or nothing when empty', () => {
    expect(serialiseStatusFilter(['nostatus', 'planning'])).toBe('planning,nostatus');
    expect(serialiseStatusFilter(['planning', 'nostatus'])).toBe('planning,nostatus');
    expect(serialiseStatusFilter([])).toBeNull();
  });

  it('recognises the not-completed shortcut whatever the order', () => {
    expect(NOT_COMPLETED_TOKENS).not.toContain('completed');
    expect(isNotCompletedFilter([...NOT_COMPLETED_TOKENS].reverse())).toBe(true);
    expect(isNotCompletedFilter([...NOT_COMPLETED_TOKENS, 'completed'])).toBe(false);
    expect(isNotCompletedFilter(['ongoing'])).toBe(false);
    expect(isNotCompletedFilter([])).toBe(false);
  });

  it('round-trips through the URL value', () => {
    const tokens = normaliseStatusTokens(['ignore', 'dropped', 'ongoing']);
    expect(parseStatusFilter(serialiseStatusFilter(tokens))).toEqual(tokens);
  });
});
