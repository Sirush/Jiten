<script setup lang="ts">
  import { useSrsStore } from '~/stores/srsStore';
  import { displayKeyName } from '~/composables/useStudyKeyboard';

  const srsStore = useSrsStore();
</script>

<template>
  <div class="text-sm text-surface-500 dark:text-surface-300 mt-6">
    <span class="md:hidden">Tap to reveal</span>
    <span class="hidden md:inline">Click or press {{ displayKeyName(srsStore.studySettings.keybinds.flipCard) }} to reveal</span>
  </div>
</template>
