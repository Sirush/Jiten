<script setup lang="ts">
  import { ref, computed, watch, onMounted, onBeforeUnmount } from 'vue';
  import Button from 'primevue/button';
  import Checkbox from 'primevue/checkbox';
  import InputText from 'primevue/inputtext';
  import InputNumber from 'primevue/inputnumber';
  import InputGroup from 'primevue/inputgroup';
  import Message from 'primevue/message';
  import SelectButton from 'primevue/selectbutton';
  import Tag from 'primevue/tag';
  import Textarea from 'primevue/textarea';
  import { useToast } from 'primevue/usetoast';
  import { formatDateTime } from '~/utils/dateFormat';
  import { naturalCompare } from '~/utils/naturalCompare';
  import { jimakuEntryPath, type JimakuKind } from '~/utils/jimakuTriage';
  import { formatSeasons, parseSeasons, patternLines, patternSeasons, toggleRelease, type JimakuRelease } from '~/utils/jimakuReleases';

  definePageMeta({
    middleware: ['auth-admin'],
  });

  interface Tracker {
    deckId: number;
    originalTitle: string;
    romajiTitle: string | null;
    englishTitle: string | null;
    coverName: string | null;
    mediaType: string;
    jimakuEntryId: number;
    filePattern: string;
    anilistId: number | null;
    tmdbId: string | null;
    tmdbSeasons: number[];
    expectedEpisodes: number | null;
    expectedEpisodesOverride: number | null;
    airedEpisodes: number | null;
    finishedAiring: boolean;
    imported: number;
    held: number;
    queued: number;
    syncEnabled: boolean;
    completedAt: string | null;
    lastCheckedAt: string | null;
    lastSyncedAt: string | null;
    nextCheckAt: string;
    consecutiveFailures: number;
    lastError: string | null;
  }

  interface TrackedFile {
    fileName: string;
    size: number;
    /** Set only when the files span several seasons. */
    season: number | null;
    episodeNumber: number | null;
    episodeNumberManual: boolean;
    episodeTitle: string | null;
    status: 'Queued' | 'Imported' | 'Held' | 'Ignored';
    holdReason: string | null;
    childDeckId: number | null;
    firstSeenAt: string;
  }

  interface SearchResult {
    id: number;
    name: string;
    japaneseName: string | null;
    englishName: string | null;
  }

  interface PreviewFile {
    name: string;
    size: number;
    matched: boolean;
    inDeck: boolean;
    episode: number | null;
    position: number | null;
    status: 'Queued' | 'Held' | null;
    holdReason: string | null;
  }

  interface Preview {
    entry: {
      id: number;
      name: string;
      japaneseName: string | null;
      englishName: string | null;
      mediaType: string;
      isMovie: boolean;
      anilistId: number | null;
      tmdbId: string | null;
    };
    airing: { total: number | null; aired: number | null; finished: boolean } | null;
    trackedDeckId: number | null;
    existingDeck: { deckId: number; originalTitle: string; seasonUncertain: boolean } | null;
    targetDeck: {
      deckId: number;
      originalTitle: string;
      mediaType: string;
      isSubdeck: boolean;
      isTracked: boolean;
      episodeCount: number;
      holdsTextDirectly: boolean;
      namedEpisodeCount: number;
    } | null;
    groups: JimakuRelease[];
    patternValid: boolean;
    files: PreviewFile[];
  }

  type Severity = 'success' | 'info' | 'warn' | 'danger' | 'secondary';

  const toast = useToast();
  const { $api } = useNuxtApp();
  const localiseTitle = useLocaliseTitle();

  const trackers = ref<Tracker[]>([]);
  const loadingTrackers = ref(true);
  const loadError = ref<string | null>(null);

  const expected = (t: Tracker) => t.expectedEpisodesOverride ?? t.expectedEpisodes;

  const flags = (t: Tracker): { label: string; severity: Severity; hint: string }[] => {
    const out: { label: string; severity: Severity; hint: string }[] = [];
    const total = expected(t);
    if (t.lastError) out.push({ label: 'Error', severity: 'danger', hint: t.lastError });
    if (t.held > 0) out.push({ label: `${t.held} held`, severity: 'warn', hint: 'Files waiting for a decision' });
    if (t.queued > 0) out.push({ label: `${t.queued} approved`, severity: 'info', hint: 'Ingested at the next check' });
    if (total != null && t.imported > total) out.push({ label: `Over by ${t.imported - total}`, severity: 'warn', hint: 'More episodes ingested than expected' });
    else if (total != null && t.finishedAiring && t.imported < total)
      out.push({ label: `Short by ${total - t.imported}`, severity: 'warn', hint: 'The show finished airing with episodes still missing' });
    else if (!t.finishedAiring && t.airedEpisodes != null && t.imported < t.airedEpisodes)
      out.push({ label: `Behind by ${t.airedEpisodes - t.imported}`, severity: 'secondary', hint: 'Aired episodes with no matching subtitle yet' });
    if (t.completedAt) out.push({ label: 'Complete', severity: 'success', hint: `Stopped ${formatDateTime(t.completedAt)}` });
    else if (!t.syncEnabled) out.push({ label: 'Paused', severity: 'secondary', hint: 'Not checked until resumed' });
    return out;
  };

  const needsAttention = (t: Tracker) => !!t.lastError || t.held > 0 || flags(t).some((f) => f.label.startsWith('Over') || f.label.startsWith('Short'));

  const pendingRemoval = ref(new Map<number, ReturnType<typeof setTimeout>>());
  const isFinished = (t: Tracker) => {
    const total = expected(t);
    return t.finishedAiring && total != null && t.imported >= total && t.queued === 0 && !needsAttention(t);
  };

  const showFinished = ref(false);
  const finishedCount = computed(() => trackers.value.filter(isFinished).length);
  const visibleTrackers = computed(() =>
    trackers.value
      .filter((t) => showFinished.value || !isFinished(t) || expandedId.value === t.deckId || pendingRemoval.value.has(t.deckId))
      .sort((a, b) => Number(needsAttention(b)) - Number(needsAttention(a)) || Number(b.syncEnabled) - Number(a.syncEnabled)),
  );

  const loadTrackers = async () => {
    try {
      trackers.value = await $api<Tracker[]>('admin/jimaku-trackers');
      loadError.value = null;
    } catch (error) {
      loadError.value = extractApiError(error, 'The tracked shows could not be loaded.');
    } finally {
      loadingTrackers.value = false;
    }
  };

  let refreshTimer: ReturnType<typeof setTimeout> | null = null;
  const refreshSoon = (deckId?: number, attempts = 10) => {
    if (refreshTimer) clearTimeout(refreshTimer);
    refreshTimer = setTimeout(async () => {
      await loadTrackers();
      if (deckId != null && expandedId.value === deckId) await loadFiles(deckId);
      const ingesting = trackers.value.some((t) => t.deckId === deckId && t.queued > 0);
      if (ingesting && attempts > 1) refreshSoon(deckId, attempts - 1);
    }, 6000);
  };

  const checkDelayMs = 3000;
  const pendingChecks = new Map<number, ReturnType<typeof setTimeout>>();

  const runCheck = async (deckId: number) => {
    clearTimeout(pendingChecks.get(deckId));
    pendingChecks.delete(deckId);
    await $api(`admin/jimaku-trackers/${deckId}/sync`, { method: 'POST' });
  };

  /** Waits for a pause between decisions, so a run of approvals costs Jimaku and AniList one check. */
  const checkSoon = (deckId: number) => {
    clearTimeout(pendingChecks.get(deckId));
    pendingChecks.set(
      deckId,
      setTimeout(async () => {
        try {
          await runCheck(deckId);
          refreshSoon(deckId);
        } catch (error) {
          toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'The check could not be queued.'), life: 5000 });
        }
      }, checkDelayMs),
    );
  };

  const expandedId = ref<number | null>(null);
  const files = ref<TrackedFile[]>([]);
  const loadingFiles = ref(false);
  const editPattern = ref('');
  const editExpected = ref<number | null>(null);
  const editSeasons = ref('');
  const editReleases = ref<JimakuRelease[] | null>(null);
  const loadingReleases = ref(false);
  const savingSettings = ref(false);

  const loadFiles = async (deckId: number) => {
    loadingFiles.value = true;
    try {
      files.value = await $api<TrackedFile[]>(`admin/jimaku-trackers/${deckId}/files`);
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'The files could not be loaded.'), life: 5000 });
    } finally {
      loadingFiles.value = false;
    }
  };

  const toggleExpanded = async (t: Tracker) => {
    if (expandedId.value === t.deckId) {
      expandedId.value = null;
      return;
    }
    expandedId.value = t.deckId;
    files.value = [];
    editingFile.value = null;
    editPattern.value = t.filePattern;
    editExpected.value = t.expectedEpisodesOverride;
    editSeasons.value = formatSeasons(t.tmdbSeasons);
    editReleases.value = null;
    await loadFiles(t.deckId);
  };

  const loadReleases = async (t: Tracker) => {
    loadingReleases.value = true;
    try {
      const data = await $api<Preview>('admin/jimaku-trackers/preview', {
        query: { jimakuId: t.jimakuEntryId, deckId: t.deckId, tmdbSeasons: t.tmdbSeasons.length > 0 ? t.tmdbSeasons : undefined },
      });
      if (expandedId.value === t.deckId) editReleases.value = data.groups;
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'The releases could not be loaded.'), life: 5000 });
    } finally {
      loadingReleases.value = false;
    }
  };

  const expectedPlaceholder = (t: Tracker) => {
    if (editSeasons.value.trim() !== formatSeasons(t.tmdbSeasons)) return 'From TMDB';
    return t.expectedEpisodes != null ? String(t.expectedEpisodes) : 'Unknown';
  };

  const toggleEditRelease = (t: Tracker, release: JimakuRelease) => {
    editPattern.value = toggleRelease(editPattern.value, release);
    if (t.anilistId) return;
    editSeasons.value = formatSeasons(patternSeasons(editPattern.value));
    editExpected.value = null;
  };

  const fileGroups = computed(() =>
    (['Held', 'Queued', 'Imported', 'Ignored'] as const)
      .map((status) => ({ status, items: files.value.filter((f) => f.status === status) }))
      .filter((g) => g.items.length > 0),
  );

  const groupTitles = { Held: 'On Hold', Queued: 'Approved', Imported: 'In the Deck', Ignored: 'Ignored' };
  const reasonLabels: Record<string, string> = {
    duplicate: 'Duplicate',
    gap: 'Gap',
    over: 'Over count',
    unnumbered: 'No number',
    archive: 'Archive',
    error: 'Error',
  };

  const splitReason = (reason: string | null) => {
    if (!reason) return null;
    const colon = reason.indexOf(':');
    if (colon < 0) return { label: 'Held', detail: reason };
    const detail = reason.slice(colon + 1).trim();
    return { label: reasonLabels[reason.slice(0, colon)] ?? 'Held', detail: detail.charAt(0).toUpperCase() + detail.slice(1) };
  };

  const formatEpisode = ({ season, episodeNumber }: TrackedFile) => {
    if (episodeNumber == null) return '';
    return season == null ? String(episodeNumber) : `S${String(season).padStart(2, '0')}E${String(episodeNumber).padStart(2, '0')}`;
  };

  const setFileStatus = async (deckId: number, file: TrackedFile, status: TrackedFile['status']) => {
    try {
      await $api(`admin/jimaku-trackers/${deckId}/files/status`, { method: 'POST', body: { fileName: file.fileName, status } });
      file.status = status;
      if (status === 'Queued') {
        file.holdReason = null;
        checkSoon(deckId);
      }
      await loadTrackers();
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'The file could not be updated.'), life: 5000 });
    }
  };

  const editingFile = ref<string | null>(null);
  const editNumber = ref<number | null>(null);
  const editTitle = ref('');
  const savingEpisode = ref(false);

  const startEpisodeEdit = (file: TrackedFile) => {
    editingFile.value = file.fileName;
    editNumber.value = file.episodeNumber;
    editTitle.value = file.episodeTitle ?? '';
  };

  const saveEpisode = async (deckId: number, file: TrackedFile) => {
    savingEpisode.value = true;
    const keepsReadNumber = !file.episodeNumberManual && editNumber.value === file.episodeNumber;
    try {
      const saved = await $api<Pick<TrackedFile, 'episodeNumber' | 'episodeNumberManual' | 'episodeTitle'>>(`admin/jimaku-trackers/${deckId}/files/episode`, {
        method: 'POST',
        body: { fileName: file.fileName, episodeNumber: keepsReadNumber ? null : editNumber.value, episodeTitle: editTitle.value.trim() || null },
      });
      Object.assign(file, { episodeNumber: saved.episodeNumber, episodeNumberManual: saved.episodeNumberManual, episodeTitle: saved.episodeTitle });
      editingFile.value = null;
      if (!keepsReadNumber) checkSoon(deckId);
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'The episode could not be updated.'), life: 5000 });
    } finally {
      savingEpisode.value = false;
    }
  };

  const checkNow = async (t: Tracker) => {
    try {
      await runCheck(t.deckId);
      toast.add({ severity: 'success', summary: 'Check queued', detail: 'The list refreshes in a few seconds.', life: 4000 });
      refreshSoon(t.deckId);
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'The check could not be queued.'), life: 5000 });
    }
  };

  const setSyncEnabled = async (t: Tracker, enabled: boolean) => {
    try {
      await $api(`admin/jimaku-trackers/${t.deckId}/sync-enabled`, { method: 'POST', body: { enabled } });
      await loadTrackers();
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'Tracking could not be changed.'), life: 5000 });
    }
  };

  const saveSettings = async (t: Tracker) => {
    const tmdbSeasons = parseSeasons(editSeasons.value);
    if (!tmdbSeasons) return;
    const pattern = patternLines(editPattern.value).join('\n');
    const reopens = t.completedAt != null;
    const changed = pattern !== t.filePattern || formatSeasons(tmdbSeasons) !== formatSeasons(t.tmdbSeasons) || editExpected.value !== t.expectedEpisodesOverride;
    savingSettings.value = true;
    try {
      await $api(`admin/jimaku-trackers/${t.deckId}/settings`, {
        method: 'POST',
        body: { pattern, expectedEpisodes: editExpected.value, tmdbSeasons },
      });
      const checks = changed && (t.syncEnabled || reopens);
      toast.add({ severity: 'success', summary: 'Saved', detail: checks ? 'Matching files are being checked now.' : undefined, life: 4000 });
      if (checks) checkSoon(t.deckId);
      await Promise.all([loadTrackers(), loadFiles(t.deckId)]);
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'The settings could not be saved.'), life: 5000 });
    } finally {
      savingSettings.value = false;
    }
  };

  const removalDelayMs = 7000;
  const removeTracker = (t: Tracker) => {
    if (expandedId.value === t.deckId) expandedId.value = null;
    const timer = setTimeout(async () => {
      pendingRemoval.value.delete(t.deckId);
      try {
        await $api(`admin/jimaku-trackers/${t.deckId}`, { method: 'DELETE' });
      } catch (error) {
        toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'Tracking could not be removed.'), life: 5000 });
      }
      await loadTrackers();
    }, removalDelayMs);
    pendingRemoval.value.set(t.deckId, timer);
  };

  const undoRemoval = (deckId: number) => {
    const timer = pendingRemoval.value.get(deckId);
    if (timer) clearTimeout(timer);
    pendingRemoval.value.delete(deckId);
  };

  const kindOptions = [
    { label: 'Anime', value: 'anime' },
    { label: 'Drama', value: 'drama' },
    { label: 'Film', value: 'film' },
  ];
  const searchKind = ref<JimakuKind>('anime');
  const searchQuery = ref('');
  const searching = ref(false);
  const searchResults = ref<SearchResult[] | null>(null);

  const triage = useJimakuTriage(searchKind, () => refreshSoon());
  const { scope: triageScope, view: triageView, query: triageQuery, yearFrom: triageYearFrom, yearTo: triageYearTo } = triage;

  watch(searchKind, () => {
    searchResults.value = null;
  });

  const jimakuId = ref<number | null>(null);
  const pattern = ref('');
  const targetDeckId = ref<number | null>(null);
  const newExpected = ref<number | null>(null);
  const newSeasons = ref('');
  const newSeasonNumbers = computed(() => parseSeasons(newSeasons.value));
  const preview = ref<Preview | null>(null);
  const previewLoading = ref(false);
  const previewError = ref<string | null>(null);
  const submitting = ref(false);

  const search = async () => {
    const query = searchQuery.value.trim();
    if (!query) return;
    const asId = /^\d+$/.test(query) ? Number(query) : Number(query.match(/jimaku\.cc\/entry\/(\d+)/)?.[1] ?? NaN);
    if (Number.isFinite(asId)) {
      if (searchKind.value === 'film') await navigateTo(jimakuEntryPath(asId, 'film'));
      else await selectEntry(asId);
      return;
    }
    searching.value = true;
    try {
      searchResults.value = await $api<SearchResult[]>('admin/jimaku-trackers/search', { query: { query, kind: searchKind.value } });
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'The search failed.'), life: 5000 });
    } finally {
      searching.value = false;
    }
  };

  let previewRequest = 0;
  let suggestedPattern = '';
  let awaitingTarget = false;

  /** Several seasons in one entry leave the choice open unless the deck already holds files of one of them. */
  const suggestedGroup = (groups: JimakuRelease[]) => {
    const best = groups[0];
    const seasons = new Set(groups.map((g) => g.season).filter((s) => s != null));
    return best && (best.inDeck > 0 || seasons.size <= 1) ? best : null;
  };

  const applySuggestion = (data: Preview) => {
    const best = suggestedGroup(data.groups);
    if (!best || pattern.value !== suggestedPattern) return;
    suggestedPattern = best.pattern;
    pattern.value = '';
    useRelease(best);
  };

  const useRelease = (release: JimakuRelease) => {
    pattern.value = toggleRelease(pattern.value, release);
    if (preview.value && !preview.value.entry.anilistId) newSeasons.value = formatSeasons(patternSeasons(pattern.value));
  };

  const loadPreview = async () => {
    if (jimakuId.value == null || !newSeasonNumbers.value) return;
    const request = ++previewRequest;
    previewLoading.value = true;
    try {
      const data = await $api<Preview>('admin/jimaku-trackers/preview', {
        query: {
          jimakuId: jimakuId.value,
          pattern: pattern.value.trim() || undefined,
          deckId: targetDeckId.value ?? undefined,
          tmdbSeasons: newSeasonNumbers.value.length > 0 ? newSeasonNumbers.value : undefined,
          expectedEpisodes: newExpected.value ?? undefined,
          autoTarget: awaitingTarget || undefined,
        },
      });
      if (request !== previewRequest) return;
      preview.value = data;
      if (awaitingTarget && data.targetDeck) targetDeckId.value = data.targetDeck.deckId;
      awaitingTarget = false;
      applySuggestion(data);
      previewError.value = null;
    } catch (error) {
      if (request !== previewRequest) return;
      previewError.value = extractApiError(error, 'This entry could not be read.');
    } finally {
      if (request === previewRequest) previewLoading.value = false;
    }
  };

  const route = useRoute();
  const router = useRouter();
  /** Set in a tab opened from a list row: the page shows that entry alone until it is dealt with. */
  const linkedEntry = computed(() => Number(route.query.entry) || null);

  useHead({
    title: () => (preview.value ? `${preview.value.entry.name}, tracking` : 'Anime & Drama Tracking'),
  });

  const openLinkedEntry = async (id: number) => {
    await selectEntry(id);
    if (preview.value) searchKind.value = preview.value.entry.mediaType === 'Anime' ? 'anime' : 'drama';
  };

  const addSection = ref<HTMLElement | null>(null);
  const fromTriage = ref(false);
  let listScroll = 0;

  const selectEntry = async (id: number) => {
    clearForm();
    jimakuId.value = id;
    searchResults.value = null;
    awaitingTarget = true;
    await loadPreview();
  };

  const onResultClick = (event: MouseEvent, id: number) => {
    if (searchKind.value === 'film' || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
    event.preventDefault();
    void selectEntry(id);
  };

  const openFromTriage = async (id: number) => {
    if (jimakuId.value == null) listScroll = window.scrollY;
    fromTriage.value = true;
    const opened = selectEntry(id);
    await nextTick();
    addSection.value?.scrollIntoView({ block: 'start' });
    await opened;
  };

  const backToList = async () => {
    const restore = fromTriage.value;
    resetForm();
    await nextTick();
    if (restore) window.scrollTo({ top: listScroll });
  };

  const openNext = async (nextId: number | null) => {
    if (nextId == null) await backToList();
    else await openFromTriage(nextId);
  };

  const skipEntry = () => openNext(jimakuId.value == null ? null : triage.nextId(jimakuId.value));

  const hideEntry = async () => {
    const entry = preview.value?.entry;
    if (!entry) return;
    const nextId = fromTriage.value ? triage.nextId(entry.id) : null;
    void triage.hide(entry);
    await openNext(nextId);
  };

  let previewTimer: ReturnType<typeof setTimeout> | null = null;
  watch([pattern, targetDeckId, newExpected, newSeasons], () => {
    if (jimakuId.value == null) return;
    if (previewTimer) clearTimeout(previewTimer);
    previewTimer = setTimeout(() => loadPreview(), 350);
  });

  const previewFiles = computed(() => [...(preview.value?.files ?? [])].sort((a, b) => naturalCompare(a.name, b.name)));
  const matchedFiles = computed(() => previewFiles.value.filter((f) => f.matched));
  const toIngest = computed(() => matchedFiles.value.filter((f) => f.status === 'Queued').length);
  const toHold = computed(() => matchedFiles.value.filter((f) => f.status === 'Held').length);
  const alreadyInDeck = computed(() => matchedFiles.value.filter((f) => f.inDeck).length);

  const episodeMarkers = [
    /(?<![a-z0-9])s\d{1,2}[ ._-]?e(\d{1,4})/i,
    /\s-\s(\d{1,4})(?![0-9a-z])/i,
    /(?<![a-z])(?:episode|ep|e)[ ._#]*(\d{1,4})(?![0-9a-z])/i,
    /[#＃]\s*(\d{1,4})/,
    /第\s*(\d{1,4})/,
  ];

  const extensionOf = (name: string) => name.match(/(\.[a-z]{2,3})?\.[a-z0-9]{2,4}$/i)?.[0] ?? '';

  const suggestPattern = (name: string) => {
    for (const marker of episodeMarkers) {
      const match = marker.exec(name);
      if (!match) continue;
      const numberStart = match.index + match[0].lastIndexOf(match[1]!);
      const prefix = name.slice(0, numberStart);
      const extension = extensionOf(name);
      const siblings = previewFiles.value.map((f) => f.name).filter((n) => n !== name && n.startsWith(prefix) && extensionOf(n) === extension);

      // Other providers share the prefix too; the sibling with the longest shared ending is the same provider
      const tail = name.slice(numberStart + match[1]!.length);
      let suffix = extension;
      for (const sibling of siblings) {
        let i = 0;
        while (i < tail.length && i < sibling.length - prefix.length && tail[tail.length - 1 - i] === sibling[sibling.length - 1 - i]) i++;
        if (i > suffix.length) suffix = tail.slice(tail.length - i);
      }
      return `${prefix}*${suffix.replace(/^\d+/, '')}`;
    }
    return name;
  };

  const blocker = computed(() => {
    const p = preview.value;
    if (!p) return null;
    if (p.entry.isMovie) return 'A film has no further episodes to track. Import it from its own page instead.';
    if (p.trackedDeckId != null) return 'This entry is already tracked.';
    if (p.targetDeck?.isSubdeck || (p.targetDeck && !['Anime', 'Drama'].includes(p.targetDeck.mediaType)))
      return 'Only a top-level anime or drama deck can be tracked.';
    if (p.targetDeck?.isTracked) return 'This deck already tracks another Jimaku entry.';
    if (p.targetDeck?.holdsTextDirectly) return 'This deck holds its text directly. Move the text into a subdeck in the media editor first.';
    return null;
  });

  const canSubmit = computed(() => {
    const p = preview.value;
    if (!p || blocker.value || !p.patternValid || previewLoading.value || !newSeasonNumbers.value) return false;
    if (targetDeckId.value == null) return !p.existingDeck && toIngest.value > 0;
    return p.targetDeck != null && matchedFiles.value.length > 0;
  });

  const clearForm = () => {
    if (previewTimer) clearTimeout(previewTimer);
    previewRequest++;
    previewLoading.value = false;
    previewError.value = null;
    jimakuId.value = null;
    preview.value = null;
    pattern.value = '';
    suggestedPattern = '';
    targetDeckId.value = null;
    newExpected.value = null;
    newSeasons.value = '';
  };

  const resetForm = () => {
    clearForm();
    fromTriage.value = false;
    searchQuery.value = '';
    if (linkedEntry.value != null) void router.replace({ query: { ...route.query, entry: undefined } });
    if (!triage.loaded.value) void triage.load();
  };

  const submit = async () => {
    if (!canSubmit.value || jimakuId.value == null || !newSeasonNumbers.value) return;
    submitting.value = true;
    try {
      await $api('admin/jimaku-trackers', {
        method: 'POST',
        body: {
          jimakuId: jimakuId.value,
          pattern: pattern.value.trim(),
          deckId: targetDeckId.value,
          tmdbSeasons: newSeasonNumbers.value,
          expectedEpisodes: newExpected.value,
        },
      });
      toast.add({
        severity: 'success',
        summary: targetDeckId.value == null ? 'Deck creation queued' : 'Tracking started',
        detail: targetDeckId.value == null ? 'The show appears in the list once its episodes are parsed.' : 'New episodes are being checked now.',
        life: 6000,
      });
      const nextId = fromTriage.value ? triage.nextId(jimakuId.value) : null;
      triage.markSubmitted(jimakuId.value);
      if (fromTriage.value) void openNext(nextId);
      else resetForm();
      await loadTrackers();
      refreshSoon();
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'Tracking could not be started.'), life: 6000 });
    } finally {
      submitting.value = false;
    }
  };

  const formatSize = (bytes: number) => (bytes >= 1024 * 1024 ? `${(bytes / (1024 * 1024)).toFixed(1)} MB` : `${Math.max(1, Math.round(bytes / 1024))} KB`);

  onMounted(() => {
    loadTrackers();
    if (linkedEntry.value != null) void openLinkedEntry(linkedEntry.value);
    else void triage.load();
  });
  onBeforeUnmount(() => {
    if (refreshTimer) clearTimeout(refreshTimer);
    if (previewTimer) clearTimeout(previewTimer);
    for (const deckId of [...pendingChecks.keys()]) void runCheck(deckId).catch(() => {});
  });
