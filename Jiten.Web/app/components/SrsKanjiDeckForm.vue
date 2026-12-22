<script setup lang="ts">
  import { debounce } from 'perfect-debounce';
  import { useToast } from 'primevue/usetoast';
  import { useSrsStore } from '~/stores/srsStore';
  import { type KanjiDeckPreviewCount, type KanjiSourceDeck, type MediaSuggestion, type StudyDeckDto, KanjiDeckSource } from '~/types';
  import { coverUrl } from '~/utils/coverImage';
  import { formatNumber } from '~/utils/formatNumber';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { isRangedKanjiSource, KANJI_DECK_SOURCES, kanjiDeckRangeOptions, kanjiDeckSourceLabel } from '~/utils/kanjiDeck';
  import {
    buildKanjiDeckRequest,
    buildKanjiDeckUpdate,
    customKanji,
    defaultKanjiDeckName,
    emptyKanjiDeckValues,
    isKanjiTextTooLong,
    kanjiDeckValuesFromDeck,
    kanjiOrderOnSourceChange,
    kanjiOrderOptions,
    kanjiRangeToOptions,
    kanjiSourceForKind,
    kanjiSourceKind,
    MAX_KANJI_DECK_TEXT,
    normaliseKanjiRange,
    type KanjiDeckFormValues,
    type KanjiSourceKind,
  } from '~/utils/srsKanjiDeckForm';

  type MediaEntry = Pick<KanjiSourceDeck, 'deckId'> & Partial<KanjiSourceDeck>;

  const props = defineProps<{ editDeck?: StudyDeckDto; initialSource?: KanjiDeckSource; initialMedia?: MediaEntry }>();
  const emit = defineEmits<{ back: []; saved: [result: { deckId: number | null; isList: boolean }] }>();

  const srsStore = useSrsStore();
  const kanjiApi = useKanjiSrsApi();
  const toast = useToast();
  const localiseTitle = useLocaliseTitle();
  const { limits: planLimits, isPlus, fetched: planFetched } = useJitenPlus();

  const isEdit = computed(() => !!props.editDeck);

  function startingValues(): KanjiDeckFormValues {
    return props.editDeck
      ? kanjiDeckValuesFromDeck(props.editDeck)
      : emptyKanjiDeckValues(props.initialSource ?? (props.initialMedia ? KanjiDeckSource.Media : KanjiDeckSource.Jlpt));
  }

  const storedMedia = new Map((props.editDeck?.kanjiSourceDecks ?? []).map((d) => [d.deckId, d]));

  const { mediaDeckIds: startingMediaDeckIds, ...startingForm } = startingValues();
  const form = reactive<Omit<KanjiDeckFormValues, 'mediaDeckIds'>>(startingForm);
  const mediaDecks = ref<MediaEntry[]>(
    props.initialMedia && !props.editDeck ? [props.initialMedia] : startingMediaDeckIds.map((deckId) => storedMedia.get(deckId) ?? { deckId })
  );
  const nameTouched = ref(isEdit.value);
  const orderChosen = ref(isEdit.value);
  const adding = ref(false);
  const saveError = ref<string | null>(null);

  const values = computed<KanjiDeckFormValues>(() => ({
    ...form,
    mediaDeckIds: mediaDecks.value.map((d) => d.deckId),
    minOccurrences: Math.max(1, Math.floor(Number(form.minOccurrences) || 1)),
  }));

  const setOptions = KANJI_DECK_SOURCES.filter((value) => kanjiSourceKind(value) === 'set').map((value) => ({ label: kanjiDeckSourceLabel(value), value }));
  const kindOptions: { label: string; value: KanjiSourceKind }[] = [
    { label: 'Kanji Set', value: 'set' },
    { label: 'Media', value: 'media' },
    { label: 'Custom List', value: 'list' },
  ];
  const lastSetSource = ref(kanjiSourceKind(form.source) === 'set' ? form.source : KanjiDeckSource.Jlpt);
  const sourceKind = computed({
    get: () => kanjiSourceKind(form.source),
    set: (kind) => {
      form.source = kanjiSourceForKind(kind, lastSetSource.value);
    },
  });
  const ranged = computed(() => isRangedKanjiSource(form.source));
  const rangeFromOptions = computed(() => kanjiDeckRangeOptions(form.source));
  const rangeToOptions = computed(() => kanjiRangeToOptions(form.source, form.rangeFrom));
  const orderOptions = computed(() => kanjiOrderOptions(form.source));
  const isMedia = computed(() => form.source === KanjiDeckSource.Media);
  const isList = computed(() => form.source === KanjiDeckSource.List);

  const mediaLabel = (entry: MediaEntry) => (entry.originalTitle ? localiseTitle({ ...entry, originalTitle: entry.originalTitle }) : `Deck ${entry.deckId}`);

  const pickerValue = ref<number | null>(null);

  function addMedia(suggestion: MediaSuggestion | null) {
    if (!suggestion) return;
    mediaDecks.value = [suggestion];
    nextTick(() => {
      pickerValue.value = null;
    });
  }

  function removeMedia(deckId: number) {
    mediaDecks.value = mediaDecks.value.filter((d) => d.deckId !== deckId);
  }

  watch(
    () => form.source,
    (source) => {
      const stored = props.editDeck && props.editDeck.kanjiSource === source ? props.editDeck : null;
      const range = normaliseKanjiRange(source, stored?.kanjiRangeFrom ?? null, stored?.kanjiRangeTo ?? null);
      form.rangeFrom = range.from;
      form.rangeTo = range.to;
      form.order = kanjiOrderOnSourceChange(source, form.order, orderChosen.value);
      if (kanjiSourceKind(source) === 'set') lastSetSource.value = source;
    }
  );

  watch(
    () => form.rangeFrom,
    (from) => {
      form.rangeTo = normaliseKanjiRange(form.source, from, form.rangeTo).to;
    }
  );

  const suggestedName = computed(() => {
    const only = mediaDecks.value[0];
    return defaultKanjiDeckName(values.value, only?.originalTitle ? localiseTitle({ ...only, originalTitle: only.originalTitle }) : undefined);
  });

  watch(
    suggestedName,
    (name) => {
      if (!nameTouched.value) form.name = name;
    },
    { immediate: true }
  );

  const textTooLong = computed(() => isKanjiTextTooLong(form.customText));
  const listKanjiCount = computed(() => customKanji(form.customText).length);

  const previewCount = ref<KanjiDeckPreviewCount | null>(null);
  const previewLoading = ref(false);
  const previewError = ref<string | null>(null);
  let previewRequestId = 0;

  const previewRequest = computed(() => {
    if (isList.value) return null;
    if (isMedia.value && mediaDecks.value.length === 0) return null;
    if (ranged.value && form.rangeFrom === null) return null;
    return { ...buildKanjiDeckRequest({ ...values.value, name: 'Preview' }), kanjiText: undefined };
  });

  async function fetchPreview() {
    const request = previewRequest.value;
    if (!request) return;
    const id = ++previewRequestId;
    previewLoading.value = true;
    try {
      const result = await kanjiApi.previewKanjiDeckCount(request);
      if (id === previewRequestId && typeof result?.total === 'number') {
        previewCount.value = result;
        previewError.value = null;
      }
    } catch (error) {
      if (id === previewRequestId) {
        previewCount.value = null;
        previewError.value = apiErrorMessage(error, 'Could not count the kanji.');
      }
    } finally {
      if (id === previewRequestId) previewLoading.value = false;
    }
  }

  const fetchPreviewDebounced = debounce(fetchPreview, 500);

  watch(
    () => JSON.stringify(previewRequest.value),
    () => {
      previewRequestId++;
      previewError.value = null;
      if (!previewRequest.value) {
        previewCount.value = null;
        previewLoading.value = false;
        return;
      }
      previewLoading.value = true;
      fetchPreviewDebounced();
    },
    { immediate: true }
  );

  const previewNewInDeck = computed(() => (previewCount.value ? previewCount.value.unlearned - (previewCount.value.components ?? 0) : 0));

  const noMatches = computed(() => !isList.value && !previewLoading.value && previewCount.value?.total === 0);

  const noMatchesText = computed(() =>
    isMedia.value ? 'No kanji reach this minimum. Lower the minimum occurrences or add more titles.' : 'No kanji match these settings.'
  );

  const capReached = computed(() => !isEdit.value && planFetched.value && srsStore.studyDeckUsage >= planLimits.value.studyDecks);

  const canSubmit = computed(
    () =>
      !!form.name.trim() && !(isMedia.value && mediaDecks.value.length === 0) && !(isList.value && textTooLong.value) && !noMatches.value && !capReached.value
  );

  const submitLabel = computed(() => (isEdit.value ? 'Save Changes' : 'Create Deck'));

  function resultSummary(result: { added?: number; skipped?: number; unknown?: number }) {
    if (result.added === undefined) return undefined;
    const parts = [`${formatNumber(result.added)} kanji added`];
    if (result.unknown) parts.push(`${formatNumber(result.unknown)} not recognised`);
    return parts.join(', ');
  }

  async function submit() {
    if (!canSubmit.value) return;
    adding.value = true;
    saveError.value = null;
    try {
      if (props.editDeck) {
        await srsStore.updateStudyDeck(props.editDeck.userStudyDeckId, buildKanjiDeckUpdate(values.value));
        toast.add({ severity: 'success', summary: 'Deck updated', life: 3000 });
        emit('saved', { deckId: props.editDeck.userStudyDeckId, isList: false });
        return;
      }
      const result = await srsStore.addStudyDeck(buildKanjiDeckRequest(values.value));
      toast.add({ severity: 'success', summary: 'Kanji deck created', detail: resultSummary(result), life: 3000 });
      emit('saved', { deckId: result.userStudyDeckId, isList: isList.value });
    } catch (error) {
      saveError.value = apiErrorMessage(error, 'Could not save the deck.');
    } finally {
      adding.value = false;
    }
  }
