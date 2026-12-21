<script setup lang="ts">
  import { storeToRefs } from 'pinia';
  import { useJitenStore } from '~/stores/jitenStore';
  import type { KanjiStrokes, KanjiStrokeSource } from '~/types';
  import { boxNotes, emphasisedStrokes, markedInk } from '~/utils/kanjiWriting/notes';
  import type { BoxResult } from '~/utils/kanjiWriting/session';
  import { kanjiPageLink as kanjiPageOf } from '~/utils/studyCard';

  const props = defineProps<{
    box: BoxResult;
    /** Null for a kanji without stroke data, whose model is the printed kanji. */
    reference?: (KanjiStrokes & KanjiStrokeSource) | null;
    showOutcome?: boolean;
    kanjiPageLink?: boolean;
    startOverlaid?: boolean;
  }>();

  const { kanjiStrokeSpeed } = storeToRefs(useJitenStore());
  const replayKey = ref(0);
  const overlaid = ref(props.startOverlaid);

  const notes = computed(() => boxNotes(props.box));
  const marked = computed(() => markedInk(props.box));
</script>

<template>
  <div class="flex flex-col gap-2">
    <div class="grid grid-cols-2 gap-3">
      <figure class="m-0">
        <KanjiPracticeModel
          :label="overlaid ? `Your writing of ${box.character} over the model` : `Your writing of ${box.character}`"
          :ink="box.ink"
          :flagged-ink="marked.wrong"
          :cautioned-ink="marked.imperfect"
          :underlay-paths="overlaid ? reference?.paths : undefined"
          :underlay-glyph="overlaid && !reference ? box.character : undefined"
        />
        <figcaption class="mt-1 text-center text-xs text-surface-600 dark:text-surface-300">
          {{ overlaid ? 'Your writing over the model' : 'Your writing' }}
        </figcaption>
      </figure>
      <figure class="m-0">
        <div
          v-if="replayKey && reference"
          class="aspect-square rounded-md border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900"
        >
          <KanjiStrokeOrder
            :key="replayKey"
            class="h-full w-full"
            :strokes="reference"
            :character="box.character"
            :show-numbers="true"
            :speed="kanjiStrokeSpeed"
            :play-key="replayKey"
          />
        </div>
        <KanjiPracticeModel
          v-else
          :label="reference ? `Model of ${box.character} with numbered strokes` : `${box.character} as printed`"
          :reference="reference"
          :glyph="reference ? undefined : box.character"
          :emphasised-paths="emphasisedStrokes(box)"
        />
        <figcaption class="mt-1 text-center text-xs text-surface-600 dark:text-surface-300">Model</figcaption>
      </figure>
    </div>

    <div class="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
      <KanjiPracticeOutcome v-if="showOutcome && !box.ungraded" :outcome="box.outcome" class="text-sm" />
      <div class="ml-auto flex items-center gap-1 max-sm:[&_.p-button]:min-h-11">
        <Button
          v-if="box.ink.length"
          label="Overlay"
          icon="pi pi-clone"
          size="small"
          text
          :severity="overlaid ? 'primary' : 'secondary'"
          :aria-pressed="overlaid"
          @click="overlaid = !overlaid"
        />
        <Button v-if="reference" label="Replay" icon="pi pi-replay" size="small" severity="secondary" text @click="replayKey++" />
        <Button
          v-if="kanjiPageLink"
          as="a"
          :href="kanjiPageOf(box.character)"
          target="_blank"
          rel="noopener"
          label="Kanji Page"
          icon="pi pi-external-link"
          size="small"
          severity="secondary"
          text
        />
      </div>
    </div>

    <ul class="m-0 min-h-5 list-none p-0 text-sm text-surface-700 dark:text-surface-200">
      <li v-for="note in notes" :key="note">{{ note }}</li>
    </ul>
  </div>
</template>
