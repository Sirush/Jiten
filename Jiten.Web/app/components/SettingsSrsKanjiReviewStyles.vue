<script setup lang="ts">
  import type { KanjiDrawMode, KanjiDrawPrompt, KanjiReviewStyles } from '~/types';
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
      description: 'See the kanji, then type one of its on or kun readings.',
      keywords: 'kanji type',
    },
    {
      key: 'meaning',
      label: 'Write-in meaning',
      description: 'See the kanji, then type one of its meanings.',
      keywords: 'kanji type',
    },
    {
      key: 'draw',
      label: 'Draw the kanji',
      description: 'See a word or a sentence with the kanji blanked out, then draw it.',
      keywords: 'handwriting stroke writing strict permissive',
    },
  ];

  const drawPromptOptions: { label: string; value: KanjiDrawPrompt; help: string }[] = [
    {
      label: 'Sentence',
      value: 'Sentence',
      help: 'a sentence with the word in kana.',
    },
    { label: 'Word', value: 'Word', help: 'the meanings, readings, and a word with the kanji blanked out.' },
  ];

  const drawModeOptions: { label: string; value: KanjiDrawMode; help: string }[] = [
    { label: 'Strict', value: 'Strict', help: 'draw a stroke and get immediate feedback.' },
    { label: 'Permissive', value: 'Permissive', help: 'draw the whole kanji, then get feedback on each stroke.' },
    {
      label: 'Self-graded',
      value: 'SelfGraded',
      help: 'draw the whole kanji, then grade it yourself against the model. Always used for kanji without stroke data.',
    },
    { label: 'Paper', value: 'Paper', help: 'write the kanji on paper, then grade it yourself against the model.' },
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
    <SettingsRow label="Drawing prompt" :choices="drawPromptOptions" :choice="resolved.drawPrompt" keywords="kanji draw sentence word example">
      <SelectButton
        :model-value="resolved.drawPrompt"
        :options="drawPromptOptions"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        :disabled="!resolved.draw"
        size="small"
        aria-label="Drawing prompt"
        @update:model-value="set({ drawPrompt: $event })"
      />
    </SettingsRow>
    <SettingsRow
      label="Drawing check"
      :choices="drawModeOptions"
      :choice="resolved.drawMode"
      keywords="kanji draw strict permissive self-graded paper pen notebook stroke"
    >
      <SelectButton
        :model-value="resolved.drawMode"
        :options="drawModeOptions"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        :disabled="!resolved.draw"
        size="small"
        class="flex-wrap [&_.p-togglebutton]:whitespace-nowrap"
        aria-label="Drawing check"
        @update:model-value="set({ drawMode: $event })"
      />
    </SettingsRow>
    <SettingsRow
      label="Show my strokes under the model"
      for="kanjiStyle-drawShowInk"
      description="Always show your stroke under the ones from the model when drawing in Strict mode."
      keywords="kanji draw ink own handwriting strict"
      inline
    >
      <ToggleSwitch
        :model-value="resolved.drawShowInk"
        input-id="kanjiStyle-drawShowInk"
        :disabled="!resolved.draw || resolved.drawMode !== 'Strict'"
        @update:model-value="set({ drawShowInk: $event })"
      />
    </SettingsRow>
    <SettingsRow
      label="Learn new kanji first"
      for="kanjiStyle-learnNew"
      description="Show the meaning, readings and stroke order, if available, the first time you see a kanji."
      keywords="kanji lesson primer introduce meet trace new"
      inline
    >
      <ToggleSwitch :model-value="resolved.learnNew" input-id="kanjiStyle-learnNew" @update:model-value="set({ learnNew: $event })" />
    </SettingsRow>
  </div>
</template>
