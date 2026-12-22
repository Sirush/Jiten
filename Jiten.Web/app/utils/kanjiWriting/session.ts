import type { KanjiWritingPrompt, KanjiWritingWordItem } from '~/types';
import { shuffleInPlace } from '../srsWriteIn';
import type { Stroke } from './geometry';
import type { DrawingMatch, PermissiveVerdict } from './permissiveMatcher';
import type { WritingMode } from './tolerance';

export type WritingOutcome = 'perfect' | 'pass' | 'fail';
export type PromptKind = 'sentence' | 'word' | 'meaning';
export type PracticeOrder = 'random' | 'source';
/** Self-graded and paper kanji are graded by the learner, so they have no tolerance column of their own. */
export type PracticeMode = WritingMode | 'selfGraded' | 'paper';
export type LearnStep = 'meet' | 'watch' | 'trace' | 'write';

export const FULL_LEARN_STEPS: LearnStep[] = ['meet', 'watch', 'trace', 'write'];
export const PRACTICE_STEPS: LearnStep[] = ['trace', 'write'];
/** Other items shown before a missed one comes back. */
export const RETRY_GAP = 4;

export const OUTCOMES: Record<WritingOutcome, { label: string; icon: string }> = {
  perfect: { label: 'Perfect', icon: 'pi pi-check-circle' },
  pass: { label: 'Pass', icon: 'pi pi-check' },
  fail: { label: 'Fail', icon: 'pi pi-times' },
};

interface WritingBox {
  character: string;
  /** UTF-16 index of the kanji in the word's text; -1 when the item has no word. */
  indexInWord: number;
}

interface WritingItemWord {
  wordId: number;
  readingIndex: number;
  text: string;
  reading: string;
  gloss: string | null;
}

/** One thing to write: a word with a box per blanked kanji, or a lone kanji prompted by its meanings. */
export interface WritingItem {
  key: string;
  word: WritingItemWord | null;
  boxes: WritingBox[];
  /** Second showing of an item missed earlier in the set. */
  retry?: boolean;
}

/** What a finished drawing got right and wrong. Strokes are numbered as on the model when `numbered`, otherwise as in the form the drawing matched. */
type ShapeNotes = Pick<DrawingMatch, 'missing' | 'misplaced' | 'extra' | 'misplacedInk' | 'imperfectInk' | 'joined' | 'split' | 'backwards' | 'outOfOrder'> & {
  numbered: boolean;
};

/** Model strokes that gave trouble while a kanji was written stroke by stroke. */
export interface Stumbles {
  retried: number[];
  hinted: number[];
  /** The same strokes as indexes into the ink. */
  retriedInk: number[];
  hintedInk: number[];
}

export interface BoxResult {
  character: string;
  outcome: WritingOutcome;
  mistakes: number;
  hintsUsed: number;
  revealed: boolean;
  /** KanjiVG variant the strokes followed when it was not the base file. */
  alternative: string | null;
  /** The look-alike kanji the drawing was read as. */
  confusable: string | null;
  /** Set when the finished shape was graded; null for a stroke-by-stroke attempt or a revealed answer. */
  shape: ShapeNotes | null;
  /** Written but not graded yet: `outcome` means nothing until the learner has compared the drawing with the model. */
  ungraded: boolean;
  /** How many strokes the kanji has, for a drawing the learner grades; null for one that was checked. */
  expectedStrokes: number | null;
  /** Null when the kanji was not written stroke by stroke, or in a form that does not line up with the model. */
  stumbles: Stumbles | null;
  ink: Stroke[];
}

export interface ItemResult {
  item: WritingItem;
  boxes: BoxResult[];
  /** The learner marked a failed item as written correctly. */
  overridden: boolean;
}

const OUTCOME_RANK: Record<WritingOutcome, number> = { perfect: 0, pass: 1, fail: 2 };

const KANJI = /[㐀-䶿一-鿿\uF900-﫿\u{20000}-\u{323af}]/u;

export function kanjiItem(prompt: KanjiWritingPrompt, promptKind: PromptKind): WritingItem {
  const word = promptKind === 'meaning' ? null : prompt.exampleWord;
  return {
    key: prompt.character,
    word: word ? { wordId: word.wordId, readingIndex: word.readingIndex, text: word.text, reading: word.reading, gloss: word.gloss } : null,
    boxes: [{ character: prompt.character, indexInWord: word ? word.kanjiStart : -1 }],
  };
}

export function wordItem(word: KanjiWritingWordItem): WritingItem {
  return {
    key: `${word.wordId}:${word.readingIndex}`,
    word: { wordId: word.wordId, readingIndex: word.readingIndex, text: word.text, reading: word.reading, gloss: word.gloss },
    boxes: word.kanji.map((k) => ({ character: k.character, indexInWord: k.index })),
  };
}

/** Puts a missed item back into the set once, after `gap` other items or at the end. */
export function withRetry(items: WritingItem[], index: number, gap: number = RETRY_GAP): WritingItem[] {
  const missed = items[index];
  if (!missed || missed.retry) return items;
  const at = Math.min(index + 1 + gap, items.length);
  return [...items.slice(0, at), { ...missed, retry: true }, ...items.slice(at)];
}

