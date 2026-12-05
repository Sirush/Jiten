<script setup lang="ts">
  import type { KanjiStrokes } from '~/types';
  import { useJitenStore } from '~/stores/jitenStore';

  const props = defineProps<{ strokes: KanjiStrokes; character: string }>();
  const visible = defineModel<boolean>('visible', { default: false });
  const showNumbers = defineModel<boolean>('showNumbers', { default: true });

  const { kanjiStrokeSpeed: speed } = storeToRefs(useJitenStore());
  const playKey = ref(0);

  const step = ref<number | null>(null);
  const strokeCount = computed(() => props.strokes.paths.length);
  const lastStroke = computed(() => strokeCount.value - 1);
  const progress = computed(() => {
    if (step.value !== null) return `Stroke ${step.value + 1} of ${strokeCount.value}`;
    return strokeCount.value === 1 ? '1 stroke' : `${strokeCount.value} strokes`;
  });

  watch(visible, (open) => {
    if (!open) return;
    playKey.value = 0;
    step.value = null;
  });

  watch(
    () => props.strokes,
    () => {
      step.value = null;
    }
  );

  function replay() {
    step.value = null;
    playKey.value++;
  }

  function nextStroke() {
    if (step.value === null) step.value = 0;
    else if (step.value < lastStroke.value) step.value++;
  }

  function previousStroke() {
    if (step.value === null) step.value = Math.max(lastStroke.value - 1, 0);
    else if (step.value > 0) step.value--;
  }

  function onKeydown(e: KeyboardEvent) {
    if (!visible.value || e.altKey || e.ctrlKey || e.metaKey || (e.target instanceof Element && e.target.closest('[role="slider"]'))) return;
    if (e.key === 'ArrowRight') nextStroke();
    else if (e.key === 'ArrowLeft') previousStroke();
    else return;
    e.preventDefault();
  }

  onMounted(() => window.addEventListener('keydown', onKeydown));
  onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown));
</script>

<template>
  <Dialog v-model:visible="visible" modal dismissable-mask header="Stroke Order" :draggable="false" class="w-[26rem] max-w-[calc(100vw-2rem)]">
    <div class="aspect-square rounded-lg border border-surface-200 bg-surface-0 dark:border-surface-700 dark:bg-surface-900">
      <KanjiStrokeOrder
        class="h-full w-full"
        :strokes="strokes"
        :character="character"
        :show-numbers="showNumbers"
        :speed="speed"
        :play-key="playKey"
        :step="step"
        enlarged
      />
    </div>
    <div class="mt-2 flex items-center justify-between gap-2">
      <Button
        icon="pi pi-chevron-left"
        label="Previous"
        aria-label="Previous Stroke"
        size="small"
        severity="secondary"
        text
        class="max-sm:min-h-11"
        :disabled="step === 0"
        @click="previousStroke"
      />
      <span class="text-sm tabular-nums text-surface-700 dark:text-surface-200" role="status">{{ progress }}</span>
      <Button
        icon="pi pi-chevron-right"
        icon-pos="right"
        label="Next"
        aria-label="Next Stroke"
        size="small"
        severity="secondary"
        text
        class="max-sm:min-h-11"
        :disabled="step === lastStroke"
        @click="nextStroke"
      />
    </div>
    <div class="mt-1 flex flex-wrap items-center justify-center gap-x-1">
      <Button icon="pi pi-replay" label="Replay" size="small" severity="secondary" text @click="replay" />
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
