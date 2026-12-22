import { KnownState } from '~/types';
import { SRS_TIER_LABELS } from '~/utils/kanjiSrsControl';

export type StudyLookupTarget = { kind: 'kanji'; character: string } | { kind: 'word'; wordId: number; readingIndex: number };

export function studyLookupKey(target: StudyLookupTarget): string {
  return target.kind === 'kanji' ? `kanji:${target.character}` : `word:${target.wordId}:${target.readingIndex}`;
}

export function studyLookupPath(target: StudyLookupTarget): string {
  return target.kind === 'kanji' ? `/kanji/${encodeURIComponent(target.character)}` : `/vocabulary/${target.wordId}/${target.readingIndex}`;
}

/** Only the kanji and word pages themselves; their sub-pages (reviews, custom sentences) have no lookup view. */
export function parseStudyLookupPath(path: string): StudyLookupTarget | null {
  const word = /^\/vocabulary\/(\d+)\/(\d+)\/?$/.exec(path);
  if (word) return { kind: 'word', wordId: Number(word[1]), readingIndex: Number(word[2]) };

  const kanji = /^\/kanji\/([^/]+)\/?$/.exec(path);
  if (!kanji) return null;
  try {
    const character = decodeURIComponent(kanji[1]!);
    return [...character].length === 1 ? { kind: 'kanji', character } : null;
  } catch {
    return null;
  }
}

/** The lookup a click asks for. Null for clicks that open a new tab and for links marked `data-full-page`. */
export function studyLookupFromClick(event: MouseEvent): StudyLookupTarget | null {
  if (event.button !== 0 || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return null;
  const anchor = (event.target as Element | null)?.closest?.<HTMLAnchorElement>('a[href]');
  if (!anchor || anchor.dataset.fullPage !== undefined || anchor.origin !== window.location.origin) return null;
  return parseStudyLookupPath(anchor.pathname);
}

export function knownStateLabel(states: KnownState[] | null | undefined): string {
  if (!states?.length) return 'New';
  if (states.includes(KnownState.Blacklisted)) return SRS_TIER_LABELS.blacklisted;
  if (states.includes(KnownState.Suspended)) return SRS_TIER_LABELS.suspended;
  if (states.includes(KnownState.Redundant)) return 'Redundant';
  if (states.includes(KnownState.Mastered)) return SRS_TIER_LABELS.mastered;
  if (states.includes(KnownState.Mature)) return SRS_TIER_LABELS.mature;
  if (states.includes(KnownState.Young)) return SRS_TIER_LABELS.young;
  return states.includes(KnownState.Due) ? 'Due' : 'New';
}
