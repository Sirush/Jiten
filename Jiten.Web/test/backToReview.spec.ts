import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';

const storage = new Map<string, string>();
let standalone = true;

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('useNuxtApp', () => ({ $api: vi.fn(() => Promise.resolve({})) }));
vi.stubGlobal('localStorage', {
  getItem: (key: string) => storage.get(key) ?? null,
  setItem: (key: string, value: string) => storage.set(key, value),
  removeItem: (key: string) => storage.delete(key),
});
vi.stubGlobal('window', { navigator: {}, matchMedia: () => ({ matches: standalone }) });
vi.mock('~/stores/authStore', () => ({ useAuthStore: () => ({ user: { id: 'u1' } }) }));

const { useSrsStore } = await import('../app/stores/srsStore');
const { useBackToReview } = await import('../app/composables/useBackToReview');

function saveSession(savedAt: number, overrides: Record<string, unknown> = {}) {
  storage.set('srs-session:v2:u1', JSON.stringify({ version: 2, savedAt, sessionMode: 'Kanji', currentBatch: [{}], currentCardIndex: 0, ...overrides }));
}

describe('back to review', () => {
  beforeEach(() => {
    storage.clear();
    standalone = true;
    setActivePinia(createPinia());
  });

  it('links to the saved session in its own mode', () => {
    saveSession(Date.now());
    const { target, refresh } = useBackToReview();
    refresh();
    expect(target.value).toEqual({ path: '/srs/study', query: { mode: 'kanji' } });
  });

  it('stays hidden in a normal browser tab', () => {
    standalone = false;
    saveSession(Date.now());
    const { target, refresh } = useBackToReview();
    refresh();
    expect(target.value).toBeNull();
  });

  it('stays hidden without a session, or with one too old to resume', () => {
    const { target, refresh } = useBackToReview();
    refresh();
    expect(target.value).toBeNull();

    saveSession(Date.now() - 3 * 60 * 60 * 1000);
    refresh();
    expect(target.value).toBeNull();
  });

  it('stays dismissed until the session is saved again', () => {
    const now = Date.now();
    saveSession(now);
    const { target, refresh, dismiss } = useBackToReview();
    refresh();
    dismiss();
    refresh();
    expect(target.value).toBeNull();

    saveSession(now + 1);
    refresh();
    expect(target.value).not.toBeNull();
  });

  it('only peeks, leaving the saved session in place', () => {
    saveSession(Date.now());
    expect(useSrsStore().peekResumableSession()).toMatchObject({ mode: 'Kanji' });
    expect(storage.has('srs-session:v2:u1')).toBe(true);
  });
});
