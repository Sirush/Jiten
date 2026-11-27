<script setup lang="ts">
  import type { CardLayoutBlock } from '~/types';
  import { useSrsStore } from '~/stores/srsStore';
  import { useCardContext } from './useCardContext';

  defineProps<{ block: CardLayoutBlock; side: 'front' | 'back' }>();

  const { card, isPreview, sample, showBackgroundImage } = useCardContext();
  const srsStore = useSrsStore();

  const cardKey = computed(() => (card.value ? `${card.value.wordId}-${card.value.readingIndex}` : ''));
  const isAgain = computed(() => !isPreview && srsStore.againCardKeys.has(cardKey.value));
  const isLearning = computed(() => !isPreview && srsStore.learningCardKeys.has(cardKey.value));
  const isNew = computed(() => (isPreview ? sample!.isNew : !!card.value?.isNewCard));
  const isLeech = computed(() => !isPreview && !!card.value?.isLeech);
</script>

<template>
  <SrsCardStatusLine class="mb-4" :again="isAgain" :learning="isLearning" :is-new="isNew" :leech="isLeech" :background-image="showBackgroundImage" />
</template>
