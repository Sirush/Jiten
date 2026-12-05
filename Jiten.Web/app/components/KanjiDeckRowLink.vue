<script setup lang="ts">
  import type { DeckKanjiItemDto } from '~/types';
  import { kanjiScaleMembership } from '~/data/kanjiGroupings';
  import { formatNumber } from '~/utils/formatNumber';
  import { jlptLevelLabel, kanjiGradeLabel } from '~/utils/kanjiLevelLabels';
  import { kanjiDeckRowMeta, kanjiDeckStatusClass, kanjiDeckStatusLabel } from '~/utils/kanjiDeck';
  import { kanjiPageLink } from '~/utils/studyCard';

  const props = defineProps<{
    item: DeckKanjiItemDto;
    showOccurrences?: boolean;
    hideStatus?: boolean;
  }>();

  const gradeLabel = computed(() => kanjiGradeLabel(props.item.grade));
  const jlptLabel = computed(() => jlptLevelLabel(props.item.jlptLevel));
  const kankenLabel = computed(() => kanjiScaleMembership(props.item.character, 'kanken'));
  const rowMeta = computed(() => kanjiDeckRowMeta(props.item));
</script>

<template>
  <NuxtLink
    :to="kanjiPageLink(item.character)"
    class="flex min-w-0 flex-1 items-center gap-3 rounded-lg no-underline! text-inherit! focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500"
  >
    <span class="w-11 shrink-0 text-center text-3xl leading-none text-blue-500 dark:text-blue-300" v-bind="japaneseTextAttrs(item.character)">{{ item.character }}</span>
    <span class="flex min-w-0 flex-1 flex-col gap-1">
      <KanjiMeaningLine class="text-sm font-bold" :character="item.character" :meanings="item.meanings" empty-text="No meaning" />
      <span class="flex flex-wrap items-center gap-x-2 gap-y-1">
        <Tag v-if="gradeLabel" severity="secondary" :value="gradeLabel" />
        <Tag v-if="jlptLabel" severity="info" :value="`JLPT ${jlptLabel}`" />
        <Tag v-if="kankenLabel" severity="success" :value="kankenLabel" />
        <span v-if="item.componentOf" class="text-xs text-surface-500 dark:text-surface-400">
          Part of <span v-bind="japaneseTextAttrs(item.componentOf)">{{ item.componentOf }}</span>
        </span>
        <span v-if="!hideStatus" class="text-xs sm:hidden" :class="kanjiDeckStatusClass(item.status)">{{ kanjiDeckStatusLabel(item.status) }}</span>
        <span v-if="rowMeta" class="text-xs tabular-nums text-surface-500 dark:text-surface-400 sm:hidden">
          {{ rowMeta }}
        </span>
      </span>
    </span>
    <span class="hidden shrink-0 items-baseline text-right text-sm sm:flex">
      <span v-if="!hideStatus" :class="kanjiDeckStatusClass(item.status)">{{ kanjiDeckStatusLabel(item.status) }}</span>
      <span v-if="showOccurrences" class="w-16 tabular-nums text-gray-500 dark:text-gray-300">
        {{ item.occurrences != null ? `x${formatNumber(item.occurrences)}` : '' }}
      </span>
      <span v-if="showOccurrences" class="px-1 text-gray-500 dark:text-gray-300" aria-hidden="true">|</span>
      <span class="w-20 text-left tabular-nums text-gray-500 dark:text-gray-300" :class="{ 'ml-3': !showOccurrences }">
        {{ item.frequencyRank ? `Rank #${formatNumber(item.frequencyRank)}` : '' }}
      </span>
    </span>
  </NuxtLink>
</template>
