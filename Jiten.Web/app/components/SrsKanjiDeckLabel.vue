<script setup lang="ts">
  import type { StudyDeckDto } from '~/types';
  import { formatNumber } from '~/utils/formatNumber';
  import { KANJI_DECK_ORDER_LABELS, kanjiDeckTypeLabel } from '~/utils/kanjiDeck';

  const props = defineProps<{ deck: StudyDeckDto; kanjiCount?: number }>();

  const orderLabel = computed(() => (props.deck.kanjiOrder === undefined ? '' : KANJI_DECK_ORDER_LABELS[props.deck.kanjiOrder]));
</script>

<template>
  <span>{{ kanjiDeckTypeLabel(deck) }}</span>
  <template v-if="kanjiCount !== undefined">
    <span v-if="kanjiCount > 0"> · {{ formatNumber(kanjiCount) }} kanji</span>
  </template>
  <span v-else-if="deck.totalWords"> · {{ deck.totalWords }} kanji</span>
  <span v-else-if="deck.building"> · Building</span>
  <span v-if="deck.kanjiComponentCount"> · {{ formatNumber(deck.kanjiComponentCount) }} {{ deck.kanjiComponentCount === 1 ? 'component' : 'components' }}</span>
  <span v-if="orderLabel"> · {{ orderLabel }}</span>
</template>
