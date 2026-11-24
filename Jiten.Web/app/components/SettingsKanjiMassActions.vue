<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import type { KanjiCardListItemDto } from '~/types';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { formatNumber } from '~/utils/formatNumber';
  import {
    KANJI_MASS_ACTION_OPTIONS,
    KANJI_MASS_DATE_TYPE_OPTIONS,
    KANJI_MASS_STATE_OPTIONS,
    KANJI_MASS_TARGET_STATE_OPTIONS,
    emptyKanjiMassActionForm,
    kanjiMassActionCanPreview,
    kanjiMassActionDescription,
    kanjiMassActionIssue,
    kanjiMassActionNeedsFilter,
    kanjiMassActionRequest,
    pluralise,
  } from '~/utils/srsKanjiCards';

  const toast = useToast();
  const kanjiApi = useKanjiSrsApi();
  const { showSwitch } = useSrsCardType();

  const form = reactive(emptyKanjiMassActionForm());

  const previewLoading = ref(false);
  const showPreview = ref(false);
  const previewData = ref<{ totalCount: number; cards: (KanjiCardListItemDto | undefined)[] } | null>(null);

  const canPreview = computed(() => kanjiMassActionCanPreview(form));
  const issue = computed(() => kanjiMassActionIssue(form));
  const actionDescription = computed(() => kanjiMassActionDescription(form));
  const showDescription = computed(() => !!actionDescription.value && (canPreview.value || kanjiMassActionNeedsFilter(form.action)));

  async function preview() {
    previewLoading.value = true;
    try {
      const result = await kanjiApi.previewKanjiMassAction(kanjiMassActionRequest(form, 0, 50));
      const cards = new Array<KanjiCardListItemDto | undefined>(result.totalItems);
      for (let i = 0; i < result.data.length; i++) cards[i] = result.data[i];
      previewData.value = { totalCount: result.totalItems, cards };
      showPreview.value = true;
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Preview failed', detail: apiErrorMessage(error, 'Could not load preview.'), life: 5000 });
    } finally {
      previewLoading.value = false;
    }
  }

  async function loadRange(offset: number, limit: number) {
    try {
      const result = await kanjiApi.previewKanjiMassAction(kanjiMassActionRequest(form, offset, limit));
      if (!previewData.value) return;
      const cards = [...previewData.value.cards];
      for (let i = 0; i < result.data.length; i++) cards[offset + i] = result.data[i];
      previewData.value = { totalCount: result.totalItems, cards };
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Error', detail: apiErrorMessage(error, 'Could not load kanji.'), life: 5000 });
    }
  }

  async function execute() {
    try {
      const result = await kanjiApi.executeKanjiMassAction(kanjiMassActionRequest(form));
      showPreview.value = false;
      toast.add({
        severity: 'success',
        summary: 'Bulk edit completed',
        detail: `${formatNumber(result.affectedCount)} kanji ${pluralise(result.affectedCount, 'card')} affected.`,
        life: 5000,
      });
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

    <Message severity="warn" :closable="false" class="mb-4">Bulk edits to kanji cards are permanent and cannot be undone.</Message>

    <div class="flex flex-col gap-4">
      <h3 class="text-sm font-semibold uppercase tracking-wider text-muted-color">Filters</h3>

      <div class="flex flex-col md:flex-row gap-4">
        <div class="flex-1 min-w-0">
          <label for="kanji-mass-status" class="block text-sm font-medium mb-1">Card Status</label>
          <MultiSelect
            v-model="form.states"
            input-id="kanji-mass-status"
            :options="KANJI_MASS_STATE_OPTIONS"
            option-label="label"
            option-value="value"
            placeholder="All statuses"
            class="w-full"
            scroll-height="40vh"
            :max-selected-labels="3"
          />
        </div>
        <div class="flex-1 min-w-0">
          <label for="kanji-mass-date-type" class="block text-sm font-medium mb-1">Date Filter</label>
          <Select
            v-model="form.dateType"
            input-id="kanji-mass-date-type"
            placeholder="None"
            :options="KANJI_MASS_DATE_TYPE_OPTIONS"
            option-label="label"
            option-value="value"
            class="w-full"
          />
        </div>
      </div>

      <div v-if="form.dateType" class="flex flex-col md:flex-row gap-4">
        <div class="flex-1 min-w-0">
          <label class="block text-sm font-medium mb-1">From</label>
          <DatePicker v-model="form.dateFrom" class="w-full" placeholder="Start date" show-button-bar />
        </div>
        <div class="flex-1 min-w-0">
          <label class="block text-sm font-medium mb-1">To</label>
          <DatePicker v-model="form.dateTo" class="w-full" placeholder="End date" show-button-bar />
        </div>
      </div>

      <div class="flex flex-col md:flex-row gap-4">
        <div class="flex-1 min-w-0">
          <label class="block text-sm font-medium mb-1">Min Lapses</label>
          <InputNumber v-model="form.minLapses" :min="0" :use-grouping="false" show-buttons placeholder="Any" class="w-full" />
        </div>
        <div class="flex-1 min-w-0">
          <label class="block text-sm font-medium mb-1">Max Lapses</label>
          <InputNumber v-model="form.maxLapses" :min="0" :use-grouping="false" show-buttons placeholder="Any" class="w-full" />
        </div>
      </div>

      <Divider />
      <h3 class="text-sm font-semibold uppercase tracking-wider text-muted-color">Action</h3>

      <div class="flex flex-col md:flex-row gap-4">
        <div class="flex-1 min-w-0">
          <label for="kanji-mass-action" class="block text-sm font-medium mb-1">Action Type</label>
          <Select
            v-model="form.action"
            input-id="kanji-mass-action"
            :options="KANJI_MASS_ACTION_OPTIONS"
            option-label="label"
            option-value="value"
            placeholder="Select an action"
            class="w-full"
          />
        </div>

        <div v-if="form.action === 'change-state'" class="flex-1 min-w-0">
          <label class="block text-sm font-medium mb-1">Target State</label>
          <Select
            v-model="form.targetState"
            :options="KANJI_MASS_TARGET_STATE_OPTIONS"
            option-label="label"
            option-value="value"
            placeholder="Select target state"
            class="w-full"
          />
        </div>

        <div v-if="form.action === 'push-due'" class="flex-1 min-w-0">
          <label class="block text-sm font-medium mb-1">Days</label>
          <InputNumber v-model="form.pushDays" :min="-365" :max="365" show-buttons class="w-full" />
        </div>

        <div v-if="form.action === 'push-due'" class="flex-1 min-w-0">
          <label class="block text-sm font-medium mb-1">Stagger (cards/batch)</label>
          <InputNumber v-model="form.staggerBatchSize" :min="1" :max="10000" show-buttons placeholder="Optional" class="w-full" />
          <p class="text-xs text-muted-color mt-1">Every N cards will get an extra day added to their due date, so reviews don't all land on the same day.</p>
        </div>
      </div>

      <Message v-if="issue" severity="info" :closable="false">{{ issue }}</Message>

      <p v-if="showDescription" class="text-sm text-muted-color italic">
        {{ actionDescription }}
      </p>

      <div>
        <Button label="Preview" icon="pi pi-eye" :loading="previewLoading" :disabled="!canPreview" @click="preview" />
      </div>
    </div>

    <SettingsKanjiMassActionsPreviewDialog
      v-model:visible="showPreview"
      :data="previewData"
      :action-description="actionDescription"
      :push-days="form.action === 'push-due' ? form.pushDays : null"
      :stagger-batch-size="form.action === 'push-due' ? form.staggerBatchSize : null"
      :on-execute="execute"
      @load-range="loadRange"
    />
  </SettingsListItem>
</template>
