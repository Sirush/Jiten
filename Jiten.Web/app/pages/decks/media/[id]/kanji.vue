<script setup lang="ts">
  import { useAuthStore } from '~/stores/authStore';
  import { type DeckKanjiItemDto, type MediaDeckKanjiDto, type PaginatedResponse, KanjiDeckSource } from '~/types';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { kanjiDeckSortOptions } from '~/utils/kanjiDeck';

  definePageMeta({
    validate: (route) => /^\d+$/.test(String(route.params.id)),
  });

  const route = useRoute();
  const router = useRouter();
  const auth = useAuthStore();
  const { $api } = useNuxtApp();
  const localiseTitle = useLocaliseTitle();
  const { hasKanji: kanjiStudyEnabled } = useSrsCardType();

  const deckId = Number(route.params.id);

  const sortByOptions = kanjiDeckSortOptions(KanjiDeckSource.Media).filter((option) => option.value !== 'deck');

  const showCardState = computed(() => auth.isAuthenticated && kanjiStudyEnabled.value);

  const { limit, search, sortBy, sortDescending, statuses, jlptLevels, jouyou, listQuery, isNarrowed, clearNarrowing } = useKanjiListQuery(
    'occurrences',
    () => showCardState.value
  );

  const {
    data: response,
    error,
    refresh,
  } = useAsyncData<MediaDeckKanjiDto>(`media-deck-kanji-${deckId}`, () => $api<MediaDeckKanjiDto>(`media-deck/${deckId}/kanji`, { query: listQuery.value }), {
    server: false,
    watch: [listQuery],
  });

  const deck = computed(() => response.value?.deck);
  const parentDeck = computed(() => response.value?.parentDeck);
  const page = computed(() => response.value?.page);

  const title = computed(() => {
    if (!deck.value) return '';
    return parentDeck.value ? `${localiseTitle(parentDeck.value)} - ${localiseTitle(deck.value)}` : localiseTitle(deck.value);
  });

  useHead(() => ({
    title: title.value ? `${title.value} - Kanji` : 'Kanji',
    meta: [{ name: 'description', content: `Kanji list for ${title.value}` }],
  }));
  useRobotsRule({ noindex: true, follow: true });

  const paged = computed<PaginatedResponse<DeckKanjiItemDto[]> | null>(() =>
    page.value ? { data: page.value.kanji, totalItems: page.value.total, pageSize: limit.value, currentOffset: page.value.offset } : null
  );

  const { start, end, totalItems, previousLink, nextLink, currentPage, totalPages, pageLinkFor, pageSize } = usePagination(paged);

  const items = computed(() => page.value?.kanji ?? []);
  const loadingFirst = computed(() => !response.value && !error.value);

  const showStudyDialog = ref(false);
  const guestPopoverActive = ref(false);
  const guestPopover = ref<{ show: (event: Event, target?: HTMLElement) => void } | null>(null);

  async function onStudy(event: MouseEvent) {
    if (auth.isAuthenticated) {
      showStudyDialog.value = true;
      return;
    }
    const target = event.currentTarget as HTMLElement;
    trackEvent('guest_locked_control_clicked', { control: 'kanji_study' });
    guestPopoverActive.value = true;
    await nextTick();
    guestPopover.value?.show({ currentTarget: target } as unknown as Event, target);
  }

  const STUDY_QUERY = 'study';
  watch(
    deck,
    (loaded) => {
      if (!loaded || !route.query[STUDY_QUERY]) return;
      if (auth.isAuthenticated) showStudyDialog.value = true;
      router.replace({ query: { ...route.query, [STUDY_QUERY]: undefined } });
    },
    { immediate: true }
  );
</script>

