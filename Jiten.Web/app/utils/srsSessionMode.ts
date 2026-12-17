import { CardType, type DueSummaryDto, type StudySessionMode, type StudySettingsDto } from '~/types';
import { CARD_TYPES } from '~/utils/cardTypes';

export const STUDY_SESSION_MODES: readonly StudySessionMode[] = ['Words', 'Kanji', 'Interleaved'];

/** Reads the study page's `mode` query value, any casing. */
export function parseSessionMode(value: unknown): StudySessionMode | null {
  if (typeof value !== 'string') return null;
  return STUDY_SESSION_MODES.find((mode) => mode.toLowerCase() === value.toLowerCase()) ?? null;
}

/** The mode a summary counts or a saved session ran; a missing mode means words, as in sessions saved before modes were recorded. */
export function sessionModeOf(source: { sessionMode?: StudySessionMode | null } | null | undefined): StudySessionMode {
  return source?.sessionMode ?? 'Words';
}

/** The card types a session in this mode reviews, for per-type endpoints. */
export function sessionModeCardTypes(mode: StudySessionMode): CardType[] {
  if (mode === 'Kanji') return [CardType.Kanji];
  if (mode === 'Interleaved') return [CardType.Word, CardType.Kanji];
  return [CardType.Word];
}

export function singleTypeModes(mode: StudySessionMode): StudySessionMode[] {
  return sessionModeCardTypes(mode).map((type) => CARD_TYPES[type].sessionMode);
}

/** The per-type parts of an interleaved summary, each with its own budget; a summary without them stands alone. */
export function summaryParts(summary: DueSummaryDto): { type: CardType; part: DueSummaryDto }[] | null {
  const types = sessionModeCardTypes('Interleaved');
  const parts = types.map((type) => ({ type, part: summary[CARD_TYPES[type].summaryPart] }));
  return parts.every((p) => p.part) ? (parts as { type: CardType; part: DueSummaryDto }[]) : null;
}

/** Reviews a session can still serve today; an interleaved summary caps each type by its own budget. */
export function offeredReviews(summary: DueSummaryDto): number {
  const parts = summaryParts(summary);
  if (parts) return parts.reduce((sum, { part }) => sum + offeredReviews(part), 0);
  return Math.min(summary.reviewsDue, summary.reviewBudgetLeft);
}

/** The part of a summary that one session mode draws from. */
export function summaryForMode(summary: DueSummaryDto | null | undefined, mode: StudySessionMode): DueSummaryDto | null {
  if (!summary) return null;
  const [only, ...others] = sessionModeCardTypes(mode);
  return others.length === 0 ? (summary[CARD_TYPES[only!].summaryPart] ?? summary) : summary;
}

export function offeredCards(summary: DueSummaryDto): number {
  return offeredReviews(summary) + summary.newCardsAvailable;
}

/** New cards to learn today; a type whose new cards are paused asks for no more than were already learned. */
export function newCardTarget(
  mode: StudySessionMode,
  settings: Pick<StudySettingsDto, 'newCardsPerDay' | 'kanjiNewCardsPerDay'>,
  summary?: DueSummaryDto | null
): number {
  return sessionModeCardTypes(mode).reduce((sum, type) => {
    const part = summaryForMode(summary, CARD_TYPES[type].sessionMode);
    return sum + (part?.newCardsPaused ? part.newCardsToday : (settings[CARD_TYPES[type].limits.newCards] ?? 0));
  }, 0);
}

export function resolveSrsCardType(preference: CardType, hasKanji: boolean): CardType {
  return preference === CardType.Kanji && hasKanji ? CardType.Kanji : CardType.Word;
}

/** A request without a mode is the main study session, which covers every card type in study, so a single-type session does not carry over to it. */
export function canResumeSession(saved: StudySessionMode, requested: StudySessionMode | null, kanjiStudyEnabled: boolean): boolean {
  return saved === (requested ?? (kanjiStudyEnabled ? 'Interleaved' : 'Words'));
}

/** A day of a mode's review forecast; `count` includes `kanjiCount`. */
export interface ReviewForecastDay {
  date: string;
  count: number;
  kanjiCount: number;
}
