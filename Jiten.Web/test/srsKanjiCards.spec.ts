import { describe, expect, it } from 'vitest';
import { CardArchiveReason, FsrsRating, FsrsState, SortOrder } from '../app/types';
import type { CardStateCountsDto, KanjiCardListItemDto, KanjiCardStatsResponseDto } from '../app/types';
import { cardIsLeech } from '../app/utils/leech';
import { pluralise } from '../app/utils/pluralise';
import { archiveMeta, archiveReasonText } from '../app/utils/srsCardArchive';
import { RECENTLY_REMOVED_LOCATION, cardMenuActions, cardOptimisticPatch, forgetCardConfirm, resetScheduleConfirm } from '../app/utils/srsCardActions';
import { formatReviewDuration, formatReviewStability, formatStability, relativeDue, reviewRatingLabel } from '../app/utils/srsCardFormat';
import { CARD_STATE_CHIPS, cardChips, cardChipsWithCounts, cardIsDue, countCardChips, moveChipCounts, scheduledDue } from '../app/utils/srsCardChips';
import { kanjiCardIsDue, kanjiCardListQuery, kanjiChipCounts, kanjiChipFilter } from '../app/utils/srsKanjiCards';
import {
  emptyMassActionForm,
  massActionCanPreview,
  massActionDescription,
  massActionHasFilter,
  massActionIssue,
  massActionNote,
  massActionOptions,
  massActionRequest,
  massDateTypeOptions,
  massLapseFilters,
  massStateOptions,
  pushedDueDate,
} from '../app/utils/srsMassActions';

function card(overrides: Partial<KanjiCardListItemDto> = {}): KanjiCardListItemDto {
  return {
    cardId: 1,
    character: '日',
    state: FsrsState.Review,
    due: '2026-11-20T10:00:00Z',
    lastReview: '2026-11-10T10:00:00Z',
    stability: 5,
    difficulty: 4,
    lapses: 0,
    createdAt: '2026-10-01T10:00:00Z',
    meanings: ['day'],
    grade: 1,
    jlptLevel: 5,
    ...overrides,
  };
}

describe('kanji card chips', () => {
  const options = { leechThreshold: 8, today: '2026-11-22' };

  it('serves all with no filter', () => {
    expect(kanjiChipFilter('all', options)).toEqual({});
  });

  it('serves due as active states due up to today', () => {
    expect(kanjiChipFilter('due', options)).toEqual({
      stateFilter: [FsrsState.Learning, FsrsState.Review, FsrsState.Relearning],
      dateType: 'due',
      dateTo: '2026-11-22',
    });
  });

  it('serves leeches as lapses at the threshold, excluding mastered and blacklisted', () => {
    const filter = kanjiChipFilter('leech', options);
    expect(filter.minLapses).toBe(8);
    expect(filter.stateFilter).toEqual([FsrsState.Learning, FsrsState.Review, FsrsState.Relearning, FsrsState.Suspended]);
  });

  it('serves a state chip as that state', () => {
    expect(kanjiChipFilter(FsrsState.Mastered, options)).toEqual({ stateFilter: [FsrsState.Mastered] });
  });

  it('builds the list query with sort, search and paging', () => {
    const query = kanjiCardListQuery({
      chip: FsrsState.Suspended,
      leechThreshold: 8,
      today: '2026-11-22',
      search: '  day ',
      sortBy: 'lapses',
      sortAsc: false,
      page: 3,
      pageSize: 50,
    });
    expect(query).toMatchObject({
      stateFilter: [FsrsState.Suspended],
      sortBy: 'lapses',
      sortOrder: SortOrder.Descending,
      search: 'day',
      offset: 100,
      limit: 50,
    });
  });

  it('drops an empty search', () => {
    const query = kanjiCardListQuery({ chip: 'all', leechThreshold: 8, today: '2026-11-22', search: ' ', sortBy: 'due', sortAsc: true, page: 1, pageSize: 50 });
    expect(query.search).toBeUndefined();
    expect(query.sortOrder).toBe(SortOrder.Ascending);
  });

  it('counts review as young plus mature and leeches as active plus suspended', () => {
    const stateCounts: CardStateCountsDto = { new: 0, learning: 4, relearning: 2, young: 10, mature: 20, suspended: 1, mastered: 3, blacklisted: 0, total: 40 };
    const leeches: KanjiCardStatsResponseDto['leeches'] = { threshold: 8, active: 2, suspended: 1, recovered: 5, top: [] };
    const counts = kanjiChipCounts({ stateCounts, dueCount: 7, leeches });
    expect(counts.all).toBe(40);
    expect(counts[FsrsState.Review]).toBe(30);
    expect(counts.due).toBe(7);
    expect(counts.leech).toBe(3);
  });

  it('counts a kanji due later today as due', () => {
    const now = new Date(2026, 10, 22, 9, 0);
    expect(kanjiCardIsDue(card({ due: new Date(2026, 10, 22, 21, 0).toISOString() }), now)).toBe(true);
    expect(kanjiCardIsDue(card({ due: new Date(2026, 10, 23, 1, 0).toISOString() }), now)).toBe(false);
    expect(kanjiCardIsDue(card({ due: new Date(2026, 10, 21).toISOString(), state: FsrsState.Suspended }), now)).toBe(false);
  });

  it('shows a count only above zero, and hides leeches when asked', () => {
    const chips = cardChipsWithCounts({ all: 1200, due: 0, leech: 3 }, String, { showLeech: true });
    expect(chips.map((c) => c.key)).toEqual(CARD_STATE_CHIPS.map((c) => c.key));
    expect(chips.find((c) => c.key === 'all')?.count).toBe('1200');
    expect(chips.find((c) => c.key === 'due')?.count).toBeNull();
    expect(chips.find((c) => c.key === FsrsState.Learning)?.count).toBeNull();
    expect(cardChipsWithCounts(null, String, { showLeech: false }).some((c) => c.key === 'leech')).toBe(false);
  });
});

