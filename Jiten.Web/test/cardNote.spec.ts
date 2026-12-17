import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CardType, type StudyCardDto, type StudyKanjiCardDto } from '../app/types';

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});

const calls: { path: string; method: string; body?: Record<string, unknown> }[] = [];
let failNote = false;

const $api = vi.fn((path: string, opts?: { method?: string; body?: Record<string, unknown> }) => {
  const method = opts?.method ?? 'GET';
  calls.push({ path, method, body: opts?.body });
  if (path === 'srs/card-examples') return Promise.resolve({ examples: {} });
  if (path.startsWith('user/custom-meanings/')) {
    if (failNote) return Promise.reject(new Error('offline'));
    return Promise.resolve({ wordId: 1, text: null, cardNote: opts?.body?.cardNote || null });
  }
  return Promise.resolve({});
});
vi.stubGlobal('useNuxtApp', () => ({ $api }));

vi.mock('~/stores/authStore', () => ({ useAuthStore: () => ({ user: { id: 'u' } }) }));

const { useSrsStore } = await import('../app/stores/srsStore');

const card = (wordId: number, readingIndex: number) => ({ wordId, readingIndex, wordText: 'x', isNewCard: false, lapses: 0 }) as unknown as StudyCardDto;

describe('saveWordNotes', () => {
  beforeEach(() => {
    calls.length = 0;
    failNote = false;
    setActivePinia(createPinia());
  });

  it('updates every queued card of the word and no other word', async () => {
    const store = useSrsStore();
    store.currentBatch = [card(1, 0), card(1, 1), card(2, 0), card(1, 0)];

    await store.saveWordNotes(1, { cardNote: 'hint' });

    expect(store.currentBatch.map((c) => (c as StudyCardDto).cardNote)).toEqual(['hint', 'hint', undefined, 'hint']);
  });

  it('clears the note when the text is empty', async () => {
    const store = useSrsStore();
    store.currentBatch = [{ ...card(1, 0), cardNote: 'hint' }];

    await store.saveWordNotes(1, { cardNote: '' });

    expect((store.currentBatch[0] as StudyCardDto).cardNote).toBeNull();
  });

  it('leaves the card note alone when only the meaning is saved', async () => {
    const store = useSrsStore();
    store.currentBatch = [{ ...card(1, 0), cardNote: 'hint' }];

    await store.saveWordNotes(1, { text: 'meaning' });

    expect((store.currentBatch[0] as StudyCardDto).cardNote).toBe('hint');
  });

  it('never writes the study settings', async () => {
    await useSrsStore().saveWordNotes(1, { cardNote: 'hint' });

    expect(calls.map((c) => c.path)).toEqual(['user/custom-meanings/1']);
  });

  it('keeps the old note when the save fails', async () => {
    failNote = true;
    const store = useSrsStore();
    store.currentBatch = [{ ...card(1, 0), cardNote: 'old' }];

    await expect(store.saveWordNotes(1, { cardNote: 'new' })).rejects.toThrow('offline');

    expect((store.currentBatch[0] as StudyCardDto).cardNote).toBe('old');
  });
});

describe('syncKanjiCardNote', () => {
  const kanjiCard = (character: string, cardNote: string | null) => ({ cardType: CardType.Kanji, character, cardNote }) as unknown as StudyKanjiCardDto;

  beforeEach(() => setActivePinia(createPinia()));

  it('updates and persists the queued card of that kanji only', () => {
    const store = useSrsStore();
    store.currentBatch = [kanjiCard('未', 'old'), kanjiCard('末', 'other')];
    const setItem = vi.fn();
    vi.stubGlobal('window', {});
    vi.stubGlobal('localStorage', { setItem });

    store.syncKanjiCardNote('未', 'new');
    store.syncKanjiCardNote('未', 'new');

    expect(store.currentBatch.map((c) => c.cardNote)).toEqual(['new', 'other']);
    expect(setItem).toHaveBeenCalledTimes(1);
    expect(setItem.mock.calls[0]![1]).toContain('"cardNote":"new"');
  });
});

describe('isNoteEditorOpen', () => {
  beforeEach(() => setActivePinia(createPinia()));

  it('stays true until every editor is closed', () => {
    const store = useSrsStore();
    store.setNoteEditorOpen('inline', true);
    store.setNoteEditorOpen('dialog', true);
    store.setNoteEditorOpen('dialog', false);
    expect(store.isNoteEditorOpen).toBe(true);

    store.setNoteEditorOpen('inline', false);
    expect(store.isNoteEditorOpen).toBe(false);
  });
});
