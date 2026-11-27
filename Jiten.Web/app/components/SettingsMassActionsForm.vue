<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import { formatNumber } from '~/utils/formatNumber';
  import { kanjiPageLink } from '~/utils/studyCard';
  import {
    MASS_ACTION_COPY,
    MASS_TARGET_STATE_OPTIONS,
    type MassActionApi,
    type MassActionCardKind,
    type MassActionPreviewCard,
    emptyMassActionForm,
    massActionCanPreview,
    massActionDescription,
    massActionIssue,
    massActionNeedsFilter,
    massActionNote,
    massActionOptions,
    massActionRequest,
    massDateTypeOptions,
    massLapseFilters,
    massStateOptions,
  } from '~/utils/srsMassActions';

  const props = defineProps<{ kind: MassActionCardKind; api: MassActionApi }>();
  const emit = defineEmits<{ changed: [] }>();

  const toast = useToast();
  const { hasKanji: showSwitch } = useSrsCardType();
  const convertToRuby = useConvertToRuby();

  const copy = MASS_ACTION_COPY[props.kind];
  const stateOptions = massStateOptions(props.kind);
  const actionOptions = massActionOptions(props.kind);
  const dateTypeOptions = massDateTypeOptions(props.kind);
  const showLapses = massLapseFilters(props.kind);
  const id = (field: string) => `${props.kind}-mass-${field}`;

  const form = reactive(emptyMassActionForm());

  const previewLoading = ref(false);
  const showPreview = ref(false);
  const previewData = ref<{ totalCount: number; cards: (MassActionPreviewCard | undefined)[] } | null>(null);

  const canPreview = computed(() => massActionCanPreview(form));
  const issue = computed(() => massActionIssue(form));
  const note = computed(() => massActionNote(props.kind, form.action));
  const actionDescription = computed(() => massActionDescription(props.kind, form));
  const showDescription = computed(() => !!actionDescription.value && (canPreview.value || massActionNeedsFilter(form.action)));

  function placeRange(cards: (MassActionPreviewCard | undefined)[], offset: number, data: MassActionPreviewCard[]) {
    for (let i = 0; i < data.length; i++) cards[offset + i] = data[i];
    return cards;
  }

  async function preview() {
    previewLoading.value = true;
    try {
      const result = await props.api.preview(massActionRequest(form, 0, 50));
      previewData.value = { totalCount: result.totalItems, cards: placeRange(new Array(result.totalItems), 0, result.data) };
      showPreview.value = true;
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Preview failed', detail: apiErrorMessage(error, 'Could not load preview.'), life: 5000 });
    } finally {
      previewLoading.value = false;
    }
  }

  async function loadRange(offset: number, limit: number) {
    try {
      const result = await props.api.preview(massActionRequest(form, offset, limit));
      if (!previewData.value) return;
      previewData.value = { totalCount: result.totalItems, cards: placeRange([...previewData.value.cards], offset, result.data) };
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: apiErrorMessage(error, copy.loadError), life: 5000 });
    }
  }

  async function execute() {
    try {
      const result = await props.api.execute(massActionRequest(form));
      showPreview.value = false;
      toast.add({ severity: 'success', summary: 'Bulk edit completed', detail: copy.affected(result.affectedCount), life: 5000 });
      emit('changed');
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Execution failed', detail: apiErrorMessage(error, 'Bulk edit failed.'), life: 5000 });
    }
  }
</script>

