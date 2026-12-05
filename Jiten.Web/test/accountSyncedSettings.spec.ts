import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { nextTick, ref } from 'vue';
import { REFRESH_AFTER_MS, SAVE_DEBOUNCE_MS, createAccountSyncedSettings } from '~/utils/accountSyncedSettings';

function setup(options: { canSave?: () => boolean; put?: () => Promise<unknown> } = {}) {
  const value = ref(1);
  const fetch = vi.fn(async () => ({ value: 5 }));
  const put = vi.fn(options.put ?? (async () => undefined));
  const sync = createAccountSyncedSettings({ label: 'test settings', snapshotKey: () => String(value.value), fetch, put, canSave: options.canSave });
  const load = () =>
    sync.init((remote) => {
      value.value = remote.value;
      sync.markSynced();
      return 'loaded';
    });
  return { value, fetch, put, sync, load };
}

async function edit(target: { value: number }, next: number) {
  target.value = next;
  await nextTick();
}

describe('createAccountSyncedSettings', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.setSystemTime(1_000_000);
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('loads once, applies the remote state and passes on what the loader returns', async () => {
    const { value, fetch, sync, load } = setup();
    const [first, second] = await Promise.all([load(), load()]);
    expect(first).toBe('loaded');
    expect(second).toBeUndefined();
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(value.value).toBe(5);
    expect(sync.status.value).toBe('ready');
  });

  it('applying the remote state does not save it back', async () => {
    const { put, load } = setup();
    await load();
    await nextTick();
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS * 2);
    expect(put).not.toHaveBeenCalled();
  });

  it('debounces a burst of edits into one save', async () => {
    const { value, put, sync, load } = setup();
    await load();
    await edit(value, 6);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS - 1);
    await edit(value, 7);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS - 1);
    expect(put).not.toHaveBeenCalled();
    expect(sync.hasPendingSave()).toBe(true);
    await vi.advanceTimersByTimeAsync(1);
    expect(put).toHaveBeenCalledTimes(1);
    expect(sync.saveState.value).toBe('saved');
  });

  it('skips the save when the edit returns to the synced state', async () => {
    const { value, put, load } = setup();
    await load();
    await edit(value, 6);
    await edit(value, 5);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    expect(put).not.toHaveBeenCalled();
  });

  it('never saves while canSave says no', async () => {
    const { value, put, sync, load } = setup({ canSave: () => false });
    await load();
    await edit(value, 6);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    await sync.saveNow();
    expect(put).not.toHaveBeenCalled();
  });

  it('marks a failed save and retries it on the next edit', async () => {
    vi.spyOn(console, 'error').mockImplementation(() => {});
    let fail = true;
    const { value, put, sync, load } = setup({
      put: async () => {
        if (fail) throw new Error('offline');
      },
    });
    await load();
    await edit(value, 6);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    expect(sync.saveState.value).toBe('error');
    fail = false;
    await edit(value, 7);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    expect(put).toHaveBeenCalledTimes(2);
    expect(sync.saveState.value).toBe('saved');
  });

  it('flushes a pending save at once', async () => {
    const { value, put, sync, load } = setup();
    await load();
    await edit(value, 6);
    await sync.flushPendingSave();
    expect(put).toHaveBeenCalledTimes(1);
    expect(sync.hasPendingSave()).toBe(false);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    expect(put).toHaveBeenCalledTimes(1);
  });

  it('refreshes only when stale, ready and with no save pending, unless forced', async () => {
    const { value, fetch, sync, load } = setup();
    const onFetched = vi.fn();
    await sync.refresh(onFetched);
    expect(fetch).not.toHaveBeenCalled();

    await load();
    await sync.refresh(onFetched);
    expect(fetch).toHaveBeenCalledTimes(1);
    expect(onFetched).not.toHaveBeenCalled();

    await sync.refresh(onFetched, true);
    expect(fetch).toHaveBeenCalledTimes(2);

    await edit(value, 6);
    vi.setSystemTime(Date.now() + REFRESH_AFTER_MS);
    await sync.refresh(onFetched, true);
    expect(fetch).toHaveBeenCalledTimes(2);

    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    await sync.refresh(onFetched);
    expect(fetch).toHaveBeenCalledTimes(3);
    expect(onFetched).toHaveBeenCalledTimes(2);
  });

  it('stops saving after a reset', async () => {
    const { value, put, sync, load } = setup();
    await load();
    await edit(value, 6);
    sync.reset();
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    await edit(value, 7);
    await vi.advanceTimersByTimeAsync(SAVE_DEBOUNCE_MS);
    expect(put).not.toHaveBeenCalled();
    expect(sync.status.value).toBe('idle');
  });
});
