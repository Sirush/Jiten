export type JimakuKind = 'anime' | 'drama';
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

/** The entry below this one, or the one above when it is the last. */
export function nextTriageId(entries: JimakuTriageEntry[], id: number): number | null {
  const index = entries.findIndex((e) => e.id === id);
  if (index < 0) return entries[0]?.id ?? null;
  return (entries[index + 1] ?? entries[index - 1])?.id ?? null;
}

const episodes = (count: number) => `${count} ${count === 1 ? 'episode' : 'episodes'}`;

export function triageSeasonText({ airing }: JimakuTriageEntry): string | null {
  if (!airing) return null;
  const season = airing.seasonNumber != null ? `Season ${airing.seasonNumber}` : airing.season;
  if (airing.year == null) return season;
  if (!season) return String(airing.year);
  return airing.seasonNumber != null ? `${season}, ${airing.year}` : `${season} ${airing.year}`;
}

export function triageEpisodesText({ airing }: JimakuTriageEntry): string {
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
