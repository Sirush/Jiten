import { CardType, type DueSummaryDto, type StudySessionMode, type StudySettingsDto } from '~/types';
import { CARD_TYPES } from '~/utils/cardTypes';
import { pluralise } from '~/utils/pluralise';
import { sessionModeCardTypes, summaryParts } from '~/utils/srsSessionMode';

export type StudyEmptyReason = 'reviewCap' | 'newLimit' | 'locked' | 'caughtUp';

type LimitSettings = Pick<StudySettingsDto, 'newCardsPerDay' | 'maxReviewsPerDay' | 'kanjiNewCardsPerDay' | 'kanjiMaxReviewsPerDay'>;

function capHit(summary: DueSummaryDto | null | undefined): boolean {
  return !!summary && summary.reviewsDue > 0 && summary.reviewBudgetLeft <= 0;
}

/** The parts of an interleaved summary checked one by one, each against its own cap. */
function modeParts(mode: StudySessionMode, summary: DueSummaryDto | null | undefined) {
  return summary && sessionModeCardTypes(mode).length > 1 ? summaryParts(summary) : null;
}

/** An interleaved summary sums both types, so each type's own cap is checked on its part. */
export function studyEmptyReason(summary: DueSummaryDto | null | undefined, newCardsRemaining: number): StudyEmptyReason {
  const parts = summary ? summaryParts(summary) : null;
  const capped = parts ? parts.some(({ part }) => capHit(part)) : capHit(summary);
  if (capped) return 'reviewCap';
  if (newCardsRemaining <= 0) return 'newLimit';
  if (lockedWordsText(summary) || componentLockedText(summary)) return 'locked';
  return 'caughtUp';
}

/** Null while new cards are offered as usual. */
export function newCardsPausedText(summary: DueSummaryDto | null | undefined): string | null {
  if (!summary) return null;
  const parts = summaryParts(summary);
  if (!parts) return summary.newCardsPaused ? 'New cards are paused until due reviews fit within the daily limit.' : null;
  const paused = parts.filter(({ part }) => part.newCardsPaused).map(({ type }) => type);
  if (paused.length === 0) return null;
  if (paused.length > 1) return 'New words and kanji are paused until due reviews fit within their daily limits.';
  return paused[0] === CardType.Kanji
    ? 'New kanji are paused until due kanji reviews fit within their daily limit.'
    : 'New words are paused until due word reviews fit within their daily limit.';
}

/** Null when the kanji gate locks nothing; a summary for kanji alone carries no locked words. */
export function lockedWordsText(summary: DueSummaryDto | null | undefined): string | null {
  const words = summary?.words ?? summary;
  const locked = words?.lockedWords ?? 0;
  if (locked <= 0) return null;
  const kanji = words?.lockedBehindKanji ?? 0;
  return `${locked} new ${pluralise(locked, 'word is', 'words are')} locked behind ${kanji} kanji.`;
}

/** Null when the component gate locks nothing. */
export function componentLockedText(summary: DueSummaryDto | null | undefined): string | null {
  const words = summary?.words ?? summary;
  const locked = words?.componentLockedWords ?? 0;
  if (locked <= 0) return null;
  const components = words?.lockedBehindWords ?? 0;
  return `${locked} new ${pluralise(locked, 'word is', 'words are')} locked behind ${components} component ${pluralise(components, 'word', 'words')}.`;
}

/** Why Study More may offer fewer new words than asked for, and what unlocks the rest; empty for a kanji session. */
export function studyMoreLockedNotes(mode: StudySessionMode, summary: DueSummaryDto | null | undefined): string[] {
  if (mode === 'Kanji') return [];
  const kanji = lockedWordsText(summary);
  const components = componentLockedText(summary);
  const notes: string[] = [];
  if (kanji) notes.push(`${kanji} ${mode === 'Words' ? 'Choose Kanji above to learn them first.' : 'Each one unlocks once its kanji are learned.'}`);
  if (components) notes.push(`${components} Each one unlocks once its component words are learned.`);
  return notes;
}

function lockedText(summary: DueSummaryDto | null | undefined): { title: string; body: string } {
  const kanji = lockedWordsText(summary);
  const components = componentLockedText(summary);
  if (kanji && components) return { title: 'New Words Locked', body: `${kanji} ${components} Each one unlocks once what it is built from is learned.` };
  if (components) return { title: 'Words Locked Behind Component Words', body: `${components} Each one unlocks once its component words are learned.` };
  return { title: 'Words Locked Behind Kanji', body: `${kanji} Each one unlocks once its kanji are learned.` };
}

