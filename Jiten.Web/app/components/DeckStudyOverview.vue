<script setup lang="ts">
  import type { Deck } from '~/types';
  import { type CoverageMilestones, deckOverviewHeading, deckOverviewParagraphs } from '~/utils/deckSeoText';

  const props = defineProps<{
    deck: Deck;
    milestones?: CoverageMilestones | null;
  }>();

  const localiseTitle = useLocaliseTitle();

  const heading = computed(() => deckOverviewHeading(localiseTitle(props.deck), props.deck));
  const paragraphs = computed(() => deckOverviewParagraphs(localiseTitle(props.deck), props.deck, props.milestones));
</script>

<template>
  <section class="pt-4">
    <h2 class="font-bold">{{ heading }}</h2>
    <p v-for="(paragraph, index) in paragraphs" :key="index" class="pt-2 max-w-3xl text-sm leading-relaxed text-surface-600 dark:text-surface-400">
      {{ paragraph }}
    </p>
  </section>
</template>
