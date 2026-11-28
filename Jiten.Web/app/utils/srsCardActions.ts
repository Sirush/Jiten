import type { ConfirmationOptions } from 'primevue/confirmationoptions';
import type { KanjiStateAction } from '~/types';
import { FsrsState } from '~/types/enums';
import type { BulkCardAction } from '~/utils/srsBulkActions';

export type CardStateAction = 'neverForget-add' | 'neverForget-remove' | 'suspend-add' | 'suspend-remove' | 'blacklist-add' | 'blacklist-remove';

export type CardMenuAction = CardStateAction | 'add-to-list' | 'clear-lapses' | 'reset-schedule' | 'forget';

export const CARD_MENU_ACTIONS: Record<CardMenuAction, { label: string; icon: string; danger?: boolean }> = {
  'neverForget-add': { label: 'Master', icon: 'pi pi-check-circle' },
  'neverForget-remove': { label: 'Unmaster', icon: 'pi pi-replay' },
  'suspend-add': { label: 'Suspend', icon: 'pi pi-pause' },
  'suspend-remove': { label: 'Resume', icon: 'pi pi-play' },
  'blacklist-add': { label: 'Blacklist', icon: 'pi pi-ban' },
  'blacklist-remove': { label: 'Unblacklist', icon: 'pi pi-undo' },
  'add-to-list': { label: 'Add to list', icon: 'pi pi-list' },
  'clear-lapses': { label: 'Clear lapses', icon: 'pi pi-eraser' },
  'reset-schedule': { label: 'Reset schedule', icon: 'pi pi-history' },
  forget: { label: 'Forget', icon: 'pi pi-trash', danger: true },
};

export function cardStateActions(state: FsrsState | null | undefined): CardStateAction[] {
  switch (state) {
    case FsrsState.Mastered:
      return ['neverForget-remove', 'suspend-add', 'blacklist-add'];
    case FsrsState.Blacklisted:
      return ['blacklist-remove', 'neverForget-add', 'suspend-add'];
    case FsrsState.Suspended:
      return ['suspend-remove', 'neverForget-add', 'blacklist-add'];
    default:
      return ['neverForget-add', 'suspend-add', 'blacklist-add'];
  }
}

export function cardMenuActions(card: { state: FsrsState; lapses?: number }): CardMenuAction[] {
  const actions: CardMenuAction[] = [...cardStateActions(card.state), 'add-to-list'];
  if ((card.lapses ?? 0) > 0) actions.push('clear-lapses');
  actions.push('reset-schedule', 'forget');
  return actions;
}

export interface CardDeckMenuAction<K extends string = string> {
  key: K;
  label: string;
  icon: string;
  danger?: boolean;
}

export interface CardDeckMenuDeck {
  id: number;
  name: string;
}

export const RECENTLY_REMOVED_LOCATION = {
  word: 'Recently Removed in your vocabulary settings',
  kanji: 'Recently Removed in your vocabulary settings, with Kanji selected',
} as const;

export function resetScheduleConfirm(label: string, accept: () => void): ConfirmationOptions {
  return {
    message: `Reset "${label}"? This clears its scheduling (stability, difficulty, lapses) and puts it back into Learning. Review history is kept.`,
    header: 'Reset Schedule',
    icon: 'pi pi-history',
    acceptLabel: 'Reset',
    rejectLabel: 'Cancel',
    accept,
  };
}

export function forgetCardConfirm(label: string, recentlyRemoved: string, accept: () => void): ConfirmationOptions {
  return {
    message: `Forget "${label}"? The card leaves your collection but your review history is kept and you can restore it or delete it completely at any time from ${recentlyRemoved}.`,
    header: 'Forget Card',
    icon: 'pi pi-exclamation-triangle',
    acceptLabel: 'Forget',
    rejectLabel: 'Cancel',
    acceptClass: 'p-button-danger',
    accept,
  };
}

export type CardStatePatch = Partial<{
  state: FsrsState;
  stability: number | null;
  difficulty: number | null;
  due: string;
  lastReview: string | null;
  lapses: number;
}>;

/** Mirrors the server's state rules; the refetch after each action corrects any difference. */
export function cardOptimisticPatch(card: { stability?: number | null }, action: BulkCardAction | KanjiStateAction, now: Date = new Date()): CardStatePatch {
  switch (action) {
    case 'neverForget-add':
      return { state: FsrsState.Mastered };
    case 'blacklist-add':
      return { state: FsrsState.Blacklisted };
    case 'suspend-add':
      return { state: FsrsState.Suspended };
    case 'neverForget-remove':
    case 'blacklist-remove':
    case 'suspend-remove':
      return { state: (card.stability ?? 0) > 0 ? FsrsState.Review : FsrsState.Learning, due: now.toISOString() };
    case 'reset-schedule':
      return { state: FsrsState.Learning, stability: null, difficulty: null, due: now.toISOString(), lastReview: null, lapses: 0 };
    case 'clear-lapses':
      return { lapses: 0 };
    default:
      return {};
  }
}