const reviewsWaiting = (n: number, type: CardType | null) =>
  `${n} ${type === CardType.Kanji ? 'kanji ' : type === CardType.Word ? 'word ' : ''}${pluralise(n, 'review', 'reviews')}`;

function reviewCapBody(mode: StudySessionMode, summary: DueSummaryDto, settings: LimitSettings): string {
  const paused = newCardsPausedText(summary);
  const tail = `They'll be ready tomorrow or you can use Study More to push ahead.${paused ? ` ${paused}` : ''}`;
  const types = sessionModeCardTypes(mode);
  const parts = modeParts(mode, summary);
  const capped = parts ? parts.filter(({ part }) => capHit(part)) : [{ type: types.length > 1 ? null : types[0]!, part: summary }];

  if (capped.length > 1)
    return `${capped.map(({ type, part }) => reviewsWaiting(part.reviewsDue, type)).join(' and ')} waiting, but you've hit both daily caps. ${tail}`;

  const { type, part } = capped[0] ?? { type: CardType.Word, part: { ...summary, reviewsDue: 0 } };
  const shown = parts || type === CardType.Kanji ? type : null;
  const cap = settings[CARD_TYPES[type ?? CardType.Word].limits.reviews];
  const kind = shown === CardType.Kanji ? 'kanji ' : shown === CardType.Word ? 'word ' : '';
  return `${reviewsWaiting(part.reviewsDue, shown)} waiting, but you've hit your daily ${kind}cap of ${cap}. ${tail}`;
}

function newLimitBody(mode: StudySessionMode, settings: LimitSettings, nextReviewText: string | null): string {
  const next = nextReviewText ? `Next review in ${nextReviewText}.` : 'Reviews are all caught up.';
  const types = sessionModeCardTypes(mode);
  const added = types.map((type) => {
    const n = settings[CARD_TYPES[type].limits.newCards];
    if (type === CardType.Kanji) return `${n} new kanji`;
    return types.length > 1 ? `${n} new ${pluralise(n, 'word', 'words')}` : `${n} new ${pluralise(n, 'card', 'cards')}`;
  });
  return `You've added your ${added.join(' and ')} for today. ${next}`;
}

function caughtUpBody(mode: StudySessionMode, nextReviewText: string | null): string {
  const types = sessionModeCardTypes(mode);
  const words = types.includes(CardType.Word);
  if (!types.includes(CardType.Kanji))
    return nextReviewText
      ? `You're all caught up — next review in ${nextReviewText}.`
      : 'Every available word is tracked and no reviews are due. Add a deck or adjust your filters to learn more.';
  if (nextReviewText) return `You're all caught up. Next review in ${nextReviewText}.`;
  if (!words) return 'Every kanji in your active kanji decks is tracked and no reviews are due. Add a kanji deck to learn more.';
  return 'Every available word and kanji is tracked and no reviews are due. Add a deck or adjust your filters to learn more.';
}

/** The empty study screen's wording; Words keeps the original wording of the word-only screen. */
export function studyEmptyText(
  mode: StudySessionMode,
  reason: StudyEmptyReason,
  summary: DueSummaryDto | null | undefined,
  settings: LimitSettings,
  nextReviewText: string | null
): { title: string; body: string } {
  if (reason === 'reviewCap' && summary) return { title: 'Daily review limit reached', body: reviewCapBody(mode, summary, settings) };
  if (reason === 'newLimit')
    return {
      title: sessionModeCardTypes(mode).includes(CardType.Word) ? 'Daily new cards done' : 'Daily new kanji done',
      body: newLimitBody(mode, settings, nextReviewText),
    };
  if (reason === 'locked') return lockedText(summary);
  return { title: 'All caught up!', body: caughtUpBody(mode, nextReviewText) };
}

/** Whether Study More offers to raise the review limit; Both checks each type against its own cap. */
export function studyMoreReviewBudgetHit(
  mode: StudySessionMode,
  reviewsToday: number,
  summary: DueSummaryDto | null | undefined,
  settings: LimitSettings
): boolean {
  const cap = (type: CardType) => settings[CARD_TYPES[type].limits.reviews];
  const parts = modeParts(mode, summary);
  if (parts) return parts.some(({ type, part }) => part.reviewsToday >= cap(type));
  return reviewsToday >= sessionModeCardTypes(mode).reduce((sum, type) => sum + cap(type), 0);
}
