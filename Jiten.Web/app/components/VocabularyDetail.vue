<script setup lang="ts">
  import {
    KnownState,
    type DerivationCoverDto,
    type ExampleSentence,
    type ExampleSentencesByDifficultyResponse,
    type MediaType,
    type UserExampleSentenceDto,
    type Word,
    type WordFrequencyRanks,
  } from '~/types';
  import type { ComputedRef } from 'vue';
  import { formatPercentageApprox } from '~/utils/formatPercentageApprox';
  import { getListedMediaTypes, getMediaTypeText } from '~/utils/mediaTypeMapper';
  import { stripRubyMarkup } from '~/utils/stripRubyMarkup';
  import { pitchColourClasses } from '~/utils/pitchAccent';
  import ExampleSentenceEntry from '~/components/ExampleSentenceEntry.vue';
  import CustomExampleSentenceEntry from '~/components/CustomExampleSentenceEntry.vue';
  import Button from 'primevue/button';
  import Select from 'primevue/select';
  import { useJitenStore } from '~/stores/jitenStore';

  const props = defineProps({
    wordId: {
      type: Number,
      required: true,
    },
    readingIndex: {
      type: Number,
      required: true,
    },
    showRedirect: {
      type: Boolean,
      required: false,
    },
    conjugations: {
      type: Array as PropType<string[]>,
      default: () => [],
      required: false,
    },
    guestStudyAction: {
      type: Boolean,
      required: false,
    },
  });

  const emit = defineEmits(['mainReadingTextChanged', 'readingSelected']);
  const { $api } = useNuxtApp();

  const store = useJitenStore();
  const stateColour = useWordStateColour();
  const authStore = useAuthStore();
  const convertToRuby = useConvertToRuby();

  const currentWordId = ref(props.wordId);
  const currentReadingIndex = ref(props.readingIndex);
  const infoUrl = computed(() => `vocabulary/${currentWordId.value}/${currentReadingIndex.value}/info`);
  const mediaFreqUrl = computed(() => `vocabulary/${props.wordId}/${currentReadingIndex.value}/media-frequency`);
  const knownStateUrl = computed(() => `vocabulary/${props.wordId}/${currentReadingIndex.value}/known-state`);
  // The /info payload is publicly cached, so the caller's own ranking is fetched separately and overlaid on it.
  const freqRanksUrl = computed(() => `vocabulary/${props.wordId}/${currentReadingIndex.value}/frequency-ranks`);

  // Nuxt reuses the first handler registered under a key, and the search page mounts this same
  // component first, so the key must follow the URL or a refresh keeps fetching the old reading.
  const keyedFetch = (url: ComputedRef<string>) => ({ key: computed(() => `api-${url.value}`), watch: false, dedupe: 'defer' });

  const { data: response, refresh: refreshInfo } = useApiFetch<Word>(infoUrl, keyedFetch(infoUrl));
  const {
    data: mediaFrequency,
    status: mediaFreqStatus,
    refresh: refreshMediaFrequency,
  } = useApiFetch<Record<string, number>>(mediaFreqUrl, { lazy: true, ...keyedFetch(mediaFreqUrl) });
  const { data: fetchedKnownStates, refresh: refreshKnownStates } = useApiFetch<KnownState[]>(knownStateUrl, {
    lazy: true,
    immediate: authStore.isAuthenticated,
    ...keyedFetch(knownStateUrl),
  });
  const { data: frequencyRanks, refresh: refreshFrequencyRanks } = useApiFetch<WordFrequencyRanks>(freqRanksUrl, {
    lazy: true,
    immediate: authStore.isAuthenticated,
    ...keyedFetch(freqRanksUrl),
  });

  const loadGuestFrequencyRanks = async () => {
    const url = freqRanksUrl.value;
    try {
      const ranks = await $api<WordFrequencyRanks>(url);
      if (url === freqRanksUrl.value) frequencyRanks.value = ranks;
    } catch {}
  };

  const listsLoading = ref(false);

  const loadFrequencyLists = async () => {
    if (listsLoading.value || frequencyRanks.value?.lists) return;
    listsLoading.value = true;
    try {
      frequencyRanks.value = await $api<WordFrequencyRanks>(`${freqRanksUrl.value}?includeLists=true`);
    } catch {
    } finally {
      listsLoading.value = false;
    }
  };

  const word = ref<Word | null | undefined>(response.value);
  watch(response, (value) => {
    if (value && value.mainReading.readingIndex === currentReadingIndex.value) {
      word.value = value;
    }
  });

  const knownStatesOverride = computed(() => fetchedKnownStates.value ?? word.value?.knownStates ?? undefined);
  const headwordPitchClass = computed(() =>
    store.pitchAccentColours && word.value ? pitchColourClasses(word.value.mainReading.text, word.value.pitchAccents) : ''
  );

  // The word payload is publicly cached, so the covering entry — which is per-user — is fetched on its own,
  // and only once the state actually says Redundant.
  const derivationCover = ref<DerivationCoverDto | null>(null);
  watch(
    [knownStatesOverride, currentWordId, currentReadingIndex],
    async ([states, wordId, readingIndex]) => {
      if (!authStore.isAuthenticated || !states?.includes(KnownState.Redundant)) {
        derivationCover.value = null;
        return;
      }
      try {
        derivationCover.value = await $api<DerivationCoverDto | null>(`vocabulary/${wordId}/${readingIndex}/derivation-cover`);
      } catch {
        derivationCover.value = null;
      }
    },
    { immediate: true }
  );

  const { resolvedGroups } = useDictionaryDefinitions(
    computed(() => word.value?.mainReading?.text),
    computed(() => word.value?.definitions)
  );

  const sortedReadings = computed(() => {
    return [...(word.value?.alternativeReadings ?? [])].sort((a, b) => b.frequencyPercentage - a.frequencyPercentage);
  });

  const mediaReadings = computed(() => toMediaReadings(sortedReadings.value));

  const LANG_NAMES: Record<string, string> = {
    eng: 'English',
    por: 'Portuguese',
    dut: 'Dutch',
    fre: 'French',
    ger: 'German',
    ita: 'Italian',
    spa: 'Spanish',
    rus: 'Russian',
    chi: 'Chinese',
    kor: 'Korean',
    lat: 'Latin',
    gre: 'Greek',
    ara: 'Arabic',
    heb: 'Hebrew',
    san: 'Sanskrit',
    tha: 'Thai',
    vie: 'Vietnamese',
    tur: 'Turkish',
    pol: 'Polish',
    swe: 'Swedish',
    nor: 'Norwegian',
    hun: 'Hungarian',
    haw: 'Hawaiian',
    afr: 'Afrikaans',
  };
  const langName = (code: string) => LANG_NAMES[code] ?? code;

  const hasWasei = computed(() => word.value?.languageSources?.some((s) => s.isWasei) ?? false);

  const etymologyLine = computed(() => {
    const sources = word.value?.languageSources;
    if (!sources || sources.length === 0) return '';
    const parts = sources
      .map((s) => {
        const name = langName(s.lang);
        return s.text ? `${name} ${s.text}` : name;
      })
      .filter((p) => p.length > 0);
    if (parts.length === 0) return '';
    return `from ${parts.join(' + ')}`;
  });

  const mediaAmountUrl = 'media-deck/decks-count';
  const { data: mediaAmountResponse } = useApiFetch<Record<MediaType, number>>(mediaAmountUrl);

  const totalMediaCount = computed(() => {
    if (!mediaAmountResponse.value) return 0;
    return Object.values(mediaAmountResponse.value).reduce((sum, count) => sum + count, 0);
  });

  const selectedMediaTypes = ref<MediaType[]>([]);
  const selectedMediaType = computed(() => (selectedMediaTypes.value.length === 1 ? selectedMediaTypes.value[0]! : null));
  const mediaTypeOptions = computed(() => getListedMediaTypes().map((mediaType) => ({ label: getMediaTypeText(mediaType), value: mediaType })));
  const mediaAccordionValue = ref('0');

  const selectMediaType = (type: number | string | null) => {
    selectedMediaTypes.value = type != null ? [Number(type) as MediaType] : [];
    mediaAccordionValue.value = '1';
    reloadExampleSentences();
  };

  const mediaTypesQuery = () => selectedMediaTypes.value.map((t) => `mediaTypes=${t}`).join('&');

  const isTransitioning = ref(false);
  let switchSeq = 0;

  const switchReadingOrWord = async () => {
    const seq = ++switchSeq;
    isTransitioning.value = true;

    if (!authStore.isAuthenticated) frequencyRanks.value = undefined;
    const perUserRefreshes = authStore.isAuthenticated ? [refreshKnownStates(), refreshFrequencyRanks()] : [];
    await Promise.all([refreshInfo(), refreshMediaFrequency(), ...perUserRefreshes]);

    if (seq !== switchSeq) return;

    isTransitioning.value = false;
    selectedMediaTypes.value = [];
    mediaAccordionValue.value = '0';

    loadCustomSentences();
    reloadExampleSentences();
  };

  const selectReading = async (index: number) => {
    emit('readingSelected', index);
    currentReadingIndex.value = index;
    await switchReadingOrWord();
  };

  watch(
    [() => props.wordId, () => props.readingIndex],
    async ([newWordId, newReadingIndex]) => {
      if (currentWordId.value === newWordId && currentReadingIndex.value === newReadingIndex) return;
      currentWordId.value = newWordId;
      currentReadingIndex.value = newReadingIndex;
      await switchReadingOrWord();
    },
    { immediate: false }
  );

  watch(
    () => word.value?.mainReading.text,
    (newText) => {
      emit('mainReadingTextChanged', newText);
    },
    { immediate: true }
  );

  const conjugationString = computed(() => {
    let conjugations = [...props.conjugations];
    conjugations = conjugations.filter((conj) => !conj.startsWith('(')).filter((conj) => conj != '');
    conjugations.reverse();

    if (conjugations.length == 0) return null;

    return conjugations.join(' ; ');
  });

  type SortMode = 'random' | 'easiest' | 'hardest';
  const sortModeOptions = [
    { label: 'Random', value: 'random' as SortMode, icon: 'pi pi-sync' },
    { label: 'Easiest first', value: 'easiest' as SortMode, icon: 'pi pi-arrow-up' },
    { label: 'Hardest first', value: 'hardest' as SortMode, icon: 'pi pi-arrow-down' },
  ];
  const selectedSortMode = ref<SortMode>('random');
  const bandSize = 0.5;

  const customSentences = ref<UserExampleSentenceDto[]>([]);
  const { limits: planLimits } = useJitenPlus();

  async function loadCustomSentences() {
    if (!authStore.isAuthenticated) return;
    try {
      customSentences.value = await $api<UserExampleSentenceDto[]>(`user/example-sentences/${props.wordId}/${currentReadingIndex.value}`);
    } catch {
      customSentences.value = [];
    }
  }

  const customSentenceTexts = computed(() => customSentences.value.map((s) => s.text));

  const exampleSentences = ref<ExampleSentence[]>([]);
  const canLoadExampleSentences = ref(true);
  const isLoadingExampleSentences = ref(true);

  const nextBandMin = ref(0);
  const nextBandMax = ref(bandSize);
  const pageSize = 3;
  // Sentences fetched past the page; kept rather than dropped because the difficulty cursor has already moved beyond them
  let lookahead: ExampleSentence[] = [];
  let sourceExhausted = false;
  let exampleSentenceSeq = 0;

  const resetExampleSentences = () => {
    exampleSentences.value = [];
    canLoadExampleSentences.value = true;
    lookahead = [];
    sourceExhausted = false;
    if (selectedSortMode.value === 'hardest') {
      nextBandMin.value = 999;
      nextBandMax.value = 999 + bandSize;
    } else {
      nextBandMin.value = 0;
      nextBandMax.value = bandSize;
    }
  };

  const reloadExampleSentences = () => {
    resetExampleSentences();
    loadExampleSentences();
  };

  onMounted(() => {
    loadCustomSentences();
    loadExampleSentences();
  });

  function isRateLimited(e: unknown) {
    const err = e as { status?: number; statusCode?: number } | null;
    return (err?.status ?? err?.statusCode) === 429;
  }

  async function loadExampleSentences() {
    const seq = ++exampleSentenceSeq;
    isLoadingExampleSentences.value = true;
    const page = [...lookahead];
    lookahead = [];

    try {
      if (!sourceExhausted) {
        const alreadyLoaded = [...exampleSentences.value, ...page].map((sentence) => sentence.sourceDeckParent?.deckId ?? sentence.sourceDeck.deckId);
        const take = pageSize - page.length + 1;
        const response =
          selectedSortMode.value === 'random'
            ? { sentences: await fetchRandomExampleSentences(alreadyLoaded, take) }
            : await fetchExampleSentencesByDifficulty(alreadyLoaded, take);
        if (seq !== exampleSentenceSeq) return;

        page.push(...response.sentences);
        if (response.sentences.length < take) sourceExhausted = true;
        if ('searchedBandMin' in response) advanceBand(response);
      }

      exampleSentences.value.push(...page.slice(0, pageSize));
      lookahead = page.slice(pageSize);
      canLoadExampleSentences.value = lookahead.length > 0 || !sourceExhausted;
    } catch (e) {
      if (seq !== exampleSentenceSeq) return;
      if (isRateLimited(e)) {
        lookahead = page;
      } else {
        exampleSentences.value.push(...page);
        canLoadExampleSentences.value = false;
      }
    } finally {
      if (seq === exampleSentenceSeq) isLoadingExampleSentences.value = false;
    }
  }

  async function fetchRandomExampleSentences(alreadyLoaded: number[], take: number) {
    const query = mediaTypesQuery();
    return await $api<ExampleSentence[]>(
      `vocabulary/${props.wordId}/${currentReadingIndex.value}/random-example-sentences?take=${take}${query ? `&${query}` : ''}`,
      { method: 'POST', body: alreadyLoaded }
    );
  }

  async function fetchExampleSentencesByDifficulty(alreadyLoaded: number[], take: number) {
    const descending = selectedSortMode.value === 'hardest';
    const query = mediaTypesQuery();
    return await $api<ExampleSentencesByDifficultyResponse>(
      `vocabulary/${props.wordId}/${currentReadingIndex.value}/example-sentences-by-difficulty?minDifficulty=${nextBandMin.value}&maxDifficulty=${nextBandMax.value}&descending=${descending}&take=${take}${query ? `&${query}` : ''}`,
      { method: 'POST', body: alreadyLoaded }
    );
  }

  function advanceBand(results: ExampleSentencesByDifficultyResponse) {
    if (selectedSortMode.value === 'hardest') {
      nextBandMax.value = results.searchedBandMin;
      nextBandMin.value = nextBandMax.value - bandSize;
      if (nextBandMax.value <= results.minDifficulty) sourceExhausted = true;
    } else {
      nextBandMin.value = results.searchedBandMax;
      nextBandMax.value = nextBandMin.value + bandSize;
      if (nextBandMin.value > results.maxDifficulty) sourceExhausted = true;
    }
  }
