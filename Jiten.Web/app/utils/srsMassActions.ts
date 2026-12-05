import { FsrsState } from '~/types/enums';
import type { KanjiCardDateType, KanjiCardListItemDto, KanjiMassAction, KanjiMassActionRequest } from '~/types';
import { formatDateAsYyyyMmDd } from '~/utils/formatDateAsYyyyMmDd';
import { formatNumber } from '~/utils/formatNumber';
import { pluralise } from '~/utils/pluralise';

export type MassActionCardKind = 'word' | 'kanji';

export type MassAction = KanjiMassAction | 'delete-cards';

export type MassActionRequest = Omit<KanjiMassActionRequest, 'action'> & { action: MassAction };

/** A row of the word preview endpoint. */
export interface MassActionWordCard {
  wordId: number;
  readingIndex: number;
  reading: string;
  mainDefinition: string | null;
  frequencyRank: number;
  state: FsrsState;
  due: string;
  createdAt: string;
}

export type MassActionPreviewCard = MassActionWordCard | KanjiCardListItemDto;

export interface MassActionApi {
  preview: (request: MassActionRequest) => Promise<{ data: MassActionPreviewCard[]; totalItems: number }>;
  execute: (request: MassActionRequest) => Promise<{ affectedCount: number }>;
}

export interface MassActionDescriptionInput {
  action: MassAction | null;
  targetState: FsrsState | null;
  pushDays: number | null;
  staggerBatchSize: number | null;
}

export interface MassActionForm extends MassActionDescriptionInput {
  states: FsrsState[];
  dateType: KanjiCardDateType | '';
  dateFrom: Date | null;
  dateTo: Date | null;
  minLapses: number | null;
  maxLapses: number | null;
}

const STATE_OPTIONS = [
  { label: 'New', value: FsrsState.New },
  { label: 'Learning', value: FsrsState.Learning },
  { label: 'Review', value: FsrsState.Review },
  { label: 'Relearning', value: FsrsState.Relearning },
  { label: 'Blacklisted', value: FsrsState.Blacklisted },
  { label: 'Mastered', value: FsrsState.Mastered },
  { label: 'Suspended', value: FsrsState.Suspended },
];

export const MASS_TARGET_STATE_OPTIONS = [
  { label: 'Learning', value: FsrsState.Learning },
  { label: 'Blacklisted', value: FsrsState.Blacklisted },
  { label: 'Mastered', value: FsrsState.Mastered },
  { label: 'Suspended', value: FsrsState.Suspended },
];

const ACTION_OPTIONS: { label: string; value: MassAction }[] = [
  { label: 'Change State', value: 'change-state' },
  { label: 'Restore Cards', value: 'restore-state' },
  { label: 'Push Due Date', value: 'push-due' },
  { label: 'Reset Schedule', value: 'reset-schedule' },
  { label: 'Clear Lapses', value: 'clear-lapses' },
  { label: 'Delete Cards', value: 'delete-cards' },
];

const DATE_TYPE_OPTIONS: { label: string; value: KanjiCardDateType | '' }[] = [
  { label: 'None', value: '' },
  { label: 'Created', value: 'created' },
  { label: 'Due', value: 'due' },
  { label: 'Last Review', value: 'lastReview' },
];

/** Kanji never hold a card in state New. */
export function massStateOptions(kind: MassActionCardKind) {
  return kind === 'kanji' ? STATE_OPTIONS.filter((o) => o.value !== FsrsState.New) : STATE_OPTIONS;
}

export function massActionOptions(kind: MassActionCardKind) {
  return kind === 'kanji' ? ACTION_OPTIONS.filter((o) => o.value !== 'delete-cards') : ACTION_OPTIONS;
}

export function massDateTypeOptions(kind: MassActionCardKind) {
  return kind === 'kanji' ? DATE_TYPE_OPTIONS : DATE_TYPE_OPTIONS.filter((o) => o.value !== 'lastReview');
}