describe('kanji card leeches', () => {
  it('flags lapses at the threshold below mature stability', () => {
    expect(cardIsLeech(card({ lapses: 8, stability: 3 }), 8)).toBe(true);
    expect(cardIsLeech(card({ lapses: 7, stability: 3 }), 8)).toBe(false);
    expect(cardIsLeech(card({ lapses: 9, stability: 30 }), 8)).toBe(false);
  });

  it('never flags mastered or blacklisted cards, or any card when the threshold is off', () => {
    expect(cardIsLeech(card({ lapses: 9, state: FsrsState.Mastered }), 8)).toBe(false);
    expect(cardIsLeech(card({ lapses: 9, state: FsrsState.Blacklisted }), 8)).toBe(false);
    expect(cardIsLeech(card({ lapses: 9 }), 0)).toBe(false);
  });
});

describe('kanji card menu', () => {
  it('offers the reverse of the current hold first', () => {
    expect(cardMenuActions(card({ state: FsrsState.Mastered })).slice(0, 3)).toEqual(['neverForget-remove', 'suspend-add', 'blacklist-add']);
    expect(cardMenuActions(card({ state: FsrsState.Blacklisted })).slice(0, 3)).toEqual(['blacklist-remove', 'neverForget-add', 'suspend-add']);
    expect(cardMenuActions(card({ state: FsrsState.Suspended })).slice(0, 3)).toEqual(['suspend-remove', 'neverForget-add', 'blacklist-add']);
    expect(cardMenuActions(card()).slice(0, 3)).toEqual(['neverForget-add', 'suspend-add', 'blacklist-add']);
  });

  it('offers clear lapses only with lapses, and always list, reset and forget', () => {
    expect(cardMenuActions(card({ lapses: 0 }))).not.toContain('clear-lapses');
    const withLapses = cardMenuActions(card({ lapses: 2 }));
    expect(withLapses).toContain('clear-lapses');
    expect(withLapses.slice(-3)).toEqual(['clear-lapses', 'reset-schedule', 'forget']);
    expect(withLapses).toContain('add-to-list');
  });
});

describe('card confirmations', () => {
  it('names the card and where its removed history lives', () => {
    const accept = () => {};
    const kanji = forgetCardConfirm('日', RECENTLY_REMOVED_LOCATION.kanji, accept);
    expect(kanji.message).toContain('"日"');
    expect(kanji.message).toContain('with Kanji selected');
    expect(kanji.accept).toBe(accept);
    expect(forgetCardConfirm('猫', RECENTLY_REMOVED_LOCATION.word, accept).message).toMatch(/in your vocabulary settings\.$/);
    expect(resetScheduleConfirm('日', accept)).toMatchObject({ header: 'Reset Schedule', icon: 'pi pi-history' });
  });
});

