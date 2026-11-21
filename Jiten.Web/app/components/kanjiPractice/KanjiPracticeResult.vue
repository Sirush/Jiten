<script setup lang="ts">
  import { storeToRefs } from 'pinia';
  import { useJitenStore } from '~/stores/jitenStore';
  import { variantKind, type WritingKanji } from '~/utils/kanjiWriting/reference';
  import { itemOutcome, strokeNumbers, worstOutcome, type BoxResult, type ItemResult } from '~/utils/kanjiWriting/session';

  const props = defineProps<{
    result: ItemResult;
    kanji: Map<string, WritingKanji>;
  }>();

  const emit = defineEmits<{ override: [overridden: boolean]; practice: [character: string] }>();

  const { kanjiStrokeSpeed } = storeToRefs(useJitenStore());
  const replayKeys = ref<number[]>([]);
  const overlaid = ref<boolean[]>([]);

  const failed = computed(() => worstOutcome(props.result.boxes.map((b) => b.outcome)) === 'fail');

  const reference = (box: BoxResult) => props.kanji.get(box.character)?.prompt.reference;

  const plural = (n: number, one: string, many: string) => (n === 1 ? `1 ${one}` : `${n} ${many}`);

  /** "Stroke 3 was drawn backwards", "Strokes 3 and 4 were drawn backwards". */
  const strokesWere = (indexes: number[], what: string) =>
    `${indexes.length === 1 ? 'Stroke' : 'Strokes'} ${strokeNumbers(indexes)} ${indexes.length === 1 ? 'was' : 'were'} ${what}`;

  /** Stroke numbers only make sense against the model, which always shows the standard form. */
  const shapeLines = (box: BoxResult): string[] => {
    const shape = box.shape;
    if (!shape) return [];
    const numbered = shape.numbered;
    const lines: string[] = [];

    if (shape.missing.length) lines.push(plural(shape.missing.length, 'stroke is missing', 'strokes are missing'));
    if (shape.misplaced.length) lines.push(plural(shape.misplaced.length, 'stroke is out of place', 'strokes are out of place'));
    if (shape.extra.length) lines.push(plural(shape.extra.length, 'extra stroke', 'extra strokes'));
    if (shape.joined.length) lines.push(numbered ? strokesWere(shape.joined, 'written as one') : 'Some strokes were written as one');
    if (shape.split.length) lines.push(numbered ? strokesWere(shape.split, 'written in two parts') : 'A stroke was written in two parts');
    if (shape.backwards.length) {
      lines.push(
        numbered ? strokesWere(shape.backwards, 'drawn backwards') : plural(shape.backwards.length, 'stroke was drawn backwards', 'strokes were drawn backwards')
      );
    }
    if (shape.outOfOrder.length) {
      lines.push(numbered ? `Stroke order differs from the standard at strokes ${strokeNumbers(shape.outOfOrder)}` : 'Stroke order differs from the standard');
    }
    return lines;
  };

  const emphasised = (box: BoxResult) => (box.shape?.numbered ? [...box.shape.missing, ...box.shape.misplaced] : undefined);

  const notes = (box: BoxResult): string[] => {
    const lines: string[] = [];
    if (box.revealed) lines.push('Answer shown');
    if (box.confusable) lines.push(`This looks like ${box.confusable}`);
    lines.push(...shapeLines(box));
    if (box.mistakes > 0) lines.push(plural(box.mistakes, 'stroke needed a retry', 'strokes needed a retry'));
    if (box.hintsUsed > 0) lines.push(plural(box.hintsUsed, 'hint used', 'hints used'));
    if (box.alternative && box.outcome !== 'fail') {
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
    <div class="flex min-h-9 items-center justify-between gap-2">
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
              :flagged-ink="box.shape?.extra"
              :underlay-paths="overlaid[i] ? (reference(box)?.paths ?? []) : undefined"
            />
            <figcaption class="mt-1 text-center text-xs text-surface-600 dark:text-surface-300">
              {{ overlaid[i] ? 'Your writing over the model' : 'Your writing' }}
            </figcaption>
          </figure>
          <figure class="m-0">
            <div
              v-if="replayKeys[i] && reference(box)"
              class="aspect-square rounded-md border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900"
            >
              <KanjiStrokeOrder
                :key="replayKeys[i]"
                class="h-full w-full"
                :strokes="reference(box)!"
                :character="box.character"
                :show-numbers="true"
                :speed="kanjiStrokeSpeed"
                :play-key="replayKeys[i]!"
              />
            </div>
            <KanjiPracticeModel
              v-else
              :label="`Model of ${box.character} with numbered strokes`"
              :reference="reference(box)"
              :emphasised-paths="emphasised(box)"
            />
            <figcaption class="mt-1 text-center text-xs text-surface-600 dark:text-surface-300">Model</figcaption>
          </figure>
        </div>

        <div class="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
          <KanjiPracticeOutcome v-if="result.boxes.length > 1" :outcome="box.outcome" class="text-sm" />
          <div class="ml-auto flex items-center gap-1 max-sm:[&_.p-button]:min-h-11">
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

        <ul class="m-0 min-h-5 list-none p-0 text-sm text-surface-700 dark:text-surface-200">
          <li v-for="note in notes(box)" :key="note">{{ note }}</li>
        </ul>

        <div v-if="box.outcome === 'fail'">
          <Button label="Practice This Kanji" icon="pi pi-pencil" size="small" severity="secondary" outlined class="max-sm:min-h-11" @click="emit('practice', box.character)" />
        </div>
      </li>
    </ul>
  </div>
</template>