/** The word endpoint takes no lapse limits. */
export function massLapseFilters(kind: MassActionCardKind): boolean {
  return kind === 'kanji';
}

const FIXED_DESCRIPTIONS: Record<MassActionCardKind, Partial<Record<MassAction, string>>> = {
  word: {
    'restore-state':
      'Return all matching cards to Review (or Learning if never studied), keeping their scheduling. Use this to bulk-unsuspend, unmaster or unblacklist.',
    'reset-schedule': 'Reset all matching cards to Learning state, clearing scheduling data and lapses but keeping review history.',
    'clear-lapses': 'Set the lapse count of all matching cards with lapses back to zero. Nothing else changes.',
    'delete-cards': 'Delete all matching cards. Their review history is kept under Recently Removed.',
  },
  kanji: {
    'restore-state':
      'Matching kanji with scheduling will return to Review and be due now. Kanji without scheduling will return to Learning. Stability, difficulty and review history stay as they are.',
    'reset-schedule': 'Matching kanji will return to Learning, with scheduling data and lapses cleared. Review history stays as it is.',
    'clear-lapses': 'The lapse count of matching kanji with lapses will go back to zero. Nothing else changes.',
  },
};

export function massActionDescription(kind: MassActionCardKind, input: MassActionDescriptionInput): string {
  switch (input.action) {
    case 'change-state': {
      const label = MASS_TARGET_STATE_OPTIONS.find((o) => o.value === input.targetState)?.label;
      return label ? `Change all matching ${kind === 'kanji' ? 'kanji' : 'cards'} to "${label}"` : '';
    }
    case 'push-due': {
      const days = input.pushDays ?? 0;
      let description = `Push due date by ${days} ${pluralise(Math.abs(days), 'day')}`;
      if (input.staggerBatchSize && input.staggerBatchSize > 0) description += `, staggered in batches of ${input.staggerBatchSize}`;
      return description;
    }
    case null:
      return '';
    default:
      return FIXED_DESCRIPTIONS[kind][input.action] ?? '';
  }
}

export interface MassActionNote {
  severity: 'warn' | 'info';
  text: string;
}

const ACTION_NOTES: Record<MassActionCardKind, Partial<Record<MassAction, MassActionNote>>> = {
  word: {
    'delete-cards': {
      severity: 'warn',
      text: 'The matching cards leave your collection but their review history is kept and can be restored at any time from Recently Removed below, or deleted completely from the same place.',
    },
    'reset-schedule': {
      severity: 'info',
      text: 'This will reset scheduling data (stability, difficulty, lapses) and set cards back to Learning. Review history is preserved.',
    },
    'clear-lapses': {
      severity: 'info',
      text: 'Clears the lapse count, so matching cards stop being flagged as leeches. Scheduling and review history are untouched. Only cards with at least one lapse are affected.',
    },
    'restore-state': {
      severity: 'info',
      text: 'This puts cards back into normal review rotation: cards with existing scheduling return to Review, cards never studied return to Learning. Stability, difficulty and review history are kept.',
    },
  },
  kanji: {},
};

export function massActionNote(kind: MassActionCardKind, action: MassAction | null): MassActionNote | null {
  return (action && ACTION_NOTES[kind][action]) || null;
}

export const MASS_ACTION_COPY: Record<
  MassActionCardKind,
  {
    warning: string;
    staggerHint: string;
    loadError: string;
    affected: (count: number) => string;
    previewHeader: (count: number) => string;
    confirmMessage: (count: number) => string;
    confirmAcceptLabel?: string;
    executeLabel: (count: number) => string;
  }
