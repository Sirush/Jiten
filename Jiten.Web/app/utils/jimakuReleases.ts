export interface JimakuRelease {
  pattern: string;
  label: string;
  extension: string;
  season: number | null;
  episodes: number;
  held: number;
  inDeck: number;
}

export const patternLines = (pattern: string): string[] =>
  pattern
    .split(/[\r\n]+/)
    .map((line) => line.trim())
    .filter(Boolean);

/** Reads the same markers as JimakuEpisodeNumbers.SeasonOf on the server. */
export const patternSeason = (line: string): number | null => {
  const match = /(?<![a-z0-9])s(\d{1,2})(?:[ ._-]?e|\s-\s)/i.exec(line.normalize('NFKC'));
  return match ? Number(match[1]) : null;
};

/** Patterns match whatever their case, so lines are compared the same way. */
const sameLine = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();

export const hasRelease = (pattern: string, release: JimakuRelease): boolean => patternLines(pattern).some((line) => sameLine(line, release.pattern));

/** A deck takes one release per season, so choosing another release of a season replaces the first. */
export function toggleRelease(pattern: string, release: JimakuRelease): string {
  const lines = patternLines(pattern);
  if (hasRelease(pattern, release)) return lines.filter((line) => !sameLine(line, release.pattern)).join('\n');

  const kept = release.season == null ? [] : lines.filter((line) => patternSeason(line) != null && patternSeason(line) !== release.season);
  return [...kept, release.pattern].sort((a, b) => (patternSeason(a) ?? 0) - (patternSeason(b) ?? 0)).join('\n');
}

/** Empty when a line has no season marker, because the seasons are then not known in full. */
export function patternSeasons(pattern: string): number[] {
  const seasons = patternLines(pattern).map(patternSeason);
  return seasons.includes(null) ? [] : [...new Set(seasons as number[])].sort((a, b) => a - b);
}

/** Null when the text is not a list of season numbers. */
export function parseSeasons(text: string): number[] | null {
  const parts = text.split(/[\s,、，]+/).filter(Boolean);
  if (parts.some((part) => !/^[1-9]\d{0,2}$/.test(part))) return null;
  return [...new Set(parts.map(Number))].sort((a, b) => a - b);
}

export const formatSeasons = (seasons: number[]): string => seasons.join(', ');