<template>
  <SettingsListItem title="Bulk Edit Cards">
    <template v-if="showSwitch" #action>
      <SrsCardTypeSwitch />
    </template>

    <Message severity="warn" :closable="false" class="mb-4">{{ copy.warning }}</Message>

    <div class="flex flex-col gap-4">
      <h3 class="text-sm font-semibold uppercase tracking-wider text-muted-color">Filters</h3>

      <div class="flex flex-col md:flex-row gap-4">
        <div class="flex-1 min-w-0">
          <label :for="id('status')" class="block text-sm font-medium mb-1">Card Status</label>
          <MultiSelect
            v-model="form.states"
            :input-id="id('status')"
            :options="stateOptions"
            option-label="label"
            option-value="value"
            placeholder="All statuses"
            class="w-full"
            scroll-height="40vh"
            :max-selected-labels="3"
          />
        </div>
        <div class="flex-1 min-w-0">
          <label :for="id('date-type')" class="block text-sm font-medium mb-1">Date Filter</label>
          <Select
            v-if="kind === 'kanji'"
            v-model="form.dateType"
            :input-id="id('date-type')"
            placeholder="None"
            :options="dateTypeOptions"
            option-label="label"
            option-value="value"
            class="w-full"
          />
          <SelectButton v-else v-model="form.dateType" :options="dateTypeOptions" option-value="value" option-label="label" aria-label="Date Filter" />
        </div>
      </div>

      <div v-if="form.dateType" class="flex flex-col md:flex-row gap-4">
        <div class="flex-1 min-w-0">
          <label :for="id('from')" class="block text-sm font-medium mb-1">From</label>
          <DatePicker v-model="form.dateFrom" :input-id="id('from')" class="w-full" placeholder="Start date" show-button-bar />
        </div>
        <div class="flex-1 min-w-0">
          <label :for="id('to')" class="block text-sm font-medium mb-1">To</label>
          <DatePicker v-model="form.dateTo" :input-id="id('to')" class="w-full" placeholder="End date" show-button-bar />
        </div>
      </div>

      <div v-if="showLapses" class="flex flex-col md:flex-row gap-4">
        <div class="flex-1 min-w-0">
          <label :for="id('min-lapses')" class="block text-sm font-medium mb-1">Min Lapses</label>
          <InputNumber v-model="form.minLapses" :input-id="id('min-lapses')" :min="0" :use-grouping="false" show-buttons placeholder="Any" class="w-full" />
        </div>
        <div class="flex-1 min-w-0">
          <label :for="id('max-lapses')" class="block text-sm font-medium mb-1">Max Lapses</label>
          <InputNumber v-model="form.maxLapses" :input-id="id('max-lapses')" :min="0" :use-grouping="false" show-buttons placeholder="Any" class="w-full" />
        </div>
      </div>

      <Divider />
      <h3 class="text-sm font-semibold uppercase tracking-wider text-muted-color">Action</h3>

      <div class="flex flex-col md:flex-row gap-4">
        <div class="flex-1 min-w-0">
          <label :for="id('action')" class="block text-sm font-medium mb-1">Action Type</label>
          <Select
            v-model="form.action"
            :input-id="id('action')"
            :options="actionOptions"
            option-label="label"
            option-value="value"
            placeholder="Select an action"
            class="w-full"
          />
        </div>

        <div v-if="form.action === 'change-state'" class="flex-1 min-w-0">
          <label :for="id('target')" class="block text-sm font-medium mb-1">Target State</label>
          <Select
            v-model="form.targetState"
            :input-id="id('target')"
            :options="MASS_TARGET_STATE_OPTIONS"
            option-label="label"
            option-value="value"
            placeholder="Select target state"
            class="w-full"
          />
        </div>

        <div v-if="form.action === 'push-due'" class="flex-1 min-w-0">
          <label :for="id('days')" class="block text-sm font-medium mb-1">Days</label>
          <InputNumber v-model="form.pushDays" :input-id="id('days')" :min="-365" :max="365" show-buttons class="w-full" />
        </div>

        <div v-if="form.action === 'push-due'" class="flex-1 min-w-0">
          <label :for="id('stagger')" class="block text-sm font-medium mb-1">Stagger (cards/batch)</label>
          <InputNumber
            v-model="form.staggerBatchSize"
            :input-id="id('stagger')"
            :min="1"
            :max="10000"
            show-buttons
            placeholder="Optional"
            class="w-full"
          />
          <p class="text-xs text-muted-color mt-1">{{ copy.staggerHint }}</p>
        </div>
      </div>

      <Message v-if="note" :severity="note.severity" :closable="false">{{ note.text }}</Message>
      <Message v-if="issue" severity="info" :closable="false">{{ issue }}</Message>

      <p v-if="showDescription" class="text-sm text-muted-color italic">
        {{ actionDescription }}
      </p>

      <div>
        <Button label="Preview" icon="pi pi-eye" :loading="previewLoading" :disabled="!canPreview" @click="preview" />
      </div>
    </div>

    <MassActionsPreviewDialog
      v-model:visible="showPreview"
      :kind="kind"
      :data="previewData"
      :action-description="actionDescription"
      :push-days="form.action === 'push-due' ? form.pushDays : null"
      :stagger-batch-size="form.action === 'push-due' ? form.staggerBatchSize : null"
      :on-execute="execute"
      @load-range="loadRange"
    >
      <template #identity>
        <Column v-if="kind === 'word'" header="Word" style="min-width: 150px">
          <template #body="{ data: card }">
            <Tooltip v-if="card" :content="card.mainDefinition ?? ''" placement="top">
              <NuxtLink :to="`/vocabulary/${card.wordId}/${card.readingIndex}`" target="_blank" class="text-blue-500 hover:underline">
                <span class="text-base font-bold" lang="ja" v-html="convertToRuby(card.reading)" />
              </NuxtLink>
            </Tooltip>
            <Skeleton v-else width="6rem" height="1.2rem" />
          </template>
        </Column>
        <template v-else>
          <Column header="Kanji" style="width: 80px">
            <template #body="{ data: card }">
              <NuxtLink
                v-if="card"
                :to="kanjiPageLink(card.character)"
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
        </template>
      </template>
      <template #extra>
        <Column v-if="kind === 'word'" header="Rank" style="width: 80px">
          <template #body="{ data: card }">
            <span v-if="card" class="text-sm text-muted-color">{{ card.frequencyRank > 0 ? `#${formatNumber(card.frequencyRank)}` : '—' }}</span>
            <Skeleton v-else width="3rem" height="1.2rem" />
          </template>
        </Column>
        <Column v-else header="Lapses" style="width: 80px">
          <template #body="{ data: card }">
            <span v-if="card" class="text-sm text-muted-color tabular-nums">{{ card.lapses }}</span>
            <Skeleton v-else width="2rem" height="1.2rem" />
          </template>
        </Column>
      </template>
    </MassActionsPreviewDialog>
  </SettingsListItem>
</template>
