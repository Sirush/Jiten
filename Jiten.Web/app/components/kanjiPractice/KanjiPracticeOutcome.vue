<script setup lang="ts">
  import type { WritingOutcome } from '~/utils/kanjiWriting/session';

  defineProps<{ outcome: WritingOutcome }>();

  const OUTCOMES: Record<WritingOutcome, { label: string; icon: string; cls: string }> = {
    perfect: { label: 'Perfect', icon: 'pi pi-check-circle', cls: 'text-green-700 dark:text-green-400' },
    pass: { label: 'Pass', icon: 'pi pi-check', cls: 'text-amber-700 dark:text-amber-400' },
    fail: { label: 'Fail', icon: 'pi pi-times', cls: 'text-red-700 dark:text-red-400' },
  };
</script>

<template>
  <span class="inline-flex items-center gap-1.5 font-semibold" :class="OUTCOMES[outcome].cls">
    <i :class="OUTCOMES[outcome].icon" aria-hidden="true" />
    {{ OUTCOMES[outcome].label }}
  </span>
</template>
