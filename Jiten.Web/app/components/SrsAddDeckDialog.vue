<script setup lang="ts">
  import { formatNumber } from '~/utils/formatNumber';
  import {
    type FranchiseNode,
    type MediaGroupMembers,
    type MediaSuggestion,
    type StudyDeckDto,
    DeckDownloadType,
    DeckOrder,
    KanjiDeckSource,
    MediaGroupKind,
    StudyDeckType,
    MediaType,
  } from '~/types';
  import { coverUrl } from '~/utils/coverImage';
  import { buildGroupStudyFilter, groupTypesForForm } from '~/utils/mediaGroupStudyDeck';
  import { countByMediaType, mediaGroupKindWord } from '~/utils/mediaGroup';
  import { studyDeckPresentation } from '~/utils/studyDeckPresentation';
  import { useSrsStore } from '~/stores/srsStore';
  import { useToast } from 'primevue/usetoast';
  import { debounce } from 'perfect-debounce';
  import { importErrorMessage } from '~/utils/importErrors';
  import { toggled } from '~/utils/toggled';

  type Mode = 'manual' | 'target' | 'occurrence';

  type PreselectedDeck = { deckId: number; originalTitle: string; coverName?: string | null };
  type PreselectedGroup = {
    kind: MediaGroupKind;
    id: number;
    name: string;
    /** Given by the page that opens the dialog, which skips the fetch and starts from its filters. */
    members?: FranchiseNode[];
    mediaTypes?: MediaType[];
    excludedDeckIds?: number[];
  };

  const props = defineProps<{
    visible: boolean;
    preselectedDeck?: PreselectedDeck;
    preselectedGroup?: PreselectedGroup;
    editDeck?: StudyDeckDto;
    preselectedFrequencyListId?: number;
    initialFilterMode?: Mode;
    initialMinOccurrences?: number;
    initialOrder?: DeckOrder;
    startAt?: 'kanji' | 'kanji-list' | null;
  }>();

  const emit = defineEmits(['update:visible', 'smart']);
  const { $api } = useNuxtApp();
  const srsStore = useSrsStore();
  const { isPlus, hasFeature, fetched: planFetched } = useJitenPlus();
  const { hasKanji: kanjiStudyEnabled } = useSrsCardType();
  const hasSmartDeck = computed(() => srsStore.studyDecks.some((d) => d.deckType === StudyDeckType.Smart));

  function pickSmart() {
    localVisible.value = false;
    emit('smart');
  }
  const toast = useToast();
  const localiseTitle = useLocaliseTitle();
  const router = useRouter();

  const localVisible = ref(props.visible);
  watch(
    () => props.visible,
    (v) => {
      localVisible.value = v;
    }
  );
  watch(localVisible, (v) => {
    emit('update:visible', v);
  });
  watch(
    () => props.visible,
    (v) => {
      if (v && props.startAt && !props.editDeck) step.value = 'kanji';
    }
  );

  const isEditMode = computed(() => !!props.editDeck);

  type Step = 'type' | 'search' | 'filters' | 'global' | 'static' | 'static-import-preview' | 'kanji';

  function initialStep(): Step {
    if (props.editDeck) {
      if (props.editDeck.deckType === StudyDeckType.GlobalDynamic) return 'global';
      if (props.editDeck.deckType === StudyDeckType.StaticWordList) return 'static';
      if (props.editDeck.deckType === StudyDeckType.KanjiDynamic) return 'kanji';
      return 'filters';
    }
    if (props.startAt) return 'kanji';
    if (props.preselectedDeck || props.preselectedGroup) return 'filters';
    if (props.preselectedFrequencyListId) return 'global';
    return 'type';
  }

  const step = ref<Step>(initialStep());
  const selectedDeck = ref<{ deckId: number; title: string; coverName?: string } | null>(
    props.editDeck?.deckType === StudyDeckType.MediaDeck
      ? { deckId: props.editDeck.deckId!, title: props.editDeck.title, coverName: props.editDeck.coverName }
      : props.preselectedDeck
        ? { deckId: props.preselectedDeck.deckId, title: props.preselectedDeck.originalTitle, coverName: props.preselectedDeck.coverName ?? undefined }
        : null
  );

  watch(
    () => props.preselectedDeck,
    (deck) => {
      if (deck) {
        selectedDeck.value = { deckId: deck.deckId, title: deck.originalTitle, coverName: deck.coverName ?? undefined };
        step.value = 'filters';
      }
    }
  );

  function groupFromDeck(deck: StudyDeckDto): PreselectedGroup {
    return { kind: deck.groupKind ?? MediaGroupKind.Series, id: deck.groupId!, name: studyDeckPresentation(deck, localiseTitle).name };
  }

  const selectedGroup = ref<PreselectedGroup | null>(
    props.editDeck?.deckType === StudyDeckType.MediaGroup ? groupFromDeck(props.editDeck) : (props.preselectedGroup ?? null)
  );
  const isGroupMode = computed(() => !!selectedGroup.value);
  const groupKindWord = computed(() => mediaGroupKindWord(selectedGroup.value?.kind));
  const groupKey = (group: { kind: MediaGroupKind; id: number } | null | undefined) => (group ? `${group.kind}:${group.id}` : null);
  const groupMembers = ref<Pick<MediaGroupMembers, 'kind' | 'id' | 'members'> | null>(null);
  const groupLoadFailed = ref(false);
  const storedGroupTypes = ref<MediaType[] | null>(null);
  const groupTypes = ref<MediaType[]>([]);
  const groupExcluded = ref<number[]>([]);

  const groupTypeCounts = computed(() => countByMediaType(groupMembers.value?.members ?? []));
  const groupAvailableTypes = computed<MediaType[]>(() => [...groupTypeCounts.value.keys()].sort((a, b) => a - b));

  const groupMemberOptions = computed(() =>
    (groupMembers.value?.members ?? []).map((m) => ({ value: m.deckId, label: `${localiseTitle(m)} (${getMediaTypeText(m.mediaType)})` }))
  );

  const groupFilter = computed(() =>
    buildGroupStudyFilter(
      groupTypes.value,
      groupAvailableTypes.value,
      groupExcluded.value,
      (groupMembers.value?.members ?? []).map((m) => m.deckId)
    )
  );

  async function loadGroupMembers(group: PreselectedGroup) {
    groupLoadFailed.value = false;
    if (group.members) {
      groupMembers.value = { kind: group.kind, id: group.id, members: group.members };
      groupTypes.value = groupTypesForForm(group.mediaTypes, groupAvailableTypes.value);
      groupExcluded.value = [...(group.excludedDeckIds ?? [])];
      return;
    }
    groupMembers.value = null;
    try {
      const members = await $api<MediaGroupMembers>('media-group/members', { query: { kind: group.kind, id: group.id } });
      if (groupKey(selectedGroup.value) !== groupKey(group)) return;
      groupMembers.value = members;
      groupTypes.value = groupTypesForForm(storedGroupTypes.value, groupAvailableTypes.value);
    } catch {
      groupMembers.value = null;
      groupLoadFailed.value = true;
    }
  }

  watch(
    () => groupKey(selectedGroup.value),
    () => {
      if (selectedGroup.value) loadGroupMembers(selectedGroup.value);
    },
    { immediate: true }
  );

  watch(
    () => props.preselectedGroup,
    (group) => {
      if (group) {
        selectedGroup.value = group;
        step.value = 'filters';
      }
    }
  );

  function modeFromDownloadType(dt: number): Mode {
    if (dt === DeckDownloadType.TargetCoverage) return 'target';
    if (dt === DeckDownloadType.OccurrenceCount) return 'occurrence';
    return 'manual';
  }

  function applyEditDeck(deck: StudyDeckDto | undefined) {
    if (!deck) return;
    if (deck.deckType === StudyDeckType.MediaDeck || deck.deckType === StudyDeckType.MediaGroup) {
      if (deck.deckType === StudyDeckType.MediaGroup) {
        const group = groupFromDeck(deck);
        storedGroupTypes.value = deck.groupMediaTypes ?? null;
        groupExcluded.value = [...(deck.groupExcludedDeckIds ?? [])];
        selectedGroup.value = group;
        selectedDeck.value = null;
        if (groupKey(groupMembers.value) === groupKey(group)) groupTypes.value = groupTypesForForm(storedGroupTypes.value, groupAvailableTypes.value);
      } else {
        selectedDeck.value = { deckId: deck.deckId!, title: deck.title, coverName: deck.coverName };
        selectedGroup.value = null;
      }
      downloadMode.value = modeFromDownloadType(deck.downloadType);
      downloadType.value = [
        DeckDownloadType.Full,
        DeckDownloadType.TopGlobalFrequency,
        DeckDownloadType.TopDeckFrequency,
        DeckDownloadType.TopChronological,
      ].includes(deck.downloadType)
        ? deck.downloadType
        : DeckDownloadType.TopGlobalFrequency;
      deckOrder.value = props.initialOrder ?? deck.order;
      minFrequency.value = deck.minFrequency;
      maxFrequency.value = deck.maxFrequency;
      targetPercentage.value = deck.targetPercentage ?? 80;
      startFromKnown.value = deck.startFromKnown ?? false;
      if (deck.minOccurrences) {
        occurrenceFilterType.value = 'gte';
        occurrenceThreshold.value = deck.minOccurrences;
      } else if (deck.maxOccurrences) {
        occurrenceFilterType.value = 'lte';
        occurrenceThreshold.value = deck.maxOccurrences;
      }
      mediaPosFilter.value = parseSavedPosFilter(deck.posFilter);
      excludeKana.value = deck.excludeKana;
      step.value = 'filters';
    } else if (deck.deckType === StudyDeckType.GlobalDynamic) {
      globalName.value = deck.name;
      globalDescription.value = deck.description ?? '';
      globalOrder.value = deck.order;
      globalMinFreq.value = deck.minGlobalFrequency;
      globalMaxFreq.value = deck.maxGlobalFrequency;
      globalPosFilter.value = parseSavedPosFilter(deck.posFilter);
      excludeKana.value = deck.excludeKana;
      freqSource.value = frequencySourceKey(deck.frequencyMediaType, deck.frequencyListId);
      globalNameTouched.value = true;
      step.value = 'global';
    } else if (deck.deckType === StudyDeckType.StaticWordList) {
      staticName.value = deck.name;
      staticDescription.value = deck.description ?? '';
      staticOrder.value = deck.order;
      step.value = 'static';
    } else if (deck.deckType === StudyDeckType.KanjiDynamic) {
      step.value = 'kanji';
    }
  }

  watch(() => props.editDeck, applyEditDeck);

  // Step: Search (media)
  const searchQuery = ref('');
  const searchResults = ref<MediaSuggestion[]>([]);
  const searching = ref(false);

  const debouncedSearch = debounce(async (query: string) => {
    if (query.length < 2) {
      searchResults.value = [];
      return;
    }
    searching.value = true;
    try {
      const response = await $api<{ suggestions: MediaSuggestion[] }>('media-deck/search-suggestions', {
        query: { query, limit: 10 },
      });
      searchResults.value = response.suggestions ?? [];
    } catch {
      searchResults.value = [];
    } finally {
      searching.value = false;
    }
  }, 300);

  watch(searchQuery, (q) => debouncedSearch(q));

  function selectMediaDeck(suggestion: MediaSuggestion) {
    selectedDeck.value = { deckId: suggestion.deckId, title: suggestion.originalTitle, coverName: suggestion.coverName };
    step.value = 'filters';
  }

  // Media filters
  const downloadMode = ref<Mode>(props.initialFilterMode ?? 'manual');
  const downloadType = ref(DeckDownloadType.TopGlobalFrequency);
  const deckOrder = ref(props.initialOrder ?? DeckOrder.DeckFrequency);
  const minFrequency = ref(0);
  const maxFrequency = ref(30000);
  const targetPercentage = ref(80);
  const targetPercentageModel = computed({
    get: () => targetPercentage.value,
    set: (value: number) => {
      const clamped = Math.min(100, Math.max(1, value ?? 1));
      targetPercentage.value = Math.round(clamped * 10) / 10;
    },
  });
  const editingTargetPercentage = ref(false);
  const targetPercentageInput = ref<{ $el?: HTMLElement } | null>(null);

  async function startEditingTargetPercentage() {
    editingTargetPercentage.value = true;
    await nextTick();
    const input = targetPercentageInput.value?.$el?.querySelector('input');
    input?.focus();
    input?.select();
  }

  function stopEditingTargetPercentage() {
    editingTargetPercentage.value = false;
    targetPercentageModel.value = targetPercentage.value;
  }
  const startFromKnown = ref(false);
  const occurrenceFilterType = ref<'gte' | 'lte'>('gte');
  const occurrenceThreshold = ref(props.initialMinOccurrences ?? 10);
  const mediaPosFilter = ref<string[]>([]);
  const excludeKana = ref(false);
  const adding = ref(false);
  const previewCount = ref<{ total: number; unlearned: number } | null>(null);
  const isCountLoading = ref(false);

  watch(downloadMode, (mode) => {
    if (isEditMode.value || deckOrder.value === DeckOrder.SentenceUnlock) return;
    deckOrder.value = mode === 'manual' ? DeckOrder.GlobalFrequency : DeckOrder.DeckFrequency;
  });

  const computedDownloadType = computed(() => {
    if (downloadMode.value === 'target') return DeckDownloadType.TargetCoverage;
    if (downloadMode.value === 'occurrence') return DeckDownloadType.OccurrenceCount;
    return downloadType.value;
  });

  let countRequestId = 0;
  const hasFilterSubject = computed(() => !!selectedDeck.value || !!selectedGroup.value);

  function subjectPayload() {
    if (selectedGroup.value) {
      return { deckType: StudyDeckType.MediaGroup, groupKind: selectedGroup.value.kind, groupId: selectedGroup.value.id, ...groupFilter.value };
    }
    return { deckType: StudyDeckType.MediaDeck, deckId: selectedDeck.value?.deckId };
  }

  const fetchPreviewCount = async () => {
    if (!hasFilterSubject.value || step.value !== 'filters') return;
    const reqId = ++countRequestId;
    isCountLoading.value = true;
    try {
      const response = await $api<{ total: number; unlearned: number }>('srs/study-decks/preview-count', {
        method: 'POST',
        body: {
          ...subjectPayload(),
          downloadType: computedDownloadType.value,
          order: deckOrder.value,
          minFrequency: minFrequency.value,
          maxFrequency: maxFrequency.value,
          targetPercentage: downloadMode.value === 'target' ? targetPercentage.value : undefined,
          startFromKnown: downloadMode.value === 'target' ? startFromKnown.value : undefined,
          minOccurrences: downloadMode.value === 'occurrence' && occurrenceFilterType.value === 'gte' ? occurrenceThreshold.value : undefined,
          maxOccurrences: downloadMode.value === 'occurrence' && occurrenceFilterType.value === 'lte' ? occurrenceThreshold.value : undefined,
          posFilter: mediaPosFilter.value.length > 0 ? JSON.stringify(mediaPosFilter.value) : undefined,
          excludeKana: excludeKana.value,
        },
      });
      if (reqId === countRequestId && response && typeof response.total === 'number') {
        previewCount.value = response;
      }
    } catch {
      if (reqId === countRequestId) previewCount.value = null;
    } finally {
      if (reqId === countRequestId) isCountLoading.value = false;
    }
  };
  const fetchPreviewCountDebounced = debounce(fetchPreviewCount, 500);

  watch(
    [
      step,
      () => selectedDeck.value?.deckId,
      () => groupKey(selectedGroup.value),
      () => (groupMembers.value ? JSON.stringify(groupFilter.value) : null),
      computedDownloadType,
      downloadType,
      deckOrder,
      minFrequency,
      maxFrequency,
      targetPercentage,
      startFromKnown,
      occurrenceFilterType,
      occurrenceThreshold,
      mediaPosFilter,
      excludeKana,
    ],
    () => {
      if (step.value !== 'filters' || !hasFilterSubject.value) {
        previewCount.value = null;
        return;
      }
      // The group filter is unknown until the members load; that load triggers the count.
      if (selectedGroup.value && !groupMembers.value) return;
      fetchPreviewCountDebounced();
    }
  );

  // Frequency deck fields
  const globalName = ref('');
  const globalNameTouched = ref(false);
  const globalDescription = ref('');
  const globalOrder = ref(DeckOrder.GlobalFrequency);
  const globalMinFreq = ref<number | undefined>(1);
  const globalMaxFreq = ref<number | undefined>(10000);
  const globalPosFilter = ref<string[]>([]);

  type SavedFrequencyList = { id: number; name: string; isSaved: boolean };

  function frequencySourceKey(mediaType?: number, listId?: number) {
    if (listId) return 'list:' + listId;
    if (mediaType) return 'type:' + mediaType;
    return 'global';
  }

  const freqSource = ref(frequencySourceKey(undefined, props.preselectedFrequencyListId));
  const mediaTypeDeckCounts = ref<Record<number, number>>({});
  const savedFrequencyLists = ref<SavedFrequencyList[]>([]);

  const frequencyMediaType = computed(() => (freqSource.value.startsWith('type:') ? Number(freqSource.value.slice(5)) : undefined));
  const frequencyListId = computed(() => (freqSource.value.startsWith('list:') ? Number(freqSource.value.slice(5)) : undefined));

  const frequencySourceLabel = computed(() => {
    if (frequencyListId.value) return savedFrequencyLists.value.find((l) => l.id === frequencyListId.value)?.name ?? 'your list';
    if (frequencyMediaType.value) return getMediaTypeText(frequencyMediaType.value);
    return 'Global';
  });

  const frequencySourceGroups = computed(() => {
    const groups: { label: string; items: { label: string; value: string }[] }[] = [
      { label: 'Everything', items: [{ label: 'Global', value: 'global' }] },
      {
        label: 'Media type',
        items: getListedMediaTypes().map((type) => ({
          label: mediaTypeDeckCounts.value[type]
            ? getMediaTypeText(type) + ' - ' + formatNumber(mediaTypeDeckCounts.value[type]!) + ' decks'
            : getMediaTypeText(type),
          value: 'type:' + type,
        })),
      },
    ];

    if (savedFrequencyLists.value.length > 0) {
      groups.push({
        label: 'Your frequency lists',
        items: savedFrequencyLists.value.map((list) => ({ label: list.name, value: 'list:' + list.id })),
      });
    }

    return groups;
  });

  const defaultFrequencyDeckName = computed(() => {
    if (frequencyListId.value) return frequencySourceLabel.value + ' Deck';
    if (frequencyMediaType.value) return frequencySourceLabel.value + ' Frequency Deck';
    return 'Global Frequency Deck';
  });

  watch(
    [freqSource, savedFrequencyLists],
    () => {
      if (isEditMode.value || globalNameTouched.value) return;
      if (freqSource.value === 'global' && !globalName.value) return;
      if (frequencyListId.value && !savedFrequencyLists.value.some((l) => l.id === frequencyListId.value)) return;
      globalName.value = defaultFrequencyDeckName.value;
    },
    { immediate: true }
  );

  async function loadFrequencySources() {
    try {
      // mediaByType is keyed by enum name ("Anime"), not the numeric value.
      const stats = await $api<{ mediaByType: Record<string, number> }>('stats/get-global-stats');
      const counts: Record<number, number> = {};
      for (const [name, count] of Object.entries(stats?.mediaByType ?? {})) {
        const type = MediaType[name as keyof typeof MediaType];
        if (typeof type === 'number') counts[type] = count;
      }
      mediaTypeDeckCounts.value = counts;
    } catch {
      mediaTypeDeckCounts.value = {};
    }

    try {
      const lists = await $api<SavedFrequencyList[]>('frequency-lists');
      savedFrequencyLists.value = (lists ?? []).filter((list) => list.isSaved);
    } catch {
      // Custom lists are Jiten+ only; without them the selector offers global and media types alone.
      savedFrequencyLists.value = [];
    }
  }

  watch(
    localVisible,
    (open) => {
      if (!open) return;
      loadFrequencySources();
      srsStore.fetchSettings();
    },
    { immediate: true }
  );

  // Static Word List fields
  const staticName = ref('');
  const staticDescription = ref('');
  const staticOrder = ref(DeckOrder.ImportOrder);

  // Static import fields
  const importParseFullText = ref(false);
  const importFile = ref<File | null>(null);
  const importUploading = ref(false);
  const importCommitting = ref(false);
  const importPreviewToken = ref('');
  const importMatched = ref<{ wordId: number; readingIndex: number; text: string; reading: string }[]>([]);
  const importUnmatched = ref<string[]>([]);
  const importTotalLines = ref(0);
  const importTruncatedAt = ref<number | null>(null);
  const importExcludedWordIds = ref(new Set<number>());

  const importIncludedCount = computed(() => importMatched.value.length - importExcludedWordIds.value.size);

  function toggleImportExclude(wordId: number) {
    importExcludedWordIds.value = toggled(importExcludedWordIds.value, wordId);
  }

  const importIsFullTextOnly = computed(() => (importFile.value ? isFullTextOnlyFile(importFile.value.name) : false));

  function onImportFileSelect(event: any) {
    const files = event.target?.files || event.files;
    if (files && files.length > 0) {
      importFile.value = files[0];
      if (importIsFullTextOnly.value) importParseFullText.value = true;
    }
  }

  async function uploadAndPreview() {
    if (!importFile.value) return;
    importUploading.value = true;
    try {
      const useFullText = importParseFullText.value || importIsFullTextOnly.value;
      const result = await srsStore.importPreview(importFile.value, useFullText);
      importPreviewToken.value = result.previewToken;
      importMatched.value = result.matched;
      importUnmatched.value = result.unmatched;
      importTotalLines.value = result.totalLines;
      importTruncatedAt.value = result.truncatedAt;
      if (!staticName.value) {
        staticName.value = importFile.value.name.replace(/\.[^.]+$/, '');
      }
      step.value = 'static-import-preview';
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Upload failed', detail: importErrorMessage(error), life: 5000 });
    } finally {
      importUploading.value = false;
    }
  }

  async function commitImport() {
    if (!staticName.value.trim()) {
      toast.add({ severity: 'warn', summary: 'Name required', life: 3000 });
      return;
    }
    importCommitting.value = true;
    try {
      const excluded = importExcludedWordIds.value.size > 0 ? [...importExcludedWordIds.value] : undefined;
      const result = await srsStore.importCommit(importPreviewToken.value, staticName.value, staticDescription.value || undefined, excluded);
      toast.add({ severity: 'success', summary: `Imported ${importIncludedCount.value} words`, life: 3000 });
      localVisible.value = false;
      const createdId = result.userStudyDeckId;
      resetForm();
      router.push(`/srs/decks/${createdId}/vocabulary`);
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Import failed', detail: importErrorMessage(error), life: 5000 });
    } finally {
      importCommitting.value = false;
    }
  }

  const dialogHeader = computed(() => {
    if (isEditMode.value) return 'Edit Study Deck';
    if (step.value === 'type') return 'Add Study Deck';
    if (step.value === 'search') return 'Add Media Deck';
    if (step.value === 'filters') return isGroupMode.value ? `Study a ${groupKindWord.value.toLowerCase()}` : 'Configure Media Deck';
    if (step.value === 'global') return isEditMode.value ? 'Edit Frequency Deck' : 'Add Frequency Deck';
    if (step.value === 'static-import-preview') return 'Import Preview';
    if (step.value === 'static') return isEditMode.value ? 'Edit Word List' : 'Create Word List';
    if (step.value === 'kanji') return 'Add Kanji Deck';
    return 'Add Study Deck';
  });

  async function addDeck() {
    adding.value = true;
    try {
      if (step.value === 'filters' && hasFilterSubject.value) {
        const filterPayload = {
          deckType: isGroupMode.value ? StudyDeckType.MediaGroup : StudyDeckType.MediaDeck,
          ...(isGroupMode.value ? groupFilter.value : {}),
          downloadType: computedDownloadType.value,
          order: deckOrder.value,
          minFrequency: minFrequency.value,
          maxFrequency: maxFrequency.value,
          targetPercentage: downloadMode.value === 'target' ? targetPercentage.value : undefined,
          startFromKnown: downloadMode.value === 'target' ? startFromKnown.value : undefined,
          minOccurrences: downloadMode.value === 'occurrence' && occurrenceFilterType.value === 'gte' ? occurrenceThreshold.value : undefined,
          maxOccurrences: downloadMode.value === 'occurrence' && occurrenceFilterType.value === 'lte' ? occurrenceThreshold.value : undefined,
          posFilter: mediaPosFilter.value.length > 0 ? JSON.stringify(mediaPosFilter.value) : undefined,
          excludeKana: excludeKana.value,
        };

        if (isEditMode.value && props.editDeck) {
          await srsStore.updateStudyDeck(props.editDeck.userStudyDeckId, filterPayload);
          toast.add({ severity: 'success', summary: 'Deck filters updated', life: 3000 });
        } else {
          await srsStore.addStudyDeck({ ...subjectPayload(), ...filterPayload });
          toast.add({ severity: 'success', summary: 'Deck added to study list', life: 3000 });
        }
      } else if (step.value === 'global') {
        const payload = {
          deckType: StudyDeckType.GlobalDynamic,
          name: globalName.value,
          description: globalDescription.value || undefined,
          downloadType: DeckDownloadType.Full,
          order: globalOrder.value,
          minFrequency: 0,
          maxFrequency: 0,
          minGlobalFrequency: globalMinFreq.value,
          maxGlobalFrequency: globalMaxFreq.value,
          posFilter: globalPosFilter.value.length > 0 ? JSON.stringify(globalPosFilter.value) : undefined,
          excludeKana: excludeKana.value,
          frequencyMediaType: frequencyMediaType.value,
          frequencyListId: frequencyListId.value,
        };

        if (isEditMode.value && props.editDeck) {
          await srsStore.updateStudyDeck(props.editDeck.userStudyDeckId, payload);
          toast.add({ severity: 'success', summary: 'Deck updated', life: 3000 });
        } else {
          await srsStore.addStudyDeck(payload);
          toast.add({ severity: 'success', summary: 'Frequency deck created', life: 3000 });
        }
      } else if (step.value === 'static') {
        const payload = {
          deckType: StudyDeckType.StaticWordList,
          name: staticName.value,
          description: staticDescription.value || undefined,
          downloadType: DeckDownloadType.Full,
          order: staticOrder.value,
          minFrequency: 0,
          maxFrequency: 0,
          excludeKana: false,
        };

        if (isEditMode.value && props.editDeck) {
          await srsStore.updateStudyDeck(props.editDeck.userStudyDeckId, payload);
          toast.add({ severity: 'success', summary: 'Word list updated', life: 3000 });
        } else {
          const result = await srsStore.addStudyDeck(payload);
          toast.add({ severity: 'success', summary: 'Word list created', life: 3000 });
          localVisible.value = false;
          const createdId = result.userStudyDeckId;
          resetForm();
          router.push(`/srs/decks/${createdId}/vocabulary`);
          return;
        }
      }
      localVisible.value = false;
      resetForm();
    } catch (error: any) {
      toast.add({ severity: 'error', summary: 'Error', detail: extractApiError(error, 'Failed to save deck'), life: 5000 });
    } finally {
      adding.value = false;
    }
  }

  function onKanjiSaved(result: { deckId: number | null; isList: boolean }) {
    localVisible.value = false;
    resetForm();
    if (result.isList && result.deckId) router.push(`/srs/decks/${result.deckId}/kanji`);
  }

  function resetForm() {
    step.value = initialStep();
    searchQuery.value = '';
    searchResults.value = [];
    if (!props.preselectedDeck && !props.editDeck) selectedDeck.value = null;
    if (!props.preselectedGroup && !props.editDeck) selectedGroup.value = null;
    groupTypes.value = groupTypesForForm(props.editDeck ? storedGroupTypes.value : props.preselectedGroup?.mediaTypes, groupAvailableTypes.value);
    groupExcluded.value = [...((props.editDeck ? props.editDeck.groupExcludedDeckIds : props.preselectedGroup?.excludedDeckIds) ?? [])];
    downloadMode.value = props.initialFilterMode ?? 'manual';
    downloadType.value = DeckDownloadType.TopGlobalFrequency;
    deckOrder.value = props.initialOrder ?? DeckOrder.DeckFrequency;
    minFrequency.value = 0;
    maxFrequency.value = 30000;
    targetPercentage.value = 80;
    editingTargetPercentage.value = false;
    startFromKnown.value = false;
    occurrenceFilterType.value = 'gte';
    occurrenceThreshold.value = props.initialMinOccurrences ?? 10;
    mediaPosFilter.value = [];
    excludeKana.value = false;
    previewCount.value = null;
    globalName.value = '';
    globalNameTouched.value = false;
    globalDescription.value = '';
    globalOrder.value = DeckOrder.GlobalFrequency;
    globalMinFreq.value = 1;
    globalMaxFreq.value = 10000;
    globalPosFilter.value = [];
    freqSource.value = frequencySourceKey(undefined, props.preselectedFrequencyListId);
    staticName.value = '';
    staticDescription.value = '';
    staticOrder.value = DeckOrder.ImportOrder;
    importFile.value = null;
    importParseFullText.value = false;
    importPreviewToken.value = '';
    importMatched.value = [];
    importUnmatched.value = [];
    importTotalLines.value = 0;
    importTruncatedAt.value = null;
    importExcludedWordIds.value = new Set();
  }

  function goBack() {
    if (props.preselectedDeck || props.preselectedGroup) {
      localVisible.value = false;
    } else if (step.value === 'filters') {
      step.value = 'search';
      selectedDeck.value = null;
    } else if (step.value === 'static-import-preview') {
      step.value = 'static';
    } else {
      step.value = 'type';
    }
  }

  const downloadTypeOptions = [
    { label: 'Full', value: DeckDownloadType.Full },
    { label: 'Top Global Frequency', value: DeckDownloadType.TopGlobalFrequency },
    { label: 'Top Deck Frequency', value: DeckDownloadType.TopDeckFrequency },
    { label: 'Top Chronological', value: DeckDownloadType.TopChronological },
  ];

  const canUseSentenceOrder = computed(() => hasFeature('sentence-order'));
  const sentenceOrderLapsed = computed(() => deckOrder.value === DeckOrder.SentenceUnlock && planFetched.value && !canUseSentenceOrder.value);
  const rankOrderLabel = computed(() => {
    const listId = srsStore.studySettings.defaultFrequencyListId;
    return frequencyOrderLabel(srsStore.studySettings, listId ? savedFrequencyLists.value.find((l) => l.id === listId)?.name : null);
  });

  const orderOptions = computed(() => [
    { label: 'Chronological', value: DeckOrder.Chronological },
    { label: rankOrderLabel.value, value: DeckOrder.GlobalFrequency },
    { label: 'Deck Frequency', value: DeckOrder.DeckFrequency },
    { label: 'Random', value: DeckOrder.Random },
    ...(isGroupMode.value
      ? []
      : [
          {
            label: getDeckOrderText(DeckOrder.SentenceUnlock),
            value: DeckOrder.SentenceUnlock,
            plusOnly: !canUseSentenceOrder.value,
            disabled: !canUseSentenceOrder.value && deckOrder.value !== DeckOrder.SentenceUnlock,
          },
        ]),
  ]);

  const globalOrderOptions = computed(() => [
    { label: 'Frequency rank', value: DeckOrder.GlobalFrequency },
    { label: 'Random', value: DeckOrder.Random },
  ]);

  const staticOrderOptions = computed(() => [
    { label: 'Import Order', value: DeckOrder.ImportOrder },
    { label: rankOrderLabel.value, value: DeckOrder.GlobalFrequency },
    { label: 'Deck Frequency', value: DeckOrder.DeckFrequency },
    { label: 'Random', value: DeckOrder.Random },
  ]);

  const modeOptions = [
    { label: 'Manual Range', value: 'manual' },
    { label: 'Target Coverage', value: 'target' },
    { label: 'Occurrence Count', value: 'occurrence' },
  ];

  // Runs last: the form refs it fills are declared above, and a dialog mounted with editDeck already set never sees the watcher fire.
  applyEditDeck(props.editDeck);
