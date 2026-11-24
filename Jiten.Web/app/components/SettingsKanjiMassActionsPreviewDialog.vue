<script setup lang="ts">
  import { useConfirm } from 'primevue/useconfirm';
  import type { KanjiCardListItemDto } from '~/types';
  import { formatDateShort } from '~/utils/dateFormat';
  import { formatNumber } from '~/utils/formatNumber';
  import { pluralise, pushedDueDate } from '~/utils/srsKanjiCards';

  const props = defineProps<{
    visible: boolean;
    data: { totalCount: number; cards: (KanjiCardListItemDto | undefined)[] } | null;
    actionDescription: string;
    pushDays?: number | null;
    staggerBatchSize?: number | null;
    onExecute: () => Promise<void>;
  }>();

  const emit = defineEmits<{
    'update:visible': [value: boolean];
    'load-range': [offset: number, limit: number];
  }>();

  const confirm = useConfirm();
  const executing = ref(false);
  const loadedRanges = ref(new Set<number>());
  const CHUNK_SIZE = 50;

  const isPushDue = computed(() => props.pushDays != null && props.pushDays !== 0);
  const totalCount = computed(() => props.data?.totalCount ?? 0);

  const allCards = computed(() => {
    if (!props.data) return [];
    const rows = new Array<KanjiCardListItemDto | undefined>(props.data.totalCount);
    for (let i = 0; i < props.data.cards.length; i++) rows[i] = props.data.cards[i];
    return rows;
  });

  function newDue(card: KanjiCardListItemDto, index: number): string {
    return formatDateShort(pushedDueDate(card.due, props.pushDays!, props.staggerBatchSize, index));
  }

  function onLazyLoad(event: { first: number; last: number }) {
    const startChunk = Math.floor(event.first / CHUNK_SIZE);
    const endChunk = Math.floor((event.last - 1) / CHUNK_SIZE);

    for (let chunk = startChunk; chunk <= endChunk; chunk++) {
      if (!loadedRanges.value.has(chunk)) {
        loadedRanges.value.add(chunk);
        emit('load-range', chunk * CHUNK_SIZE, CHUNK_SIZE);
      }
    }
  }

  function confirmExecute() {
    confirm.require({
      message: `${formatNumber(totalCount.value)} kanji ${pluralise(totalCount.value, 'card')} will be changed. This cannot be undone.`,
      header: 'Confirm Mass Action',
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Apply',
      rejectLabel: 'Cancel',
      acceptClass: 'p-button-danger',
      rejectClass: 'p-button-secondary',
      accept: async () => {
        executing.value = true;
        try {
          await props.onExecute();
        } finally {
          executing.value = false;
        }
      },
    });
  }

  watch(
    () => props.visible,
    (visible) => {
      if (visible) loadedRanges.value = new Set([0]);
    }
  );
</script>

<template>
  <Dialog
    :visible="visible"
    modal
    :header="`Preview: ${formatNumber(totalCount)} kanji`"
    :style="{ width: '900px', maxWidth: '95vw' }"
    :closable="true"
    @update:visible="emit('update:visible', $event)"
  >
    <p class="text-sm text-muted-color mb-3 italic">{{ actionDescription }}</p>

    <DataTable
      :value="allCards"
      scrollable
      scroll-height="60vh"
      :virtual-scroller-options="{ lazy: true, onLazyLoad, itemSize: 46, showLoader: true }"
      striped-rows
      class="p-datatable-sm"
    >
      <Column header="#" style="width: 55px">
        <template #body="{ index }">
          <span class="text-sm text-muted-color">{{ formatNumber(index + 1) }}</span>
        </template>
      </Column>
      <Column header="Kanji" style="width: 80px">
        <template #body="{ data: card }">
          <NuxtLink
            v-if="card"
            :to="`/kanji/${card.character}`"
            target="_blank"
            class="text-blue-500 hover:underline text-xl font-bold"
            v-bind="japaneseTextAttrs(card.character)"
          >
            {{ card.character }}
          </NuxtLink>
          <Skeleton v-else width="2rem" height="1.2rem" />
        </template>
      </Column>
      <Column header="Meaning" style="min-width: 140px">
        <template #body="{ data: card }">
          <span v-if="card" class="text-sm">{{ card.meaning || '-' }}</span>
          <Skeleton v-else width="6rem" height="1.2rem" />
        </template>
      </Column>
      <Column header="State" style="width: 110px">
        <template #body="{ data: card }">
          <Tag v-if="card" :severity="getFsrsStateSeverity(card.state)" :value="getFsrsStateName(card.state)" />
          <Skeleton v-else width="4rem" height="1.2rem" />
        </template>
      </Column>
      <Column header="Due" style="width: 150px">
        <template #body="{ data: card }">
          <span v-if="card" class="text-sm whitespace-nowrap">{{ formatDateShort(card.due) }}</span>
          <Skeleton v-else width="5rem" height="1.2rem" />
        </template>
      </Column>
      <Column v-if="isPushDue" header="New Due" style="width: 150px">
        <template #body="{ data: card, index }">
          <span v-if="card" class="text-sm font-semibold text-primary-500 whitespace-nowrap">{{ newDue(card, index) }}</span>
          <Skeleton v-else width="5rem" height="1.2rem" />
        </template>
      </Column>
      <Column header="Created" style="width: 150px">
        <template #body="{ data: card }">
          <span v-if="card" class="text-sm whitespace-nowrap">{{ formatDateShort(card.createdAt) }}</span>
          <Skeleton v-else width="5rem" height="1.2rem" />
        </template>
      </Column>
      <Column header="Lapses" style="width: 80px">
        <template #body="{ data: card }">
          <span v-if="card" class="text-sm text-muted-color tabular-nums">{{ card.lapses }}</span>
          <Skeleton v-else width="2rem" height="1.2rem" />
        </template>
      </Column>
    </DataTable>

    <template #footer>
      <div class="flex justify-end gap-2">
        <Button label="Cancel" severity="secondary" @click="emit('update:visible', false)" />
        <Button
          :label="`Apply to ${formatNumber(totalCount)} kanji`"
          severity="danger"
          icon="pi pi-check"
          :loading="executing"
          :disabled="!totalCount"
          @click="confirmExecute"
        />
      </div>
    </template>
  </Dialog>
</template>