</script>

<template>
  <Card class="p-4 transition-opacity duration-300 ease-in-out" :class="{ 'opacity-60': isTransitioning }">
    <template v-if="word" #content>
      <div class="flex flex-col justify-between md:flex-row">
        <div class="flex flex-col gap-4 w-full min-w-0 max-w-2xl">
          <div class="flex flex-col gap-2">
            <div class="min-w-0">
              <div v-if="conjugationString != null" class="text-gray-500 dark:text-gray-400 text-xs font-noto-sans">(Conjugation: {{ conjugationString }})</div>
              <div class="flex items-center gap-2 min-w-0">
                <NuxtLink v-if="showRedirect" :to="`/vocabulary/${wordId}/${currentReadingIndex}`" class="min-w-0">
                  <div
                    class="font-noto-sans leading-relaxed"
                    :class="[headwordSizeClass(word.mainReading.text, false, store.headwordSize), headwordPitchClass]"
                    :style="stateColour(knownStatesOverride)"
                    lang="ja"
                    v-html="convertToRuby(word.mainReading.text, undefined, knownStatesOverride)"
                  />
                </NuxtLink>
                <div
                  v-if="!showRedirect"
                  class="font-noto-sans leading-relaxed min-w-0"
                  :class="[headwordSizeClass(word.mainReading.text, false, store.headwordSize), headwordPitchClass]"
                  :style="stateColour(knownStatesOverride)"
                  lang="ja"
                  v-html="convertToRuby(word.mainReading.text, undefined, knownStatesOverride)"
                />
                <PitchAccentNumbers
                  v-if="(store.pitchAccentDisplay === 'number' || store.pitchAccentDisplay === 'both') && word.pitchAccents?.length"
                  :accents="word.pitchAccents"
                  :reading="word.mainReading.text"
                  class="shrink-0"
                />
                <TtsButton :text="stripRubyMarkup(word.mainReading.text)" :word-id="wordId" :reading-index="currentReadingIndex" size="md" class="shrink-0" />
              </div>
            </div>
            <div class="flex flex-wrap items-center justify-between gap-x-4 gap-y-1 md:hidden">
              <VocabularyFrequencyRank
                class="text-gray-500 dark:text-gray-300"
                :ranks="frequencyRanks"
                :fallback-rank="word.mainReading.frequencyRank"
                :lists-loading="listsLoading"
                :load-guest-ranks="loadGuestFrequencyRanks"
                align="left"
                @request-lists="loadFrequencyLists"
                @changed="refreshFrequencyRanks"
              />
              <VocabularyStatus :word="word" :known-states-override="knownStatesOverride" :redundant-via="derivationCover" :guest-study-action="guestStudyAction" />
            </div>
          </div>

          <div
            v-if="(word.languageSources && word.languageSources.length > 0) || (word.entryInfo && word.entryInfo.length > 0)"
            class="flex flex-wrap items-center gap-2"
          >
            <span
              v-if="hasWasei"
              class="inline-block rounded-full px-2 py-0.5 text-xs font-medium bg-rose-100 text-rose-700 dark:bg-rose-900/30 dark:text-rose-300"
              title="Japanese-made — constructed in Japanese from foreign words, not a real foreign phrase"
            >
              和製 wasei
            </span>
            <span v-if="etymologyLine" class="text-sm text-gray-500 dark:text-gray-400">{{ etymologyLine }}</span>
            <div v-for="(note, i) in word.entryInfo" :key="'ei' + i" class="w-full text-sm italic text-gray-500 dark:text-gray-400">
              {{ note }}
            </div>
          </div>

          <div>
            <h1 class="text-gray-500 dark:text-gray-300 text-sm">Meanings</h1>
            <div class="pl-2">
              <ClientOnly>
                <VocabularyDictionaryDefinitions
                  :resolved-groups="resolvedGroups"
                  :is-compact="false"
                  :current-reading-index="currentReadingIndex"
                  :readings="word.alternativeReadings"
                  :word-id="props.wordId"
                />
                <template #fallback>
                  <VocabularyDefinitions
                    :definitions="word.definitions"
                    :is-compact="false"
                    :current-reading-index="currentReadingIndex"
                    :readings="word.alternativeReadings"
                    :word-id="props.wordId"
                  />
                </template>
              </ClientOnly>
              <HiddenDefinitionsToggle :word-id="props.wordId" class="mt-2" />
              <CustomMeaning :word-id="props.wordId" editable with-card-note class="mt-2" />
            </div>
          </div>

          <div>
            <h1 class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm">Forms</h1>
            <div class="pl-2 flex flex-row flex-wrap gap-8">
              <span v-for="reading in sortedReadings" :key="reading.readingIndex">
                <div :class="reading.readingIndex === currentReadingIndex ? 'font-bold !text-purple-500' : ' text-blue-500'">
                  <div class="text-center font-noto-sans cursor-pointer hover:underline" lang="ja" @click="selectReading(reading.readingIndex)">
                    {{ reading.text }}
                    <div class="text-xs">({{ formatPercentageApprox(reading.frequencyPercentage) }})</div>
                  </div>
                </div>
              </span>
            </div>
          </div>

          <div
            v-if="word.pitchAccents?.length && (store.pitchAccentDisplay === 'graph' || store.pitchAccentDisplay === 'both')"
            :key="`pitch-${wordId}-${currentReadingIndex}`"
          >
            <h1 class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm">Pitch accents</h1>
            <PitchAccentView :reading="word.mainReading.text" :accents="word.pitchAccents" numbers-beside-word class="pl-2" />
          </div>

          <KanjiBreakdown :key="`${wordId}-${currentReadingIndex}`" :word-id="wordId" :reading-index="currentReadingIndex" />

          <div v-if="authStore.isAuthenticated" class="flex flex-wrap items-center gap-x-3 gap-y-1">
            <h1 class="text-gray-500 dark:text-gray-300 text-sm">Card media</h1>
            <LazyCardMediaEditor
              :key="`media-${wordId}-${currentReadingIndex}`"
              :word-id="wordId"
              :reading-index="currentReadingIndex"
              :readings="mediaReadings"
              compact
            />
          </div>
        </div>

        <div class="md:min-w-64">
          <div class="text-gray-500 dark:text-gray-300 text-right hidden md:block">
            <VocabularyStatus :word="word" :known-states-override="knownStatesOverride" :redundant-via="derivationCover" :guest-study-action="guestStudyAction" />
            <div class="flex justify-end">
              <VocabularyFrequencyRank
                :ranks="frequencyRanks"
                :fallback-rank="word.mainReading.frequencyRank"
                :lists-loading="listsLoading"
                :load-guest-ranks="loadGuestFrequencyRanks"
                align="right"
                @request-lists="loadFrequencyLists"
                @changed="refreshFrequencyRanks"
              />
            </div>
          </div>
          <div class="md:text-right pt-4 cursor-pointer" @click="selectMediaType(null)">
            Appears in
            <b>{{ word.mainReading.usedInMediaAmount }} media</b>
            ({{ totalMediaCount > 0 ? ((word.mainReading.usedInMediaAmount / totalMediaCount) * 100).toFixed(0) : '0' }}%)
          </div>
          <ClientOnly>
            <div v-if="mediaFreqStatus === 'pending' && !mediaFrequency && word.mainReading.usedInMediaAmount > 0" class="space-y-2 mt-2">
              <div v-for="i in 3" :key="i" class="h-4 w-48 bg-surface-200 dark:bg-surface-700 rounded animate-pulse" />
            </div>
            <table v-else-if="mediaFrequency && Object.keys(mediaFrequency).length > 0">
              <thead>
                <tr>
                  <th />
                  <th class="text-gray-500 dark:text-gray-300 text-sm pl-4">Amount</th>
                  <th class="text-gray-500 dark:text-gray-300 text-sm pl-4">% of total</th>
                </tr>
              </thead>
              <tr
                v-for="(amount, mediaType) in mediaFrequency"
                :key="mediaType"
                class="cursor-pointer hover:bg-primary-100 dark:hover:bg-primary-900/30 transition-colors"
                @click="selectMediaType(mediaType)"
              >
                <th class="text-right p-0.5 !font-bold">{{ getMediaTypeText(Number(mediaType)) }}</th>
                <th class="text-right p-0.5">{{ amount }}</th>
                <th class="text-right p-0.5">{{ mediaAmountResponse ? ((amount / mediaAmountResponse[mediaType as MediaType]) * 100).toFixed(0) : '0' }}%</th>
              </tr>
            </table>
          </ClientOnly>
        </div>
      </div>

      <WordComposition v-if="word?.composedOf?.length" :components="word.composedOf" />

      <WordDerivations :derived-from="word?.derivedFrom" :derives="word?.derives" />

      <WordUsedIn
        v-if="word?.usedInTotal"
        :key="`usedin-${word.wordId}-${currentReadingIndex}`"
        :word-id="word.wordId"
        :reading-index="currentReadingIndex"
        :initial-items="word.usedIn ?? []"
        :total="word.usedInTotal"
        :highlight="word.mainReading.text"
      />

      <ClientOnly>
        <div v-if="exampleSentences.length > 0 || customSentences.length > 0 || isLoadingExampleSentences || authStore.isAuthenticated">
          <Accordion value="1" lazy>
            <AccordionPanel value="1">
              <AccordionHeader>
                <div class="flex flex-wrap items-center gap-1 cursor-pointer w-full">
                  <span>Example sentences</span>
                  <NuxtLink
                    v-if="authStore.isAuthenticated"
                    :to="`/vocabulary/${props.wordId}/${currentReadingIndex}/custom-sentences`"
                    class="text-surface-400 hover:text-primary-500 transition-colors ml-1"
                    title="Edit custom sentences"
                    @click.stop
                  >
                    <i class="pi pi-pencil text-sm" />
                  </NuxtLink>
                  <Select
                    v-if="exampleSentences.length > 0 || isLoadingExampleSentences"
                    v-model="selectedSortMode"
                    :options="sortModeOptions"
                    option-label="label"
                    option-value="value"
                    variant="filled"
                    class="sort-mode-select"
                    @click.stop
                    @change="reloadExampleSentences()"
                  >
                    <template #value="{ value }">
                      <div class="flex items-center gap-1.5 text-gray-500 dark:text-gray-400">
                        <i :class="sortModeOptions.find((o) => o.value === value)?.icon" class="text-xs" />
                        <span>{{ sortModeOptions.find((o) => o.value === value)?.label }}</span>
                      </div>
                    </template>
                    <template #option="{ option }">
                      <div class="flex items-center gap-2">
                        <i :class="option.icon" />
                        <span>{{ option.label }}</span>
                      </div>
                    </template>
                  </Select>
                  <MultiSelect
                    v-model="selectedMediaTypes"
                    :options="mediaTypeOptions"
                    option-label="label"
                    option-value="value"
                    placeholder="All media"
                    :show-toggle-all="false"
                    :max-selected-labels="2"
                    selected-items-label="{0} media types"
                    variant="filled"
                    class="sort-mode-select"
                    aria-label="Media type"
                    @click.stop
                    @change="reloadExampleSentences()"
                  />
                </div>
              </AccordionHeader>
              <AccordionContent>
                <div v-if="exampleSentences.length > 0" class="text-xs pb-2">
                  Quotations belong to their original creators and are presented here for educational purposes only, as per the
                  <NuxtLink :to="`/terms`" target="_blank" class="hover:underline text-primary-600">terms of service.</NuxtLink>
                </div>
                <template v-if="customSentences.length > 0">
                  <CustomExampleSentenceEntry
                    v-for="sentence in customSentences"
                    :key="`custom-${sentence.userExampleSentenceId}`"
                    :sentence="sentence"
                    editable
                    @changed="loadCustomSentences()"
                  />
                  <div v-if="exampleSentences.length > 0" class="border-b border-surface-200 dark:border-surface-700 my-2" />
                </template>
                <template v-if="exampleSentences.length > 0">
                  <ExampleSentenceEntry
                    v-for="(exampleSentence, index) in exampleSentences"
                    :key="index"
                    :example-sentence="exampleSentence"
                    :show-source="true"
                    :word-id="props.wordId"
                    :reading-index="currentReadingIndex"
                    :at-limit="customSentences.length >= planLimits.customSentencesPerWord"
                    :saved-texts="customSentenceTexts"
                    @favourited="loadCustomSentences()"
                  />
                </template>
                <template v-else-if="isLoadingExampleSentences">
                  <div v-for="i in 3" :key="i" class="flex flex-col mb-2">
                    <div class="border-l-4 border-surface-300 dark:border-surface-600 pl-5 pr-3 py-3 bg-gray-50 dark:bg-gray-900 rounded-r">
                      <div class="h-5 w-3/4 bg-surface-200 dark:bg-surface-700 rounded animate-pulse" />
                    </div>
                    <div class="flex items-center mb-2 ml-4 mt-1">
                      <div class="h-3 w-48 bg-surface-200 dark:bg-surface-700 rounded animate-pulse" />
                    </div>
                  </div>
                </template>
                <template v-else-if="customSentences.length === 0">
                  <div class="text-sm text-surface-400 py-2">
                    No example sentences for this word.
                    <NuxtLink
                      v-if="authStore.isAuthenticated"
                      :to="`/vocabulary/${props.wordId}/${currentReadingIndex}/custom-sentences`"
                      class="text-primary-500 hover:underline"
                    >
                      Add a custom one
                    </NuxtLink>
                  </div>
                </template>
                <Button
                  v-if="exampleSentences.length > 0 && canLoadExampleSentences"
                  label="Load more"
                  :loading="isLoadingExampleSentences"
                  @click="loadExampleSentences()"
                />
                <div v-else-if="exampleSentences.length > 0 && !isLoadingExampleSentences" class="text-sm text-surface-400 py-2">
                  No more example sentences.
                </div>
              </AccordionContent>
            </AccordionPanel>
          </Accordion>
        </div>
      </ClientOnly>

      <ClientOnly>
        <Accordion lazy>
          <AccordionPanel value="readable">
            <AccordionHeader>
              <div class="flex items-center gap-2 cursor-pointer">
                <span>Sentences you can read (i+1)</span>
                <JitenPlusBadge :link="false" />
              </div>
            </AccordionHeader>
            <AccordionContent>
              <ReadableSentencesSection
                :word-id="props.wordId"
                :reading-index="currentReadingIndex"
                :at-limit="customSentences.length >= planLimits.customSentencesPerWord"
                :saved-texts="customSentenceTexts"
                :known-states="knownStatesOverride"
                @favourited="loadCustomSentences()"
              />
            </AccordionContent>
          </AccordionPanel>
        </Accordion>
      </ClientOnly>

      <Accordion v-if="word.mainReading.usedInMediaAmount > 0" :value="mediaAccordionValue" lazy>
        <AccordionPanel value="1">
          <AccordionHeader>
            <div class="cursor-pointer">
              View the
              <b>{{ word.mainReading.usedInMediaAmount }}</b>
              media it appears in
            </div>
          </AccordionHeader>
          <AccordionContent>
            <MediaList :word="word" :default-media-type="selectedMediaType" />
          </AccordionContent>
        </AccordionPanel>
      </Accordion>
    </template>
  </Card>
</template>

<style scoped>
  th {
    font-weight: normal;
  }

  :deep(.p-accordioncontent-wrapper) {
    min-width: 0;
  }

  :deep(.sort-mode-select) {
    background: transparent !important;
    border: none !important;
    box-shadow: none !important;
    padding: 0 !important;
    min-width: auto !important;
    font-size: 0.875rem;
  }

  :deep(.sort-mode-select .p-select-label),
  :deep(.sort-mode-select .p-multiselect-label) {
    padding: 0.125rem 0.25rem !important;
  }

  :deep(.sort-mode-select .p-select-dropdown),
  :deep(.sort-mode-select .p-multiselect-dropdown) {
    width: 1.25rem;
    color: var(--p-text-muted-color);
  }

  :deep(.sort-mode-select:hover) {
    background: var(--p-surface-100) !important;
    border-radius: var(--radius-md);
  }

  :deep(.dark .sort-mode-select:hover) {
    background: var(--p-surface-800) !important;
  }
</style>
