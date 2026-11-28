<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import { useConfirm } from 'primevue/useconfirm';
  import { useSrsStore } from '~/stores/srsStore';
  import { debounce } from 'perfect-debounce';
  import { type DeckKanjiItemDto, type DeckKanjiPageDto, type PaginatedResponse, CardType, KanjiDeckSource, SortOrder, StudyDeckType } from '~/types';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { kanjiScaleMembership } from '~/data/kanjiGroupings';
  import { formatNumber } from '~/utils/formatNumber';
  import { jlptLevelLabel, kanjiGradeLabel } from '~/utils/kanjiLevelLabels';
  import {
    clampKanjiPageSize,
    kanjiDeckJlptQuery,
    kanjiDeckRowMeta,
    kanjiDeckSortOptions,
    kanjiDeckStatusClass,
    kanjiDeckStatusLabel,
    kanjiDeckStatusQuery,
    withoutDeckKanji,
  } from '~/utils/kanjiDeck';
  import { parseStringArray } from '~/utils/queryParams';
  import { type BulkActionDef, type BulkKanjiInfo, bulkStatusFromFsrsState } from '~/utils/srsBulkActions';
  import { kanjiPageLink } from '~/utils/studyCard';
  import { studyDeckPresentation } from '~/utils/studyDeckPresentation';

  definePageMeta({ middleware: ['auth'] });

  const route = useRoute();
  const { meaningOf } = useKanjiKeywords();
  const router = useRouter();
  const srsStore = useSrsStore();
  const kanjiApi = useKanjiSrsApi();
  const toast = useToast();
  const confirm = useConfirm();
  const localiseTitle = useLocaliseTitle();

  const deckId = Number(route.params.id);

  const offset = computed(() => Math.max(0, Number(route.query.offset) || 0));
  const limit = computed(() => clampKanjiPageSize(route.query.limit));

  const DEFAULT_SORT = 'deck';

  /** Any change to the search, sort or filters starts again from the first page. */
  function setListQuery(patch: Record<string, string | number | undefined>) {
    router.replace({ query: { ...route.query, ...patch, offset: undefined } });
  }

  const appliedSearch = computed(() => route.query.search?.toString() ?? '');
  const search = ref(appliedSearch.value);
  const applySearch = debounce((value: string) => {
    if (value.trim() !== appliedSearch.value) setListQuery({ search: value.trim() || undefined });
  }, 300);
  watch(search, applySearch);

  const sortBy = computed({
    get: () => route.query.sortBy?.toString() || DEFAULT_SORT,
    set: (value) => setListQuery({ sortBy: value === DEFAULT_SORT ? undefined : value, sortOrder: undefined }),
  });
  const sortDescending = computed({
    get: () => (route.query.sortOrder ? route.query.sortOrder === String(SortOrder.Descending) : sortBy.value === 'occurrences'),
    set: (value) => setListQuery({ sortOrder: value ? SortOrder.Descending : SortOrder.Ascending }),
  });
  const statuses = computed({
    get: () => parseStringArray(route.query.status),
    set: (value) => setListQuery({ status: value.join(',') || undefined }),
  });
  const jlptLevels = computed({
    get: () => parseStringArray(route.query.jlpt),
    set: (value) => setListQuery({ jlpt: value.join(',') || undefined }),
  });

  const listQuery = computed(() => ({
    offset: offset.value,
    limit: limit.value,
    search: appliedSearch.value || undefined,
    sortBy: sortBy.value === DEFAULT_SORT ? undefined : sortBy.value,
    sortOrder: sortDescending.value ? SortOrder.Descending : SortOrder.Ascending,
    status: kanjiDeckStatusQuery(statuses.value),
    jlpt: kanjiDeckJlptQuery(jlptLevels.value),
  }));
  const isNarrowed = computed(() => !!(listQuery.value.search || listQuery.value.status || listQuery.value.jlpt));

  function clearNarrowing() {
    search.value = '';
    setListQuery({ search: undefined, status: undefined, jlpt: undefined });
  }

  const decksReady = srsStore.studyDecks.length === 0 ? srsStore.fetchStudyDecks() : null;
  const pageRequest = useAsyncData<DeckKanjiPageDto>(`deck-kanji-${deckId}`, () => kanjiApi.getDeckKanji(deckId, listQuery.value), {
    server: false,
    watch: [listQuery],
  });
  await decksReady;

  const deck = computed(() => srsStore.studyDecks.find((d) => d.userStudyDeckId === deckId));
  const kanjiDeck = computed(() => (deck.value?.deckType === StudyDeckType.KanjiDynamic ? deck.value : null));
  const isListDeck = computed(() => kanjiDeck.value?.kanjiSource === KanjiDeckSource.List);
  const isMediaDeck = computed(() => kanjiDeck.value?.kanjiSource === KanjiDeckSource.Media);
  const sortByOptions = computed(() => kanjiDeckSortOptions(kanjiDeck.value?.kanjiSource));

  if (deck.value && !kanjiDeck.value) {
    await navigateTo(`/srs/decks/${deckId}/vocabulary`, { replace: true });
  }

  const { data: page, error, refresh } = await pageRequest;

  const deckName = computed(() => (deck.value ? studyDeckPresentation(deck.value, localiseTitle).title : 'Kanji'));

  useHead(() => ({ title: `${deckName.value} - Kanji` }));

  const paged = computed<PaginatedResponse<DeckKanjiItemDto[]> | null>(() =>
    page.value ? { data: page.value.kanji, totalItems: page.value.total, pageSize: limit.value, currentOffset: page.value.offset } : null
  );

  const { start, end, totalItems, previousLink, nextLink, currentPage, totalPages, pageLinkFor, pageSize } = usePagination(paged);

  const items = computed(() => page.value?.kanji ?? []);
  const loadingFirst = computed(() => !page.value && !error.value);

  const gradeLabel = (item: DeckKanjiItemDto) => kanjiGradeLabel(item.grade);
  const jlptLabel = (item: DeckKanjiItemDto) => jlptLevelLabel(item.jlptLevel);
  const kankenLabel = (item: DeckKanjiItemDto) => kanjiScaleMembership(item.character, 'kanken');

  const showAddDialog = ref(false);
  const removing = ref(false);
  const {
    selectedOnPage: selectedItems,
    allOnPage,
    isSelected,
    toggle: toggleSelect,
    togglePage,
    clear: clearSelection,
  } = usePageSelection(items, (k) => k.character);

  function dropFromPage(characters: string[]) {
    if (page.value) page.value = withoutDeckKanji(page.value, new Set(characters));
  }

  function confirmRemove(characters: string[]) {
    if (characters.length === 0) return;
    const single = characters.length === 1;
    confirm.require({
      message: single ? `Remove "${characters[0]}" from this deck?` : `Remove ${characters.length} kanji from this deck?`,
      header: 'Remove Kanji',
      acceptLabel: 'Remove',
      rejectLabel: 'Cancel',
      acceptClass: 'p-button-danger',
      accept: () => remove(characters),
    });
  }

  async function remove(characters: string[]) {
    removing.value = true;
    try {
      const { removed } = await kanjiApi.removeDeckKanjiBatch(deckId, characters);
      dropFromPage(characters);
      toast.add({ severity: 'info', summary: removed === 1 ? 'Kanji removed' : `${removed} kanji removed`, life: 2500 });
    } catch (e) {
      toast.add({ severity: 'error', summary: 'Could not remove the kanji', detail: apiErrorMessage(e, ''), life: 4000 });
    } finally {
      removing.value = false;
    }
  }

  const describeKanji = (item: DeckKanjiItemDto): BulkKanjiInfo => ({
    character: item.character,
    status: item.state === null ? 'none' : bulkStatusFromFsrsState(item.state),
  });

  const extraBulkActions = computed<BulkActionDef[]>(() =>
    isListDeck.value
      ? [{ label: 'Remove from deck', icon: 'pi pi-minus-circle', severity: 'danger', run: () => confirmRemove(selectedItems.value.map((k) => k.character)) }]
      : []
  );

  function onAdded() {
    refresh();
  }
