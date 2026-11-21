<script setup lang="ts">
  import { OUTCOMES, type WritingOutcome } from '~/utils/kanjiWriting/session';

  defineProps<{ outcome: WritingOutcome }>();

  const COLOURS: Record<WritingOutcome, string> = {
    perfect: 'text-green-700 dark:text-green-400',
    pass: 'text-amber-700 dark:text-amber-400',
    fail: 'text-red-700 dark:text-red-400',
  };
</script>

<template>
  <span class="inline-flex items-center gap-1.5 font-semibold" :class="COLOURS[outcome]">
    <i :class="OUTCOMES[outcome].icon" aria-hidden="true" />
    {{ OUTCOMES[outcome].label }}
  </span>
</template>