<template>
  <div class="flex flex-col gap-2">
    <DeckBreadcrumb :deck="deck" :parent-deck="parentDeck" current="Kanji" />
    <div class="flex items-center justify-between gap-2 min-h-[2.5rem]">
      <h1 class="text-lg font-bold md:text-2xl truncate">
        <span v-bind="japaneseTextAttrs(title)">{{ title }}</span>
        <span v-if="title" class="hidden md:inline"> - Kanji List</span>
      </h1>
      <div v-if="deck && page?.deckTotal" class="flex shrink-0">
        <Button icon="pi pi-graduation-cap" label="Study These Kanji" class="!hidden sm:!inline-flex" @click="onStudy" />
        <Button icon="pi pi-graduation-cap" class="sm:!hidden" aria-label="Study these kanji" @click="onStudy" />
      </div>
    </div>

    <VocabularyFilters
      v-model:sort-by="sortBy"
      v-model:sort-descending="sortDescending"
      v-model:search="search"
      :sort-by-options="sortByOptions"
      search-placeholder="Search kanji, meanings, or readings"
      hide-advanced-filters
    >
      <template #filters>
        <SrsKanjiDeckFilter v-model:statuses="statuses" v-model:jlpt-levels="jlptLevels" v-model:jouyou="jouyou" :hide-statuses="!showCardState" />
      </template>
    </VocabularyFilters>

    <PaginationControls
      v-if="items.length"
      :previous-link="previousLink"
      :next-link="nextLink"
      :current-page="currentPage"
      :total-pages="totalPages"
      :page-link-for="pageLinkFor"
      :start="start"
      :end="end"
      :total-items="totalItems"
      item-label="kanji"
      :page-size="pageSize"
      :page-size-options="[100, 200, 500, 1000]"
      mobile-compact
    />

    <div v-if="loadingFirst" class="flex flex-col gap-2">
      <Skeleton v-for="i in 10" :key="i" width="100%" height="4rem" border-radius="12px" />
    </div>

    <div v-else-if="error && !response" class="flex flex-col items-center gap-3 py-16 text-center">
      <p class="m-0 text-red-600 dark:text-red-400">{{ apiErrorMessage(error, 'Could not load the kanji list.') }}</p>
      <Button icon="pi pi-refresh" label="Try Again" severity="secondary" @click="refresh()" />
    </div>

    <div v-else-if="items.length === 0" class="flex flex-col items-center justify-center gap-2 py-16 text-center">
      <i class="pi pi-book text-4xl text-primary-500 mb-2" />
      <template v-if="isNarrowed">
        <p class="m-0 text-lg font-medium text-primary-700 dark:text-primary-300">No kanji match</p>
        <p class="m-0 text-sm text-surface-500 dark:text-surface-400">Change the search or the filters to see more kanji.</p>
        <Button icon="pi pi-filter-slash" label="Clear Search & Filters" severity="secondary" class="mt-3" @click="clearNarrowing" />
      </template>
      <template v-else>
        <p class="m-0 text-lg font-medium text-primary-700 dark:text-primary-300">No kanji in this title</p>
        <p class="m-0 text-sm text-surface-500 dark:text-surface-400">None of its words are written with kanji.</p>
      </template>
    </div>

    <div v-else class="flex flex-col gap-2">
      <div
        v-for="(item, index) in items"
        :key="item.character"
        class="flex items-center gap-2 sm:gap-3 rounded-xl border border-surface-200 bg-surface-0 p-2 sm:p-3 shadow-sm dark:border-surface-700 dark:bg-surface-900"
        :class="index >= 12 ? '[content-visibility:auto] [contain-intrinsic-size:auto_4.5rem]' : ''"
      >
        <KanjiDeckRowLink :item="item" show-occurrences :hide-status="!showCardState" />
        <KanjiSrsControl v-if="showCardState" class="shrink-0" :character="item.character" :listed-state="item.state" @changed="refresh()" />
      </div>
    </div>

    <PaginationControls
      v-if="items.length"
      :previous-link="previousLink"
      :next-link="nextLink"
      :current-page="currentPage"
      :total-pages="totalPages"
      :page-link-for="pageLinkFor"
      :start="start"
      :end="end"
      :total-items="totalItems"
      :show-summary="false"
      :scroll-to-top-on-navigate="true"
    />

    <GuestAccountPopover
      v-if="guestPopoverActive"
      ref="guestPopover"
      message="Study the kanji in this title with Jiten's SRS, most used first or built up from their components."
      prompt="kanji_study_button"
      :redirect="`/decks/media/${deckId}/kanji?study=1`"
    />
    <LazySrsAddDeckDialog v-if="showStudyDialog && deck" v-model:visible="showStudyDialog" :preselected-deck="deck" start-at="kanji" />
  </div>
</template>