/** The results a set is scored on: a retry never changes the score of its item. */
export function firstAttempts(results: ItemResult[]): ItemResult[] {
  return results.filter((r) => !r.item.retry);
}

/** A result with nothing to note; `details` holds what the attempt adds. */
export function boxResult(character: string, outcome: WritingOutcome, details: Partial<Omit<BoxResult, 'character' | 'outcome'>> = {}): BoxResult {
  return {
    character,
    outcome,
    mistakes: 0,
    hintsUsed: 0,
    revealed: false,
    alternative: null,
    confusable: null,
    shape: null,
    ungraded: false,
    expectedStrokes: null,
    stumbles: null,
    ink: [],
    ...details,
  };
}

/** The learner's verdict on the drawings that wait for one; a drawing already checked keeps its own outcome. */
export function selfGraded(boxes: BoxResult[], passed: boolean): BoxResult[] {
  return boxes.map((box) => (box.ungraded ? { ...box, ungraded: false, outcome: passed ? 'pass' : 'fail' } : box));
}

export function kanjiToLearn(item: WritingItem, learned: ReadonlySet<string>): string[] {
  return [...new Set(item.boxes.map((b) => b.character))].filter((c) => !learned.has(c));
}

/** The kanji a sentence must not show outside the word. */
export function blankedKanji(item: WritingItem): string {
  return [...new Set(item.boxes.map((b) => b.character))].join('');
}

/** -1 when every box has a result. */
export function nextOpenBox(boxCount: number, written: (BoxResult | undefined)[]): number {
  for (let i = 0; i < boxCount; i++) if (!written[i]) return i;
  return -1;
}

/** The word's text cut around its boxes, so each blanked kanji can be drawn as an empty square. */
export function wordSegments(item: WritingItem): ({ text: string } | { box: number })[] {
  if (!item.word) return item.boxes.map((_, box) => ({ box }));

  const segments: ({ text: string } | { box: number })[] = [];
  const boxes = item.boxes.map((b, box) => ({ ...b, box })).sort((a, b) => a.indexInWord - b.indexInWord);
  let cursor = 0;
  for (const b of boxes) {
    if (b.indexInWord > cursor) segments.push({ text: item.word.text.slice(cursor, b.indexInWord) });
    segments.push({ box: b.box });
    cursor = b.indexInWord + b.character.length;
  }
  if (cursor < item.word.text.length) segments.push({ text: item.word.text.slice(cursor) });
  return segments;
}

export function strictOutcome(mistakes: number, hintsUsed: number, revealed: boolean, confusable: string | null = null): WritingOutcome {
  if (revealed || hintsUsed > 0 || confusable !== null) return 'fail';
  return mistakes > 0 ? 'pass' : 'perfect';
}

/** Order, direction and joined or split strokes never fail a finished shape; they only keep it from being perfect. */
export function permissiveOutcome(verdict: PermissiveVerdict): WritingOutcome {
  if (!verdict.passed) return 'fail';
  const { joined, split, backwards, outOfOrder } = verdict.match;
  return joined.length + split.length + backwards.length + outOfOrder.length > 0 ? 'pass' : 'perfect';
}

/** "3", "3 and 4", "2, 3, and 4": stroke indexes as the numbers shown on the model. */
export function strokeNumbers(indexes: number[]): string {
  const numbers = indexes.map((i) => String(i + 1));
  if (numbers.length <= 2) return numbers.join(' and ');
  return `${numbers.slice(0, -1).join(', ')}, and ${numbers[numbers.length - 1]}`;
}

export function worstOutcome(outcomes: WritingOutcome[]): WritingOutcome {
  return outcomes.reduce<WritingOutcome>((worst, o) => (OUTCOME_RANK[o] > OUTCOME_RANK[worst] ? o : worst), 'perfect');
}

/** A word is only as good as its worst box; an override turns a failed item into a pass. */
export function itemOutcome(result: ItemResult): WritingOutcome {
  const outcome = worstOutcome(result.boxes.map((b) => b.outcome));
  return outcome === 'fail' && result.overridden ? 'pass' : outcome;
}

export function countOutcomes(results: ItemResult[]): Record<WritingOutcome, number> {
  const counts: Record<WritingOutcome, number> = { perfect: 0, pass: 0, fail: 0 };
  for (const result of results) counts[itemOutcome(result)]++;
  return counts;
}

export function passedCount(results: ItemResult[]): number {
  const counts = countOutcomes(results);
  return counts.perfect + counts.pass;
}

/** Every distinct kanji in free text, in the order first seen; kana, Latin and punctuation are dropped. */
export function parseKanjiList(text: string): string[] {
  const seen = new Set<string>();
  for (const character of text) {
    if (KANJI.test(character)) seen.add(character);
  }
  return [...seen];
}

export function pickCharacters(source: string[], count: number, order: PracticeOrder): string[] {
  return (order === 'source' ? source : shuffleInPlace([...source])).slice(0, count);
}
