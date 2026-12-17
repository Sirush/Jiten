<script setup lang="ts">
  import { CardType } from '~/types';
  import type { FsrsCardWithWordDto } from '~/types/types';
  import { cardIsLeech } from '~/utils/leech';
  import { type BulkCardAction, bulkStatusFromFsrsState } from '~/utils/srsBulkActions';
  import { RECENTLY_REMOVED_LOCATION, cardOptimisticPatch } from '~/utils/srsCardActions';
  import { cardIsDue, countCardChips } from '~/utils/srsCardChips';
  import type { CardListAdapter, CardListQuery } from '~/utils/srsCardsList';

  const wordRankLabel = useWordRankLabel();

  const { $api } = useNuxtApp();
  const { subscriptions, fetchSubscriptions } = useWordSets();
  const { wordList } = useAddToListTargets();

  const wordSetTotalWords = computed(() => subscriptions.value.reduce((sum, s) => sum + s.wordCount, 0));
  const hasWordSetSubscriptions = computed(() => subscriptions.value.length > 0);

  onMounted(() => fetchSubscriptions());

  const SORT_OPTIONS = [
    { label: 'Due', value: 'due' },
    { label: 'Rank', value: 'rank' },
    { label: 'State', value: 'state' },
    { label: 'Lapses', value: 'lapses' },
    { label: 'Stability', value: 'stability' },
    { label: 'Difficulty', value: 'difficulty' },
    { label: 'Created', value: 'created' },
    { label: 'Last Review', value: 'lastReview' },
  ];

  const allCards = ref<FsrsCardWithWordDto[]>([]);
  const lastQuery = shallowRef<CardListQuery | null>(null);
  let loaded = false;
  let pending: Promise<void> = Promise.resolve();

  async function fetchAll() {
    const fetched = await $api<FsrsCardWithWordDto[]>('user/vocabulary/cards');
    allCards.value = fetched.map((card) => ({ ...card, wordTextPlain: stripRuby(card.wordText) }));
    loaded = true;
  }

  const isDue = (card: FsrsCardWithWordDto) => cardIsDue(card);
  const time = (date: Date | string | undefined) => (date ? new Date(date).getTime() : 0);

  function sortValue(card: FsrsCardWithWordDto, sortBy: string): number {
    switch (sortBy) {
      case 'due':
        return time(card.due);
      case 'state':
        return card.state;
      case 'rank':
        return card.frequencyRank || 999999;
      case 'lapses':
        return card.lapses || 0;
      case 'stability':
        return card.stability ?? 0;
      case 'difficulty':
        return card.difficulty ?? 0;
      case 'created':
        return time(card.createdAt);
      case 'lastReview':
        return time(card.lastReview);
      default:
        return 0;
    }
  }

  function matching(query: CardListQuery): FsrsCardWithWordDto[] {
    const search = query.search.toLowerCase();
    const result = allCards.value.filter((card) => {
      if (query.chip === 'due' && !isDue(card)) return false;
      if (query.chip === 'leech' && !cardIsLeech(card, query.leechThreshold)) return false;
      if (typeof query.chip === 'number' && card.state !== query.chip) return false;
      return !search || !!card.wordTextPlain?.toLowerCase().includes(search);
    });
    const dir = query.sortAsc ? 1 : -1;
    return result.sort((a, b) => dir * (sortValue(a, query.sortBy) - sortValue(b, query.sortBy)));
  }

  function applyBulk(action: BulkCardAction, targets: FsrsCardWithWordDto[]) {
    if (action === 'forget-add') {
      const targetSet = new Set(targets);
      const removed: { card: FsrsCardWithWordDto; idx: number }[] = [];
      const kept: FsrsCardWithWordDto[] = [];
      allCards.value.forEach((card, idx) => (targetSet.has(card) ? removed.push({ card, idx }) : kept.push(card)));
      allCards.value = kept;
      return () => {
        const current = allCards.value;
        const restored: FsrsCardWithWordDto[] = [];
        let ci = 0;
        for (const { card, idx } of removed) {
          while (restored.length < idx && ci < current.length) restored.push(current[ci++]!);
          restored.push(card);
        }
        allCards.value = restored.concat(current.slice(ci));
      };
    }

    const snapshots = targets.map((card) => ({ card, previous: { ...card } }));
    for (const card of targets) Object.assign(card, cardOptimisticPatch(card, action));
    return () => {
      for (const { card, previous } of snapshots) Object.assign(card, previous);
    };
  }

  const historyVisible = ref(false);
  const historyCard = shallowRef<FsrsCardWithWordDto | null>(null);

  function openHistory(card: FsrsCardWithWordDto) {
    historyCard.value = card;
    historyVisible.value = true;
  }

  const adapter: CardListAdapter<FsrsCardWithWordDto> = {
    cardType: CardType.Word,
    sortOptions: SORT_OPTIONS,
    removedLocation: RECENTLY_REMOVED_LOCATION.word,
    keyOf: (card) => `${card.wordId}-${card.readingIndex}`,
    label: (card) => stripRuby(card.wordText),
    isDue,
    async load(query, { fresh }) {
      if (fresh || !loaded) pending = fetchAll();
      await pending;
      lastQuery.value = query;
      const list = matching(query);
      const start = (query.page - 1) * query.pageSize;
      return { data: list.slice(start, start + query.pageSize), totalItems: list.length };
    },
    async count(leechThreshold) {
      await pending;
      return countCardChips(allCards.value, isDue, leechThreshold);
    },
    setState: (card, action) =>
      $api('srs/set-vocabulary-state', { method: 'POST', body: { wordId: card.wordId, readingIndex: card.readingIndex, state: action } }),
    async forget(card) {
      const idx = allCards.value.indexOf(card);
      if (idx >= 0) allCards.value.splice(idx, 1);
      try {
        await $api(`user/vocabulary/remove/${card.wordId}/${card.readingIndex}`, { method: 'POST' });
      } catch (error) {
        if (idx >= 0) allCards.value.splice(idx, 0, card);
        throw error;
      }
    },
    describe: (card) => ({ wordId: card.wordId, readingIndex: card.readingIndex, status: bulkStatusFromFsrsState(card.state), lapses: card.lapses }),
    addToListTarget: (cards) => wordList(cards.map((card) => ({ wordId: card.wordId, readingIndex: card.readingIndex }))),
    openHistory,
    local: {
      all: () => allCards.value,
      matching: () => (lastQuery.value ? matching(lastQuery.value) : []),
      applyBulk,
    },
  };