</script>

<template>
  <div class="container mx-auto p-2 md:p-4 pb-24">
    <SrsSubNav />
    <div class="flex flex-col gap-2">
      <SrsDeckBreadcrumb :deck-name="deckName" section="Kanji" />
      <div class="flex items-center justify-between gap-2 min-h-[2.5rem]">
        <h1 class="text-lg font-bold md:text-2xl truncate">
          <span v-bind="japaneseTextAttrs(deckName)">{{ deckName }}</span>
          <span class="hidden md:inline"> - Kanji List</span>
        </h1>
        <div v-if="isListDeck" class="flex gap-2 shrink-0">
          <Button icon="pi pi-plus" label="Add Kanji" class="!hidden sm:!inline-flex" @click="showAddDialog = true" />
          <Button icon="pi pi-plus" class="sm:!hidden" aria-label="Add Kanji" @click="showAddDialog = true" />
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
          <SrsKanjiDeckFilter v-model:statuses="statuses" v-model:jlpt-levels="jlptLevels" />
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

      <SrsSelectionRow
        v-if="items.length > 0"
        :all-on-page-selected="allOnPage"
        :selected-count="selectedItems.length"
        :page-count="items.length"
        @toggle-page="togglePage()"
      />

      <div v-if="loadingFirst" class="flex flex-col gap-2">
        <Skeleton v-for="i in 10" :key="i" width="100%" height="4rem" border-radius="12px" />
      </div>

      <div v-else-if="error && !page" class="flex flex-col items-center gap-3 py-16 text-center">
        <p class="m-0 text-red-500 dark:text-red-400">{{ apiErrorMessage(error, 'Could not load the kanji list.') }}</p>
        <Button icon="pi pi-refresh" label="Try Again" severity="secondary" @click="refresh()" />
      </div>

      <div v-else-if="items.length === 0" class="flex flex-col items-center justify-center gap-2 py-16 text-center">
        <i class="pi pi-book text-4xl text-primary-500 mb-2" />
        <template v-if="isNarrowed">
          <p class="m-0 text-lg font-medium text-primary-700 dark:text-primary-300">No kanji match</p>
          <p class="m-0 text-sm text-surface-400">Change the search or the filters to see more kanji.</p>
          <Button icon="pi pi-filter-slash" label="Clear Search & Filters" severity="secondary" class="mt-3" @click="clearNarrowing" />
        </template>
        <template v-else-if="isListDeck">
          <p class="m-0 text-lg font-medium text-primary-700 dark:text-primary-300">No kanji in this list yet</p>
          <p class="m-0 text-sm text-surface-400">Add kanji from any text to start studying them.</p>
          <Button icon="pi pi-plus" label="Add Kanji" class="mt-3" @click="showAddDialog = true" />
        </template>
        <template v-else>
          <p class="m-0 text-lg font-medium text-primary-700 dark:text-primary-300">No kanji in this deck</p>
          <p class="m-0 text-sm text-surface-400">No kanji match the settings of this deck. Edit the deck to widen them.</p>
        </template>
      </div>

      <div v-else class="flex flex-col gap-2">
        <div
          v-for="(item, index) in items"
          :key="item.character"
          class="flex items-center gap-2 sm:gap-3 rounded-xl border border-surface-200 bg-surface-0 p-2 sm:p-3 shadow-sm dark:border-surface-700 dark:bg-surface-900"
          :class="[
            index >= 12 ? '[content-visibility:auto] [contain-intrinsic-size:auto_4.5rem]' : '',
            isSelected(item) ? 'border-primary-400 dark:border-primary-500' : '',
          ]"
        >
          <Checkbox
            :model-value="isSelected(item)"
            :binary="true"
            :aria-label="`Select ${item.character}`"
            class="shrink-0"
            @change="toggleSelect(item)"
          />
          <span class="hidden w-10 shrink-0 text-right text-xs tabular-nums text-surface-400 sm:block">{{ item.position }}</span>
          <NuxtLink
            :to="kanjiPageLink(item.character)"
            class="flex min-w-0 flex-1 items-center gap-3 rounded-lg no-underline! text-inherit hover:text-primary-500 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500 transition-colors"
          >
            <span class="w-11 shrink-0 text-center text-3xl leading-none" v-bind="japaneseTextAttrs(item.character)">{{ item.character }}</span>
            <span class="flex min-w-0 flex-1 flex-col gap-1">
              <span class="truncate text-sm font-medium">{{ meaningOf(item.character, item.meaning) ?? 'No meaning' }}</span>
              <span class="flex flex-wrap items-center gap-x-2 gap-y-1">
                <Tag v-if="gradeLabel(item)" severity="secondary" :value="gradeLabel(item)!" />
                <Tag v-if="jlptLabel(item)" severity="info" :value="`JLPT ${jlptLabel(item)}`" />
                <Tag v-if="kankenLabel(item)" severity="success" :value="kankenLabel(item)!" />
                <span class="text-xs sm:hidden" :class="kanjiDeckStatusClass(item.status)">{{ kanjiDeckStatusLabel(item.status) }}</span>
                <span v-if="kanjiDeckRowMeta(item)" class="text-xs tabular-nums text-surface-500 dark:text-surface-400 sm:hidden">
                  {{ kanjiDeckRowMeta(item) }}
                </span>
              </span>
            </span>
            <span class="hidden shrink-0 items-baseline text-right text-sm sm:flex">
              <span :class="kanjiDeckStatusClass(item.status)">{{ kanjiDeckStatusLabel(item.status) }}</span>
              <span v-if="isMediaDeck" class="w-16 tabular-nums text-gray-500 dark:text-gray-300">
                {{ item.occurrences != null ? `x${formatNumber(item.occurrences)}` : '' }}
              </span>
              <span v-if="isMediaDeck" class="px-1 text-gray-500 dark:text-gray-300" aria-hidden="true">|</span>
              <span class="w-20 text-left tabular-nums text-gray-500 dark:text-gray-300" :class="{ 'ml-3': !isMediaDeck }">
                {{ item.frequencyRank ? `Rank #${formatNumber(item.frequencyRank)}` : '' }}
              </span>
            </span>
          </NuxtLink>
          <KanjiSrsControl class="shrink-0" :character="item.character" :listed-state="item.state" @changed="refresh()" />
          <Tooltip v-if="isListDeck" content="Remove" placement="top">
            <Button
              icon="pi pi-trash"
              severity="danger"
              text
              size="small"
              :disabled="removing"
              :aria-label="`Remove ${item.character}`"
              @click="confirmRemove([item.character])"
            />
          </Tooltip>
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
    </div>

    <LazySrsKanjiDeckAddDialog v-if="isListDeck" v-model:visible="showAddDialog" :deck-id="deckId" @added="onAdded" />

    <SrsBulkActionBar
      :items="selectedItems"
      :describe="describeKanji"
      :card-type="CardType.Kanji"
      :extra-actions="extraBulkActions"
      :busy="removing"
      @clear="clearSelection()"
      @changed="refresh()"
    />
  </div>
</template>
