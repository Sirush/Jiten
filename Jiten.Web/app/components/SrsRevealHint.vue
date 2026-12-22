<script setup lang="ts">
  import { useSrsStore } from '~/stores/srsStore';
  import { displayKeyName } from '~/composables/useStudyKeyboard';

  const SHOWN_COUNT_KEY = 'jiten-srs-reveal-hint-shown';
  const ALWAYS_SHOWN_COUNT = 10;
  const IDLE_DELAY_MS = 20_000;

  const srsStore = useSrsStore();

  const visible = ref(false);
  const fadesIn = ref(false);
  let idleTimer: ReturnType<typeof setTimeout> | undefined;

  function isIntroductoryShowing(): boolean {
    try {
      const shown = Number(localStorage.getItem(SHOWN_COUNT_KEY)) || 0;
      if (shown >= ALWAYS_SHOWN_COUNT) return false;
      localStorage.setItem(SHOWN_COUNT_KEY, String(shown + 1));
      return true;
    } catch {
      return false;
    }
  }

  onMounted(() => {
    if (isIntroductoryShowing()) {
      visible.value = true;
      return;
    }
    fadesIn.value = true;
    idleTimer = setTimeout(() => (visible.value = true), IDLE_DELAY_MS);
  });

  onBeforeUnmount(() => clearTimeout(idleTimer));
</script>

<template>
  <div
    class="text-sm text-surface-500 dark:text-surface-300 mt-6"
    :class="[visible ? 'opacity-100' : 'opacity-0', { 'transition-opacity duration-700 motion-reduce:transition-none': fadesIn }]"
    :aria-hidden="!visible"
  >
    <span class="md:hidden">Tap to reveal</span>
    <span class="hidden md:inline">Click or press {{ displayKeyName(srsStore.studySettings.keybinds.flipCard) }} to reveal</span>
  </div>
</template>