</script>

<template>
  <Dialog
    v-model:visible="localVisible"
    :header="dialogHeader"
    modal
    :style="{ width: step === 'static-import-preview' ? '600px' : '550px', maxWidth: '95vw', minHeight: '450px' }"
    :pt="{ content: { class: 'p-4' } }"
  >
    <!-- Step: Choose deck type -->
    <div v-if="step === 'type'" class="flex flex-col gap-3">
      <button
        class="flex items-center gap-4 p-4 rounded-lg border border-gray-200 dark:border-gray-700 hover:border-purple-400 dark:hover:border-purple-500 transition-colors text-left cursor-pointer"
        @click="step = 'search'"
      >
        <Icon name="material-symbols:book-2" size="28" class="text-purple-500 shrink-0" />
        <div>
          <div class="font-semibold">Media Deck</div>
          <div class="text-sm text-gray-500 dark:text-gray-400">Study vocabulary from anime, novels, games, etc.</div>
        </div>
      </button>
      <button
        class="flex items-center gap-4 p-4 rounded-lg border border-gray-200 dark:border-gray-700 hover:border-blue-400 dark:hover:border-blue-500 transition-colors text-left cursor-pointer"
        @click="step = 'global'"
      >
        <Icon name="material-symbols:language" size="28" class="text-blue-500 shrink-0" />
        <div>
          <div class="font-semibold">Frequency Deck</div>
          <div class="text-sm text-gray-500 dark:text-gray-400">
            Study words by frequency rank, by global frequency, media type frequency or custom frequency.
          </div>
        </div>
      </button>
      <button
        class="flex items-center gap-4 p-4 rounded-lg border border-gray-200 dark:border-gray-700 hover:border-green-400 dark:hover:border-green-500 transition-colors text-left cursor-pointer"
        @click="step = 'static'"
      >
        <Icon name="material-symbols:list-alt" size="28" class="text-green-500 shrink-0" />
        <div>
          <div class="font-semibold">Word List</div>
          <div class="text-sm text-gray-500 dark:text-gray-400">Create a custom word list or import from file. Also used for mining with Jiten Reader.</div>
        </div>
      </button>
      <button
        v-if="!hasSmartDeck"
        class="flex items-center gap-4 p-4 rounded-lg border border-gray-200 dark:border-gray-700 hover:border-primary-400 dark:hover:border-primary-500 transition-colors text-left cursor-pointer"
        @click="pickSmart"
      >
        <Icon name="material-symbols:track-changes" size="28" class="text-primary-500 shrink-0" />
        <div>
          <div class="font-semibold flex items-center gap-2">Smart Deck <JitenPlusBadge v-if="!isPlus" :link="false" /></div>
          <div class="text-sm text-gray-500 dark:text-gray-400">Automatically selects the best words to learn for what you're currently immersing in.</div>
        </div>
      </button>
      <button
        class="flex items-center gap-4 p-4 rounded-lg border border-gray-200 dark:border-gray-700 hover:border-teal-400 dark:hover:border-teal-500 transition-colors text-left cursor-pointer"
        @click="step = 'kanji'"
      >
        <Icon name="mdi:ideogram-cjk" size="28" class="text-teal-500 shrink-0" />
        <div>
          <div class="font-semibold">Kanji Deck</div>
          <div class="text-sm text-gray-500 dark:text-gray-400">Study kanji by JLPT level, school grade, course, media or your own list.</div>
          <div v-if="!kanjiStudyEnabled" class="text-xs text-gray-500 dark:text-gray-400 mt-1">
            Adding one turns on kanji study. It can be turned off in SRS Settings.
          </div>
        </div>
      </button>
    </div>

    <!-- Step: Media search -->
    <div v-if="step === 'search'">
      <div class="flex items-center gap-2 mb-4">
        <Button icon="pi pi-arrow-left" severity="secondary" text size="small" @click="goBack" />
        <span class="text-sm text-gray-500 dark:text-gray-400">Search for a media deck</span>
      </div>
      <div class="mb-4">
        <InputText v-model="searchQuery" placeholder="Type to search..." class="w-full" autofocus />
      </div>

      <div v-if="searching" class="flex justify-center py-4">
        <ProgressSpinner style="width: 30px; height: 30px" />
      </div>

      <div v-else class="flex flex-col gap-1 max-h-[400px] overflow-y-auto" role="listbox" aria-label="Search results">
        <div
          v-for="result in searchResults"
          :key="result.deckId"
          role="option"
          tabindex="0"
          class="flex items-center gap-3 p-2 rounded cursor-pointer hover:bg-gray-100 dark:hover:bg-gray-700 transition-colors"
          @click="selectMediaDeck(result)"
          @keydown.enter="selectMediaDeck(result)"
        >
          <img
            :src="coverUrl(result.coverName, 'xs')"
            :alt="localiseTitle(result)"
            class="w-10 h-14 object-cover rounded shrink-0"
          />
          <div class="flex-1 min-w-0">
            <div class="text-sm font-medium truncate" v-bind="japaneseTextAttrs(localiseTitle(result))">{{ localiseTitle(result) }}</div>
            <div class="text-xs text-gray-500 dark:text-gray-400">{{ getMediaTypeText(result.mediaType) }}</div>
          </div>
        </div>
        <div v-if="searchQuery.length >= 2 && searchResults.length === 0 && !searching" class="text-center text-sm text-gray-500 dark:text-gray-400 py-4">
          No results found
        </div>
      </div>
    </div>

    <!-- Step: Media deck filters -->
    <div v-if="step === 'filters' && (selectedDeck || selectedGroup)">
      <div class="flex items-center gap-2 mb-4 pb-3 border-b border-gray-200 dark:border-gray-700">
        <Button v-if="!preselectedDeck && !preselectedGroup && !isEditMode" icon="pi pi-arrow-left" severity="secondary" text size="small" @click="goBack" />
        <span v-if="selectedGroup" class="font-semibold min-w-0 break-words">
          {{ groupKindWord }}: <span v-bind="japaneseTextAttrs(selectedGroup.name)">{{ selectedGroup.name }}</span>
        </span>
        <span v-else-if="selectedDeck" class="font-semibold" v-bind="japaneseTextAttrs(selectedDeck.title)">{{ selectedDeck.title }}</span>
      </div>

      <template v-if="selectedGroup">
        <p v-if="groupLoadFailed" class="mb-3 text-sm text-red-600 dark:text-red-400">
          This {{ groupKindWord.toLowerCase() }} could not be loaded, so its media types and titles are unavailable.
        </p>
        <template v-else-if="groupMembers">
          <fieldset v-if="groupAvailableTypes.length > 1" class="mb-3">
            <legend class="block text-sm font-medium mb-1">Media types</legend>
            <div class="flex flex-wrap gap-x-4 gap-y-2">
              <div v-for="type in groupAvailableTypes" :key="type" class="flex items-center gap-2">
                <Checkbox v-model="groupTypes" :input-id="`groupType${type}`" :value="type" />
                <label :for="`groupType${type}`" class="text-sm cursor-pointer">
                  {{ getMediaTypePluralText(type) }}
                  <span class="text-gray-500 dark:text-gray-400">({{ groupTypeCounts.get(type) ?? 0 }})</span>
                </label>
              </div>
            </div>
          </fieldset>
          <div class="mb-3">
            <label for="groupExcluded" class="block text-sm font-medium mb-1">Skip titles <span class="text-gray-400">(optional)</span></label>
            <MultiSelect
              v-model="groupExcluded"
              input-id="groupExcluded"
              :options="groupMemberOptions"
              option-label="label"
              option-value="value"
              placeholder="Every title is included"
              filter
              display="chip"
              :max-selected-labels="3"
              selected-items-label="{0} titles skipped"
              class="w-full"
            />
          </div>
        </template>
        <div v-else class="mb-3 flex items-center gap-2 text-sm text-gray-500 dark:text-gray-400">
          <i class="pi pi-spin pi-spinner text-xs" />
          <span>Loading the {{ groupKindWord.toLowerCase() }}...</span>
        </div>
      </template>

      <div class="mb-4">
        <label class="block text-sm font-medium mb-1">Filter Mode</label>
        <SelectButton v-model="downloadMode" :options="modeOptions" option-label="label" option-value="value" class="w-full" />
      </div>

      <template v-if="downloadMode === 'manual'">
        <div class="mb-3">
          <label class="block text-sm font-medium mb-1">Download Type</label>
          <Select v-model="downloadType" :options="downloadTypeOptions" option-label="label" option-value="value" class="w-full" />
        </div>
        <div v-if="downloadType !== DeckDownloadType.Full" class="grid grid-cols-1 sm:grid-cols-2 gap-3 mb-3">
          <div class="min-w-0">
            <label class="block text-xs mb-1">Min</label>
            <InputNumber v-model="minFrequency" :min="0" class="w-full [&_input]:w-full" />
          </div>
          <div class="min-w-0">
            <label class="block text-xs mb-1">Max</label>
            <InputNumber v-model="maxFrequency" :min="0" class="w-full [&_input]:w-full" />
          </div>
        </div>
      </template>

      <template v-if="downloadMode === 'target'">
        <div class="mb-3">
          <div class="flex items-center gap-1 text-sm font-medium mb-1">
            <span>Target Coverage:</span>
            <InputNumber
              v-if="editingTargetPercentage"
              ref="targetPercentageInput"
              v-model="targetPercentageModel"
              :min="1"
              :max="100"
              :step="0.1"
              :min-fraction-digits="1"
              :max-fraction-digits="1"
              suffix="%"
              class="w-24"
              input-class="w-24 py-1"
              @blur="stopEditingTargetPercentage"
              @focusout="stopEditingTargetPercentage"
              @keydown.enter.prevent="stopEditingTargetPercentage"
            />
            <button v-else type="button" class="cursor-text underline decoration-dotted underline-offset-2" @click="startEditingTargetPercentage">
              {{ targetPercentage.toFixed(1) }}%
            </button>
          </div>
          <Slider v-model="targetPercentageModel" :min="1" :max="100" :step="0.1" class="w-full" />
        </div>
        <div class="flex items-center gap-2 mb-3">
          <Checkbox v-model="startFromKnown" input-id="srsStartFromKnown" :binary="true" />
          <label for="srsStartFromKnown" class="text-sm cursor-pointer">Start from my current coverage</label>
        </div>
      </template>

      <template v-if="downloadMode === 'occurrence'">
        <div class="grid grid-cols-1 sm:grid-cols-2 gap-3 mb-3">
          <div class="min-w-0">
            <label class="block text-xs mb-1">Filter Type</label>
            <Select
              v-model="occurrenceFilterType"
              :options="[
                { label: 'Over or equal to (≥)', value: 'gte' },
                { label: 'Under or equal to (≤)', value: 'lte' },
              ]"
              option-value="value"
              option-label="label"
              class="w-full"
            />
          </div>
          <div class="min-w-0">
            <label class="block text-xs mb-1">Threshold</label>
            <InputNumber v-model="occurrenceThreshold" :min="1" :useGrouping="false" class="w-full [&_input]:w-full" />
          </div>
        </div>
      </template>

      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">Only include words tagged <span class="text-gray-400">(optional)</span></label>
        <PosFilterSelect v-model="mediaPosFilter" />
      </div>

      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">Card Order</label>
        <Select v-model="deckOrder" :options="orderOptions" option-label="label" option-value="value" option-disabled="disabled" class="w-full">
          <template #option="{ option }">
            <span class="flex items-center gap-2">{{ option.label }} <JitenPlusBadge v-if="option.plusOnly" :link="false" /></span>
          </template>
        </Select>
        <p v-if="sentenceOrderLapsed" class="mt-1 text-xs text-gray-500 dark:text-gray-400">
          Sentence unlock needs
          <NuxtLink to="/jiten-plus" class="text-primary-600 dark:text-primary-400 hover:underline">Jiten+</NuxtLink>. New cards follow deck frequency until
          you subscribe again.
        </p>
        <p v-else-if="deckOrder === DeckOrder.SentenceUnlock && selectedDeck" class="mt-1 text-xs text-gray-500 dark:text-gray-400">
          New cards follow the list on this title's
          <NuxtLink :to="`/decks/media/${selectedDeck.deckId}/sentences`" class="text-primary-600 dark:text-primary-400 hover:underline"
            >sentences page</NuxtLink
          >, presenting to you the words that will make the most sentences readable first. The order updates as you learn.
        </p>
      </div>

      <div class="flex flex-col gap-2 mb-4">
        <div class="flex items-center gap-2">
          <Checkbox v-model="excludeKana" input-id="excludeKana" :binary="true" />
          <label for="excludeKana" class="text-sm cursor-pointer">Exclude kana-only words</label>
        </div>
      </div>

      <div class="flex items-center justify-between mb-3">
        <span class="text-sm text-gray-600 dark:text-gray-300 inline-flex items-center gap-2">
          <template v-if="isCountLoading">
            <i class="pi pi-spin pi-spinner text-gray-400 dark:text-gray-400 text-xs" />
            <span>Counting...</span>
          </template>
          <template v-else-if="previewCount !== null">
            <span
              >~<span class="font-bold text-gray-900 dark:text-gray-100">{{ formatNumber(previewCount.total) }}</span> words match
              <span v-if="previewCount.unlearned !== previewCount.total" class="text-gray-500"
                >(<span class="font-bold text-gray-900 dark:text-gray-100">{{ formatNumber(previewCount.unlearned) }}</span> unknown)</span
              >
            </span>
          </template>
        </span>
      </div>
      <Button
        :label="isEditMode ? 'Save Changes' : 'Add to Study List'"
        class="w-full"
        :loading="adding"
        :disabled="isGroupMode && (!groupMembers || (groupAvailableTypes.length > 1 && groupTypes.length === 0))"
        @click="addDeck"
      />
    </div>

    <!-- Step: Global Dynamic form -->
    <div v-if="step === 'global'">
      <div v-if="!isEditMode" class="flex items-center gap-2 mb-4">
        <Button icon="pi pi-arrow-left" severity="secondary" text size="small" @click="goBack" />
      </div>

      <div class="mb-3">
        <label for="freqSource" class="block text-sm font-medium mb-1">Frequency source</label>
        <Select
          id="freqSource"
          v-model="freqSource"
          :options="frequencySourceGroups"
          option-group-label="label"
          option-group-children="items"
          option-label="label"
          option-value="value"
          class="w-full"
        />
        <p class="text-xs text-gray-500 dark:text-gray-400 mt-1">Ranks come from {{ frequencySourceLabel }}.</p>
      </div>

      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">Deck Name</label>
        <InputText v-model="globalName" placeholder="e.g. Top 5000 words" class="w-full" :maxlength="200" @input="globalNameTouched = true" />
      </div>
      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">Description <span class="text-gray-400">(optional)</span></label>
        <Textarea v-model="globalDescription" class="w-full" rows="2" :maxlength="2000" />
      </div>
      <div class="grid grid-cols-1 sm:grid-cols-2 gap-3 mb-3">
        <div class="min-w-0">
          <label class="block text-xs mb-1">Min Rank ({{ frequencySourceLabel }})</label>
          <InputNumber v-model="globalMinFreq" :min="1" class="w-full [&_input]:w-full" />
        </div>
        <div class="min-w-0">
          <label class="block text-xs mb-1">Max Rank ({{ frequencySourceLabel }})</label>
          <InputNumber v-model="globalMaxFreq" :min="1" class="w-full [&_input]:w-full" />
        </div>
      </div>

      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">Only include words tagged <span class="text-gray-400">(optional)</span></label>
        <PosFilterSelect v-model="globalPosFilter" />
      </div>

      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">Card Order</label>
        <Select v-model="globalOrder" :options="globalOrderOptions" option-label="label" option-value="value" class="w-full" />
      </div>

      <div class="flex flex-col gap-2 mb-4">
        <div class="flex items-center gap-2">
          <Checkbox v-model="excludeKana" input-id="gExcludeKana" :binary="true" />
          <label for="gExcludeKana" class="text-sm cursor-pointer">Exclude kana-only words</label>
        </div>
      </div>

      <Button :label="isEditMode ? 'Save Changes' : 'Create Deck'" class="w-full" :loading="adding" :disabled="!globalName.trim()" @click="addDeck" />
    </div>

    <!-- Step: Static Word List form -->
    <div v-if="step === 'static'">
      <div v-if="!isEditMode" class="flex items-center gap-2 mb-4">
        <Button icon="pi pi-arrow-left" severity="secondary" text size="small" @click="goBack" />
      </div>

      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">List Name</label>
        <InputText v-model="staticName" placeholder="e.g. JLPT N2 Vocabulary" class="w-full" :maxlength="200" />
      </div>
      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">Description <span class="text-gray-400">(optional)</span></label>
        <Textarea v-model="staticDescription" class="w-full" rows="2" :maxlength="2000" />
      </div>
      <div class="mb-4">
        <label class="block text-sm font-medium mb-1">Card Order</label>
        <Select v-model="staticOrder" :options="staticOrderOptions" option-label="label" option-value="value" class="w-full" />
      </div>

      <template v-if="!isEditMode">
        <div class="mb-4">
          <label class="block text-sm font-medium mb-2">Import from file <span class="text-gray-400">(optional)</span></label>
          <input
            type="file"
            :accept="IMPORT_ACCEPT_ATTR"
            class="block w-full text-sm text-gray-500 dark:text-gray-400 file:mr-4 file:py-2 file:px-4 file:rounded file:border-0 file:text-sm file:font-semibold file:bg-purple-50 file:text-purple-700 dark:file:bg-purple-900/30 dark:file:text-purple-300 hover:file:bg-purple-100 dark:hover:file:bg-purple-800/40"
            @change="onImportFileSelect"
          />
          <p class="text-xs text-gray-400 mt-1">Supports {{ IMPORT_ACCEPT_EXTENSIONS.join(', ') }}</p>
        </div>

        <div v-if="importFile && !importIsFullTextOnly" class="mb-4">
          <label class="block text-sm font-medium mb-1">Input mode</label>
          <SelectButton
            :model-value="importParseFullText ? 'fulltext' : 'wordlist'"
            :options="[
              { label: 'Word list', value: 'wordlist' },
              { label: 'Full text', value: 'fulltext' },
            ]"
            option-label="label"
            option-value="value"
            @update:model-value="(v: string) => (importParseFullText = v === 'fulltext')"
          />
          <p class="text-xs text-gray-400 mt-1">{{ importParseFullText ? 'Extracts all vocabulary from sentences' : 'One word per line' }}</p>
        </div>
        <div v-if="importFile && importIsFullTextOnly" class="text-xs text-gray-400 mb-4">All vocabulary will be extracted from this file.</div>

        <div class="flex gap-2">
          <Button
            v-if="importFile"
            label="Upload & Preview"
            icon="pi pi-upload"
            class="flex-1"
            :loading="importUploading"
            :disabled="!staticName.trim()"
            @click="uploadAndPreview"
          />
          <Button
            :label="importFile ? 'Create Empty' : 'Create Word List'"
            :severity="importFile ? 'secondary' : undefined"
            :class="importFile ? 'flex-1' : 'w-full'"
            :loading="adding"
            :disabled="!staticName.trim()"
            @click="addDeck"
          />
        </div>
      </template>
      <template v-else>
        <Button label="Save Changes" class="w-full" :loading="adding" :disabled="!staticName.trim()" @click="addDeck" />
      </template>
    </div>

    <LazySrsKanjiDeckForm
      v-if="step === 'kanji'"
      :key="editDeck?.userStudyDeckId ?? 'new'"
      :edit-deck="editDeck"
      :initial-source="startAt === 'kanji-list' ? KanjiDeckSource.List : undefined"
      :initial-media="startAt === 'kanji' ? preselectedDeck : undefined"
      @back="goBack"
      @saved="onKanjiSaved"
    />

    <!-- Step: Static import preview -->
    <div v-if="step === 'static-import-preview'">
      <div class="flex items-center justify-between mb-4 pb-3 border-b border-gray-200 dark:border-gray-700">
        <Button icon="pi pi-arrow-left" severity="secondary" text size="small" @click="goBack" />
        <span class="text-sm text-gray-500 dark:text-gray-400">{{ importTotalLines }} lines parsed</span>
      </div>

      <SrsImportPreview
        :matched="importMatched"
        :unmatched="importUnmatched"
        :truncated-at="importTruncatedAt"
        :excluded-word-ids="importExcludedWordIds"
        @toggle-exclude="toggleImportExclude"
      />

      <div class="mb-3">
        <label class="block text-sm font-medium mb-1">Deck Name</label>
        <InputText v-model="staticName" class="w-full" :maxlength="200" />
      </div>

      <Button
        :label="`Import ${importIncludedCount} words`"
        class="w-full"
        :loading="importCommitting"
        :disabled="importIncludedCount === 0 || !staticName.trim()"
        @click="commitImport"
      />
    </div>
  </Dialog>
</template>
