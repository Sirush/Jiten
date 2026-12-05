<script setup lang="ts" generic="T extends { reviewDateTime: string; reviewDuration?: number | null; rating: FsrsRating; cardState: FsrsState }">
  import type { FsrsRating, FsrsState } from '~/types';
  import { formatDateTime } from '~/utils/dateFormat';
  import { formatReviewDuration, reviewRatingClass, reviewRatingLabel } from '~/utils/srsCardFormat';

  defineProps<{ reviews: T[]; showState?: boolean }>();
  defineSlots<{ link(props: { review: T }): unknown }>();
</script>

<template>
  <div
    class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm overflow-hidden divide-y divide-surface-100 dark:divide-surface-800"
  >
    <div v-for="(review, i) in reviews" :key="i" class="flex items-center gap-2 text-sm py-2 px-3 row-hover">
      <div v-if="showState" class="min-w-0 flex flex-col sm:flex-row sm:items-center sm:gap-2">
        <span class="text-surface-500 dark:text-surface-400 text-sm">{{ formatDateTime(review.reviewDateTime) }}</span>
        <span class="text-xs" :class="fsrsStateTone(review.cardState).tone">{{ fsrsStateTone(review.cardState).label }}</span>
      </div>
      <span v-else class="text-surface-500 dark:text-surface-400 text-sm min-w-0">{{ formatDateTime(review.reviewDateTime) }}</span>
      <slot name="link" :review="review" />
      <span class="text-surface-400 text-sm shrink-0 w-[40px] text-right ml-auto">
        {{ review.reviewDuration != null ? formatReviewDuration(review.reviewDuration) : '' }}
      </span>
      <span class="px-1.5 py-0.5 rounded text-sm font-medium w-[48px] text-center shrink-0" :class="reviewRatingClass(review.rating)">
        {{ reviewRatingLabel(review.rating) }}
      </span>
    </div>
  </div>
</template>
