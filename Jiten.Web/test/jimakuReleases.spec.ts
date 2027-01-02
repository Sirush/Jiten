import { describe, expect, it } from 'vitest';
import { hasRelease, parseSeasons, patternSeason, patternSeasons, toggleRelease, type JimakuRelease } from '~/utils/jimakuReleases';

const release = (pattern: string, season: number | null): JimakuRelease => ({ pattern, label: 'x', extension: 'srt', season, episodes: 6, held: 0, inDeck: 0 });
const s1 = release('Warota! S01E* AMZN.srt', 1);
const s2 = release('Warota! S02E* AMZN.srt', 2);
const s2Netflix = release('Warota! S02E* Netflix.srt', 2);
const unmarked = release('[Raws] Warota - *.srt', null);

describe('toggleRelease', () => {
  it('adds seasons in order, whichever is chosen first', () => {
    const pattern = toggleRelease(toggleRelease('', s2), s1);
    expect(pattern).toBe(`${s1.pattern}\n${s2.pattern}`);
    expect(patternSeasons(pattern)).toEqual([1, 2]);
  });

  it('removes a chosen release and keeps the other season', () => {
    expect(toggleRelease(`${s1.pattern}\n${s2.pattern}`, s1)).toBe(s2.pattern);
  });

  it('swaps the release of one season', () => {
    expect(toggleRelease(`${s1.pattern}\n${s2.pattern}`, s2Netflix)).toBe(`${s1.pattern}\n${s2Netflix.pattern}`);
  });

  it('replaces everything when a side has no season marker', () => {
    expect(toggleRelease(`${s1.pattern}\n${s2.pattern}`, unmarked)).toBe(unmarked.pattern);
    expect(toggleRelease(unmarked.pattern, s1)).toBe(s1.pattern);
  });

  it('keeps a pattern typed by hand for another season', () => {
    expect(toggleRelease('Warota! S01E**AMZN*.srt', s2)).toBe(`Warota! S01E**AMZN*.srt\n${s2.pattern}`);
    expect(hasRelease(s2.pattern.toLowerCase(), s2)).toBe(true);
  });
});

describe('seasons', () => {
  it('reads the season of a pattern', () => {
    expect(patternSeason('[Raws] Show S3 - * (TV).srt')).toBe(3);
    expect(patternSeason('Shows - *.srt')).toBeNull();
    expect(patternSeasons(`${s1.pattern}\n${unmarked.pattern}`)).toEqual([]);
  });

  it('parses a typed list', () => {
    expect(parseSeasons('2, 1,2')).toEqual([1, 2]);
    expect(parseSeasons(' ')).toEqual([]);
    expect(parseSeasons('1-2')).toBeNull();
    expect(parseSeasons('0')).toBeNull();
  });
});
