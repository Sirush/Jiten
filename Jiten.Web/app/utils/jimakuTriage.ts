export type JimakuKind = 'anime' | 'drama' | 'film';
export type JimakuScope = 'recent' | 'all';
export type JimakuTriageView = 'Airing' | 'Missing' | 'OnJiten' | 'Hidden';

export interface JimakuTriageEntry {
  id: number;
  name: string;
  japaneseName: string | null;
  englishName: string | null;
  lastModified: string;
  hidden: boolean;
  view: Exclude<JimakuTriageView, 'Hidden'>;
  airing: {
    episodes: { total: number | null; aired: number | null; finished: boolean };
    onAir: boolean;
    year: number | null;
    season: string | null;
    seasonNumber: number | null;
    coverUrl: string | null;
  } | null;
  /** False while the lookup is outstanding; a known show can still have no airing data. */
  airingKnown: boolean;
  year: number | null;
  deck: {
    deckId: number;
    originalTitle: string;
    romajiTitle: string | null;
    englishTitle: string | null;
    coverName: string | null;
    episodeCount: number;
    seasonUncertain: boolean;
  } | null;
  deckIncomplete: boolean;
  request: { id: number; votes: number } | null;
}

export const triageViewOf = (entry: JimakuTriageEntry): JimakuTriageView => (entry.hidden ? 'Hidden' : entry.view);

/** Rows already on screen keep their place while later lookups come in, so nothing moves under the pointer. */
export function mergeTriageEntries(shown: JimakuTriageEntry[], incoming: JimakuTriageEntry[]): JimakuTriageEntry[] {
  const byId = new Map(incoming.map((e) => [e.id, e]));
  const kept = shown.flatMap((e) => byId.get(e.id) ?? []);
  const keptIds = new Set(kept.map((e) => e.id));
  return [...kept, ...incoming.filter((e) => !keptIds.has(e.id))];
}

/** Refreshes the shown rows and adds the new ones below; a row the server no longer ranks this high stays. */
export function extendTriageEntries(shown: JimakuTriageEntry[], incoming: JimakuTriageEntry[]): JimakuTriageEntry[] {
  const byId = new Map(incoming.map((e) => [e.id, e]));
  const shownIds = new Set(shown.map((e) => e.id));
  return [...shown.map((e) => byId.get(e.id) ?? e), ...incoming.filter((e) => !shownIds.has(e.id))];
}

/** Films are imported from their own page; shows open in the tracking form. */
export const jimakuEntryPath = (id: number, kind: JimakuKind) => (kind === 'film' ? `/dashboard/add-jimaku?id=${id}` : `/dashboard/anime-drama?entry=${id}`);

/** The entry below this one, or the one above when it is the last. */
export function nextTriageId(entries: JimakuTriageEntry[], id: number): number | null {
  const index = entries.findIndex((e) => e.id === id);
  if (index < 0) return entries[0]?.id ?? null;
  return (entries[index + 1] ?? entries[index - 1])?.id ?? null;
}

const episodes = (count: number) => `${count} ${count === 1 ? 'episode' : 'episodes'}`;

export function triageSeasonText({ airing, year }: JimakuTriageEntry): string | null {
  if (!airing) return year != null ? String(year) : null;
  const season = airing.seasonNumber != null ? `Season ${airing.seasonNumber}` : airing.season;
  if (airing.year == null) return season;
  if (!season) return String(airing.year);
  return airing.seasonNumber != null ? `${season}, ${airing.year}` : `${season} ${airing.year}`;
}

export function triageEpisodesText({ airing, airingKnown }: JimakuTriageEntry): string {
  if (!airingKnown) return 'Looking up…';
  if (!airing) return 'Unknown to AniList and TMDB';
  const { total, aired, finished } = airing.episodes;
  if (!finished && aired != null) return total != null ? `${aired} of ${total} aired` : `${episodes(aired)} aired`;
  return total != null ? episodes(total) : 'Unknown episode count';
}

export function triageDeckText({ deck, airing }: JimakuTriageEntry): string {
  if (!deck) return 'Not on Jiten';
  if (deck.seasonUncertain) return 'On Jiten, check the season';
  if (deck.episodeCount === 0) return 'On Jiten';
  const expected = airing?.episodes.finished ? airing.episodes.total : airing?.episodes.aired;
  return expected != null && deck.episodeCount < expected ? `On Jiten, ${deck.episodeCount} of ${episodes(expected)}` : `On Jiten, ${episodes(deck.episodeCount)}`;
}

const filmFileRank = (name: string) => {
  const lower = name.toLowerCase();
  if (!/\.(srt|ass|ssa|vtt)$/.test(lower)) return -1;
  if (/forced|signs|songs|(?<![a-z])(en|eng|english|chs|cht|zh)(?![a-z])/.test(lower)) return 0;
  return (lower.endsWith('.srt') ? 2 : 1) + (/(?<![a-z])(ja|jpn|jp)(?![a-z])/.test(lower) ? 2 : 0);
};

/** The one subtitle to import for a film: Japanese before unmarked, .srt before .ass, never a forced or foreign track. */
export function suggestFilmFile(names: string[]): string | null {
  const best = names.map((name) => ({ name, rank: filmFileRank(name) })).reduce<{ name: string; rank: number } | null>((a, b) => (a && a.rank >= b.rank ? a : b), null);
  return best && best.rank > 0 ? best.name : null;
}
