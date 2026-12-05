<script setup lang="ts">
  import type { KanjiCardLayoutSettings } from '~/types';
  import { KANJI_LAYOUT_OPTIONS, resolveKanjiLayout, withKanjiLayoutFlag } from '~/utils/settingsSrsKanji';

  const { gridClass } = useSrsSettingsForm();
  const layout = defineModel<KanjiCardLayoutSettings | undefined>('layout');

  const resolved = computed(() => resolveKanjiLayout(layout.value));

  function setFlag(key: keyof KanjiCardLayoutSettings, value: boolean) {
    layout.value = withKanjiLayoutFlag(layout.value, key, value);
  }
</script>

<template>
  <div :class="gridClass">
    <SettingsRow
      v-for="option in KANJI_LAYOUT_OPTIONS"
      :key="option.key"
      :label="option.label"
      :for="`kanjiCard-${option.key}`"
      :description="option.description"
      inline
    >
      <ToggleSwitch :model-value="resolved[option.key]" :input-id="`kanjiCard-${option.key}`" @update:model-value="setFlag(option.key, $event)" />
    </SettingsRow>
  </div>
</template>
