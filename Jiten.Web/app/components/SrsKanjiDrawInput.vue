<script setup lang="ts">
  import type { KanjiDrawMode } from '~/types';
  import type { WritingKanji } from '~/utils/kanjiWriting/reference';
  import type { BoxResult, PracticeMode } from '~/utils/kanjiWriting/session';
  import { modeFor } from '~/utils/kanjiWriting/writer';

  const props = defineProps<{
    cardKey: string;
    /** Undefined while the stroke data loads. */
    kanji: WritingKanji | null | undefined;
    loadFailed: boolean;
    mode: KanjiDrawMode;
    showOwnInk: boolean;
    shake: boolean;
    message: string | null;
    disabled: boolean;
  }>();

  const emit = defineEmits<{
    finish: [result: BoxResult];
    change: [];
    retryLoad: [];
    suspend: [];
  }>();

  const writing = useWritingAttempt();

  const MODES: Record<KanjiDrawMode, PracticeMode> = { Strict: 'strict', Permissive: 'permissive', SelfGraded: 'selfGraded', Paper: 'paper' };
  const mode = computed(() => modeFor(MODES[props.mode], props.kanji));
  const withoutStrokes = computed(() => !!props.kanji && !props.kanji.prompt.reference);

  watch(
    () => [props.cardKey, props.kanji, mode.value] as const,
    ([, kanji, opened]) => {
      if (kanji) writing.open(kanji, opened);
      else writing.close();
    },
    { immediate: true }
  );

  function check() {
    const result = props.disabled ? null : writing.check();
    if (result) emit('finish', result);
  }

  defineExpose({ check, reveal: writing.reveal });
</script>

<template>
  <div class="draw mx-auto flex w-full flex-col gap-2" :class="{ noticed: withoutStrokes }">
    <div
      v-if="withoutStrokes"
      class="mx-auto flex w-full max-w-md items-center gap-3 rounded-lg border border-surface-300 bg-surface-50 px-3 py-2 text-left dark:border-surface-600 dark:bg-surface-800"
    >
      <p class="m-0 min-w-0 flex-1 text-sm text-surface-700 dark:text-surface-200">
        There is no stroke data for this kanji. You can grade it yourself or suspend it if you want to stop studying it.
      </p>
      <Button label="Suspend" size="small" severity="secondary" outlined class="shrink-0 max-sm:min-h-11" :disabled="disabled" @click="emit('suspend')" />
    </div>
    <KanjiWritingPad
      v-if="kanji"
      :writing="writing"
      :permissive="mode === 'permissive'"
      :self-graded="mode === 'selfGraded'"
      :show-own-ink="showOwnInk"
      :disabled="disabled"
      :message="message"
      :shake="shake"
      card-layout
      @finish="emit('finish', $event)"
      @change="emit('change')"
    />
    <div v-else-if="loadFailed" class="flex flex-col items-center gap-3 py-8 text-center">
      <p class="m-0 text-sm text-surface-700 dark:text-surface-200" role="alert">Could not load the drawing area. Check the connection and try again.</p>
      <Button label="Retry" icon="pi pi-refresh" size="small" severity="secondary" outlined class="max-sm:min-h-11" @click="emit('retryLoad')" />
    </div>
    <SrsKanjiDrawPlaceholder v-else />
  </div>
</template>

<style scoped>
  .draw :deep(.writing-canvas) {
    width: var(--srs-draw-width);
    margin-inline: auto;
  }

  @media (max-width: 640px) {
    .draw.noticed :deep(.writing-canvas) {
      width: min(100%, clamp(11rem, 100dvh - 35rem, 24rem));
    }
  }
</style>