</script>

<template>
  <div class="container mx-auto p-4">
    <h1 class="text-3xl font-bold mb-2">Anime & Drama Tracking</h1>
    <p class="text-surface-600 dark:text-surface-300 mb-6 max-w-3xl">
      Tracked shows are checked on Jimaku once a day. Each new subtitle file that matches the show's pattern becomes the next episode. Anything unexpected
      waits here for a decision.
    </p>

    <section v-show="linkedEntry == null" aria-labelledby="tracked-heading" class="mb-10">
      <div class="flex flex-wrap items-center gap-x-3 gap-y-1 mb-3">
        <h2 id="tracked-heading" class="text-xl font-semibold">Tracked Shows</h2>
        <Button label="Refresh" icon="pi pi-refresh" size="small" severity="secondary" text @click="loadTrackers" />
        <div v-if="finishedCount > 0" class="flex items-center gap-2 min-h-11 sm:ml-auto">
          <Checkbox v-model="showFinished" input-id="showFinished" binary />
          <label for="showFinished" class="text-sm cursor-pointer">Show finished ({{ finishedCount }})</label>
        </div>
      </div>

      <Message v-if="loadError" severity="error" :closable="false">{{ loadError }}</Message>
      <div v-else-if="loadingTrackers" class="text-sm text-surface-600 dark:text-surface-300 py-6">Loading tracked shows…</div>
      <div v-else-if="trackers.length === 0" class="rounded-lg border border-dashed border-surface-300 dark:border-surface-600 p-6 text-sm">
        No show is tracked yet. Find an entry below and give it a file pattern to start.
      </div>
      <div v-else-if="visibleTrackers.length === 0" class="rounded-lg border border-dashed border-surface-300 dark:border-surface-600 p-6 text-sm">
        Every tracked show has finished airing and is fully ingested.
      </div>

      <ul v-else class="rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-200 dark:divide-surface-700">
        <li v-for="t in visibleTrackers" :key="t.deckId" class="first:rounded-t-lg last:rounded-b-lg row-hover">
          <div v-if="pendingRemoval.has(t.deckId)" class="flex items-center gap-3 px-3 py-3 text-sm">
            <span class="min-w-0 truncate">Tracking of {{ localiseTitle(t) }} will be removed.</span>
            <Button label="Undo" size="small" severity="secondary" class="ml-auto shrink-0" @click="undoRemoval(t.deckId)" />
          </div>

          <template v-else>
            <div class="flex flex-col lg:flex-row lg:items-center gap-x-4 gap-y-2 px-3 py-3">
              <div class="min-w-0 flex-1 flex items-center gap-3">
                <img :src="coverUrl(t.coverName, 'xs')" alt="" width="40" height="60" loading="lazy" class="h-15 w-10 shrink-0 rounded-sm object-cover" />
                <div class="min-w-0 flex-1">
                <div class="flex flex-wrap items-center gap-2">
                  <NuxtLink :to="`/dashboard/media/${t.deckId}`" class="font-medium hover:underline truncate" v-bind="japaneseTextAttrs(localiseTitle(t))">
                    {{ localiseTitle(t) }}
                  </NuxtLink>
                  <Tag :value="t.mediaType" severity="secondary" />
                  <Tooltip v-for="flag in flags(t)" :key="flag.label" :content="flag.hint">
                    <Tag :value="flag.label" :severity="flag.severity" />
                  </Tooltip>
                </div>
                <div class="text-xs text-surface-600 dark:text-surface-300 mt-1 break-all">
                  <a :href="`https://jimaku.cc/entry/${t.jimakuEntryId}`" target="_blank" rel="noopener" class="underline">Jimaku {{ t.jimakuEntryId }}</a>
                  <span class="mx-1" aria-hidden="true">|</span>
                  <code class="whitespace-pre-line">{{ t.filePattern }}</code>
                </div>
                <p v-if="t.lastError" class="text-xs text-red-700 dark:text-red-300 mt-1">{{ t.lastError }}</p>
                </div>
              </div>

              <dl class="grid grid-cols-3 gap-x-4 text-sm shrink-0 lg:w-80">
                <div>
                  <dt class="text-xs text-surface-600 dark:text-surface-300">Ingested</dt>
                  <dd class="tabular-nums font-medium">{{ t.imported }} of {{ expected(t) ?? '?' }}</dd>
                </div>
                <div>
                  <dt class="text-xs text-surface-600 dark:text-surface-300">Aired</dt>
                  <dd class="tabular-nums">{{ t.finishedAiring ? 'Finished' : (t.airedEpisodes ?? 'Unknown') }}</dd>
                </div>
                <div>
                  <dt class="text-xs text-surface-600 dark:text-surface-300">{{ t.syncEnabled ? 'Next check' : 'Last check' }}</dt>
                  <dd class="text-xs leading-5">
                    {{ t.syncEnabled ? formatDateTime(t.nextCheckAt) : t.lastCheckedAt ? formatDateTime(t.lastCheckedAt) : 'Never' }}
                  </dd>
                </div>
              </dl>

              <div class="flex flex-wrap items-center gap-2 shrink-0">
                <Button label="Check Now" size="small" severity="secondary" @click="checkNow(t)" />
                <Button
                  :label="expandedId === t.deckId ? 'Hide Files' : 'Show Files'"
                  size="small"
                  severity="secondary"
                  :aria-expanded="expandedId === t.deckId"
                  @click="toggleExpanded(t)"
                />
              </div>
            </div>

            <div v-if="expandedId === t.deckId" class="px-3 pb-4 pt-1 bg-surface-50 dark:bg-surface-950">
              <div class="grid grid-cols-1 md:grid-cols-[minmax(0,1fr)_10rem_10rem] gap-3 items-start mb-3">
                <div>
                  <label :for="`pattern-${t.deckId}`" class="block text-sm font-medium mb-1">File pattern</label>
                  <Textarea
                    :id="`pattern-${t.deckId}`"
                    v-model="editPattern"
                    rows="1"
                    auto-resize
                    size="small"
                    class="w-full font-mono break-all"
                    :aria-describedby="`pattern-hint-${t.deckId}`"
                  />
                  <p :id="`pattern-hint-${t.deckId}`" class="text-xs text-surface-600 dark:text-surface-300 mt-1">For several seasons, enter one pattern per line, first season first.</p>
                </div>
                <div>
                  <label :for="`expected-${t.deckId}`" class="block text-sm font-medium mb-1">Episode count</label>
                  <InputNumber
                    v-model="editExpected"
                    :input-id="`expected-${t.deckId}`"
                    :min="1"
                    :placeholder="expectedPlaceholder(t)"
                    fluid
                  />
                </div>
                <div v-if="!t.anilistId">
                  <label :for="`season-${t.deckId}`" class="block text-sm font-medium mb-1">TMDB seasons</label>
                  <InputText
                    :id="`season-${t.deckId}`"
                    v-model="editSeasons"
                    placeholder="All"
                    :invalid="!parseSeasons(editSeasons)"
                    :aria-describedby="parseSeasons(editSeasons) ? undefined : `season-error-${t.deckId}`"
                    fluid
                  />
                  <p v-if="!parseSeasons(editSeasons)" :id="`season-error-${t.deckId}`" class="text-xs text-red-700 dark:text-red-300 mt-1">Enter season numbers, such as 1, 2.</p>
                </div>
              </div>
              <DashboardJimakuReleaseList
                v-if="editReleases && editReleases.length > 0"
                :releases="editReleases"
                :pattern="editPattern"
                class="mb-3 max-w-2xl"
                @toggle="toggleEditRelease(t, $event)"
              />
              <p v-else-if="editReleases" class="text-sm mb-3">No release could be read from the files of this entry.</p>
              <div class="flex flex-wrap items-center gap-2 mb-4">
                <Button label="Save" size="small" :loading="savingSettings" :disabled="!editPattern.trim() || !parseSeasons(editSeasons)" @click="saveSettings(t)" />
                <Button v-if="!editReleases" label="Show releases" size="small" severity="secondary" :loading="loadingReleases" @click="loadReleases(t)" />
                <Button v-if="t.syncEnabled" label="Pause" size="small" severity="secondary" @click="setSyncEnabled(t, false)" />
                <Button v-else label="Resume" size="small" severity="secondary" @click="setSyncEnabled(t, true)" />
                <Button label="Remove Tracking" size="small" severity="danger" text @click="removeTracker(t)" />
                <span class="text-xs text-surface-600 dark:text-surface-300">Removing keeps the deck and its episodes.</span>
              </div>

              <div v-if="loadingFiles && files.length === 0" class="text-sm text-surface-600 dark:text-surface-300">Loading files…</div>
              <div v-else-if="files.length === 0" class="text-sm text-surface-600 dark:text-surface-300">
                No matching file has been seen yet. The next check lists what the pattern finds.
              </div>

              <div v-for="group in fileGroups" :key="group.status" class="mb-3 last:mb-0">
                <h3 class="text-sm font-semibold mb-1">{{ groupTitles[group.status] }} ({{ group.items.length }})</h3>
                <ul class="rounded border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-200 dark:divide-surface-700">
                  <li v-for="file in group.items" :key="file.fileName" class="flex flex-col sm:flex-row sm:flex-wrap sm:items-center gap-x-3 gap-y-1 px-3 py-2 text-sm first:rounded-t last:rounded-b row-hover">
                    <span class="shrink-0 tabular-nums text-surface-600 dark:text-surface-300" :class="file.season == null ? 'w-10' : 'w-14'">{{ formatEpisode(file) }}</span>
                    <div class="min-w-0 flex-1">
                      <div class="break-all">{{ file.fileName }}</div>
                      <div v-if="file.episodeTitle && file.status !== 'Imported'" class="text-xs mt-0.5">
                        <span class="font-semibold">Title:</span> <span v-bind="japaneseTextAttrs(file.episodeTitle)">{{ file.episodeTitle }}</span>
                      </div>
                      <div v-if="splitReason(file.holdReason)" class="text-xs mt-0.5">
                        <span class="font-semibold">{{ splitReason(file.holdReason)!.label }}:</span>
                        {{ splitReason(file.holdReason)!.detail }}
                      </div>
                    </div>
                    <div class="flex items-center gap-2 shrink-0">
                      <Button
                        v-if="(file.status === 'Held' || file.status === 'Queued') && !file.holdReason?.startsWith('archive') && editingFile !== file.fileName"
                        label="Edit"
                        size="small"
                        severity="secondary"
                        text
                        :aria-label="`Edit the episode number and title of ${file.fileName}`"
                        @click="startEpisodeEdit(file)"
                      />
                      <template v-if="file.status === 'Held'">
                        <Button
                          v-if="!file.holdReason?.startsWith('archive')"
                          label="Approve"
                          size="small"
                          :aria-label="`Approve ${file.fileName}`"
                          @click="setFileStatus(t.deckId, file, 'Queued')"
                        />
                        <Button label="Ignore" size="small" severity="secondary" :aria-label="`Ignore ${file.fileName}`" @click="setFileStatus(t.deckId, file, 'Ignored')" />
                      </template>
                      <Button
                        v-else-if="file.status === 'Queued'"
                        label="Put on Hold"
                        size="small"
                        severity="secondary"
                        :aria-label="`Put ${file.fileName} on hold`"
                        @click="setFileStatus(t.deckId, file, 'Held')"
                      />
                      <Button
                        v-else-if="file.status === 'Ignored'"
                        label="Restore"
                        size="small"
                        severity="secondary"
                        :aria-label="`Restore ${file.fileName}`"
                        @click="setFileStatus(t.deckId, file, 'Held')"
                      />
                      <NuxtLink v-else-if="file.childDeckId" :to="`/dashboard/media/${file.childDeckId}`" class="text-xs underline">Subdeck {{ file.childDeckId }}</NuxtLink>
                    </div>
                    <form
                      v-if="editingFile === file.fileName && (file.status === 'Held' || file.status === 'Queued')"
                      class="w-full basis-full grid grid-cols-1 sm:grid-cols-[9rem_minmax(0,1fr)_auto] gap-3 items-end py-2 sm:pl-13"
                      @submit.prevent="saveEpisode(t.deckId, file)"
                      @keydown.esc="editingFile = null"
                    >
                      <div>
                        <label for="editEpisodeNumber" class="block text-sm font-medium mb-1">Episode number</label>
                        <InputNumber v-model="editNumber" input-id="editEpisodeNumber" :min="0" :max="9999" :max-fraction-digits="1" locale="en-US" :use-grouping="false" placeholder="From name" autofocus fluid />
                      </div>
                      <div>
                        <label for="editEpisodeTitle" class="block text-sm font-medium mb-1">Episode title</label>
                        <InputText id="editEpisodeTitle" v-model="editTitle" maxlength="200" placeholder="Numbered by position" fluid />
                      </div>
                      <div class="flex gap-2">
                        <Button type="submit" label="Save" size="small" :loading="savingEpisode" />
                        <Button type="button" label="Cancel" size="small" severity="secondary" @click="editingFile = null" />
                      </div>
                    </form>
                  </li>
                </ul>
                <div v-if="group.status === 'Queued'" class="mt-2">
                  <Button label="Ingest Now" size="small" @click="checkNow(t)" />
                </div>
              </div>
            </div>
          </template>
        </li>
      </ul>
    </section>

    <section ref="addSection" aria-labelledby="add-heading" class="scroll-mt-20">
      <h2 id="add-heading" class="text-xl font-semibold mb-3">Track a Show</h2>

      <div v-show="linkedEntry == null" class="max-w-2xl mb-4">
        <label for="jimakuSearch" class="block text-sm font-medium mb-1">Jimaku entry</label>
        <div class="flex flex-col sm:flex-row gap-2">
          <SelectButton v-model="searchKind" :options="kindOptions" option-label="label" option-value="value" :allow-empty="false" aria-label="Entry type" />
          <InputGroup class="flex-1">
            <InputText id="jimakuSearch" v-model="searchQuery" placeholder="Title, entry number, or entry link" @keydown.enter="search" />
            <Button label="Find" icon="pi pi-search" :loading="searching" :disabled="!searchQuery.trim()" @click="search" />
          </InputGroup>
        </div>

        <div v-if="searchResults && searchResults.length === 0" class="text-sm mt-3">No entry matches this title. Try the romaji title or paste the entry link.</div>
        <ul
          v-else-if="searchResults"
          class="mt-3 rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-200 dark:divide-surface-700 max-h-72 overflow-y-auto"
        >
          <li v-for="result in searchResults" :key="result.id">
            <a
              :href="jimakuEntryPath(result.id, searchKind)"
              :target="searchKind === 'film' ? '_blank' : undefined"
              class="block px-3 py-2 min-h-11 hover:bg-surface-100 dark:hover:bg-surface-800 focus-visible:outline focus-visible:outline-2 focus-visible:outline-primary-500 focus-visible:-outline-offset-2"
              @click="onResultClick($event, result.id)"
            >
              <span class="font-medium">{{ result.name }}</span>
              <span v-if="result.japaneseName" class="block text-xs text-surface-600 dark:text-surface-300" v-bind="japaneseTextAttrs(result.japaneseName)">{{ result.japaneseName }}</span>
            </a>
          </li>
        </ul>

      </div>

      <div v-show="jimakuId == null && !searchResults" class="mt-6">
        <h3 class="font-semibold mb-2">{{ searchKind === 'film' ? 'Films on Jimaku' : 'Entries not tracked yet' }}</h3>
        <DashboardJimakuTriageList
          v-model:scope="triageScope"
          v-model:view="triageView"
          v-model:query="triageQuery"
          v-model:year-from="triageYearFrom"
          v-model:year-to="triageYearTo"
          :kind="searchKind"
          :entries="triage.shown.value"
          :counts="triage.counts.value"
          :remaining="triage.remaining.value"
          :pending="triage.pending.value"
          :loaded="triage.loaded.value"
          :loading-more="triage.loadingMore.value"
          :error="triage.error.value"
          @more="triage.showMore"
          @select="openFromTriage"
          @hide="triage.hide"
          @unhide="triage.unhide"
          @retry="triage.load()"
        />
      </div>

      <Message v-if="previewError" severity="error" :closable="false" class="mb-4 max-w-2xl">{{ previewError }}</Message>
      <div v-else-if="jimakuId != null && !preview" class="text-sm text-surface-600 dark:text-surface-300">Reading entry {{ jimakuId }}…</div>

      <div v-if="preview" class="grid grid-cols-1 xl:grid-cols-[minmax(0,26rem)_minmax(0,1fr)] gap-6">
        <div>
          <div class="rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 p-4 mb-4">
            <div class="flex flex-wrap items-center gap-1 mb-2 -ml-2">
              <Button label="Choose another entry" icon="pi pi-arrow-left" size="small" severity="secondary" text @click="backToList" />
              <div v-if="preview.trackedDeckId == null" class="ml-auto flex gap-1">
                <Button v-if="fromTriage" label="Skip" size="small" severity="secondary" text aria-label="Skip to the next entry" @click="skipEntry" />
                <Button label="Hide" size="small" severity="secondary" text aria-label="Hide this entry" @click="hideEntry" />
              </div>
            </div>
            <h3 class="font-semibold">
              <a :href="`https://jimaku.cc/entry/${preview.entry.id}`" target="_blank" rel="noopener" class="hover:underline">
                {{ preview.entry.name }}
                <i class="pi pi-external-link text-xs align-middle" aria-hidden="true" />
              </a>
            </h3>
            <div v-if="preview.entry.japaneseName" class="text-sm" v-bind="japaneseTextAttrs(preview.entry.japaneseName)">{{ preview.entry.japaneseName }}</div>
            <div class="text-sm text-surface-600 dark:text-surface-300 mt-2">
              {{ preview.entry.mediaType }}, Jimaku {{ preview.entry.id }}.
              <template v-if="preview.airing?.total != null">
                {{ preview.entry.anilistId ? 'AniList' : 'TMDB' }} lists {{ preview.airing.total }} episodes<template v-if="preview.airing.finished"
                  >, finished airing</template
                ><template v-else-if="preview.airing.aired != null">, {{ preview.airing.aired }} aired</template>.
              </template>
              <template v-else>The episode count is unknown.</template>
            </div>
          </div>

          <Message v-if="blocker" severity="warn" :closable="false" class="mb-4">
            {{ blocker }}
            <NuxtLink v-if="preview.entry.isMovie" :to="jimakuEntryPath(preview.entry.id, 'film')" class="underline ml-1">Import this film</NuxtLink>
            <NuxtLink v-if="preview.trackedDeckId != null" :to="`/dashboard/media/${preview.trackedDeckId}`" class="underline ml-1">Open deck {{ preview.trackedDeckId }}</NuxtLink>
          </Message>
          <Message v-else-if="preview.existingDeck && targetDeckId == null" severity="warn" :closable="false" class="mb-4">
            <span v-bind="japaneseTextAttrs(preview.existingDeck.originalTitle)">{{ preview.existingDeck.originalTitle }}</span> is already on Jiten as deck {{ preview.existingDeck.deckId }}.
            <template v-if="preview.existingDeck.seasonUncertain">Check that it covers this season.</template>
            <Button label="Track That Deck" size="small" class="ml-2" @click="targetDeckId = preview.existingDeck.deckId" />
          </Message>

          <DashboardJimakuReleaseList v-if="preview.groups.length > 0" :releases="preview.groups" :pattern="pattern" class="mb-4" @toggle="useRelease" />

          <div class="mb-4">
            <label for="newPattern" class="block text-sm font-medium mb-1">File pattern</label>
            <Textarea
              id="newPattern"
              v-model="pattern"
              rows="1"
              auto-resize
              size="small"
              class="w-full font-mono break-all"
              placeholder="Show.S01E*.WEBRip.Netflix.ja[cc].srt"
              aria-describedby="newPatternHint"
            />
            <p id="newPatternHint" class="text-xs text-surface-600 dark:text-surface-300 mt-1">
              * stands for any text. Upper and lower case are treated alike. Select a file in the list to build the pattern from its name. For several seasons,
              enter one pattern per line, first season first.
            </p>
          </div>

          <div class="grid grid-cols-2 gap-3 mb-4">
            <div>
              <label for="targetDeck" class="block text-sm font-medium mb-1">Existing deck number</label>
              <InputNumber v-model="targetDeckId" input-id="targetDeck" :use-grouping="false" :min="1" placeholder="New deck" fluid />
            </div>
            <div>
              <label for="newExpected" class="block text-sm font-medium mb-1">Episode count</label>
              <InputNumber
                v-model="newExpected"
                input-id="newExpected"
                :min="1"
                :placeholder="preview.airing?.total != null ? String(preview.airing.total) : 'Unknown'"
                fluid
              />
            </div>
            <div v-if="!preview.entry.anilistId">
              <label for="newSeasons" class="block text-sm font-medium mb-1">TMDB seasons</label>
              <InputText
                id="newSeasons"
                v-model="newSeasons"
                placeholder="All"
                :invalid="!newSeasonNumbers"
                :aria-describedby="newSeasonNumbers ? undefined : 'newSeasonsError'"
                fluid
              />
              <p v-if="!newSeasonNumbers" id="newSeasonsError" class="text-xs text-red-700 dark:text-red-300 mt-1">Enter season numbers, such as 1, 2.</p>
            </div>
          </div>

          <p v-if="preview.targetDeck" class="text-sm mb-4">
            <span v-bind="japaneseTextAttrs(preview.targetDeck.originalTitle)">{{ preview.targetDeck.originalTitle }}</span> has {{ preview.targetDeck.episodeCount }} subdecks.
            <template v-if="preview.targetDeck.episodeCount > 0 && preview.targetDeck.namedEpisodeCount === 0">
              None carries a file name, so the first {{ alreadyInDeck }} matching files count as already ingested.
            </template>
          </p>

          <p v-if="preview.patternValid" class="text-sm mb-4" aria-live="polite">
            <span class="font-semibold tabular-nums">{{ matchedFiles.length }}</span> matching,
            <span class="font-semibold tabular-nums">{{ toIngest }}</span> to ingest<template v-if="alreadyInDeck"
              >, <span class="font-semibold tabular-nums">{{ alreadyInDeck }}</span> already in the deck</template
            ><template v-if="toHold">, <span class="font-semibold tabular-nums">{{ toHold }}</span> on hold</template>.
          </p>

          <Button
            :label="targetDeckId == null ? 'Create Deck & Track' : 'Start Tracking'"
            icon="pi pi-plus"
            :loading="submitting"
            :disabled="!canSubmit"
            @click="submit"
          />
        </div>

        <div class="min-w-0">
          <h3 class="font-semibold mb-2">Files in This Entry ({{ previewFiles.length }})</h3>
          <div v-if="previewFiles.length === 0" class="text-sm">This entry has no file yet. Tracking can start once the first episode is uploaded.</div>
          <ul
            v-else
            class="rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-200 dark:divide-surface-700 overflow-y-auto"
            style="max-height: min(70vh, 44rem)"
          >
            <li v-for="file in previewFiles" :key="file.name">
              <button
                type="button"
                class="w-full text-left flex flex-col sm:flex-row sm:items-center gap-x-3 gap-y-1 px-3 py-2 min-h-11 hover:bg-surface-100 dark:hover:bg-surface-800 focus-visible:outline focus-visible:outline-2 focus-visible:outline-primary-500 focus-visible:-outline-offset-2"
                :class="file.matched ? 'bg-primary-50 dark:bg-primary-950' : ''"
                :aria-label="`Build the pattern from ${file.name}`"
                @click="pattern = suggestPattern(file.name)"
              >
                <span class="min-w-0 flex-1 break-all text-sm" :class="file.matched ? 'font-medium' : ''">{{ file.name }}</span>
                <span class="flex items-center gap-2 shrink-0 text-xs">
                  <Tag v-if="file.inDeck" value="In deck" severity="secondary" />
                  <Tag v-else-if="file.position != null" :value="`Episode ${file.position}`" severity="success" />
                  <Tag v-else-if="file.status === 'Held'" :value="`Hold: ${splitReason(file.holdReason)?.label ?? ''}`" severity="warn" />
                  <span class="tabular-nums text-surface-600 dark:text-surface-300">{{ formatSize(file.size) }}</span>
                </span>
              </button>
            </li>
          </ul>
        </div>
      </div>
    </section>
  </div>
</template>
