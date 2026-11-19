<script setup lang="ts">
  import { storeToRefs } from 'pinia';
  import type { KanjiWritingPrompt } from '~/types';
  import { useJitenStore } from '~/stores/jitenStore';
  import { variantKind } from '~/utils/kanjiWriting/reference';
  import { itemOutcome, worstOutcome, type BoxResult, type ItemResult } from '~/utils/kanjiWriting/session';

  const props = defineProps<{
    result: ItemResult;
    prompts: Map<string, KanjiWritingPrompt>;
  }>();

  const emit = defineEmits<{ override: [overridden: boolean] }>();

  const { kanjiStrokeSpeed } = storeToRefs(useJitenStore());
  const replayKeys = ref<number[]>([]);
  const overlaid = ref<boolean[]>([]);

  const failed = computed(() => worstOutcome(props.result.boxes.map((b) => b.outcome)) === 'fail');

  const notes = (box: BoxResult): string[] => {
    const lines: string[] = [];
    if (box.revealed) lines.push('Answer shown');
    if (box.mistakes === 1) lines.push('1 stroke needed a retry');
    else if (box.mistakes > 1) lines.push(`${box.mistakes} strokes needed a retry`);
    if (box.hintsUsed === 1) lines.push('1 hint used');
    else if (box.hintsUsed > 1) lines.push(`${box.hintsUsed} hints used`);
    if (box.alternative) {
      lines.push(
        variantKind(box.alternative) === 'order'
          ? 'Accepted alternative stroke order. The model shows the standard order.'
          : 'Accepted alternative form. The model shows the standard form.'
      );
    }
    return lines;
  };

  const replay = (index: number) => {
    replayKeys.value[index] = (replayKeys.value[index] ?? 0) + 1;
  };
</script>

<template>
  <div class="flex flex-col gap-3">
    <div class="flex items-center justify-between gap-2">
      <KanjiPracticeOutcome :outcome="itemOutcome(result)" class="text-lg" />
      <Button
        v-if="failed"
        :label="result.overridden ? 'Undo' : 'I Wrote It Correctly'"
        :icon="result.overridden ? 'pi pi-undo' : undefined"
        size="small"
        severity="secondary"
        outlined
        @click="emit('override', !result.overridden)"
      />
    </div>

    <ul class="m-0 flex list-none flex-col gap-3 p-0">
      <li v-for="(box, i) in result.boxes" :key="i" class="flex flex-col gap-2">
        <div class="grid grid-cols-2 gap-3">
          <figure class="m-0">
            <KanjiPracticeModel
              :label="overlaid[i] ? `Your writing of ${box.character} over the model` : `Your writing of ${box.character}`"
              :ink="box.ink"
              :underlay-paths="overlaid[i] ? (prompts.get(box.character)?.reference.paths ?? []) : undefined"
            />
            <figcaption class="mt-1 text-center text-xs text-surface-600 dark:text-surface-300">
              {{ overlaid[i] ? 'Your writing over the model' : 'Your writing' }}
            </figcaption>
          </figure>
          <figure class="m-0">
            <div
              v-if="replayKeys[i] && prompts.get(box.character)"
              class="aspect-square rounded-md border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900"
            >
              <KanjiStrokeOrder
                :key="replayKeys[i]"
                class="h-full w-full"
                :strokes="prompts.get(box.character)!.reference"
                :character="box.character"
                :show-numbers="true"
                :speed="kanjiStrokeSpeed"
                :play-key="replayKeys[i]!"
              />
            </div>
            <KanjiPracticeModel
              v-else
              :label="`Model of ${box.character} with numbered strokes`"
              :paths="prompts.get(box.character)?.reference.paths ?? []"
              :number-positions="prompts.get(box.character)?.reference.numberPositions ?? []"
            />
            <figcaption class="mt-1 text-center text-xs text-surface-600 dark:text-surface-300">Model</figcaption>
          </figure>
        </div>

        <div class="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
          <KanjiPracticeOutcome v-if="result.boxes.length > 1" :outcome="box.outcome" class="text-sm" />
          <div class="ml-auto flex items-center gap-1">
            <Button
              v-if="box.ink.length"
              label="Overlay"
              icon="pi pi-clone"
              size="small"
              text
              :severity="overlaid[i] ? 'primary' : 'secondary'"
              :aria-pressed="!!overlaid[i]"
              @click="overlaid[i] = !overlaid[i]"
            />
            <Button label="Replay" icon="pi pi-replay" size="small" severity="secondary" text @click="replay(i)" />
            <Button
              as="a"
              :href="`/kanji/${encodeURIComponent(box.character)}`"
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

        <ul v-if="notes(box).length" class="m-0 list-none p-0 text-sm text-surface-700 dark:text-surface-200">
          <li v-for="note in notes(box)" :key="note">{{ note }}</li>
        </ul>
      </li>
    </ul>
  </div>
</template>
