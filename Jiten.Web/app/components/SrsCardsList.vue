<script setup lang="ts" generic="T extends CardListRow">
  import { useConfirm } from 'primevue/useconfirm';
  import { useToast } from 'primevue/usetoast';
  import type { Ref } from 'vue';
  import { useSrsStore } from '~/stores/srsStore';
  import { apiErrorMessage, apiStatusCode } from '~/utils/apiErrorMessage';
  import { formatDateTime } from '~/utils/dateFormat';
  import { formatNumber } from '~/utils/formatNumber';
  import { cardIsLeech } from '~/utils/leech';
  import type { BulkCardAction } from '~/utils/srsBulkActions';
  import { type CardMenuAction, cardMenuActions, cardOptimisticPatch, forgetCardConfirm, resetScheduleConfirm } from '~/utils/srsCardActions';
  import { type CardChip, type CardChipCounts, cardChips, cardChipsWithCounts, moveChipCounts, scheduledDue } from '~/utils/srsCardChips';
  import { dueClass, relativeDue } from '~/utils/srsCardFormat';
  import { CARD_LIST_VIEWS, type CardListAdapter, type CardListRow, type CardRowAction } from '~/utils/srsCardsList';

  const props = defineProps<{ adapter: CardListAdapter<T> }>();

  const { typeTitle } = useSrsCardType();

  defineSlots<{
    notice?: (props: { loading: boolean }) => unknown;
    'no-cards'?: () => unknown;
    identity: (props: { card: T }) => unknown;
    details?: (props: { card: T }) => unknown;
  }>();

  const PAGE_SIZE = 50;
  const SEARCH_DEBOUNCE_MS = 300;

  const route = useRoute();
  const toast = useToast();
  const confirm = useConfirm();
  const srsStore = useSrsStore();

  const view = computed(() => CARD_LIST_VIEWS[props.adapter.cardType]);
  const local = computed(() => props.adapter.local);

  const cards = ref<T[]>([]) as Ref<T[]>;
  const totalItems = ref(0);
  const loading = ref(true);
  const updating = ref(false);
  const loadFailed = ref(false);
  const counts = ref<CardChipCounts | null>(null);
  const activeFilter = ref<CardChip>('all');
  const searchQuery = ref('');
  const appliedSearch = ref('');
  const sortBy = ref('due');
  const sortAsc = ref(true);
  const page = ref(1);
  const expandedKeys = ref(new Set<string>());
  const actionsOpenFor = ref<string | null>(null);
  const addToListVisible = ref(false);
  const addToListCards = shallowRef<T[]>([]);

  const leechThreshold = computed(() => srsStore.studySettings.leechThreshold);
  const filterChips = computed(() => cardChipsWithCounts(counts.value, formatNumber, { showLeech: leechThreshold.value > 0 }));
  const totalPages = computed(() => Math.max(1, Math.ceil(totalItems.value / PAGE_SIZE)));
  const pageStart = computed(() => (page.value - 1) * PAGE_SIZE + 1);
  const pageEnd = computed(() => Math.min(page.value * PAGE_SIZE, totalItems.value));
  const titleTotal = computed(() => counts.value?.all ?? (activeFilter.value === 'all' && !appliedSearch.value ? totalItems.value : null));
  const hasNoCards = computed(() => activeFilter.value === 'all' && !appliedSearch.value && totalItems.value === 0);

  const keyOf = (card: T) => props.adapter.keyOf(card);
  const selection = usePageSelection(cards, keyOf, { keepOffPage: !!props.adapter.local });
  const { allOnPage: allOnPageSelected, isSelected, toggle: toggleSelect, togglePage: toggleSelectAll } = selection;
  const clearSelection = () => selection.clear();

  const selectedCards = computed(() => (local.value ? local.value.all().filter(isSelected) : selection.selectedOnPage.value));
  const allMatchingSelected = computed(() => {
    const matching = local.value?.matching() ?? [];
    return matching.length > 0 && matching.every(isSelected);
  });
  const hiddenSelectedCount = computed(() => (local.value ? selection.selected.value.size - selection.selectedOnPage.value.length : 0));

  function selectAllMatching() {
    if (local.value) selection.select(local.value.matching());
  }

  let requestId = 0;

  async function fetchCards(options: { quiet?: boolean; fresh?: boolean } = {}) {
    const id = ++requestId;
    if (options.quiet) updating.value = true;
    else loading.value = true;
    try {
      const result = await props.adapter.load(
        {
          chip: activeFilter.value,
          search: appliedSearch.value,
          sortBy: sortBy.value,
          sortAsc: sortAsc.value,
          page: page.value,
          pageSize: PAGE_SIZE,
          leechThreshold: leechThreshold.value,
        },
        { fresh: !!options.fresh }
      );
      if (id !== requestId) return;
      if (result.data.length === 0 && result.totalItems > 0 && page.value > 1) {
        page.value = Math.ceil(result.totalItems / PAGE_SIZE);
        await fetchCards({ quiet: options.quiet });
        return;
      }
      cards.value = result.data;
      totalItems.value = result.totalItems;
      loadFailed.value = false;
    } catch (error) {
      if (id !== requestId) return;
      loadFailed.value = true;
      toast.add({ severity: 'error', summary: 'Error', detail: apiErrorMessage(error, 'Failed to load cards'), life: 5000 });
    } finally {
      if (id === requestId) {
        loading.value = false;
        updating.value = false;
      }
    }
  }

  async function loadCounts() {
    try {
      counts.value = await props.adapter.count(leechThreshold.value);
    } catch {}
  }

  function reload() {
    return Promise.all([fetchCards({ fresh: true }), loadCounts()]);
  }

  function resync() {
    void fetchCards({ quiet: true });
    void loadCounts();
  }

  onMounted(() => {
    document.addEventListener('click', closeActions);
    document.addEventListener('keydown', onKeydown);
    const settings = srsStore.fetchSettings();
    if (route.query.filter !== 'leech') {
      void fetchCards({ fresh: true });
      void settings.then(loadCounts);
      return;
    }
    void settings.then(() => {
      if (leechThreshold.value > 0) activeFilter.value = 'leech';
      void fetchCards({ fresh: true });
      return loadCounts();
    });
  });

  onBeforeUnmount(() => {
    document.removeEventListener('click', closeActions);
    document.removeEventListener('keydown', onKeydown);
    clearTimeout(searchTimer);
  });

  function resetPaging() {
    page.value = 1;
    clearSelection();
  }

  function setFilter(key: CardChip) {
    activeFilter.value = activeFilter.value === key ? 'all' : key;
    resetPaging();
    void fetchCards({ quiet: true });
  }

  let searchTimer: ReturnType<typeof setTimeout> | undefined;

  function applySearch() {
    clearTimeout(searchTimer);
    if (searchQuery.value.trim() === appliedSearch.value.trim()) return;
    appliedSearch.value = searchQuery.value;
    resetPaging();
    void fetchCards({ quiet: true });
  }

  function onSearchInput() {
    clearTimeout(searchTimer);
    searchTimer = setTimeout(applySearch, local.value ? 0 : SEARCH_DEBOUNCE_MS);
  }

  function onSortChange() {
    resetPaging();
    void fetchCards({ quiet: true });
  }

  function goToPage(target: number) {
    if (target < 1 || target > totalPages.value || target === page.value) return;
    page.value = target;
    if (!local.value) clearSelection();
    void fetchCards({ quiet: true });
  }

  function toggleExpand(key: string) {
    if (expandedKeys.value.has(key)) expandedKeys.value.delete(key);
    else expandedKeys.value.add(key);
  }

  function toggleActions(key: string) {
    actionsOpenFor.value = actionsOpenFor.value === key ? null : key;
  }

  function closeActions() {
    actionsOpenFor.value = null;
  }

  function onKeydown(event: KeyboardEvent) {
    if (event.key === 'Escape') closeActions();
  }

  function formatFullDateTime(date: string | Date | null): string {
    return date ? formatDateTime(date) : '-';
  }

  const isLeech = (card: T) => cardIsLeech(card, leechThreshold.value);
  const chipsOf = (card: T) => cardChips(card, props.adapter.isDue(card), leechThreshold.value);

  function moveCounts(from: CardChip[], to: CardChip[]) {
    if (counts.value) counts.value = moveChipCounts(counts.value, from, to);
  }

  async function setCardState(card: T, action: CardRowAction) {
    const previous = { ...card };
    const before = chipsOf(card);
    Object.assign(card, cardOptimisticPatch(card, action));
    const after = chipsOf(card);
    moveCounts(before, after);
    try {
      await props.adapter.setState(card, action);
    } catch (error) {
      Object.assign(card, previous);
      moveCounts(after, before);
      if (apiStatusCode(error) !== 429) {
        toast.add({ severity: 'error', summary: 'Error', detail: apiErrorMessage(error, 'Failed to update card'), life: 5000 });
      }
    }
    void fetchCards({ quiet: true });
  }

  async function forgetCard(card: T) {
    const before = chipsOf(card);
    cards.value = cards.value.filter((c) => c !== card);
    totalItems.value = Math.max(0, totalItems.value - 1);
    selection.deselect([card]);
    moveCounts(before, []);
    try {
      await props.adapter.forget(card);
    } catch (error) {
      moveCounts([], before);
      toast.add({ severity: 'error', summary: 'Error', detail: apiErrorMessage(error, 'Failed to forget card'), life: 5000 });
    }
    void fetchCards({ quiet: true });
  }

  function openHistory(card: T) {
    props.adapter.openHistory(card);
    closeActions();
  }

  function runMenuAction(card: T, action: CardMenuAction) {
    const label = props.adapter.label(card);
    if (action === 'add-to-list') {
      addToListCards.value = [card];
      addToListVisible.value = true;
    } else if (action === 'reset-schedule') {
      confirm.require(resetScheduleConfirm(label, () => setCardState(card, 'reset-schedule')));
    } else if (action === 'forget') {
      confirm.require(forgetCardConfirm(label, props.adapter.removedLocation, () => forgetCard(card)));
    } else {
      void setCardState(card, action);
    }
    closeActions();
  }

  const applyBulkOptimistic = computed(() => {
    const rows = local.value;
    if (!rows) return undefined;
    return (action: BulkCardAction, targets: T[]) => {
      const rollback = rows.applyBulk(action, targets);
      resync();
      return () => {
        rollback();
        resync();
      };
    };
  });
