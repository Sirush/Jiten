<script setup lang="ts">
  import type { KanjiDrawMode } from '~/types';
  import type { WritingKanji } from '~/utils/kanjiWriting/reference';
  import type { BoxResult } from '~/utils/kanjiWriting/session';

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
  }>();

  const writing = useWritingAttempt();
  const permissive = computed(() => props.mode === 'Permissive');

  watch(
    () => [props.cardKey, props.kanji, props.mode] as const,
    ([, kanji]) => {
      if (kanji) writing.open(kanji, permissive.value ? 'permissive' : 'strict');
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
  <div class="draw mx-auto flex w-full flex-col gap-2">
    <KanjiWritingPad
      v-if="kanji"
      :writing="writing"
      :permissive="permissive"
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
</style>
