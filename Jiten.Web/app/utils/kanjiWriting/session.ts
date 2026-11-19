import type { KanjiWritingPrompt } from '~/types';
import type { Stroke } from './geometry';
import type { PermissiveVerdict } from './permissiveMatcher';
import type { StrokeMistake } from './strictMatcher';
import type { WritingMode } from './tolerance';

export type WritingOutcome = 'perfect' | 'pass' | 'fail';
export type PromptKind = 'word' | 'meaning';
export type PracticeOrder = 'random' | 'source';

export interface WritingBox {
  character: string;
  /** UTF-16 index of the kanji in the word's text; -1 when the item has no word. */
  indexInWord: number;
}

export interface WritingItemWord {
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
}

export type WritingErrorKind = StrokeMistake | 'missing' | 'extra' | 'split' | 'confusable';

/** What a finished drawing got right and wrong, as stroke indexes of the form it was matched to. */
export interface ShapeNotes {
  missing: number[];
  misplaced: number[];
  /** Indexes into the learner's own strokes. */
  extra: number[];
  joined: number[];
  split: number[];
  backwards: number[];
  outOfOrder: number[];
}

export interface BoxResult {
  character: string;
  mode: WritingMode;
  outcome: WritingOutcome;
  mistakes: number;
  hintsUsed: number;
  errorKinds: WritingErrorKind[];
  revealed: boolean;
  /** KanjiVG variant the strokes followed when it was not the base file. */
  alternative: string | null;
  /** The look-alike kanji the drawing was read as. */
  confusable: string | null;
  /** Set when the finished shape was graded; null for a stroke-by-stroke attempt or a revealed answer. */
  shape: ShapeNotes | null;
  ink: Stroke[];
}

export interface ItemResult {
  item: WritingItem;
  boxes: BoxResult[];
  /** The learner marked a failed item as written correctly. */
  overridden: boolean;
}

const OUTCOME_RANK: Record<WritingOutcome, number> = { perfect: 0, pass: 1, fail: 2 };

const KANJI = /[㐀-䶿一-鿿豈-﫿\u{20000}-\u{323af}]/u;

export function kanjiItem(prompt: KanjiWritingPrompt, promptKind: PromptKind): WritingItem {
  const word = promptKind === 'word' ? prompt.exampleWord : null;
  return {
    key: prompt.character,
    word: word ? { wordId: word.wordId, readingIndex: word.readingIndex, text: word.text, reading: word.reading, gloss: word.gloss } : null,
    boxes: [{ character: prompt.character, indexInWord: word ? word.kanjiStart : -1 }],
  };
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

export function shapeNotes(verdict: PermissiveVerdict): ShapeNotes {
  const { missing, misplaced, extra, joined, split, backwards, outOfOrder } = verdict.match;
  return { missing, misplaced, extra, joined, split, backwards, outOfOrder };
}

/** Order, direction and joined or split strokes never fail a finished shape; they only keep it from being perfect. */
export function permissiveOutcome(verdict: PermissiveVerdict): WritingOutcome {
  if (!verdict.passed) return 'fail';
  const { joined, split, backwards, outOfOrder } = verdict.match;
  return joined.length + split.length + backwards.length + outOfOrder.length > 0 ? 'pass' : 'perfect';
}

export function permissiveErrorKinds(verdict: PermissiveVerdict): WritingErrorKind[] {
  const { missing, misplaced, extra, joined, split, backwards, outOfOrder } = verdict.match;
  const kinds: WritingErrorKind[] = [];
  if (missing.length > 0) kinds.push('missing');
  if (misplaced.length > 0) kinds.push('misplaced');
  if (extra.length > 0) kinds.push('extra');
  if (joined.length > 0) kinds.push('merged');
  if (split.length > 0) kinds.push('split');
  if (backwards.length > 0) kinds.push('backwards');
  if (outOfOrder.length > 0) kinds.push('wrongOrder');
  if (verdict.confusable !== null) kinds.push('confusable');
  return kinds;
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

/** Every distinct kanji in free text, in the order first seen; kana, Latin and punctuation are dropped. */
export function parseKanjiList(text: string): string[] {
  const seen = new Set<string>();
  for (const character of text) {
    if (KANJI.test(character)) seen.add(character);
  }
  return [...seen];
}

export function pickCharacters(source: string[], count: number, order: PracticeOrder, random: () => number = Math.random): string[] {
  if (order === 'source') return source.slice(0, count);

  const pool = [...source];
  for (let i = pool.length - 1; i > 0; i--) {
    const j = Math.floor(random() * (i + 1));
    [pool[i], pool[j]] = [pool[j]!, pool[i]!];
  }
  return pool.slice(0, count);
}

export function chunk<T>(items: T[], size: number): T[][] {
  const chunks: T[][] = [];
  for (let i = 0; i < items.length; i += size) chunks.push(items.slice(i, i + size));
  return chunks;
}
