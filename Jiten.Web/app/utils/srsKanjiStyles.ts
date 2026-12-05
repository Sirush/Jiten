import { FsrsRating, type KanjiReviewStyles, type StudyKanjiCardDto } from '~/types';
import { DEFAULT_KANJI_REVIEW_STYLES } from '~/utils/defaultStudySettings';
import type { BoxResult, WritingOutcome } from '~/utils/kanjiWriting/session';
import { readingSpellings } from '~/utils/kanjiReadings';
import { canonReading, contentTokens, readingCandidates, type StudyCardMode, type WriteInResult } from '~/utils/srsWriteIn';

export function resolveKanjiReviewStyles(stored: Partial<KanjiReviewStyles> | null | undefined): KanjiReviewStyles {
  return { ...DEFAULT_KANJI_REVIEW_STYLES, ...stored };
}

/** The styles in rotation, as card modes; an empty rotation means standard cards. */
export function kanjiModes(styles: KanjiReviewStyles): StudyCardMode[] {
  const modes: StudyCardMode[] = [];
  if (styles.standard) modes.push('srs');
  if (styles.reading) modes.push('reading');
  if (styles.meaning) modes.push('meaning');
  if (styles.draw) modes.push('draw');
  return modes.length ? modes : ['srs'];
}

function plainMeaning(text: string): string {
  return text
    .replace(/\([^)]*\)/g, ' ')
    .toLowerCase()
    .replace(/\s+/g, ' ')
    .trim();
}

function hasReading(card: StudyKanjiCardDto): boolean {
  return card.kanji.onReadings.length + card.kanji.kunReadings.length > 0;
}

/** Any listed on or kun reading, with or without its okurigana, or the reading the kanji takes in a known word. */
export function checkKanjiReading(input: string, card: StudyKanjiCardDto): WriteInResult {
  const { onReadings, kunReadings, knownWords } = card.kanji;
  const accepted = new Set([...onReadings, ...kunReadings, ...knownWords.map((g) => g.reading)].flatMap(readingSpellings).map(canonReading));
  const candidates = readingCandidates(input);
  const matched = candidates.filter((c) => c.length > 0 && accepted.has(c));
  return { ok: matched.length > 0, normalized: candidates[0] ?? '', expected: onReadings[0] ?? kunReadings[0] ?? '', matched };
}

/** Shorter words are too often one letter apart from another word ("mouth" and "month"). */
const MIN_TYPO_LENGTH = 6;

/** One letter missing, added, changed or swapped with its neighbour. */
function isOneTypoAway(typed: string, word: string): boolean {
  if (Math.min(typed.length, word.length) < MIN_TYPO_LENGTH - 1 || word.length < MIN_TYPO_LENGTH || Math.abs(typed.length - word.length) > 1) return false;
  let start = 0;
  while (start < typed.length && typed[start] === word[start]) start++;
  let typedEnd = typed.length;
  let wordEnd = word.length;
  while (typedEnd > start && wordEnd > start && typed[typedEnd - 1] === word[wordEnd - 1]) {
    typedEnd--;
    wordEnd--;
  }
  const typedPart = typed.slice(start, typedEnd);
  const wordPart = word.slice(start, wordEnd);
  return (typedPart.length <= 1 && wordPart.length <= 1) || (typedPart.length === 2 && wordPart === typedPart[1]! + typedPart[0]!);
}

/** More than half of the meaning's content words. */
function namesMeaning(typed: string[], meaning: string): boolean {
  const words = contentTokens(meaning);
  const named = words.filter((w) => typed.some((t) => t === w || isOneTypoAway(t, w)));
  return named.length * 2 > words.length;
}

/** A whole listed meaning or the user's keyword, or most of its content words; digits and one-letter meanings ("10,000", "I") only match whole. */
export function checkKanjiMeaning(input: string, card: StudyKanjiCardDto, keyword: string | null = null): WriteInResult {
  const meanings = keyword ? [keyword, ...card.kanji.meanings] : card.kanji.meanings;
  const normalized = plainMeaning(input);
  const expected = meanings[0] ?? '';
  const whole = normalized ? meanings.filter((m) => plainMeaning(m) === normalized) : [];
  if (whole.length > 0) return { ok: true, normalized, expected, matched: whole };

  const typed = contentTokens(input);
  if (typed.length === 0 && !/\d/.test(normalized)) return { ok: false, invalid: true, normalized, expected };
  const matched = meanings.filter((m) => namesMeaning(typed, m));
  return { ok: matched.length > 0, normalized, expected, matched };
}

/** Whether a kanji has what a style asks for; `drawable` is false once the kanji is known to have no stroke data. */
export function kanjiModeFits(mode: StudyCardMode, card: StudyKanjiCardDto, drawable: boolean): boolean {
  switch (mode) {
    case 'meaning':
      return card.kanji.meanings.length > 0;
    case 'reading':
      return hasReading(card);
    case 'draw':
      return drawable && (card.kanji.meanings.length > 0 || hasReading(card));
    default:
      return true;
  }
}

const FALLBACK_ORDER: StudyCardMode[] = ['meaning', 'reading', 'draw'];

/** The drawn style, or another enabled one when the kanji lacks what it asks for. */
export function fittingKanjiMode(drawn: StudyCardMode, enabled: StudyCardMode[], card: StudyKanjiCardDto, drawable: boolean): StudyCardMode {
  if (kanjiModeFits(drawn, card, drawable)) return drawn;
  return FALLBACK_ORDER.find((mode) => enabled.includes(mode) && kanjiModeFits(mode, card, drawable)) ?? 'srs';
}

const DRAWING_RATINGS: Record<WritingOutcome, FsrsRating> = {
  perfect: FsrsRating.Good,
  pass: FsrsRating.Hard,
  fail: FsrsRating.Again,
};

/** With two grading buttons there is no Hard, so a pass counts as Good. */
export function drawingRating(result: BoxResult, gradingButtons: number): FsrsRating {
  const rating = DRAWING_RATINGS[result.outcome];
  return rating === FsrsRating.Hard && gradingButtons === 2 ? FsrsRating.Good : rating;
}

/** A word's text cut around every occurrence of the kanji, so none of them gives the answer away. */
export function blankedWord(text: string, character: string): { text: string; blank: boolean }[] {
  return text
    .split(character)
    .flatMap((part, i) => [...(i > 0 ? [{ text: character, blank: true }] : []), ...(part ? [{ text: part, blank: false }] : [])]);
}