</script>

<template>
  <div>
    <SrsCardsList :adapter="adapter">
      <template #notice="{ loading }">
        <Message v-if="hasWordSetSubscriptions && !loading" severity="info" :closable="true" class="mb-4">
          Word set subscriptions (~{{ wordSetTotalWords }} words) are managed separately.
          <NuxtLink to="/settings/word-sets" class="font-semibold underline ml-1">Manage Word Sets</NuxtLink>
        </Message>
      </template>

      <template #no-cards>
        <template v-if="hasWordSetSubscriptions">
          <p class="text-surface-500 dark:text-surface-400 mb-2">No individual cards.</p>
          <p class="text-surface-400 text-sm mb-4">
            Your vocabulary includes ~{{ wordSetTotalWords }} words from {{ subscriptions.length }} word set{{ subscriptions.length === 1 ? '' : 's' }}.
          </p>
          <NuxtLink to="/settings/word-sets">
            <Button icon="pi pi-cog" label="Manage Word Sets" severity="secondary" size="small" />
          </NuxtLink>
        </template>
        <template v-else>
          <p class="text-surface-400 mb-2">No cards yet</p>
          <p class="text-surface-400 text-sm">Import vocabulary or add study decks to get started.</p>
        </template>
      </template>

      <template #identity="{ card }">
        <span
          class="font-medium text-primary-600 dark:text-primary-400 truncate min-w-0 col-start-1 col-span-2 row-start-2 sm:hidden"
          v-html="sanitiseHtml(card.wordText)"
        />
        <NuxtLink
          :to="`/vocabulary/${card.wordId}/${card.readingIndex}`"
          target="_blank"
          class="font-medium text-primary-600 dark:text-primary-400 hover:underline truncate min-w-0 hidden sm:inline sm:order-1 sm:shrink"
          @click.stop
          v-html="sanitiseHtml(card.wordText)"
        />

        <span v-if="wordRankLabel(card.frequencyRank)" class="text-xs text-surface-400 tabular-nums row-start-1 col-start-1 sm:order-2 sm:shrink-0">
          {{ wordRankLabel(card.frequencyRank) }}
        </span>

        <div class="hidden sm:block sm:flex-1 sm:order-3" />
      </template>

      <template #details="{ card }">
        <NuxtLink
          :to="`/vocabulary/${card.wordId}/${card.readingIndex}`"
          target="_blank"
          class="inline-flex items-center gap-1 text-sm text-primary-600 dark:text-primary-400 hover:underline pl-9 mb-1.5 sm:hidden"
        >
          View word
          <i class="pi pi-external-link text-xs" />
        </NuxtLink>
      </template>
    </SrsCardsList>

    <SrsWordHistoryDialog
      v-model:visible="historyVisible"
      :word-id="historyCard?.wordId ?? 0"
      :reading-index="historyCard?.readingIndex ?? 0"
      :word="stripRuby(historyCard?.wordText ?? '')"
    />
  </div>
</template>
