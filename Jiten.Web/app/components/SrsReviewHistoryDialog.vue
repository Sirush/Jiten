<script setup lang="ts">
  import type { ReviewHistoryDto } from '~/types';
  import { useSrsStore } from '~/stores/srsStore';
  import { cardIsLeech } from '~/utils/leech';

  type HistoryCard = NonNullable<ReviewHistoryDto['card']>;

  const props = defineProps<{
    load: () => Promise<ReviewHistoryDto>;
    describeState: (card: HistoryCard) => { label: string; class: string };
    leechHint: string;
    subject?: string;
    pageLink?: string;
  }>();
  const visible = defineModel<boolean>('visible', { default: false });

  const srsStore = useSrsStore();

  const history = ref<ReviewHistoryDto | null>(null);
  const loadState = ref<'loading' | 'loaded' | 'failed'>('loading');
  let requestId = 0;

  const fetchHistory = async () => {
    const id = ++requestId;
    loadState.value = 'loading';
    try {
      const [result] = await Promise.all([props.load(), srsStore.fetchSettings()]);
      if (id !== requestId) return;
      history.value = result;
      loadState.value = 'loaded';
    } catch {
      if (id !== requestId) return;
      loadState.value = 'failed';
    }
  };

  watch(visible, (open) => {
    if (open) void fetchHistory();
  });

  const title = computed(() => (props.subject ? `Review history for ${props.subject}` : 'Review history'));
  const state = computed(() => (history.value?.card ? props.describeState(history.value.card) : { label: '-', class: '' }));
  const isLeech = computed(() => !!history.value?.card && cardIsLeech(history.value.card, srsStore.studySettings.leechThreshold));
</script>

<template>
  <Dialog
    v-model:visible="visible"
    modal
    dismissable-mask
    :draggable="false"
    class="w-[32rem] max-w-[calc(100vw-2rem)]"
    :pt="{ root: { 'aria-label': title } }"
  >
    <template #header>
      <span class="p-dialog-title min-w-0 break-words">
        <template v-if="subject">
          Review history for <span v-bind="japaneseTextAttrs(subject)">{{ subject }}</span>
        </template>
        <template v-else>Review history</template>
      </span>
    </template>

    <div v-if="loadState === 'loading'" class="flex justify-center py-12">
      <i class="pi pi-spin pi-spinner text-2xl text-surface-400" />
    </div>

    <div v-else-if="loadState === 'failed'" class="flex flex-col items-center gap-3 py-6 text-center">
      <p class="m-0 text-sm text-surface-500 dark:text-surface-400">The review history did not load.</p>
      <Button label="Retry" icon="pi pi-refresh" size="small" severity="secondary" @click="fetchHistory" />
    </div>

    <SrsReviewHistoryPanel
      v-else-if="history"
      :history="history"
      :state-label="state.label"
      :state-class="state.class"
      :leech="isLeech"
      :leech-hint="leechHint"
      variant="dialog"
    />

    <NuxtLink v-if="pageLink" :to="pageLink" target="_blank" class="mt-4 inline-flex items-center gap-1 text-sm">
      Open full page
      <i class="pi pi-external-link text-xs" aria-hidden="true" />
    </NuxtLink>
  </Dialog>
</template>