> = {
  word: {
    warning: 'Bulk edits are permanent and cannot be undone. Export a complete backup first.',
    staggerHint: "Spreads cards out over time — every N cards get an extra day added to their due date, so reviews don't all land on the same day.",
    loadError: 'Could not load cards.',
    affected: (count) => `${formatNumber(count)} ${pluralise(count, 'card')} affected.`,
    previewHeader: (count) => `Preview — ${formatNumber(count)} card(s)`,
    confirmMessage: (count) => `This will affect ${formatNumber(count)} card(s). Are you sure?`,
    executeLabel: (count) => `Execute (${formatNumber(count)} cards)`,
  },
  kanji: {
    warning: 'Bulk edits to kanji cards are permanent and cannot be undone.',
    staggerHint: "Every N cards will get an extra day added to their due date, so reviews don't all land on the same day.",
    loadError: 'Could not load kanji.',
    affected: (count) => `${formatNumber(count)} kanji ${pluralise(count, 'card')} affected.`,
    previewHeader: (count) => `Preview: ${formatNumber(count)} kanji`,
    confirmMessage: (count) => `${formatNumber(count)} kanji ${pluralise(count, 'card')} will be changed. This cannot be undone.`,
    confirmAcceptLabel: 'Apply',
    executeLabel: (count) => `Apply to ${formatNumber(count)} kanji`,
  },
};

export function emptyMassActionForm(): MassActionForm {
  return {
    states: [],
    dateType: '',
    dateFrom: null,
    dateTo: null,
    minLapses: null,
    maxLapses: null,
    action: null,
    targetState: null,
    pushDays: 1,
    staggerBatchSize: null,
  };
}

export function massActionRequest(form: MassActionForm, offset = 0, limit = 50): MassActionRequest {
  const request: MassActionRequest = { action: form.action!, offset, limit };
  if (form.states.length > 0) request.stateFilter = form.states;
  if (form.dateType) {
    request.dateType = form.dateType;
    if (form.dateFrom) request.dateFrom = formatDateAsYyyyMmDd(form.dateFrom);
    if (form.dateTo) request.dateTo = formatDateAsYyyyMmDd(form.dateTo);
  }
  if (form.minLapses != null) request.minLapses = form.minLapses;
  if (form.maxLapses != null) request.maxLapses = form.maxLapses;
  if (form.action === 'change-state' && form.targetState != null) request.targetState = form.targetState;
  if (form.action === 'push-due') {
    if (form.pushDays != null) request.pushDays = form.pushDays;
    if (form.staggerBatchSize && form.staggerBatchSize > 0) request.staggerBatchSize = form.staggerBatchSize;
  }
  return request;
}

export function massActionHasFilter(form: MassActionForm): boolean {
  return form.states.length > 0 || (!!form.dateType && (!!form.dateFrom || !!form.dateTo)) || form.minLapses != null || form.maxLapses != null;
}

/** The server refuses these without a filter. */
export function massActionNeedsFilter(action: MassAction | null): boolean {
  return action === 'reset-schedule' || action === 'restore-state' || action === 'delete-cards';
}

export function massActionIssue(form: MassActionForm): string | null {
  if (form.dateType && form.dateFrom && form.dateTo && form.dateFrom > form.dateTo) return 'The start date is after the end date.';
  if (form.minLapses != null && form.maxLapses != null && form.minLapses > form.maxLapses) return 'The minimum lapses exceed the maximum.';
  if (massActionNeedsFilter(form.action) && !massActionHasFilter(form)) return 'Choose at least one filter for this action.';
  return null;
}

export function massActionCanPreview(form: MassActionForm): boolean {
  if (!form.action || massActionIssue(form)) return false;
  if (form.action === 'change-state') return form.targetState != null;
  if (form.action === 'push-due') return form.pushDays != null && form.pushDays !== 0;
  return true;
}

export function pushedDueDate(due: string | Date, pushDays: number, staggerBatchSize: number | null | undefined, index: number): Date {
  const result = new Date(due);
  let days = pushDays;
  if (staggerBatchSize && staggerBatchSize > 0) days += Math.floor(index / staggerBatchSize);
  result.setDate(result.getDate() + days);
  return result;
}
