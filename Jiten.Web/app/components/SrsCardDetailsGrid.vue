<script setup lang="ts">
  import type { FsrsState } from '~/types';
  import { formatDateShort } from '~/utils/dateFormat';
  import { formatDifficulty, formatStability } from '~/utils/srsCardFormat';

  defineProps<{
    state: FsrsState;
    stability?: number | null;
    difficulty?: number | null;
    lapses?: number;
    leech: boolean;
    due?: string | Date | null;
    createdAt?: string | Date | null;
    lastReview?: string | Date | null;
  }>();

  const formatDate = (date: string | Date | null | undefined) => (date ? formatDateShort(date) : '-');
</script>

<template>
  <div class="grid grid-cols-2 sm:grid-cols-3 gap-x-6 gap-y-2 text-sm pl-9">
    <div>
      <div class="text-surface-400 text-xs">State</div>
      <div class="font-medium">{{ getFsrsStateName(state) }}</div>
    </div>
    <div>
      <div class="text-surface-400 text-xs">Stability</div>
      <div class="font-medium">{{ formatStability(stability) }}</div>
    </div>
    <div>
      <div class="text-surface-400 text-xs">Difficulty</div>
      <div class="font-medium">{{ formatDifficulty(difficulty) }}</div>
    </div>
    <div>
      <div class="text-surface-400 text-xs">Lapses</div>
      <div class="font-medium" :class="leech ? 'text-amber-600 dark:text-amber-400' : ''">{{ lapses }}</div>
    </div>
    <div>
      <div class="text-surface-400 text-xs">Due</div>
      <div class="font-medium">{{ formatDate(due) }}</div>
    </div>
    <div>
      <div class="text-surface-400 text-xs">Created</div>
      <div class="font-medium">{{ formatDate(createdAt) }}</div>
    </div>
    <div>
      <div class="text-surface-400 text-xs">Last review</div>
      <div class="font-medium">{{ formatDate(lastReview) }}</div>
    </div>
  </div>
</template>
