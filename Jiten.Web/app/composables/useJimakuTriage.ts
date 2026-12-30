import { useToast } from 'primevue/usetoast';
import { showUndoToast } from '~/composables/useMediaListSync';
import {
  extendTriageEntries,
  mergeTriageEntries,
  nextTriageId,
  triageViewOf,
  type JimakuKind,
  type JimakuScope,
  type JimakuTriageEntry,
  type JimakuTriageView,
} from '~/utils/jimakuTriage';

const RECENT_POLL_MS = 2500;
const CATALOGUE_POLL_MS = 6000;
const FILTER_DELAY_MS = 350;
const PAGE = 40;

type Counts = Record<JimakuTriageView, number>;
const noCounts = (): Counts => ({ Airing: 0, Missing: 0, OnJiten: 0, Hidden: 0 });

type TriageMessage = { type: 'submitted'; id: number } | { type: 'hidden'; id: number; hidden: boolean };

/** Tells the other tabs what was done to an entry, so the list they show stays current. */
export function announceJimakuChange(message: TriageMessage) {
  if (typeof BroadcastChannel === 'undefined') return;
  const channel = new BroadcastChannel('jimaku-triage');
  channel.postMessage(message);
  channel.close();
}

export function useJimakuTriage(kind: Ref<JimakuKind>, onSubmittedElsewhere?: () => void) {
  const { $api } = useNuxtApp();
  const toast = useToast();

  const scope = ref<JimakuScope>('recent');
  const entries = ref<JimakuTriageEntry[]>([]);
  const view = ref<JimakuTriageView>('Airing');
  const pending = ref(0);
  const loaded = ref(false);
  const loadingMore = ref(false);
  const error = ref<string | null>(null);
  const limit = ref(PAGE);
  const query = ref('');
  const yearFrom = ref<number | null>(null);
  const yearTo = ref<number | null>(null);
  const catalogueCounts = ref<Counts>(noCounts());
  /** Deck creation runs in a job, so a submitted entry stays untracked on the server for a while. */
  const submitted = ref(new Set<number>());

  let request = 0;
  let timer: ReturnType<typeof setTimeout> | null = null;
  let filterTimer: ReturnType<typeof setTimeout> | null = null;

  const fetchRecent = async (current: number, merge: boolean) => {
    const data = await $api<{ entries: JimakuTriageEntry[]; pending: number }>('admin/jimaku-trackers/recent', { query: { kind: kind.value } });
    if (current !== request) return;
    entries.value = merge ? mergeTriageEntries(entries.value, data.entries) : data.entries;
    pending.value = data.pending;
    if (data.pending > 0) timer = setTimeout(() => load('refresh'), RECENT_POLL_MS);
  };

  /** The server counts a submitted entry until its job has run: a tracked show then leaves the catalogue, a film gains a deck. */
  const settleSubmitted = (listed: Set<number>) => {
    for (const entry of entries.value.filter((e) => submitted.value.has(e.id))) {
      if (!listed.has(entry.id)) entries.value = entries.value.filter((e) => e.id !== entry.id);
      else if (kind.value === 'film' && entry.deck) submitted.value = new Set([...submitted.value].filter((id) => id !== entry.id));
      else shiftCount(triageViewOf(entry), -1);
    }
  };

  /** A refresh can raise the count, as a year filter only matches a show once its year is known; the list is then topped up. */
  const fetchCatalogue = async (current: number, mode: 'reset' | 'refresh' | 'more'): Promise<void> => {
    const unknown = entries.value.filter((e) => !e.airingKnown || submitted.value.has(e.id)).map((e) => e.id);
    const page = mode === 'refresh' ? { limit: 0, ids: unknown } : { limit: limit.value };
    const data = await $api<{ entries: JimakuTriageEntry[]; pending: number; counts: Partial<Counts> }>('admin/jimaku-trackers/catalogue', {
      query: {
        kind: kind.value,
        view: view.value,
        query: query.value.trim() || undefined,
        yearFrom: yearFrom.value ?? undefined,
        yearTo: yearTo.value ?? undefined,
        ...page,
      },
    });
    if (current !== request) return;
    entries.value = mode === 'reset' ? data.entries : extendTriageEntries(entries.value, data.entries);
    pending.value = data.pending;
    catalogueCounts.value = { ...noCounts(), ...data.counts };
    settleSubmitted(new Set(data.entries.map((e) => e.id)));

    if (mode === 'refresh' && visible.value.length < Math.min(limit.value, catalogueCounts.value[view.value])) return load('more');
    if (data.pending > 0 || entries.value.some((e) => !e.airingKnown)) timer = setTimeout(() => load('refresh'), CATALOGUE_POLL_MS);
  };

  const load = async (mode: 'reset' | 'refresh' | 'more' = 'reset'): Promise<void> => {
    if (timer) clearTimeout(timer);
    const current = ++request;
    if (mode === 'reset') limit.value = PAGE;
    loadingMore.value = mode === 'more';
    try {
      if (scope.value === 'all') await fetchCatalogue(current, mode);
      else await fetchRecent(current, mode === 'refresh');
      if (current === request) error.value = null;
    } catch (e) {
      if (current !== request) return;
      pending.value = 0;
      error.value = extractApiError(e, scope.value === 'all' ? 'The catalogue could not be loaded.' : 'The latest uploads could not be loaded.');
    } finally {
      if (current === request) {
        loaded.value = true;
        loadingMore.value = false;
      }
    }
  };

  const restart = () => {
    if (filterTimer) clearTimeout(filterTimer);
    entries.value = [];
    pending.value = 0;
    loaded.value = false;
    catalogueCounts.value = noCounts();
    return load();
  };

  watch([kind, scope], ([newKind, newScope], [, oldScope]) => {
    if (newKind === 'film' && view.value === 'Airing') view.value = 'Missing';
    if (newScope !== oldScope) view.value = newScope === 'all' || newKind === 'film' ? 'Missing' : 'Airing';
    void restart();
  });

  watch(view, () => {
    limit.value = PAGE;
    if (scope.value !== 'all' || !loaded.value) return;
    entries.value = [];
    loaded.value = false;
    void load();
  });

  watch([query, yearFrom, yearTo], () => {
    if (scope.value !== 'all') return;
    if (filterTimer) clearTimeout(filterTimer);
    filterTimer = setTimeout(() => load(), FILTER_DELAY_MS);
  });

  const open = computed(() => entries.value.filter((e) => !submitted.value.has(e.id)));
  const visible = computed(() => open.value.filter((e) => triageViewOf(e) === view.value));
  const counts = computed(() => {
    if (scope.value === 'all') return catalogueCounts.value;
    const result = noCounts();
    for (const entry of open.value) result[triageViewOf(entry)]++;
    return result;
  });

  const shown = computed(() => (scope.value === 'all' ? visible.value : visible.value.slice(0, limit.value)));
  const remaining = computed(() => Math.max(0, (scope.value === 'all' ? counts.value[view.value] : visible.value.length) - shown.value.length));

  const showMore = () => {
    limit.value += PAGE;
    if (scope.value === 'all') void load('more');
  };

  const shiftCount = (listing: JimakuTriageView, by: number) => {
    catalogueCounts.value = { ...catalogueCounts.value, [listing]: Math.max(0, catalogueCounts.value[listing] + by) };
  };

  const patchHidden = (id: number, hidden: boolean) => {
    const entry = entries.value.find((e) => e.id === id);
    if (!entry || entry.hidden === hidden) return;
    shiftCount(triageViewOf(entry), -1);
    shiftCount(triageViewOf({ ...entry, hidden }), 1);
    entries.value = entries.value.map((e) => (e.id === id ? { ...e, hidden } : e));
  };

  const setHidden = async (id: number, hidden: boolean) => {
    patchHidden(id, hidden);
    try {
      await $api(`admin/jimaku-trackers/hidden/${id}`, { method: hidden ? 'PUT' : 'DELETE' });
      announceJimakuChange({ type: 'hidden', id, hidden });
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

  const removeSubmitted = (id: number) => {
    if (submitted.value.has(id)) return;
    const entry = entries.value.find((e) => e.id === id);
    if (entry) shiftCount(triageViewOf(entry), -1);
    submitted.value = new Set(submitted.value).add(id);
  };

  const markSubmitted = (id: number) => {
    removeSubmitted(id);
    announceJimakuChange({ type: 'submitted', id });
  };

  let channel: BroadcastChannel | null = null;
  onMounted(() => {
    if (typeof BroadcastChannel === 'undefined') return;
    channel = new BroadcastChannel('jimaku-triage');
    channel.onmessage = ({ data }: MessageEvent<TriageMessage>) => {
      if (data.type === 'hidden') patchHidden(data.id, data.hidden);
      else {
        removeSubmitted(data.id);
        onSubmittedElsewhere?.();
      }
    };
  });

  onBeforeUnmount(() => {
    request++;
    if (timer) clearTimeout(timer);
    if (filterTimer) clearTimeout(filterTimer);
    channel?.close();
  });

  const nextId = (id: number) => nextTriageId(visible.value, id);

  return {
    scope, view, pending, loaded, loadingMore, error, query, yearFrom, yearTo, shown, remaining, counts,
    load, showMore, hide, unhide: (id: number) => setHidden(id, false), markSubmitted, nextId,
  };
}