</script>

<template>
  <div>
    <div v-if="!isEdit" class="flex items-center gap-2 mb-4">
      <Button icon="pi pi-arrow-left" severity="secondary" text size="small" aria-label="Back" @click="emit('back')" />
    </div>

    <div class="mb-3">
      <span id="kanjiDeckKind" class="block text-sm font-medium mb-1">Kanji from</span>
      <SelectButton
        v-model="sourceKind"
        :options="kindOptions"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        aria-labelledby="kanjiDeckKind"
        class="w-full [&>*]:flex-1"
      />
    </div>

    <div v-if="sourceKind === 'set'" class="mb-3">
      <label for="kanjiDeckSource" class="block text-sm font-medium mb-1">Set</label>
      <Select
        v-model="form.source"
        input-id="kanjiDeckSource"
        :options="setOptions"
        option-label="label"
        option-value="value"
        scroll-height="24rem"
        class="w-full"
      />
    </div>

    <div v-if="ranged" class="grid grid-cols-2 gap-3 mb-3">
      <div class="min-w-0">
        <label for="kanjiDeckFrom" class="block text-sm font-medium mb-1">From</label>
        <Select v-model="form.rangeFrom" input-id="kanjiDeckFrom" :options="rangeFromOptions" option-label="label" option-value="value" class="w-full" />
      </div>
      <div class="min-w-0">
        <label for="kanjiDeckTo" class="block text-sm font-medium mb-1">To</label>
        <Select v-model="form.rangeTo" input-id="kanjiDeckTo" :options="rangeToOptions" option-label="label" option-value="value" class="w-full" />
      </div>
    </div>

    <template v-if="isMedia">
      <div class="mb-3">
        <label for="kanjiDeckMedia" class="block text-sm font-medium mb-1">Media deck</label>
        <MediaDeckPicker
          v-if="mediaDecks.length === 0"
          v-model="pickerValue"
          input-id="kanjiDeckMedia"
          placeholder="Search for a media deck"
          :allow-raw-id="false"
          @select="addMedia"
        />
        <ul v-else class="m-0 p-0 list-none">
          <li
            v-for="entry in mediaDecks"
            :key="entry.deckId"
            class="flex items-center gap-2 rounded-lg border border-surface-200 p-1.5 dark:border-surface-700"
          >
            <img v-if="entry.coverName" :src="coverUrl(entry.coverName, 'xs')" alt="" class="h-10 w-7 shrink-0 rounded object-cover" />
            <div v-else class="h-10 w-7 shrink-0 rounded bg-surface-100 dark:bg-surface-700" />
            <div class="min-w-0 flex-1">
              <div class="truncate text-sm font-medium" v-bind="japaneseTextAttrs(mediaLabel(entry))">{{ mediaLabel(entry) }}</div>
              <div v-if="entry.mediaType" class="text-xs text-gray-500 dark:text-gray-400">{{ getMediaTypeText(entry.mediaType) }}</div>
            </div>
            <Tooltip content="Remove" placement="top">
              <Button
                icon="pi pi-times"
                severity="secondary"
                text
                size="small"
                :aria-label="`Remove ${mediaLabel(entry)}`"
                @click="removeMedia(entry.deckId)"
              />
            </Tooltip>
          </li>
        </ul>
      </div>
      <div class="mb-3">
        <label for="kanjiDeckMinOccurrences" class="block text-sm font-medium mb-1">Minimum occurrences</label>
        <InputNumber
          v-model="form.minOccurrences"
          input-id="kanjiDeckMinOccurrences"
          :min="1"
          :use-grouping="false"
          :allow-empty="false"
          class="w-full [&_input]:w-full"
        />
        <p class="mt-1 mb-0 text-xs text-gray-500 dark:text-gray-400">Only kanji that are present at least this amount of time will be added to the deck.</p>
      </div>
    </template>

    <div v-if="isList && !isEdit" class="mb-3">
      <label for="kanjiDeckText" class="block text-sm font-medium mb-1">Kanji to add <span class="text-gray-400">(optional)</span></label>
      <Textarea id="kanjiDeckText" v-model="form.customText" rows="4" lang="ja" placeholder="日月火水木金土" class="w-full" />
      <p v-if="textTooLong" class="mt-1 mb-0 text-xs text-red-600 dark:text-red-400">
        The text is over the limit of {{ formatNumber(MAX_KANJI_DECK_TEXT) }} characters.
      </p>
    </div>
    <p v-else-if="isList" class="mb-3 mt-0 text-sm text-gray-600 dark:text-gray-300">
      <template v-if="editDeck?.kanjiSource === KanjiDeckSource.List">
        Add and remove kanji on the deck's
        <NuxtLink :to="`/srs/decks/${editDeck.userStudyDeckId}/kanji`" class="text-primary-600 dark:text-primary-400 hover:underline">kanji list</NuxtLink>.
      </template>
      <template v-else>Save the deck first, then add kanji on its kanji list.</template>
    </p>

    <div v-if="form.source === KanjiDeckSource.All" class="mb-3">
      <div class="flex items-center gap-2">
        <ToggleSwitch v-model="form.includeRare" input-id="kanjiDeckRare" class="shrink-0" />
        <label for="kanjiDeckRare" class="text-sm cursor-pointer">Include rare kanji</label>
      </div>
      <p class="mt-1 mb-0 text-xs text-gray-500 dark:text-gray-400">Rarely used kanji, and characters found in no dictionary word or study list.</p>
    </div>

    <div class="mb-3">
      <div class="flex items-center gap-2">
        <ToggleSwitch v-model="form.includeComponents" input-id="kanjiDeckComponents" class="shrink-0" />
        <label for="kanjiDeckComponents" class="text-sm cursor-pointer">Include components</label>
      </div>
      <p class="mt-1 mb-0 text-xs text-gray-500 dark:text-gray-400">Add kanji that compose the ones in your list but are not present in it.</p>
    </div>

    <div class="mb-3">
      <label for="kanjiDeckOrder" class="block text-sm font-medium mb-1">Card order</label>
      <Select
        v-model="form.order"
        input-id="kanjiDeckOrder"
        :options="orderOptions"
        option-label="label"
        option-value="value"
        class="w-full"
        @change="orderChosen = true"
      />
    </div>

    <div class="mb-3">
      <label for="kanjiDeckName" class="block text-sm font-medium mb-1">Deck name</label>
      <InputText id="kanjiDeckName" v-model="form.name" class="w-full" :maxlength="200" @input="nameTouched = true" />
    </div>
    <div class="mb-3">
      <label for="kanjiDeckDescription" class="block text-sm font-medium mb-1">Description <span class="text-gray-400">(optional)</span></label>
      <Textarea id="kanjiDeckDescription" v-model="form.description" class="w-full" rows="2" :maxlength="2000" />
    </div>

    <div class="mb-3 min-h-5 text-sm text-gray-600 dark:text-gray-300" aria-live="polite">
      <template v-if="isList">
        <span v-if="!isEdit && listKanjiCount > 0"
          ><span class="font-bold text-gray-900 dark:text-gray-100">{{ formatNumber(listKanjiCount) }}</span> kanji will be added</span
        >
      </template>
      <span v-else-if="previewLoading" class="inline-flex items-center gap-2">
        <i class="pi pi-spin pi-spinner text-gray-400 text-xs" />
        <span>Counting…</span>
      </span>
      <span v-else-if="previewError" class="text-red-600 dark:text-red-400">{{ previewError }}</span>
      <span v-else-if="noMatches" class="text-amber-600 dark:text-amber-400">{{ noMatchesText }}</span>
      <span v-else-if="previewCount">
        <span class="font-bold text-gray-900 dark:text-gray-100">{{ formatNumber(previewCount.total) }}</span> kanji match,
        <template v-if="previewNewInDeck !== previewCount.total"
          ><span class="font-bold text-gray-900 dark:text-gray-100">{{ formatNumber(previewNewInDeck) }}</span> new to you</template
        ><template v-else>all new to you</template
        ><template v-if="previewCount.components > 0"
          >, plus <span class="font-bold text-gray-900 dark:text-gray-100">{{ formatNumber(previewCount.components) }}</span>
          {{ previewCount.components === 1 ? 'component' : 'components' }}
        </template>
      </span>
    </div>

    <Message v-if="capReached" severity="warn" :closable="false" class="mb-3">
      <span>Study deck limit reached. Remove a deck to add another.</span>
      <NuxtLink v-if="!isPlus" to="/jiten-plus" class="ml-1 text-primary-600 dark:text-primary-400 hover:underline">Need more?</NuxtLink>
    </Message>
    <Message v-if="saveError" severity="error" :closable="false" class="mb-3">{{ saveError }}</Message>

    <Button :label="submitLabel" class="w-full" :loading="adding" :disabled="!canSubmit" @click="submit" />
  </div>
</template>
