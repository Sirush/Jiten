<script setup lang="ts">
  import { CardType, type KanjiCardListItemDto, type KanjiCardSortField, type KanjiCardStatsResponseDto } from '~/types';
  import { formatDateAsYyyyMmDd } from '~/utils/formatDateAsYyyyMmDd';
  import { bulkStatusFromFsrsState } from '~/utils/srsBulkActions';
  import { RECENTLY_REMOVED_LOCATION } from '~/utils/srsCardActions';
  import type { CardListAdapter } from '~/utils/srsCardsList';
  import { KANJI_SORT_OPTIONS, kanjiCardIsDue, kanjiCardListQuery, kanjiChipCounts } from '~/utils/srsKanjiCards';
  import { kanjiPageLink } from '~/utils/studyCard';

  const kanjiApi = useKanjiSrsApi();
  const { kanjiList } = useAddToListTargets();
  const { $api } = useNuxtApp();

  const historyVisible = ref(false);
  const historyCharacter = ref('');

  function openHistory(card: KanjiCardListItemDto) {
    historyCharacter.value = card.character;
    historyVisible.value = true;
  }

  const adapter: CardListAdapter<KanjiCardListItemDto> = {
    cardType: CardType.Kanji,
    sortOptions: KANJI_SORT_OPTIONS,
    removedLocation: RECENTLY_REMOVED_LOCATION.kanji,
    keyOf: (card) => card.character,
    label: (card) => card.character,
    isDue: (card) => kanjiCardIsDue(card),
    load: (query) =>
      kanjiApi.getKanjiCards(kanjiCardListQuery({ ...query, sortBy: query.sortBy as KanjiCardSortField, today: formatDateAsYyyyMmDd(new Date()) })),
    count: async () => kanjiChipCounts(await $api<KanjiCardStatsResponseDto>('srs/card-stats', { query: { cardType: 'Kanji' } })),
    setState: (card, action) => kanjiApi.setKanjiState(card.character, action),
    forget: (card) => kanjiApi.setKanjiState(card.character, 'forget-add'),
    describe: (card) => ({ character: card.character, status: bulkStatusFromFsrsState(card.state), lapses: card.lapses }),
    addToListTarget: (cards) => kanjiList(cards.map((card) => card.character)),
    openHistory,
  };
</script>

<template>
  <div>
    <SrsCardsList :adapter="adapter">
      <template #no-cards>
        <p class="text-surface-400 mb-2">No kanji cards yet</p>
        <p class="text-surface-400 text-sm mb-4">A kanji becomes a card after its first review. Add a kanji deck and start studying.</p>
        <NuxtLink to="/srs/decks">
          <Button icon="pi pi-th-large" label="Open Decks" severity="secondary" size="small" />
        </NuxtLink>
      </template>

      <template #identity="{ card }">
        <NuxtLink
          :to="kanjiPageLink(card.character)"
          target="_blank"
          class="col-start-1 row-start-1 row-span-2 w-9 text-center text-2xl leading-none font-medium text-primary-600 dark:text-primary-400 hover:underline sm:shrink-0"
          v-bind="japaneseTextAttrs(card.character)"
          @click.stop
        >
          {{ card.character }}
        </NuxtLink>

        <KanjiMeaningLine class="col-start-2 row-start-1 min-w-0 text-sm sm:flex-1" :character="card.character" :meanings="card.meanings" empty-text="-" />
      </template>

      <template #details="{ card }">
        <KanjiNote class="mb-2 sm:pl-9" :character="card.character" :dictionary-meaning="card.meanings[0]" editable />
      </template>
    </SrsCardsList>

    <KanjiSrsHistoryDialog v-model:visible="historyVisible" :character="historyCharacter" show-character />
  </div>
</template>
