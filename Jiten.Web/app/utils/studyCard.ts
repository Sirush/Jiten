import { CardType, type StudyBatchCard, type StudyCardDto, type StudyKanjiCardDto } from '~/types';
import { CARD_TYPES, kanjiRef, wordRef, type CardRef } from '~/utils/cardTypes';
import type { BoxResult } from '~/utils/kanjiWriting/session';
import { cardReading } from '~/utils/srsWriteIn';

export interface StudyCardMenuItem {
  key: string;
  label: string;
  icon: string;
  /** Opens in a new tab; items without it call `run`. */
  to?: string;
  run?: () => void;
  disabled?: boolean;
}

/** What the study page asks of whichever card is showing. */
export interface StudyCardHandle {
  readonly editItems: StudyCardMenuItem[];
  readonly linkItems: StudyCardMenuItem[];
  replayAudio: () => void;
  cycleDictionary: (direction: 1 | -1) => void;
  /** The drawing left unfinished when the answer is revealed without being checked. */
  unfinishedAnswer: () => BoxResult | null;
  /** Handles an answer key the card owns; false leaves it to the page. */
  onKey: (e: KeyboardEvent) => boolean;
}

export function isKanjiStudyCard(card: StudyBatchCard | null | undefined): card is StudyKanjiCardDto {
  return (card as StudyKanjiCardDto | null | undefined)?.cardType === CardType.Kanji;
}

export function studyCardType(card: StudyBatchCard | null | undefined): CardType {
  return isKanjiStudyCard(card) ? CardType.Kanji : CardType.Word;
}

export function isWordStudyCard(card: StudyBatchCard | null | undefined): card is StudyCardDto {
  return !!card && !isKanjiStudyCard(card);
}

export function cardRefOf(card: StudyBatchCard): CardRef {
  return isKanjiStudyCard(card) ? kanjiRef(card.character) : wordRef(card.wordId, card.readingIndex);
}

/** Server rows carry no card type: a kanji row names its character, a word row its id. */
export function cardRefOfRow(row: { character: string } | { wordId: number; readingIndex: number }): CardRef {
  return 'character' in row ? kanjiRef(row.character) : wordRef(row.wordId, row.readingIndex);
}

/** Word keys keep the `${wordId}-${readingIndex}` form that the example cache and saved sessions use. */
export function cardRefKey(ref: CardRef): string {
  return ref.type === CardType.Kanji ? kanjiCardKey(ref.character) : `${ref.wordId}-${ref.readingIndex}`;
}

export function studyCardKey(card: StudyBatchCard): string {
  return cardRefKey(cardRefOf(card));
}

export function kanjiCardKey(character: string): string {
  return `k:${character}`;
}

export function kanjiPageLink(character: string): string {
  return `/kanji/${encodeURIComponent(character)}`;
}

export function cardRefLink(ref: CardRef): string {
  return ref.type === CardType.Kanji ? kanjiPageLink(ref.character) : `/vocabulary/${ref.wordId}/${ref.readingIndex}`;
}

export function cardRefIdentity(ref: CardRef): { character: string } | { wordId: number; readingIndex: number } {
  return ref.type === CardType.Kanji ? { character: ref.character } : { wordId: ref.wordId, readingIndex: ref.readingIndex };
}

/** The server calls of a study card. */
export function studyCardApi(card: StudyBatchCard) {
  const ref = cardRefOf(card);
  return { identity: cardRefIdentity(ref), ...CARD_TYPES[ref.type].endpoints };
}

/** What the card is called in toasts and the session summary. */
export function studyCardText(card: StudyBatchCard): string {
  return isKanjiStudyCard(card) ? card.character : card.wordTextPlain;
}

export function studyCardReading(card: StudyBatchCard): string {
  return isKanjiStudyCard(card) ? '' : cardReading(card);
}
