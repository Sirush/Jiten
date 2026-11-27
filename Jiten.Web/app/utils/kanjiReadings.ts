import { canonReading } from '~/utils/srsWriteIn';

export interface KanjiReading {
  /** The kana the kanji itself stands for. */
  stem: string;
  okurigana: string;
}

function parseReading(reading: string): KanjiReading {
  const bare = reading.replace(/^[-‐－]+|[-‐－]+$/g, '');
  const dot = bare.indexOf('.');
  return dot < 0 ? { stem: bare, okurigana: '' } : { stem: bare.slice(0, dot), okurigana: bare.slice(dot + 1).replace(/\./g, '') };
}

/** Every accepted spelling of a KANJIDIC reading: "ひと.つ" gives ひと and ひとつ, "-び" gives び. */
export function readingSpellings(reading: string): string[] {
  const { stem, okurigana } = parseReading(reading);
  return [...new Set([stem, stem + okurigana])].filter(Boolean);
}

/** KANJIDIC readings without affix marks; readings spelled alike ("う.まれる" and "うま.れる") are listed once. */
export function displayReadings(readings: string[]): KanjiReading[] {
  const seen = new Set<string>();
  return readings.map(parseReading).filter(({ stem, okurigana }) => {
    const spelled = stem + okurigana;
    if (!spelled || seen.has(spelled)) return false;
    seen.add(spelled);
    return true;
  });
}

/** Up to `max` readings, one per stem first so that a verb family does not fill the list. */
export function shortReadings(readings: string[], max: number): KanjiReading[] {
  const all = displayReadings(readings);
  if (all.length <= max) return all;
  const firstOfStem = all.filter((r, i) => all.findIndex((other) => other.stem === r.stem) === i);
  const kept = new Set([...firstOfStem, ...all].slice(0, max));
  return all.filter((r) => kept.has(r));
}

/** Whether an answer names this reading, with or without its okurigana. */
export function readingMatches(reading: KanjiReading, answers: ReadonlySet<string>): boolean {
  return answers.has(canonReading(reading.stem)) || answers.has(canonReading(reading.stem + reading.okurigana));
}
