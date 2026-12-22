<script setup lang="ts">
  import { storeToRefs } from 'pinia';
  import type { Kanji } from '~/types';
  import { kanjiScaleMembership } from '~/data/kanjiGroupings';
  import { useJitenStore } from '~/stores/jitenStore';
  import { displayReadings } from '~/utils/kanjiReadings';
  import { pluralise } from '~/utils/pluralise';

  const props = defineProps<{ kanji: Kanji }>();

  const COMMON_WORDS = 5;

  const { kanjiScale, kanjiStrokeSpeed } = storeToRefs(useJitenStore());
  const { meaningsOf } = useKanjiKeywords();
  const wordRankLabel = useWordRankLabel();

  const strokePlayKey = ref(1);
  const strokes = computed(() => (props.kanji.strokes?.paths.length ? props.kanji.strokes : null));

  const meanings = computed(() => meaningsOf(props.kanji.character, props.kanji.meanings));
  const details = computed(() =>
    [
      `${props.kanji.strokeCount} ${pluralise(props.kanji.strokeCount, 'stroke', 'strokes')}`,
      kanjiScale.value === 'none' ? null : kanjiScaleMembership(props.kanji.character, kanjiScale.value, props.kanji.grade),
      props.kanji.frequencyRank ? wordRankLabel(props.kanji.frequencyRank) : null,
    ]
      .filter(Boolean)
      .join(', ')
  );
  const readingRows = computed(() =>
    [
      { label: "On'yomi", readings: displayReadings(props.kanji.onReadings) },
      { label: "Kun'yomi", readings: displayReadings(props.kanji.kunReadings) },
    ].filter((row) => row.readings.length > 0)
  );
  const commonWords = computed(() => props.kanji.topWords?.slice(0, COMMON_WORDS) ?? []);
</script>

<template>
  <div class="flex flex-col gap-5">
    <div class="grid grid-cols-[7rem_minmax(0,1fr)] gap-4">
      <button
        v-if="strokes"
        type="button"
        class="relative block h-28 w-28 cursor-pointer rounded-lg focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500"
        aria-label="Replay stroke order"
        title="Replay stroke order"
        @click="strokePlayKey++"
      >
        <KanjiStrokeOrder
          class="h-full w-full"
          :strokes="strokes"
          :character="kanji.character"
          :show-numbers="false"
          :speed="kanjiStrokeSpeed"
          :play-key="strokePlayKey"
        />
        <i class="pi pi-replay pointer-events-none absolute bottom-1 right-1 !text-xs text-surface-600 dark:text-surface-400" aria-hidden="true" />
      </button>
      <div v-else class="flex h-28 w-28 items-center justify-center text-8xl" lang="ja">{{ kanji.character }}</div>

      <div class="min-w-0">
        <p v-if="meanings[0]" class="m-0 break-words text-xl font-semibold leading-snug">{{ meanings[0] }}</p>
        <p v-if="meanings.length > 1" class="m-0 break-words text-sm text-surface-600 dark:text-surface-300">{{ meanings.slice(1, 5).join(', ') }}</p>
        <p class="m-0 mt-1.5 text-sm text-surface-600 dark:text-surface-400">{{ details }}</p>
      </div>
    </div>

    <dl v-if="readingRows.length" class="m-0 grid grid-cols-[auto_minmax(0,1fr)] items-baseline gap-x-4 gap-y-1.5">
      <template v-for="row in readingRows" :key="row.label">
        <dt class="text-sm text-surface-600 dark:text-surface-400">{{ row.label }}</dt>
        <dd class="m-0 flex flex-wrap gap-x-4 gap-y-0.5"><KanjiReadingText v-for="(reading, i) in row.readings" :key="i" :reading="reading" /></dd>
      </template>
    </dl>

    <KanjiNote class="empty:hidden" :character="kanji.character" />

    <section v-if="kanji.components?.length">
      <h3 class="mb-2 text-sm text-surface-600 dark:text-surface-400">Composed of</h3>
      <KanjiComponentTiles :components="kanji.components" :nested-radical="kanji.nestedRadical ?? null" />
    </section>

    <section v-if="commonWords.length">
      <h3 class="mb-1 text-sm text-surface-600 dark:text-surface-400">Common words</h3>
      <KanjiWordRow v-for="word in commonWords" :key="`${word.wordId}-${word.readingIndex}`" class="-mx-2 min-h-11" :word="word" compact show-rank />
    </section>

    <KanjiVgCredit v-if="strokes || kanji.components?.length" class="!mt-0" />
  </div>
</template>
