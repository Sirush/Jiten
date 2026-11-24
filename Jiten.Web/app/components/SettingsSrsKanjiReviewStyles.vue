<script setup lang="ts">
  import type { KanjiDrawMode, KanjiReviewStyles } from '~/types';
  import { resolveKanjiReviewStyles } from '~/utils/srsKanjiStyles';

  const styles = defineModel<KanjiReviewStyles | undefined>('styles');

  const resolved = computed(() => resolveKanjiReviewStyles(styles.value));

  function set(patch: Partial<KanjiReviewStyles>) {
    styles.value = { ...resolved.value, ...patch };
  }

  const styleOptions: { key: 'standard' | 'reading' | 'meaning' | 'draw'; label: string; description: string; keywords?: string }[] = [
    { key: 'standard', label: 'Standard cards', description: 'See the kanji, flip to reveal, grade your recall.', keywords: 'kanji' },
    {
      key: 'reading',
      label: 'Write-in reading',
      description: 'See the kanji, then type one of its on or kun readings. Okurigana can be left out.',
      keywords: 'kanji type',
    },
    {
      key: 'meaning',
      label: 'Write-in meaning',
      description: 'See the kanji, then type one of its meanings or a key word from one.',
      keywords: 'kanji type',
    },
    {
      key: 'draw',
      label: 'Draw the kanji',
      description: 'See the meanings, readings, and a word with the kanji blanked out, then draw it..',
      keywords: 'handwriting stroke writing strict permissive',
    },
  ];

  const drawModeOptions: { label: string; value: KanjiDrawMode; help: string }[] = [
    { label: 'Strict', value: 'Strict', help: 'draw a stroke and get immediate feedback.' },
    { label: 'Permissive', value: 'Permissive', help: 'draw the whole kanji, then get feedback on each stroke.' },
  ];
</script>

<template>
  <div role="group" aria-label="Kanji cards" class="grid auto-rows-min grid-cols-1 gap-y-4 rounded-lg border border-surface-200 p-4 dark:border-surface-700">
    <h4 class="m-0 text-sm font-semibold">Kanji Cards</h4>
    <SettingsRow
      v-for="option in styleOptions"
      :key="option.key"
      :label="option.label"
      :for="`kanjiStyle-${option.key}`"
      :description="option.description"
      :keywords="option.keywords"
      inline
    >
      <Checkbox :model-value="resolved[option.key]" :binary="true" :input-id="`kanjiStyle-${option.key}`" @update:model-value="set({ [option.key]: $event })" />
    </SettingsRow>
    <SettingsRow label="Drawing check" :choices="drawModeOptions" :choice="resolved.drawMode" keywords="kanji draw strict permissive stroke">
      <SelectButton
        :model-value="resolved.drawMode"
        :options="drawModeOptions"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        :disabled="!resolved.draw"
        size="small"
        aria-label="Drawing check"
        @update:model-value="set({ drawMode: $event })"
      />
    </SettingsRow>
  </div>
</template>
