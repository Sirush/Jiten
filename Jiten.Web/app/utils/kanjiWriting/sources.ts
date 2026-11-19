import { kanjiScaleGroups, type KanjiScale } from '~/data/kanjiGroupings';
import { parseKanjiList, type PracticeOrder, type PromptKind } from './session';
import type { WritingMode } from './tolerance';

export type PracticeSource = KanjiScale | 'known' | 'custom';

export interface KanjiPracticeSetup {
  source: PracticeSource;
  /** Group name inside the chosen scale, or the grade number as text. */
  group: string;
  customText: string;
  count: number;
  order: PracticeOrder;
  promptKind: PromptKind;
  mode: WritingMode;
  /** Keeps the learner's own ink visible under the model strokes while writing. */
  showInk: boolean;
}

export const PRACTICE_COUNTS = [10, 20, 50];
export const MAX_PRACTICE_COUNT = 50;
export const GRADES = ['1', '2', '3', '4', '5', '6'];

export const DEFAULT_KANJI_PRACTICE_SETUP: KanjiPracticeSetup = {
  source: 'jlpt',
  group: 'N5',
  customText: '',
  count: 10,
  order: 'random',
  promptKind: 'word',
  mode: 'strict',
  showInk: false,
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
];

export function isListedScale(source: PracticeSource): source is Exclude<KanjiScale, 'grade'> {
  return source !== 'grade' && source !== 'known' && source !== 'custom';
}

export function practiceGroupOptions(source: PracticeSource): { label: string; value: string }[] {
  if (source === 'grade') return GRADES.map((grade) => ({ label: `Grade ${grade}`, value: grade }));
  if (!isListedScale(source)) return [];
  return kanjiScaleGroups(source).map((g) => ({ label: g.name.replace(/\s*Kanji$/, ''), value: g.name }));
}

/** The kanji of a source that needs no request; null when the list lives on the server. */
export function localSourceCharacters(setup: KanjiPracticeSetup): string[] | null {
  if (setup.source === 'custom') return parseKanjiList(setup.customText);
  if (!isListedScale(setup.source)) return null;
  const group = kanjiScaleGroups(setup.source).find((g) => g.name === setup.group);
  return group ? [...group.characters] : [];
}