describe('local chip counts', () => {
  const now = new Date('2026-11-22T12:00:00Z');

  it('places a card in all, its state, and due and leech when they apply', () => {
    expect(cardChips(card({ lapses: 8, stability: 3 }), true, 8)).toEqual(['all', FsrsState.Review, 'due', 'leech']);
    expect(cardChips(card({ state: FsrsState.Mastered, lapses: 8, stability: 3 }), false, 8)).toEqual(['all', FsrsState.Mastered]);
  });

  it('treats only active cards due by the cutoff as due', () => {
    expect(cardIsDue(card({ due: '2026-11-22T11:00:00Z' }), now)).toBe(true);
    expect(cardIsDue(card({ due: '2026-11-22T13:00:00Z' }), now)).toBe(false);
    expect(cardIsDue(card({ due: '2026-11-22T11:00:00Z', state: FsrsState.Suspended }), now)).toBe(false);
  });

  it('drops the due date of a card that is out of study', () => {
    expect(scheduledDue(card({ due: '2026-11-22T11:00:00Z' }))).toBe('2026-11-22T11:00:00Z');
    for (const state of [FsrsState.Mastered, FsrsState.Blacklisted, FsrsState.Suspended]) {
      expect(scheduledDue(card({ due: '2026-11-22T11:00:00Z', state }))).toBeNull();
    }
  });

  it('counts every chip from the cards', () => {
    const cards = [card({ lapses: 9, stability: 1 }), card({ state: FsrsState.Suspended, lapses: 9, stability: 1 }), card({ state: FsrsState.Learning })];
    const counts = countCardChips(cards, (c) => c.state === FsrsState.Learning, 8);
    expect(counts).toMatchObject({
      all: 3,
      due: 1,
      leech: 2,
      [FsrsState.Review]: 1,
      [FsrsState.Suspended]: 1,
      [FsrsState.Learning]: 1,
      [FsrsState.Mastered]: 0,
    });
  });

  it('moves a card between chips and leaves chips without a count alone', () => {
    const counts = { all: 10, due: null, leech: 2, [FsrsState.Review]: 6, [FsrsState.Suspended]: 1 };
    const moved = moveChipCounts(counts, ['all', FsrsState.Review, 'due', 'leech'], ['all', FsrsState.Suspended, 'leech']);
    expect(moved).toEqual({ all: 10, due: null, leech: 2, [FsrsState.Review]: 5, [FsrsState.Suspended]: 2 });
    expect(moveChipCounts(counts, ['all', FsrsState.Review], [])).toMatchObject({ all: 9, [FsrsState.Review]: 5 });
    expect(moveChipCounts({ all: 0 }, ['all'], []).all).toBe(0);
  });
});

describe('card optimistic patch', () => {
  const now = new Date('2026-11-22T12:00:00Z');

  it('moves a held card back to review when it has stability, else learning', () => {
    expect(cardOptimisticPatch({ stability: 4 }, 'suspend-remove', now)).toEqual({ state: FsrsState.Review, due: now.toISOString() });
    expect(cardOptimisticPatch({ stability: null }, 'blacklist-remove', now).state).toBe(FsrsState.Learning);
  });

  it('clears scheduling on reset and only lapses on clear lapses', () => {
    expect(cardOptimisticPatch({ stability: 4 }, 'reset-schedule', now)).toMatchObject({
      state: FsrsState.Learning,
      stability: null,
      lapses: 0,
      lastReview: null,
    });
    expect(cardOptimisticPatch({ stability: 4 }, 'clear-lapses', now)).toEqual({ lapses: 0 });
  });

  it('sets the held states directly', () => {
    expect(cardOptimisticPatch({ stability: 1 }, 'neverForget-add', now)).toEqual({ state: FsrsState.Mastered });
    expect(cardOptimisticPatch({ stability: 1 }, 'suspend-add', now)).toEqual({ state: FsrsState.Suspended });
    expect(cardOptimisticPatch({ stability: 1 }, 'blacklist-add', now)).toEqual({ state: FsrsState.Blacklisted });
  });
});

