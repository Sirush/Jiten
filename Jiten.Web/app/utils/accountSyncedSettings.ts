import { ref, watch } from 'vue';
import { onSettingChangedInOtherTab } from '~/utils/settingsTabSync';

export const SAVE_DEBOUNCE_MS = 800;
export const REFRESH_AFTER_MS = 60_000;

export type AccountSyncStatus = 'idle' | 'loading' | 'ready' | 'error';
export type AccountSaveState = 'saved' | 'saving' | 'error';

export interface AccountSyncedSettingsOptions<Remote> {
  label: string;
  snapshotKey: () => string;
  fetch: () => Promise<Remote>;
  put: () => Promise<unknown>;
  canSave?: () => boolean;
}

export function createAccountSyncedSettings<Remote>(options: AccountSyncedSettingsOptions<Remote>) {
  const status = ref<AccountSyncStatus>('idle');
  const saveState = ref<AccountSaveState>('saved');

  let lastSyncedKey = '';
  let lastFetchAt = 0;
  let saveTimer: ReturnType<typeof setTimeout> | null = null;
  let stopWatch: (() => void) | null = null;

  function markSynced() {
    lastSyncedKey = options.snapshotKey();
  }

  async function saveNow() {
    if (options.canSave && !options.canSave()) return;
    const key = options.snapshotKey();
    if (key === lastSyncedKey) return;

    saveState.value = 'saving';
    try {
      await options.put();
      lastSyncedKey = key;
      saveState.value = 'saved';
    } catch (error) {
      console.error(`Failed to save ${options.label}`, error);
      saveState.value = 'error';
    }
  }

  function scheduleSave() {
    if (saveTimer) clearTimeout(saveTimer);
    saveTimer = setTimeout(() => {
      saveTimer = null;
      saveNow();
    }, SAVE_DEBOUNCE_MS);
  }

  function hasPendingSave() {
    return saveTimer !== null;
  }

  async function flushPendingSave() {
    if (!saveTimer) return;
    clearTimeout(saveTimer);
    saveTimer = null;
    await saveNow();
  }

  function startWatching() {
    stopWatch?.();
    stopWatch = watch(
      options.snapshotKey,
      (key) => {
        if (key !== lastSyncedKey) scheduleSave();
      },
      { flush: 'post' }
    );
  }

  /** Resolves to what onLoaded returns, or undefined when a load is already running or the load failed. */
  async function init<R>(onLoaded: (remote: Remote) => R | Promise<R>): Promise<R | undefined> {
    if (status.value === 'loading') return undefined;
    status.value = 'loading';
    try {
      const remote = await options.fetch();
      lastFetchAt = Date.now();
      const result = await onLoaded(remote);
      status.value = 'ready';
      startWatching();
      return result;
    } catch (error) {
      console.error(`Failed to load ${options.label}`, error);
      status.value = 'error';
      return undefined;
    }
  }

  /** Picks up edits made on another device, unless this one has an edit still waiting to save. */
  async function refresh(onFetched: (remote: Remote) => void, force = false) {
    if (status.value !== 'ready' || saveTimer || (!force && Date.now() - lastFetchAt < REFRESH_AFTER_MS)) return;
    try {
      const remote = await options.fetch();
      lastFetchAt = Date.now();
      onFetched(remote);
    } catch (error) {
      console.error(`Failed to refresh ${options.label}`, error);
    }
  }

  function reset() {
    stopWatch?.();
    stopWatch = null;
    if (saveTimer) clearTimeout(saveTimer);
    saveTimer = null;
    lastSyncedKey = '';
    status.value = 'idle';
    saveState.value = 'saved';
  }

  /** The tab that made the change saves it; saving it again here would only repeat the same PUT. */
  function adoptOtherTabEdit() {
    if (status.value === 'ready' && !saveTimer) markSynced();
  }

  if (import.meta.client) onSettingChangedInOtherTab(adoptOtherTabEdit);

  return { status, saveState, markSynced, saveNow, hasPendingSave, flushPendingSave, init, refresh, reset };
}
