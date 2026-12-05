import type { KanjiScale } from '~/data/kanjiGroupings';
import type { PracticeMode, PracticeOrder, PromptKind } from './session';

export type PracticeSource = KanjiScale | 'known' | 'custom' | 'words' | 'deck';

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
