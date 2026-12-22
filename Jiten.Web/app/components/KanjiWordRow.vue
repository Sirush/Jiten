<script setup lang="ts">
  import type { WordSummary } from '~/types';

  const wordRankLabel = useWordRankLabel();

  const props = defineProps<{
    word: WordSummary;
    compact?: boolean;
    newTab?: boolean;
    /** Compact rows leave the rank out by default. */
    showRank?: boolean;
  }>();

  const convertToRuby = useConvertToRuby();
  const rankLabel = computed(() => wordRankLabel(props.word.frequencyRank));
</script>

<template>
  <NuxtLink
    :to="`/vocabulary/${word.wordId}/${word.readingIndex}`"
    rel="nofollow"
    :target="newTab ? '_blank' : undefined"
    class="rounded-lg hover:bg-surface-100 dark:hover:bg-surface-800 transition-colors"
    :class="
      compact
        ? 'flex min-w-0 items-baseline gap-3 px-2 py-1'
        : 'grid grid-cols-[minmax(0,1fr)_auto] sm:grid-cols-[minmax(8rem,auto)_1fr_auto] items-baseline gap-x-4 gap-y-0.5 p-2'
    "
  >
    <template v-if="compact">
      <span
        class="shrink-0 text-lg font-medium"
        :class="word.isGrammatical ? 'text-surface-500 dark:text-surface-400' : undefined"
        lang="ja"
        v-html="convertToRuby(word.readingFurigana || word.reading)"
      />
      <span v-if="word.mainDefinition" class="min-w-0 truncate text-sm text-surface-600 dark:text-surface-400">{{ word.mainDefinition }}</span>
      <span v-if="showRank && rankLabel" class="ml-auto shrink-0 text-xs tabular-nums text-surface-600 dark:text-surface-400">{{ rankLabel }}</span>
    </template>
    <template v-else>
      <span class="text-xl font-medium" lang="ja" v-html="convertToRuby(word.readingFurigana)" />
      <span
        v-if="word.mainDefinition"
        class="order-last sm:order-none col-span-2 sm:col-span-1 text-surface-600 dark:text-surface-400 text-sm max-sm:line-clamp-2 sm:truncate"
      >
        {{ word.mainDefinition }}
      </span>
      <span v-else class="hidden sm:block" />
      <Tag v-if="rankLabel" severity="secondary" class="text-xs shrink-0" :class="{ '!font-normal': rankLabel === NO_OCCURRENCES }">{{ rankLabel }}</Tag>
    </template>
  </NuxtLink>
</template>