describe('kanji mass actions', () => {
  it('sends only the filters that are set', () => {
    const form = emptyMassActionForm();
    form.action = 'clear-lapses';
    expect(massActionRequest(form)).toEqual({ action: 'clear-lapses', offset: 0, limit: 50 });
  });

  it('sends states, last-review dates and lapse limits', () => {
    const form = emptyMassActionForm();
    form.action = 'restore-state';
    form.states = [FsrsState.Suspended];
    form.dateType = 'lastReview';
    form.dateFrom = new Date(2026, 0, 5);
    form.dateTo = new Date(2026, 10, 22);
    form.minLapses = 1;
    form.maxLapses = 4;
    expect(massActionRequest(form, 50, 50)).toEqual({
      action: 'restore-state',
      offset: 50,
      limit: 50,
      stateFilter: [FsrsState.Suspended],
      dateType: 'lastReview',
      dateFrom: '2026-01-05',
      dateTo: '2026-11-22',
      minLapses: 1,
      maxLapses: 4,
    });
  });

  it('ignores dates while no date type is chosen', () => {
    const form = emptyMassActionForm();
    form.action = 'clear-lapses';
    form.dateFrom = new Date(2026, 0, 5);
    expect(massActionRequest(form).dateFrom).toBeUndefined();
  });

  it('sends the target state, push days and stagger only for their action', () => {
    const form = emptyMassActionForm();
    form.action = 'push-due';
    form.pushDays = -3;
    form.staggerBatchSize = 20;
    form.targetState = FsrsState.Mastered;
    const push = massActionRequest(form);
    expect(push).toMatchObject({ pushDays: -3, staggerBatchSize: 20 });
    expect(push.targetState).toBeUndefined();

    form.action = 'change-state';
    const change = massActionRequest(form);
    expect(change.targetState).toBe(FsrsState.Mastered);
    expect(change.pushDays).toBeUndefined();
  });

  it('counts a date type without dates as no filter, as the server does', () => {
    const form = emptyMassActionForm();
    form.dateType = 'due';
    expect(massActionHasFilter(form)).toBe(false);
    form.dateTo = new Date();
    expect(massActionHasFilter(form)).toBe(true);
    form.dateType = '';
    expect(massActionHasFilter(form)).toBe(false);
    form.minLapses = 0;
    expect(massActionHasFilter(form)).toBe(true);
  });

  it('requires a filter for reset, restore and delete only', () => {
    const form = emptyMassActionForm();
    form.action = 'reset-schedule';
    expect(massActionIssue(form)).toBe('Choose at least one filter for this action.');
    expect(massActionCanPreview(form)).toBe(false);
    form.states = [FsrsState.Learning];
    expect(massActionCanPreview(form)).toBe(true);

    const clear = emptyMassActionForm();
    clear.action = 'clear-lapses';
    expect(massActionCanPreview(clear)).toBe(true);

    const remove = emptyMassActionForm();
    remove.action = 'delete-cards';
    expect(massActionCanPreview(remove)).toBe(false);
  });

  it('offers last-review dates and lapse limits for kanji only', () => {
    expect(massDateTypeOptions('kanji').map((o) => o.value)).toContain('lastReview');
    expect(massDateTypeOptions('word').map((o) => o.value)).toEqual(['', 'created', 'due']);
    expect(massLapseFilters('kanji')).toBe(true);
    expect(massLapseFilters('word')).toBe(false);
  });

  it('explains word actions and keeps kanji free of those notes', () => {
    expect(massActionNote('word', 'delete-cards')?.severity).toBe('warn');
    expect(massActionNote('word', 'reset-schedule')?.severity).toBe('info');
    expect(massActionNote('kanji', 'reset-schedule')).toBeNull();
    expect(massActionNote('word', null)).toBeNull();
  });

  it('blocks inverted ranges', () => {
    const form = emptyMassActionForm();
    form.action = 'clear-lapses';
    form.minLapses = 5;
    form.maxLapses = 2;
    expect(massActionIssue(form)).toBe('The minimum lapses exceed the maximum.');
    form.minLapses = null;
    form.maxLapses = null;
    form.dateType = 'created';
    form.dateFrom = new Date(2026, 5, 1);
    form.dateTo = new Date(2026, 1, 1);
    expect(massActionIssue(form)).toBe('The start date is after the end date.');
    expect(massActionCanPreview(form)).toBe(false);
  });

  it('needs a target state to change state and non-zero days to push', () => {
    const form = emptyMassActionForm();
    form.action = 'change-state';
    expect(massActionCanPreview(form)).toBe(false);
    form.targetState = FsrsState.Suspended;
    expect(massActionCanPreview(form)).toBe(true);

    form.action = 'push-due';
    form.pushDays = 0;
    expect(massActionCanPreview(form)).toBe(false);
    form.pushDays = 2;
    expect(massActionCanPreview(form)).toBe(true);
  });

  it('describes what restore does to kanji with and without scheduling', () => {
    const form = emptyMassActionForm();
    form.action = 'restore-state';
    const text = massActionDescription('kanji', form);
    expect(text).toContain('return to Review');
    expect(text).toContain('return to Learning');
  });

  it('keeps each card type its own wording', () => {
    const form = { action: 'change-state' as const, targetState: FsrsState.Mastered, pushDays: null, staggerBatchSize: null };
    expect(massActionDescription('kanji', form)).toBe('Change all matching kanji to "Mastered"');
    expect(massActionDescription('word', form)).toBe('Change all matching cards to "Mastered"');
    expect(massActionDescription('word', { ...form, action: 'delete-cards' })).toContain('Recently Removed');
    expect(massActionDescription('kanji', { ...form, action: 'delete-cards' })).toBe('');
  });

  it('offers kanji neither New cards nor deletion', () => {
    expect(massStateOptions('kanji').map((o) => o.value)).not.toContain(FsrsState.New);
    expect(massStateOptions('word').map((o) => o.value)).toContain(FsrsState.New);
    expect(massActionOptions('kanji').map((o) => o.value)).not.toContain('delete-cards');
    expect(massActionOptions('word').map((o) => o.value)).toContain('delete-cards');
  });

  it('describes a push with its stagger', () => {
    const form = emptyMassActionForm();
    form.action = 'push-due';
    form.pushDays = 1;
    form.staggerBatchSize = 25;
    expect(massActionDescription('kanji', form)).toBe('Push due date by 1 day, staggered in batches of 25');
  });

  it('adds a day per stagger batch to the pushed due date', () => {
    const due = '2026-11-20T10:00:00';
    expect(pushedDueDate(due, 2, null, 120).getDate()).toBe(22);
    expect(pushedDueDate(due, 2, 50, 0).getDate()).toBe(22);
    expect(pushedDueDate(due, 2, 50, 49).getDate()).toBe(22);
    expect(pushedDueDate(due, 2, 50, 50).getDate()).toBe(23);
    expect(pushedDueDate(due, 2, 50, 120).getDate()).toBe(24);
  });
});