</script>

<template>
  <div>
    <div class="flex flex-wrap items-center justify-between gap-2 mb-4 min-h-[2.5rem]">
      <div class="flex items-center gap-2">
        <SettingsBackLink />
        <h1 class="text-2xl font-bold">{{ typeTitle((type) => `My ${type} Cards`, 'My Cards') }}</h1>
        <span v-if="!loading && titleTotal !== null" class="text-surface-500 dark:text-surface-400 text-sm">({{ formatNumber(titleTotal) }})</span>
      </div>
      <div class="flex items-center gap-2">
        <SrsCardTypeSwitch />
        <Button icon="pi pi-refresh" severity="secondary" text rounded aria-label="Refresh cards" :loading="loading" @click="reload" />
      </div>
    </div>

    <slot name="notice" :loading="loading" />

    <SrsCardFilterChips :chips="filterChips" :active="activeFilter" @select="setFilter" />

    <SrsCardListToolbar
      v-model:search="searchQuery"
      v-model:sort-by="sortBy"
      v-model:sort-asc="sortAsc"
      :sort-options="adapter.sortOptions"
      :placeholder="view.searchPlaceholder"
      :search-label="view.searchLabel"
      :maxlength="view.searchMaxlength"
      @input="onSearchInput"
      @submit="applySearch"
      @clear="applySearch"
      @sort-change="onSortChange"
    />

    <SrsCardListSkeleton v-if="loading" :label-width="view.skeletonLabel.width" :label-height="view.skeletonLabel.height" />

    <div v-else-if="cards.length === 0" class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 p-12 text-center">
      <p v-if="loadFailed" class="text-surface-400">{{ view.loadFailed }}</p>
      <slot v-else-if="hasNoCards" name="no-cards" />
      <p v-else class="text-surface-400">No cards match your filters</p>
    </div>

    <template v-else>
      <Message v-if="hiddenSelectedCount > 0" severity="warn" :closable="false" class="mb-2">
        <span class="font-semibold">{{ selection.selected.value.size }} card{{ selection.selected.value.size !== 1 ? 's' : '' }} selected,</span>
        including {{ hiddenSelectedCount }} on other pages. Bulk actions will affect every selected card, not just the ones you can see.
      </Message>
      <SrsSelectionRow
        :all-on-page-selected="allOnPageSelected"
        :selected-count="selectedCards.length"
        :page-count="cards.length"
        :matching-count="local ? totalItems : undefined"
        :all-matching-selected="local ? allMatchingSelected : undefined"
        @toggle-page="toggleSelectAll"
        @select-all-matching="selectAllMatching"
      />

      <div
        class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm overflow-visible divide-y divide-surface-100 dark:divide-surface-800 transition-opacity"
        :class="{ 'opacity-60': updating }"
      >
        <SrsCardRow
          v-for="card in cards"
          :key="keyOf(card)"
          :selected="isSelected(card)"
          :expanded="expandedKeys.has(keyOf(card))"
          :menu-open="actionsOpenFor === keyOf(card)"
          :actions="cardMenuActions(card)"
          :select-label="`Select ${adapter.label(card)}`"
          :menu-label="`Actions for ${adapter.label(card)}`"
          @toggle-expand="toggleExpand(keyOf(card))"
          @toggle-select="toggleSelect(card)"
          @toggle-menu="toggleActions(keyOf(card))"
          @action="runMenuAction(card, $event)"
          @history="openHistory(card)"
        >
          <div class="flex-1 min-w-0 grid grid-cols-[auto_1fr_auto] gap-y-0.5 items-center sm:flex sm:items-center sm:gap-3" :class="view.row.grid">
            <slot name="identity" :card="card" />

            <div :class="view.row.due">
              <Tooltip :content="formatFullDateTime(scheduledDue(card))" placement="top">
                <span class="text-xs whitespace-nowrap" :class="dueClass(relativeDue(scheduledDue(card)).severity)">
                  {{ relativeDue(scheduledDue(card)).text }}
                </span>
              </Tooltip>
            </div>

            <Tag
              v-if="isLeech(card)"
              value="Leech"
              class="shrink-0 !text-xs justify-self-end !bg-amber-100 !text-amber-700 dark:!bg-amber-900/40 dark:!text-amber-300"
              :class="view.row.leech"
            />
            <Tag :value="getFsrsStateName(card.state)" :severity="getFsrsStateSeverity(card.state)" class="shrink-0 !text-xs" :class="view.row.state" />

            <i
              class="pi text-xs text-surface-400 shrink-0 transition-transform duration-200 hidden sm:inline"
              :class="[view.row.chevron, expandedKeys.has(keyOf(card)) ? 'pi-chevron-up' : 'pi-chevron-down']"
            />
          </div>

          <template #details>
            <slot name="details" :card="card" />
            <SrsCardDetailsGrid
              :state="card.state"
              :stability="card.stability"
              :difficulty="card.difficulty"
              :lapses="card.lapses"
              :leech="isLeech(card)"
              :due="scheduledDue(card)"
              :created-at="card.createdAt"
              :last-review="card.lastReview"
            />
          </template>
        </SrsCardRow>
      </div>

      <SrsCardPager
        :page="page"
        :total-pages="totalPages"
        :start="pageStart"
        :end="pageEnd"
        :total="formatNumber(totalItems)"
        @previous="goToPage(page - 1)"
        @next="goToPage(page + 1)"
      />
    </template>

    <SrsBulkActionBar
      :items="selectedCards"
      :describe="adapter.describe"
      :card-type="adapter.cardType"
      :add-to-list-target="adapter.addToListTarget"
      :apply-optimistic="applyBulkOptimistic"
      @clear="clearSelection()"
      @changed="resync"
    />

    <SrsAddToListDialog v-model:visible="addToListVisible" :target="adapter.addToListTarget(addToListCards)" />
  </div>
</template>
