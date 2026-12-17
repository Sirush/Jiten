<script setup lang="ts">
  import type { LinkedDeck } from '~/types/types';
  import { splitDeckLinks } from '~/utils/splitDeckLinks';

  const props = defineProps<{ text: string; decks: LinkedDeck[] }>();

  const localiseTitle = useLocaliseTitle();

  const segments = computed(() => splitDeckLinks(props.text, props.decks).map((s) => (s.deck ? { deckId: s.deck.deckId, text: localiseTitle(s.deck) } : s)));
</script>

<template>
  <span class="break-words"
    ><template v-for="(segment, i) in segments" :key="i"
      ><NuxtLink
        v-if="'deckId' in segment"
        :to="`/decks/media/${segment.deckId}/detail`"
        target="_blank"
        class="rounded-sm font-semibold text-primary-700! underline! underline-offset-2 hover:text-primary-800! focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-purple-500 dark:text-primary-300! dark:hover:text-primary-200!"
        v-bind="japaneseTextAttrs(segment.text)"
        >{{ segment.text }}</NuxtLink
      ><template v-else>{{ segment.text }}</template></template
    ></span
  >
</template>
