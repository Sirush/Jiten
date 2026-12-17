import { defineStore } from 'pinia';
import type { UserKanjiNoteDto } from '~/types';
import { useAuthStore } from '~/stores/authStore';

export const KANJI_KEYWORD_MAX_LENGTH = 40;
export const KANJI_NOTE_MAX_LENGTH = 500;

/** Read keywords through useKanjiKeywords(), which also loads them. */
export const useKanjiNoteStore = defineStore('kanjiNotes', () => {
  const authStore = useAuthStore();
  const { $api } = useNuxtApp();

  const keywords = ref<Record<string, string>>({});
  /** Null marks a kanji known to have no keyword and no notes. */
  const notes = ref<Record<string, UserKanjiNoteDto | null>>({});
  let keywordsRequest: Promise<void> | null = null;
  const noteRequests = new Map<string, Promise<void>>();

  function reset() {
    keywords.value = {};
    notes.value = {};
    keywordsRequest = null;
    noteRequests.clear();
  }

  watch(
    () => authStore.isAuthenticated,
    (authenticated) => {
      if (!authenticated) reset();
    }
  );

  function loadKeywords(): Promise<void> {
    if (!authStore.isAuthenticated) return Promise.resolve();
    keywordsRequest ??= $api<Record<string, string>>('user/kanji-keywords')
      .then((map) => {
        keywords.value = map ?? {};
      })
      .catch(() => {
        keywordsRequest = null;
      });
    return keywordsRequest;
  }

  function loadNote(character: string): Promise<void> {
    if (!authStore.isAuthenticated || character in notes.value) return Promise.resolve();
    let request = noteRequests.get(character);
    if (!request) {
      request = $api<UserKanjiNoteDto | null>(`user/kanji-notes/${encodeURIComponent(character)}`)
        .then((dto) => store(character, dto || null))
        .catch(() => {})
        .finally(() => noteRequests.delete(character));
      noteRequests.set(character, request);
    }
    return request;
  }

  function store(character: string, dto: UserKanjiNoteDto | null) {
    notes.value = { ...notes.value, [character]: dto };
    const { [character]: _previous, ...others } = keywords.value;
    keywords.value = dto?.keyword ? { ...others, [character]: dto.keyword } : others;
  }

  /** Empty fields are cleared; all empty removes the entry. */
  const save = (character: string, keyword: string, text: string, cardNote: string) => put(character, { keyword, text, cardNote });

  /** Leaves the keyword and the mnemonic unchanged. */
  const saveCardNote = (character: string, cardNote: string) => put(character, { cardNote });

  async function put(character: string, body: { keyword?: string; text?: string; cardNote: string }) {
    const dto = await $api<UserKanjiNoteDto | null>(`user/kanji-notes/${encodeURIComponent(character)}`, {
      method: 'PUT',
      body,
    });
    store(character, dto || null);
  }

  return { keywords, notes, loadKeywords, loadNote, save, saveCardNote };
});