describe('kanji archive rows', () => {
  it('reads a forgotten kanji with its review count', () => {
    const meta = archiveMeta(archiveReasonText(CardArchiveReason.Forget, 'kanji'), '5 Nov 2026', 1, (n) => String(n));
    expect(meta).toBe('You clicked forget on this kanji · 5 Nov 2026 · 1 review');
  });

  it('falls back to a plain reason', () => {
    expect(archiveMeta(archiveReasonText(CardArchiveReason.Unknown, 'kanji'), '5 Nov 2026', 12, (n) => String(n))).toBe('Removed · 5 Nov 2026 · 12 reviews');
  });

  it('names the covering spelling of a replaced word card', () => {
    expect(archiveReasonText(CardArchiveReason.KanaRedundancy, 'card', '日本')).toBe('Replaced by 日本');
    expect(archiveReasonText(CardArchiveReason.FormPrune, 'card')).toBe('Replaced by another spelling');
  });
});

describe('shared card formatting', () => {
  const now = new Date('2026-11-22T12:00:00Z');

  it('reads overdue and upcoming due dates', () => {
    expect(relativeDue('2026-11-22T11:00:00Z', now)).toEqual({ text: 'Overdue 1d', severity: 'overdue' });
    expect(relativeDue('2026-11-23T13:00:00Z', now).text).toBe('Tomorrow');
    expect(relativeDue('2026-12-02T12:00:00Z', now).text).toBe('In 1w');
    expect(relativeDue(null, now)).toEqual({ text: '-', severity: 'none' });
  });

  it('rounds stability in review history and keeps a decimal in card lists', () => {
    expect(formatReviewStability(0.5)).toBe('12h');
    expect(formatReviewStability(12.4)).toBe('12d');
    expect(formatReviewStability(45)).toBe('1.5mo');
    expect(formatReviewStability(null)).toBe('-');
    expect(formatStability(12.4)).toBe('12.4d');
    expect(formatStability(400)).toBe('1.1y');
  });

  it('formats a review duration and labels ratings', () => {
    expect(formatReviewDuration(2500)).toBe('2.5s');
    expect(reviewRatingLabel(FsrsRating.Again)).toBe('Again');
    expect(reviewRatingLabel(FsrsRating.Easy)).toBe('Easy');
  });

  it('pluralises', () => {
    expect(pluralise(1, 'review')).toBe('review');
    expect(pluralise(2, 'review')).toBe('reviews');
    expect(pluralise(0, 'entry', 'entries')).toBe('entries');
  });
});
