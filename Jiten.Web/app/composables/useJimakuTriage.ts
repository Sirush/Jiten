import { useToast } from 'primevue/usetoast';
import { showUndoToast } from '~/composables/useMediaListSync';
import { mergeTriageEntries, nextTriageId, triageViewOf, type JimakuKind, type JimakuTriageEntry, type JimakuTriageView } from '~/utils/jimakuTriage';

const POLL_MS = 2500;

export function useJimakuTriage(kind: Ref<JimakuKind>) {
  const { $api } = useNuxtApp();
  const toast = useToast();

  const entries = ref<JimakuTriageEntry[]>([]);
  const view = ref<JimakuTriageView>('Airing');
  const pending = ref(0);
  const loaded = ref(false);
  const error = ref<string | null>(null);
  /** Deck creation runs in a job, so a submitted entry stays untracked on the server for a while. */
  const submitted = ref(new Set<number>());

  let request = 0;
  let timer: ReturnType<typeof setTimeout> | null = null;

  const load = async (merge = false) => {
    if (timer) clearTimeout(timer);
    const current = ++request;
    try {
      const data = await $api<{ entries: JimakuTriageEntry[]; pending: number }>('admin/jimaku-trackers/recent', { query: { anime: kind.value === 'anime' } });
      if (current !== request) return;
      entries.value = merge ? mergeTriageEntries(entries.value, data.entries) : data.entries;
      pending.value = data.pending;
      error.value = null;
      if (data.pending > 0) timer = setTimeout(() => load(true), POLL_MS);
    } catch (e) {
      if (current !== request) return;
      pending.value = 0;
      error.value = extractApiError(e, 'The latest uploads could not be loaded.');
    } finally {
      if (current === request) loaded.value = true;
    }
  };

  watch(kind, () => {
    entries.value = [];
    pending.value = 0;
    loaded.value = false;
    load();
  });

  onBeforeUnmount(() => {
    request++;
    if (timer) clearTimeout(timer);
  });

  const open = computed(() => entries.value.filter((e) => !submitted.value.has(e.id)));
  const visible = computed(() => open.value.filter((e) => triageViewOf(e) === view.value));
  const counts = computed(() => {
    const result: Record<JimakuTriageView, number> = { Airing: 0, Missing: 0, OnJiten: 0, Hidden: 0 };
    for (const entry of open.value) result[triageViewOf(entry)]++;
    return result;
  });

  const patchHidden = (id: number, hidden: boolean) => {
    entries.value = entries.value.map((e) => (e.id === id ? { ...e, hidden } : e));
  };

  const setHidden = async (id: number, hidden: boolean) => {
    patchHidden(id, hidden);
    try {
      await $api(`admin/jimaku-trackers/hidden/${id}`, { method: hidden ? 'PUT' : 'DELETE' });
      return true;
    } catch (e) {
      patchHidden(id, !hidden);
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(e, 'The entry could not be changed.'), life: 5000 });
      return false;
    }
  };

  const hide = async (entry: { id: number; name: string }) => {
    if (await setHidden(entry.id, true)) showUndoToast(toast, `${entry.name} is hidden`, () => setHidden(entry.id, false));
  };

  const markSubmitted = (id: number) => {
    submitted.value = new Set(submitted.value).add(id);
  };

  const nextId = (id: number) => nextTriageId(visible.value, id);

  return { entries, view, pending, loaded, error, visible, counts, load, hide, unhide: (id: number) => setHidden(id, false), markSubmitted, nextId };
}
