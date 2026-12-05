<script setup lang="ts">
  import type { ReviewHistoryDto } from '~/types';
  import { formatDateShort, formatDateTime } from '~/utils/dateFormat';
  import { pluralise } from '~/utils/pluralise';
  import { formatDifficulty, formatReviewDuration, formatReviewStability, reviewRatingClass, reviewRatingLabel } from '~/utils/srsCardFormat';

  const props = defineProps<{
    history: ReviewHistoryDto;
    stateLabel: string;
    stateClass: string;
    leech: boolean;
    leechHint: string;
    variant: 'page' | 'dialog';
  }>();

  const onPage = computed(() => props.variant === 'page');
</script>

<template>
  <template v-if="history.card">
    <div
      class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900"
      :class="onPage ? 'shadow-sm p-5 mb-6' : 'p-4 mb-4'"
    >
      <div class="grid grid-cols-2 sm:grid-cols-3 gap-x-6 gap-y-3 text-sm">
        <div>
          <div class="text-surface-400 text-xs uppercase tracking-wide mb-0.5">State</div>
          <div class="font-medium" :class="stateClass">{{ stateLabel }}</div>
        </div>
        <div>
          <div class="text-surface-400 text-xs uppercase tracking-wide mb-0.5">Stability</div>
          <div class="font-medium">{{ formatReviewStability(history.card.stability) }}</div>
        </div>
        <div>
          <div class="text-surface-400 text-xs uppercase tracking-wide mb-0.5">Difficulty</div>
          <div class="font-medium">{{ formatDifficulty(history.card.difficulty) }}</div>
        </div>
        <div>
          <div class="text-surface-400 text-xs uppercase tracking-wide mb-0.5">Lapses</div>
          <div class="font-medium flex items-center gap-1.5" :class="leech ? 'text-amber-600 dark:text-amber-400' : ''">
            {{ history.card.lapses }}
            <Tooltip v-if="leech" :content="leechHint" placement="top">
              <span class="text-xs px-1.5 py-0.5 rounded bg-amber-100 dark:bg-amber-900/40 text-amber-700 dark:text-amber-300 font-medium cursor-help">
                Leech
              </span>
            </Tooltip>
          </div>
        </div>
        <div>
          <div class="text-surface-400 text-xs uppercase tracking-wide mb-0.5">Due</div>
          <div class="font-medium">{{ formatDateShort(history.card.due) }}</div>
        </div>
        <div>
          <div class="text-surface-400 text-xs uppercase tracking-wide mb-0.5">Created</div>
          <div class="font-medium">{{ formatDateShort(history.card.createdAt) }}</div>
        </div>
        <div v-if="history.card.lastReview">
          <div class="text-surface-400 text-xs uppercase tracking-wide mb-0.5">Last review</div>
          <div class="font-medium">{{ formatDateShort(history.card.lastReview) }}</div>
        </div>
      </div>
    </div>

    <div class="text-sm text-surface-400 mb-3">{{ history.reviews.length }} {{ pluralise(history.reviews.length, 'review') }}</div>

    <div
      v-if="history.reviews.length > 0"
      class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 divide-y divide-surface-100 dark:divide-surface-800"
      :class="onPage ? 'shadow-sm overflow-hidden' : 'max-h-80 overflow-y-auto'"
    >
      <div v-for="(review, i) in history.reviews" :key="i" class="flex items-center gap-3 text-sm py-3 px-4" :class="{ 'row-hover': onPage }">
        <span class="text-surface-500 dark:text-surface-400 min-w-0 sm:min-w-[150px]">{{ formatDateTime(review.reviewDateTime) }}</span>
        <span class="px-2 py-0.5 rounded text-xs font-medium min-w-[48px] text-center" :class="reviewRatingClass(review.rating)">
          {{ reviewRatingLabel(review.rating) }}
        </span>
        <span v-if="review.reviewDuration != null" class="text-surface-400 text-xs">{{ formatReviewDuration(review.reviewDuration) }}</span>
      </div>
    </div>
  </template>

  <div
    v-else
    class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 p-12 text-center text-surface-400"
    :class="{ 'shadow-sm': onPage }"
  >
    No reviews yet
  </div>
</template>
