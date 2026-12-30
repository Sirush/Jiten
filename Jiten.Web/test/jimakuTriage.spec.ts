import { describe, expect, it } from 'vitest';
import { extendTriageEntries, jimakuEntryPath, mergeTriageEntries, nextTriageId, suggestFilmFile, triageDeckText, triageEpisodesText, triageSeasonText, triageViewOf, type JimakuTriageEntry } from '~/utils/jimakuTriage';

const airing = (over: Partial<NonNullable<JimakuTriageEntry['airing']>> = {}): JimakuTriageEntry['airing'] => ({
  episodes: { total: 12, aired: 8, finished: false },
  onAir: true,
  year: 2026,
  season: 'Fall',
  seasonNumber: null,
  coverUrl: null,
  ...over,
});
const deck = (episodeCount: number, seasonUncertain = false): JimakuTriageEntry['deck'] => ({
  deckId: 1,
  originalTitle: 'x',
  romajiTitle: null,
  englishTitle: null,
  coverName: null,
  episodeCount,
  seasonUncertain,
});
const entry = (id: number, over: Partial<JimakuTriageEntry> = {}): JimakuTriageEntry => ({
  id,
  name: `Show ${id}`,
  japaneseName: null,
  englishName: null,
  lastModified: '2026-12-29T00:00:00Z',
  hidden: false,
  view: 'Airing',
  airing: airing(),
  airingKnown: true,
  year: 2026,
  deck: null,
  deckIncomplete: false,
  request: null,
  ...over,
});

describe('jimaku triage', () => {
  it('keeps shown rows in place and appends the new ones', () => {
    const merged = mergeTriageEntries([entry(3), entry(1), entry(9)], [entry(1, { hidden: true }), entry(2), entry(3)]);
    expect(merged.map((e) => e.id)).toEqual([3, 1, 2]);
    expect(merged[1]!.hidden).toBe(true);
  });

  it('fills in shown rows without dropping any, and adds new ones below', () => {
    const extended = extendTriageEntries([entry(3, { airingKnown: false }), entry(1)], [entry(5), entry(3)]);
    expect(extended.map((e) => e.id)).toEqual([3, 1, 5]);
    expect(extended[0]!.airingKnown).toBe(true);
  });

  it('links films to their import page and shows to the tracking form', () => {
    expect(jimakuEntryPath(7, 'film')).toBe('/dashboard/add-jimaku?id=7');
    expect(jimakuEntryPath(7, 'drama')).toBe('/dashboard/anime-drama?entry=7');
  });

  it('suggests the Japanese subtitle of a film', () => {
    expect(suggestFilmFile(['Film.en.srt', 'Film.ja.ass', 'Film.ja[cc].srt', 'Film.zip'])).toBe('Film.ja[cc].srt');
    expect(suggestFilmFile(['映画.srt', '映画.ja.forced.srt'])).toBe('映画.srt');
    expect(suggestFilmFile(['Film.zip', 'Film.eng.srt'])).toBeNull();
    expect(suggestFilmFile([])).toBeNull();
  });

  it('says when a row is still being looked up', () => {
    expect(triageEpisodesText(entry(1, { airing: null, airingKnown: false }))).toBe('Looking up…');
    expect(triageSeasonText(entry(1, { airing: null, year: 1999 }))).toBe('1999');
  });

  it('moves to the row below, or above from the last one', () => {
    const list = [entry(1), entry(2), entry(3)];
    expect(nextTriageId(list, 1)).toBe(2);
    expect(nextTriageId(list, 3)).toBe(2);
    expect(nextTriageId([entry(1)], 1)).toBeNull();
    expect(nextTriageId(list, 99)).toBe(1);
  });

  it('files a hidden entry under Hidden', () => {
    expect(triageViewOf(entry(1, { hidden: true, view: 'Missing' }))).toBe('Hidden');
  });

  it('describes the season and episodes', () => {
    expect(triageSeasonText(entry(1))).toBe('Fall 2026');
    expect(triageSeasonText(entry(1, { airing: airing({ season: null, seasonNumber: 3 }) }))).toBe('Season 3, 2026');
    expect(triageEpisodesText(entry(1))).toBe('8 of 12 aired');
    expect(triageEpisodesText(entry(1, { airing: airing({ episodes: { total: null, aired: 1, finished: false } }) }))).toBe('1 episode aired');
    expect(triageEpisodesText(entry(1, { airing: airing({ episodes: { total: 12, aired: 12, finished: true } }) }))).toBe('12 episodes');
    expect(triageEpisodesText(entry(1, { airing: null }))).toBe('Unknown to AniList and TMDB');
  });

  it('describes the deck', () => {
    expect(triageDeckText(entry(1))).toBe('Not on Jiten');
    expect(triageDeckText(entry(1, { deck: deck(5) }))).toBe('On Jiten, 5 of 8 episodes');
    expect(triageDeckText(entry(1, { deck: deck(8) }))).toBe('On Jiten, 8 episodes');
    expect(triageDeckText(entry(1, { deck: deck(0) }))).toBe('On Jiten');
    expect(triageDeckText(entry(1, { deck: deck(5, true) }))).toBe('On Jiten, check the season');
  });
});
