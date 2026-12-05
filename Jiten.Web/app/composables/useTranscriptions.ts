import { useToast } from 'primevue/usetoast';
import { showUndoToast, UNDO_VISIBLE_MS } from '~/composables/useMediaListSync';
import { isRateLimited } from '~/utils/isRateLimited';
import {
  describeTranscriptionRefusal,
  filenameFromContentDisposition,
  isUnfinished,
  mergeStatus,
  nextPollDelay,
  partRanges,
  POLL_MAX_IDS,
  POLL_MIN_MS,
  type PollOutcome,
  type TranscriptionFormat,
  type TranscriptionItem,
  type TranscriptionLimits,
  type TranscriptionListResponse,
  type TranscriptionRefusal,
  type TranscriptionStartResponse,
  type TranscriptionStatusResponse,
} from '~/utils/transcription';
import { AudioPreparationError, audioPreparationMessage, prepareAudio } from '~/utils/transcriptionAudio';

export type UploadStage = 'idle' | 'preparing' | 'uploading';

export function useTranscriptions() {
  const { $api } = useNuxtApp();
  const toast = useToast();

  const items = ref<TranscriptionItem[] | null>(null);
  const hasMore = ref(false);
  const limits = ref<TranscriptionLimits | null>(null);
  const loadFailed = ref(false);
  const loadingMore = ref(false);
  /** Rows whose deletion can still be undone: hidden at once, deleted on the server when the toast is gone. */
  const pendingDeletes = new Map<string, ReturnType<typeof setTimeout>>();
  const hiddenIds = ref(new Set<string>());

  const visibleItems = computed(() => (items.value ? items.value.filter((item) => !hiddenIds.value.has(item.id)) : null));

  function unhide(id: string) {
    const next = new Set(hiddenIds.value);
    next.delete(id);
    hiddenIds.value = next;
  }

  function merge(page: TranscriptionItem[]) {
    const fresh = new Map(page.map((item) => [item.id, item]));
    const known = new Set((items.value ?? []).map((item) => item.id));
    const added = page.filter((item) => !known.has(item.id));
    items.value = [...added, ...(items.value ?? []).map((item) => fresh.get(item.id) ?? item)];
  }

  async function load() {
    try {
      const page = await $api<TranscriptionListResponse>('transcriptions', { query: { offset: 0 } });
      limits.value = page.limits ?? limits.value;
      if (items.value === null) {
        items.value = page.items;
        hasMore.value = page.hasMore;
      } else {
        merge(page.items);
      }
      loadFailed.value = false;
    } catch {
      loadFailed.value = items.value === null;
    }
  }

  async function loadMore() {
    if (!items.value || loadingMore.value) return;
    loadingMore.value = true;
    try {
      const page = await $api<TranscriptionListResponse>('transcriptions', { query: { offset: items.value.length } });
      const known = new Set(items.value.map((item) => item.id));
      items.value = [...items.value, ...page.items.filter((item) => !known.has(item.id))];
      hasMore.value = page.hasMore;
    } catch {
      toast.add({ severity: 'error', summary: 'Transcriptions not loaded', detail: 'Try again in a moment.', life: 5000 });
    } finally {
      loadingMore.value = false;
    }
  }

  const unfinishedIds = computed(() =>
    (items.value ?? [])
      .filter((item) => isUnfinished(item.status))
      .map((item) => item.id)
      .slice(0, POLL_MAX_IDS)
  );

  let pollTimer: ReturnType<typeof setTimeout> | null = null;
  let pollDelay = POLL_MIN_MS;
  let lastPollAt = 0;
  let polling = false;

  function stopPolling() {
    if (pollTimer) clearTimeout(pollTimer);
    pollTimer = null;
  }

  function schedulePoll(delay = pollDelay) {
    stopPolling();
    if (!import.meta.client || polling || document.hidden || unfinishedIds.value.length === 0) return;
    pollTimer = setTimeout(() => void poll(), delay);
  }

  async function poll() {
    pollTimer = null;
    const ids = unfinishedIds.value;
    if (polling || ids.length === 0 || !items.value) return;
    polling = true;
    lastPollAt = Date.now();
    let outcome: PollOutcome = 'unchanged';
    try {
      const response = await $api<TranscriptionStatusResponse>('transcriptions/status', { query: { ids: ids.join(',') }, retry: 0 });
      if (items.value) {
        const merged = mergeStatus(items.value, ids, response.items);
        if (merged.changed) {
          items.value = merged.items;
          outcome = 'changed';
        }
      }
    } catch (error) {
      if (isRateLimited(error)) outcome = 'rate-limited';
    } finally {
      polling = false;
    }
    pollDelay = nextPollDelay(pollDelay, outcome);
    schedulePoll();
  }

  function restartPolling() {
    pollDelay = POLL_MIN_MS;
    schedulePoll();
  }

  function onVisibilityChange() {
    if (document.hidden) {
      stopPolling();
      return;
    }
    pollDelay = POLL_MIN_MS;
    schedulePoll(Math.max(0, POLL_MIN_MS - (Date.now() - lastPollAt)));
  }

  watch(
    () => unfinishedIds.value.join(','),
    () => {
      if (!pollTimer) schedulePoll();
    },
    { immediate: true }
  );

  onMounted(() => document.addEventListener('visibilitychange', onVisibilityChange));

  async function deleteNow(id: string) {
    pendingDeletes.delete(id);
    try {
      await $api(`transcriptions/${id}`, { method: 'DELETE' });
      items.value = (items.value ?? []).filter((item) => item.id !== id);
    } catch {
      toast.add({ severity: 'error', summary: 'Transcription not deleted', detail: 'Try again in a moment.', life: 5000 });
    } finally {
      unhide(id);
    }
  }

  function remove(item: TranscriptionItem) {
    hiddenIds.value = new Set(hiddenIds.value).add(item.id);
    pendingDeletes.set(
      item.id,
      setTimeout(() => void deleteNow(item.id), UNDO_VISIBLE_MS)
    );
    showUndoToast(toast, 'Transcription deleted', async () => {
      const pending = pendingDeletes.get(item.id);
      if (pending === undefined) return;
      clearTimeout(pending);
      pendingDeletes.delete(item.id);
      unhide(item.id);
    });
  }

  function flushDeletes() {
    for (const [id, pending] of pendingDeletes) {
      clearTimeout(pending);
      void deleteNow(id);
    }
  }

  const downloadingKey = ref<string | null>(null);

  async function download(item: TranscriptionItem, format: TranscriptionFormat) {
    downloadingKey.value = `${item.id}:${format}`;
    let disposition: string | null = null;
    try {
      const file = await $api<Blob>(`transcriptions/${item.id}/download`, {
        query: { format },
        responseType: 'blob',
        onResponse: ({ response }) => {
          disposition = response.headers.get('content-disposition');
        },
      });
      const url = URL.createObjectURL(file);
      const link = document.createElement('a');
      link.href = url;
      link.download = filenameFromContentDisposition(disposition, `transcript.${format}`);
      link.click();
      URL.revokeObjectURL(url);
    } catch {
      toast.add({ severity: 'error', summary: 'Subtitles not downloaded', detail: 'Try again in a moment.', life: 5000 });
    } finally {
      downloadingKey.value = null;
    }
  }

  const stage = ref<UploadStage>('idle');
  const progress = ref(0);
  const refusal = ref<TranscriptionRefusal | null>(null);
  let abort: AbortController | null = null;

  /** Resolves true once the file is queued; a refusal or a failure lands in `refusal`, a cancel leaves nothing behind. */
  async function upload(file: File, title: string): Promise<boolean> {
    refusal.value = null;
    progress.value = 0;
    stage.value = 'preparing';
    abort = new AbortController();
    const signal = abort.signal;
    let id: string | null = null;

    try {
      if (!limits.value) await load();
      const uploadLimits = limits.value;
      if (!uploadLimits) throw new Error('Transcription limits not loaded');
      const audio = await prepareAudio(file, { signal, limits: uploadLimits, onProgress: (value) => (progress.value = value) });
      signal.throwIfAborted();

      stage.value = 'uploading';
      progress.value = 0;
      const started = await $api<TranscriptionStartResponse>('transcriptions', {
        method: 'POST',
        body: {
          source: 'web',
          method: 'whole',
          title,
          durationSeconds: audio.durationSeconds,
          totalBytes: audio.blob.size,
        },
      });
      id = started.id;

      for (const part of partRanges(audio.blob.size, uploadLimits.partBytes)) {
        signal.throwIfAborted();
        await $api(`transcriptions/${id}/parts/${part.number}`, {
          method: 'PUT',
          query: { offset: part.start },
          body: audio.blob.slice(part.start, part.end),
          headers: { 'Content-Type': 'application/octet-stream' },
          retry: 2,
          signal,
        });
        progress.value = part.end / audio.blob.size;
      }

      signal.throwIfAborted();
      await $api(`transcriptions/${id}/finish`, { method: 'POST', body: { totalBytes: audio.blob.size } });
      await load();
      restartPolling();
      return true;
    } catch (error) {
      if (id) void $api(`transcriptions/${id}`, { method: 'DELETE' }).catch(() => {});
      if (signal.aborted || (error instanceof AudioPreparationError && error.code === 'canceled')) return false;

      refusal.value =
        error instanceof AudioPreparationError
          ? { code: error.code, message: audioPreparationMessage(error.code as Exclude<typeof error.code, 'canceled'>, limits.value) }
          : describeTranscriptionRefusal(error, limits.value);
      return false;
    } finally {
      stage.value = 'idle';
      abort = null;
    }
  }

  function cancelUpload() {
    abort?.abort();
  }

  function clearRefusal() {
    refusal.value = null;
  }

  onBeforeUnmount(() => {
    stopPolling();
    if (import.meta.client) document.removeEventListener('visibilitychange', onVisibilityChange);
    cancelUpload();
    flushDeletes();
  });

  return {
    items: visibleItems,
    hasMore,
    limits,
    loadFailed,
    loadingMore,
    load,
    loadMore,
    remove,
    download,
    downloadingKey,
    stage,
    progress,
    refusal,
    upload,
    cancelUpload,
    clearRefusal,
  };
}
