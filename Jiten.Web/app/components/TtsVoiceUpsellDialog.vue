<script setup lang="ts">
  import type { TtsVoice } from '~/utils/ttsVoices';

  const visible = ref(false);
  const label = ref<string>();

  function open(voice: TtsVoice) {
    label.value = voice.label;
    visible.value = true;
  }

  defineExpose({ open });
</script>

<template>
  <JitenPlusUpsellDialog v-model:visible="visible" feature="tts-voices" :feature-label="label" />
</template>
