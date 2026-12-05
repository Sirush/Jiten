<script setup lang="ts">
  import type { ReviewHistoryDto } from '~/types';
  import { useSrsStore } from '~/stores/srsStore';
  import { SRS_TIER_CLASSES, SRS_TIER_LABELS, kanjiSrsTier } from '~/utils/kanjiSrsControl';
  import { cardIsLeech } from '~/utils/leech';

  const props = defineProps<{ character: string }>();
  const visible = defineModel<boolean>('visible', { default: false });

  const srsStore = useSrsStore();
  const kanjiApi = useKanjiSrsApi();

  const history = ref<ReviewHistoryDto | null>(null);
  const loadState = ref<'idle' | 'loading' | 'loaded' | 'failed'>('idle');
  let requestId = 0;

  const load = async () => {
    const id = ++requestId;
    loadState.value = 'loading';
    try {
      const [result] = await Promise.all([kanjiApi.getKanjiReviewHistory(props.character), srsStore.fetchSettings()]);
      if (id !== requestId) return;
      history.value = result;
      loadState.value = 'loaded';
    } catch {
      if (id !== requestId) return;
      loadState.value = 'failed';
    }
  };

  watch(visible, (open) => {
    if (open) void load();
  });

  const tier = computed(() => kanjiSrsTier(history.value?.card));

  const isLeech = computed(() => !!history.value?.card && cardIsLeech(history.value.card, srsStore.studySettings.leechThreshold));
</script>

<template>
  <Dialog v-model:visible="visible" modal header="Review History" :draggable="false" class="w-[32rem] max-w-[calc(100vw-2rem)]">
    <div v-if="loadState === 'loading' || loadState === 'idle'" class="flex justify-center py-12">
      <i class="pi pi-spin pi-spinner text-2xl text-surface-400" />
    </div>

    <div v-else-if="loadState === 'failed'" class="flex flex-col items-center gap-3 py-6 text-center">
      <p class="m-0 text-sm text-surface-500 dark:text-surface-400">The review history did not load.</p>
      <Button label="Retry" icon="pi pi-refresh" size="small" severity="secondary" @click="load" />
    </div>

    <SrsReviewHistoryPanel
      v-else-if="history"
      :history="history"
      :state-label="tier ? SRS_TIER_LABELS[tier] : '-'"
      :state-class="tier ? SRS_TIER_CLASSES[tier] : ''"
      :leech="isLeech"
      leech-hint="This card is a leech and keeps lapsing. Consider suspending it."
      variant="dialog"
    />
  </Dialog>
</template>
