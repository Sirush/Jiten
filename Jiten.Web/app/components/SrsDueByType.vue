<script setup lang="ts">
  import { useSrsStore } from '~/stores/srsStore';
  import type { DueSummaryDto, StudySessionMode } from '~/types';
  import { formatNextReview } from '~/utils/nextReview';
  import { componentLockedText, lockedWordsText, newCardsPausedText } from '~/utils/srsStudyEmpty';

  const srsStore = useSrsStore();
  const { startStudy } = useStudySummary();

  interface DueRow {
    mode: StudySessionMode;
    label: string;
    unit: string;
    summary: DueSummaryDto | null;
  }

  const rows = computed<DueRow[]>(() => {
    const due = srsStore.dueSummary;
    return [
      { mode: 'Words', label: 'Words', unit: 'words', summary: due?.words ?? due },
      { mode: 'Kanji', label: 'Kanji', unit: 'kanji', summary: due?.kanji ?? null },
    ];
  });

  const hasWork = (summary: DueSummaryDto) => summary.reviewsDue + summary.newCardsAvailable > 0;

  function accessibleName(row: DueRow, summary: DueSummaryDto) {
    return `Study ${row.unit} only. Reviews: ${summary.reviewsDue}. New: ${summary.newCardsAvailable}.`;
  }

  const pausedText = computed(() => newCardsPausedText(srsStore.dueSummary));

  const gateDialogVisible = ref(false);
  const componentGateDialogVisible = ref(false);
  const lockedRows = computed(() =>
    [
      { key: 'kanji', text: lockedWordsText(srsStore.dueSummary), name: 'View the kanji of locked words', open: () => (gateDialogVisible.value = true) },
      {
        key: 'components',
        text: componentLockedText(srsStore.dueSummary),
        name: 'View the component words of locked words',
        open: () => (componentGateDialogVisible.value = true),
      },
    ].filter((row) => row.text)
  );

  const gridClass = 'grid grid-cols-[minmax(4rem,1.2fr)_1fr_1fr_1.2fr_2.75rem] items-center gap-1 px-3 md:px-4';
</script>

<template>
  <div class="flex-1 min-w-0 flex flex-col">
    <div :class="gridClass" class="pt-3 pb-1 text-xs text-gray-500 dark:text-gray-400">
      <span class="text-[10px] font-semibold uppercase tracking-wide text-surface-400 dark:text-surface-400">Due now</span>
      <span class="text-center">Reviews</span>
      <span class="text-center">New</span>
      <span class="text-center">Next review</span>
    </div>
    <div class="flex-1 flex flex-col divide-y divide-surface-200 dark:divide-surface-700">
      <div
        v-for="row in rows"
        :key="row.mode"
        class="relative flex-1 min-h-12 py-1 transition-colors has-[button]:hover:bg-surface-50 has-[button]:dark:hover:bg-surface-800"
        :class="gridClass"
      >
        <span class="text-sm font-semibold">{{ row.label }}</span>
        <template v-if="row.summary">
          <span
            class="text-center text-[clamp(0.95rem,5vw,1.5rem)] font-bold tabular-nums"
            :class="row.summary.reviewsDue > 0 ? 'text-blue-600 dark:text-blue-400' : 'text-gray-400 dark:text-gray-400'"
            >{{ row.summary.reviewsDue }}</span
          >
          <span
            class="text-center text-[clamp(0.95rem,5vw,1.5rem)] font-bold tabular-nums"
            :class="row.summary.newCardsAvailable > 0 ? 'text-green-400 dark:text-green-600' : 'text-gray-400 dark:text-gray-400'"
            >{{ row.summary.newCardsAvailable }}</span
          >
          <span class="text-center text-sm font-bold tabular-nums text-gray-600 dark:text-gray-300">{{ formatNextReview(row.summary.nextReviewAt) ?? '-' }}</span>
          <div class="flex justify-center">
            <Tooltip v-if="hasWork(row.summary)" :content="`Study ${row.unit} only`" placement="top">
              <button
                type="button"
                class="flex h-10 w-10 cursor-pointer items-center justify-center rounded-md after:absolute after:inset-0 focus-visible:outline-2 focus-visible:outline-primary-500"
                :aria-label="accessibleName(row, row.summary)"
                @click="startStudy(row.mode)"
              >
                <Icon name="material-symbols:play-arrow-rounded" size="1.75rem" class="text-green-600 dark:text-green-400" />
              </button>
            </Tooltip>
          </div>
        </template>
        <template v-else>
          <span v-for="i in 3" :key="i" class="flex justify-center">
            <Skeleton width="2rem" height="1.5rem" />
          </span>
        </template>
      </div>
    </div>
    <SrsNewCardsPausedNote v-if="pausedText" :text="pausedText" />
    <div
      v-for="row in lockedRows"
      :key="row.key"
      class="flex flex-wrap items-center gap-x-3 gap-y-1 border-t border-surface-200 px-3 py-2 text-xs text-gray-600 dark:border-surface-700 dark:text-gray-300 md:px-4"
    >
      <span class="flex items-center gap-1.5">
        <Icon name="material-symbols:lock-outline" size="1rem" class="shrink-0 text-amber-500 dark:text-amber-400" />
        {{ row.text }}
      </span>
      <Button label="View List" :aria-label="row.name" size="small" text class="!px-2 !py-1" @click="row.open()" />
    </div>
    <SrsKanjiGateDialog v-model:visible="gateDialogVisible" />
    <SrsComponentGateDialog v-model:visible="componentGateDialogVisible" />
  </div>
</template>
