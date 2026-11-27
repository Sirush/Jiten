<script setup lang="ts">
  import type { KanjiStrokes } from '~/types';
  import { useJitenStore } from '~/stores/jitenStore';

  defineProps<{ strokes: KanjiStrokes; character: string }>();
  const visible = defineModel<boolean>('visible', { default: false });
  const showNumbers = defineModel<boolean>('showNumbers', { default: true });

  const { kanjiStrokeSpeed: speed } = storeToRefs(useJitenStore());
  const playKey = ref(0);

  watch(visible, (open) => {
    if (open) playKey.value = 0;
  });
</script>

<template>
  <Dialog v-model:visible="visible" modal dismissable-mask header="Stroke Order" :draggable="false" class="w-[26rem] max-w-[calc(100vw-2rem)]">
    <div class="aspect-square rounded-lg border border-surface-200 bg-surface-0 dark:border-surface-700 dark:bg-surface-900">
      <KanjiStrokeOrder class="h-full w-full" :strokes="strokes" :character="character" :show-numbers="showNumbers" :speed="speed" :play-key="playKey" enlarged />
    </div>
    <div class="mt-2 flex flex-wrap items-center justify-center gap-x-1">
      <Button icon="pi pi-replay" label="Replay" size="small" severity="secondary" text @click="playKey++" />
      <Button
        icon="pi pi-sort-numeric-down"
        label="Numbers"
        size="small"
        text
        :severity="showNumbers ? 'primary' : 'secondary'"
        :aria-pressed="showNumbers"
        @click="showNumbers = !showNumbers"
      />
      <label class="flex items-center gap-3 px-2 py-1 text-sm text-surface-600 dark:text-surface-400">
        Speed
        <Slider v-model="speed" :min="0.25" :max="3" :step="0.25" class="w-24" aria-label="Stroke animation speed" />
        <span class="w-9 text-left tabular-nums">{{ speed }}×</span>
      </label>
    </div>
  </Dialog>
</template>
