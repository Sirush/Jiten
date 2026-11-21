import { kanjiScaleGroups, type KanjiScale } from '~/data/kanjiGroupings';
import { parseKanjiList, type PracticeMode, type PracticeOrder, type PromptKind } from './session';

export type PracticeSource = KanjiScale | 'known' | 'custom' | 'words' | 'deck';
type ListedScale = Exclude<KanjiScale, 'grade'>;

export interface KanjiPracticeSetup {
  source: PracticeSource;
  /** Group name inside the chosen scale, or the grade number as text. */
  group: string;
  groupTo: string;
  customText: string;
  deckId: number | null;
  includeUnknown: boolean;
  count: number;
  order: PracticeOrder;
  promptKind: PromptKind;
  mode: PracticeMode;
  learnFirst: boolean;
  /** Keeps the learner's own ink visible under the model strokes while writing. */
  showInk: boolean;
  showPreview: boolean;
}

export const MAX_SET_COUNT = 9999;
const GRADES = ['1', '2', '3', '4', '5', '6'];

export const DEFAULT_KANJI_PRACTICE_SETUP: KanjiPracticeSetup = {
  source: 'jlpt',
  group: 'N5',
  groupTo: 'N5',
  customText: '',
  deckId: null,
  includeUnknown: false,
  count: 10,
  order: 'random',
  promptKind: 'sentence',
  mode: 'strict',
  learnFirst: false,
  showInk: false,
  showPreview: false,
};

export const practiceSourceOptions: { label: string; value: PracticeSource; signedInOnly?: boolean }[] = [
  { label: 'JLPT', value: 'jlpt' },
  { label: 'School grade', value: 'grade' },
  { label: 'Kanken', value: 'kanken' },
  { label: 'WaniKani', value: 'wanikani' },
  { label: 'RTK', value: 'rtk' },
  { label: 'KLC', value: 'klc' },
  { label: 'TMW', value: 'tmw' },
  { label: 'My kanji', value: 'known', signedInOnly: true },
  { label: 'Custom list', value: 'custom' },
  { label: 'My words', value: 'words', signedInOnly: true },
  { label: 'Deck', value: 'deck', signedInOnly: true },
];

/** Word sources blank every kanji of a word; the others blank one kanji. */
export function isWordSource(source: PracticeSource): source is 'words' | 'deck' {
  return source === 'words' || source === 'deck';
}

const LISTED_SCALES: Record<ListedScale, true> = { jlpt: true, kanken: true, wanikani: true, rtk: true, klc: true, tmw: true };

function isListedScale(source: PracticeSource): source is ListedScale {
  return source in LISTED_SCALES;
}

/** Sources whose kanji need no request. */
export function isLocalSource(source: PracticeSource): source is ListedScale | 'custom' {
  return source === 'custom' || isListedScale(source);
}

export function practiceGroupOptions(source: PracticeSource): { label: string; value: string }[] {
  if (source === 'grade') return GRADES.map((grade) => ({ label: `Grade ${grade}`, value: grade }));
  if (!isListedScale(source)) return [];
  return kanjiScaleGroups(source).map((g) => ({ label: g.name.replace(/\s*Kanji$/, ''), value: g.name }));
}

/** Group values from `group` to `groupTo` inclusive; `group` alone when `groupTo` does not come after it. */
export function practiceGroupRange(setup: KanjiPracticeSetup): string[] {
  const values = practiceGroupOptions(setup.source).map((o) => o.value);
  const from = values.indexOf(setup.group);
  if (from < 0) return [];
  return values.slice(from, Math.max(from, values.indexOf(setup.groupTo)) + 1);
}

/** The kanji of a source that needs no request; null when the list lives on the server. */
export function localSourceCharacters(setup: KanjiPracticeSetup): string[] | null {
  if (setup.source === 'custom') return parseKanjiList(setup.customText);
  if (!isListedScale(setup.source)) return null;
  const range = new Set(practiceGroupRange(setup));
  const groups = kanjiScaleGroups(setup.source).filter((g) => range.has(g.name));
  return [...new Set(groups.flatMap((g) => [...g.characters]))];
}
