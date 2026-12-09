import { formatNumber } from '~/utils/formatNumber';
import type { Reading, ResolvedFrequencyRank, StudySettingsDto } from '~/types';
import { getMediaTypeText } from './mediaTypeMapper';

/** Name of the account default rank source, or null for the site-wide ranking; a list falls back to "List" when its name is unknown. */
export function defaultFrequencySourceName(
  settings: Pick<StudySettingsDto, 'defaultFrequencyMediaType' | 'defaultFrequencyListId'> | null | undefined,
  listName?: string | null
): string | null {
  if (settings?.defaultFrequencyListId) return listName || 'List';
  if (settings?.defaultFrequencyMediaType) return getMediaTypeText(settings.defaultFrequencyMediaType);
  return null;
}

/** Media, media group and word list decks in frequency order sort by the account default rank source. */
export function frequencyOrderLabel(
  settings: Pick<StudySettingsDto, 'defaultFrequencyMediaType' | 'defaultFrequencyListId'> | null | undefined,
  listName?: string | null
): string {
  return `${defaultFrequencySourceName(settings, listName) ?? 'Global'} Frequency`;
}

/**
 * Single-number encoding for a rank source, so one Select and one popover can offer all three kinds:
 * 0 = the site-wide ranking, positive = a MediaType id, negative = a custom frequency list id.
 */
export function frequencySourceValue(resolved: ResolvedFrequencyRank | null | undefined): number {
  if (!resolved) return 0;
  if (resolved.source === 'list' && resolved.listId != null) return -resolved.listId;
  // A fallback rank still belongs to the media type the user chose, not to Global.
  return resolved.mediaType ?? 0;
}

/** The settings fields for an encoded source; 0 is the explicit "back to global" the server expects. */
export function frequencySourcePatch(value: number) {
  return {
    defaultFrequencyMediaType: value > 0 ? value : 0,
    defaultFrequencyListId: value < 0 ? -value : 0,
  };
}

export const fallbackRankHint = (sourceLabel: string) => `Not present in ${sourceLabel} yet, using the global rank instead.`;

export const NO_OCCURRENCES = 'No occurrences';

/** Every form found in no media shares the last global rank, which no media type or custom list ranking reaches. */
export const isUnseenRank = (rank: number, unseenRank: number | null) => unseenRank !== null && rank >= unseenRank;

/** How dictionary payloads mark a form the ranking does not hold. */
const UNRANKED = 2147483647;

/** A form's rank, or that it occurs in no media; null for an unranked form. */
export function formatWordRank(rank: number | null | undefined, unseenRank: number | null): string | null {
  if (!rank || rank >= UNRANKED) return null;
  return isUnseenRank(rank, unseenRank) ? NO_OCCURRENCES : `#${formatNumber(rank)}`;
}

/**
 * What a list row prints for its rank: the row's own fallback flag wins over the page-level
 * source label, so a global stand-in rank is never labelled with the requested media type.
 */
export function rowRankLabel(
  reading: Pick<Reading, 'frequencyRank' | 'frequencyRankSource' | 'isFrequencyFallback'>,
  requestedSourceLabel?: string,
  unseenRank: number | null = null
): { rank: string; source: string | null; hint: string | null } {
  if (isUnseenRank(reading.frequencyRank, unseenRank)) return { rank: NO_OCCURRENCES, source: null, hint: null };
  const rank = `Rank #${reading.frequencyRank > 0 ? formatNumber(reading.frequencyRank) : '\u2014'}`;
  if (!requestedSourceLabel) return { rank, source: null, hint: null };
  if (reading.isFrequencyFallback) {
    return { rank, source: 'global', hint: fallbackRankHint(requestedSourceLabel) };
  }
  if (!reading.frequencyRankSource || reading.frequencyRankSource === 'global') return { rank, source: null, hint: null };
  return { rank, source: requestedSourceLabel, hint: null };
}
