<script setup lang="ts">
  import { storeToRefs } from 'pinia';
  import type { KanjiList } from '~/types';
  import { useJitenStore } from '~/stores/jitenStore';
  import { kanjiScaleMembership } from '~/data/kanjiGroupings';
  import { pluralise } from '~/utils/pluralise';

  const props = defineProps({
    wordId: {
      type: Number,
      required: true,
    },
    readingIndex: {
      type: Number,
      required: true,
    },
    hideHeading: {
      type: Boolean,
      default: false,
    },
    dense: {
      type: Boolean,
      default: false,
    },
  });

  const { data: kanjis, status } = useApiFetch<KanjiList[]>(() => `vocabulary/${props.wordId}/${props.readingIndex}/kanji`);

  const { kanjiScale } = storeToRefs(useJitenStore());
  const { meaningOf } = useKanjiKeywords();

  const scaleLabel = (kanji: KanjiList) => (kanjiScale.value === 'none' ? null : kanjiScaleMembership(kanji.character, kanjiScale.value, kanji.grade));

  const denseDetails = (kanji: KanjiList) =>
    [`${kanji.strokeCount} ${pluralise(kanji.strokeCount, 'stroke', 'strokes')}`, scaleLabel(kanji)].filter(Boolean).join(', ');

  // On touch devices the hover tooltip is unreachable, so the first tap reveals it
  // and only a second tap follows the link.
  const activeKanji = ref<string | null>(null);
  const handleTileClick = (kanji: KanjiList, event: MouseEvent) => {
    if (!kanji.meanings?.length) return;
    if (!window.matchMedia('(hover: none)').matches) return;
    if (activeKanji.value !== kanji.character) {
      event.preventDefault();
      activeKanji.value = kanji.character;
    }
  };
</script>

<template>
  <div v-if="status === 'success' && kanjis && kanjis.length > 0" :class="{ 'mt-2': !dense }">
    <h3 v-if="!hideHeading" class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm" :class="dense ? 'mb-1' : 'mb-2'">Kanji breakdown</h3>
    <div class="flex flex-wrap" :class="dense ? 'gap-x-4 gap-y-1' : 'gap-2'">
      <NuxtLink
        v-for="kanji in kanjis"
        :key="kanji.character"
        :to="`/kanji/${kanji.character}`"
        class="group relative inline-flex items-center gap-2 transition-all"
        :class="
          dense
            ? 'min-h-11 rounded !no-underline'
            : 'px-3 py-2 rounded-lg border border-surface-200 dark:border-surface-700 hover:border-primary-500 dark:hover:border-primary-400 hover:bg-surface-50 dark:hover:bg-surface-800'
        "
        @click="handleTileClick(kanji, $event)"
      >
        <span class="text-2xl font-medium" lang="ja">{{ kanji.character }}</span>
        <div v-if="dense" class="flex min-w-0 flex-col leading-tight">
          <span class="max-w-[10rem] truncate text-sm text-surface-700 dark:text-surface-200">{{ meaningOf(kanji.character, kanji.meanings?.[0]) }}</span>
          <span class="text-xs text-surface-600 dark:text-surface-400">{{ denseDetails(kanji) }}</span>
        </div>
        <div v-else class="flex flex-col text-xs">
          <span class="text-surface-600 dark:text-surface-400 text-[10px]">{{ kanji.strokeCount }} strokes</span>
          <span v-if="meaningOf(kanji.character, kanji.meanings?.[0])" class="text-surface-700 dark:text-surface-300 text-sm max-w-[10rem] truncate">
            {{ meaningOf(kanji.character, kanji.meanings?.[0]) }}
          </span>
          <span v-if="scaleLabel(kanji)" class="text-primary-600 dark:text-primary-400 text-[10px]">
            {{ scaleLabel(kanji) }}
          </span>
        </div>

        <!-- Tooltip with meanings: hover on desktop, tap-to-reveal on touch -->
        <div
          class="absolute bottom-full left-1/2 -translate-x-1/2 mb-2 px-3 py-2 bg-surface-800 dark:bg-surface-100 text-white dark:text-surface-900 text-xs rounded-lg opacity-0 group-hover:opacity-100 transition-opacity whitespace-nowrap pointer-events-none z-10"
          :class="{ 'opacity-100': activeKanji === kanji.character }"
        >
          {{ kanji.meanings.slice(0, 3).join(', ') }}
          <div class="absolute top-full left-1/2 -translate-x-1/2 border-4 border-transparent border-t-surface-800 dark:border-t-surface-100" />
        </div>
      </NuxtLink>
    </div>
  </div>
</template>
