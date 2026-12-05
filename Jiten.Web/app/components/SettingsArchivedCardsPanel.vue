<script setup lang="ts" generic="T extends ArchivedCardRow">
  import { useConfirm } from 'primevue/useconfirm';
  import { useToast } from 'primevue/usetoast';
  import type { Ref } from 'vue';
  import { formatDateShort } from '~/utils/dateFormat';
  import { formatNumber } from '~/utils/formatNumber';
  import { pluralise } from '~/utils/pluralise';
  import { archiveMeta, type ArchiveNoun, type ArchiveTarget, type ArchivedCardRow, type ArchivedCardsAdapter } from '~/utils/srsCardArchive';

  const props = withDefaults(
    defineProps<{
      adapter: ArchivedCardsAdapter<T>;
      noun: ArchiveNoun;
      description: string;
      emptyText: string;
      archivedCount?: number;
      countLoading?: boolean;
      /** The list can be narrowed, so "everything" means every matching entry. */
      filtered?: boolean;
    }>(),
    { archivedCount: 0, countLoading: false, filtered: false }
  );

  const emit = defineEmits<{ changed: []; loaded: [totalItems: number] }>();

  defineSlots<{
    filters?: (props: { reload: () => void }) => unknown;
    row: (props: { row: T }) => unknown;
    meta?: (props: { row: T }) => unknown;
  }>();

  const PAGE_SIZE = 50;
  const PAGE_SIZE_OPTIONS = [50, 100, 200];

  const toast = useToast();
  const confirm = useConfirm();

  const loading = ref(false);
  const busy = ref(false);
  const showDialog = ref(false);
  const rows = ref<T[]>([]) as Ref<T[]>;
  const totalItems = ref(0);
  const offset = ref(0);
  const pageSize = ref(PAGE_SIZE);
  /** Selection lives on the loaded page, so acting on everything the filter matches is a separate mode the user can see. */
  const selectAllMatching = ref(false);

  const selection = usePageSelection(rows, (row) => props.adapter.keyOf(row));
  const selected = selection.selectedOnPage;
  const pageFullySelected = selection.allOnPage;
  const hasMorePages = computed(() => totalItems.value > rows.value.length);
  const actionCount = computed(() => (selectAllMatching.value ? totalItems.value : selected.value.length));
  const nounFor = (count: number) => pluralise(count, props.noun.one, props.noun.many);

  watch(pageFullySelected, (full) => {
    if (!full) selectAllMatching.value = false;
  });

  function selectEverything() {
    selection.select(rows.value);
    selectAllMatching.value = true;
  }

  function metaText(row: T): string {
    return archiveMeta(props.adapter.reasonText(row), formatDateShort(row.archivedAt), row.reviewCount, formatNumber);
  }

  /** Only paging keeps an "everything matching" selection: any other reload either changed the matching set or already acted on it. */
  async function load(newOffset = 0, keepSelectAll = false) {
    const wasSelectAll = keepSelectAll && selectAllMatching.value;
    loading.value = true;
    try {
      const result = await props.adapter.load({ offset: newOffset, limit: pageSize.value });
      if (newOffset > 0 && result.data.length === 0 && result.totalItems > 0) {
        await load(0);
        return;
      }

      rows.value = result.data;
      totalItems.value = result.totalItems;
      offset.value = newOffset;
      selection.clear();
      if (wasSelectAll) selection.select(rows.value);
      selectAllMatching.value = wasSelectAll;
      showDialog.value = true;
      emit('loaded', result.totalItems);
    } catch (e) {
      toast.add({ severity: 'error', summary: 'Could not load', detail: apiErrorMessage(e, `Could not load removed ${props.noun.many}.`), life: 5000 });
    } finally {
      loading.value = false;
    }
  }

  function onPage(event: { first: number; rows: number }) {
    pageSize.value = event.rows;
    load(event.first, true);
  }

  function targetOf(row: T | undefined): ArchiveTarget<T> {
    if (row) return { rows: [row] };
    return selectAllMatching.value ? { everything: true } : { rows: selected.value };
  }

  async function restore(row?: T) {
    busy.value = true;
    try {
      const result = await props.adapter.restore(targetOf(row));
      const failures = result.results.filter((r) => r.error);

      if (result.restored === 0) {
        toast.add({
          severity: 'warn',
          summary: 'Nothing restored',
          detail: failures[0]?.error ?? (row ? `This ${props.noun.one} could not be restored.` : `These ${props.noun.many} could not be restored.`),
          life: 5000,
        });
        return;
      }

      const notes: string[] = [];
      if (failures.length > 0) notes.push(`${formatNumber(failures.length)} could not be restored.`);
      if (result.remaining > 0) notes.push(`${formatNumber(result.remaining)} still to go. Run it again to continue.`);

      toast.add({
        severity: 'success',
        summary: `${pluralise(result.restored, props.noun.titleOne, props.noun.titleMany)} restored`,
        detail: row
          ? props.adapter.labelOf(row)
          : `Restored ${formatNumber(result.restored)} ${nounFor(result.restored)} with their review history. ${notes.join(' ')}`.trim(),
        life: row ? 2500 : 6000,
      });

      await load(result.remaining > 0 ? 0 : offset.value);
      emit('changed');
    } catch (e) {
      toast.add({ severity: 'error', summary: 'Restore failed', detail: apiErrorMessage(e, `Could not restore these ${props.noun.many}.`), life: 5000 });
    } finally {
      busy.value = false;
    }
  }

  function confirmForget(row?: T) {
    const count = actionCount.value;
    const reviews = row ? `Its ${formatNumber(row.reviewCount)} kept ${pluralise(row.reviewCount, 'review')} will be` : 'The kept review history will be';
    const subject = row ? `the ${props.noun.one}` : `these ${props.noun.many}`;

    confirm.require({
      header: row ? `Forget ${props.adapter.labelOf(row)}` : `Forget ${formatNumber(count)} ${pluralise(count, 'entry', 'entries')}`,
      message: `This is permanent. ${reviews} deleted, ${subject} can no longer be restored, and your heatmap, streaks and retention will be rebuilt without those reviews.`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Forget for good',
      rejectLabel: 'Cancel',
      acceptProps: { severity: 'danger' },
      accept: () => forget(row),
    });
  }

  async function forget(row?: T) {
    busy.value = true;
    try {
      const result = await props.adapter.forget(targetOf(row));
      toast.add({
        severity: 'success',
        summary: row ? 'Entry forgotten' : 'Entries forgotten',
        detail: row ? props.adapter.labelOf(row) : `Removed ${formatNumber(result.removed)} ${pluralise(result.removed, 'entry', 'entries')} from the list.`,
        life: row ? 2500 : 5000,
      });
      await load(offset.value);
      emit('changed');
    } catch (e) {
      toast.add({ severity: 'error', summary: 'Failed', detail: apiErrorMessage(e, 'Could not remove these entries.'), life: 5000 });
    } finally {
      busy.value = false;
    }
  }
</script>

<template>
  <SettingsListItem title="Recently Removed" :description="description">
    <template #action>
      <SrsCardTypeSwitch />
      <Skeleton v-if="countLoading" width="7rem" height="1.2rem" />
      <span v-else-if="archivedCount === 0" class="text-sm text-muted-color italic">Nothing has been removed.</span>
      <span v-else class="text-sm text-muted-color">
        <strong>{{ formatNumber(archivedCount) }}</strong>
        {{ nounFor(archivedCount) }} kept
      </span>
      <Button
        :label="`Show Removed ${noun.titleMany}`"
        icon="pi pi-history"
        severity="secondary"
        outlined
        size="small"
        :loading="loading"
        :disabled="!countLoading && archivedCount === 0"
        @click="load(0)"
      />

      <Dialog
        v-model:visible="showDialog"
        modal
        :header="`Recently removed: ${formatNumber(totalItems)} ${nounFor(totalItems)}`"
        :style="{ width: '800px', maxWidth: '95vw' }"
      >
        <p class="text-sm text-muted-color mb-3">
          Every {{ noun.one }} here kept the review history it had when it left your collection, and restoring one brings its schedule and reviews back with it.
          Newest first.
          <strong>Forgetting</strong>
          an entry deletes those reviews and cannot be undone.
        </p>

        <slot name="filters" :reload="() => load(0)" />

        <div v-if="rows.length === 0" class="text-sm text-muted-color italic py-4 text-center">{{ emptyText }}</div>

        <template v-else>
          <div
            v-if="selectAllMatching"
            class="mb-2 rounded border border-amber-300 dark:border-amber-700/70 bg-amber-50 dark:bg-amber-900/20 px-3 py-2 text-xs text-amber-800 dark:text-amber-200"
          >
            <strong>All {{ formatNumber(totalItems) }} {{ filtered ? 'matching ' : '' }}entries are selected,</strong>
            including the ones on other pages. Restore and Forget will act on every one of them.
          </div>

          <div class="flex items-center justify-between gap-3 border-b border-surface-200 dark:border-surface-700 pb-2 mb-1">
            <label class="flex items-center gap-2 cursor-pointer select-none">
              <Checkbox
                :model-value="pageFullySelected"
                binary
                :indeterminate="!pageFullySelected && selected.length > 0"
                @update:model-value="selection.togglePage()"
              />
              <span class="text-sm">Select all</span>
            </label>
            <div class="flex items-center gap-3 text-xs">
              <button
                v-if="hasMorePages && !selectAllMatching"
                class="text-primary-600 dark:text-primary-400 hover:underline cursor-pointer"
                @click="selectEverything"
              >
                Select all {{ formatNumber(totalItems) }}
              </button>
              <button v-if="selectAllMatching" class="text-primary-600 dark:text-primary-400 hover:underline cursor-pointer" @click="selectAllMatching = false">
                Select only this page
              </button>
              <span class="text-muted-color">{{ actionCount > 0 ? `${formatNumber(actionCount)} selected` : 'Nothing selected' }}</span>
            </div>
          </div>

          <div class="max-h-[55vh] overflow-y-auto divide-y divide-surface-200 dark:divide-surface-700">
            <div
              v-for="row in rows"
              :key="adapter.keyOf(row)"
              class="flex items-start gap-3 px-1 py-2.5 cursor-pointer row-hover"
              @click="selection.toggle(row)"
            >
              <Checkbox
                :model-value="selection.isSelected(row)"
                binary
                class="mt-1 shrink-0"
                :aria-label="`Select ${adapter.labelOf(row)}`"
                @click.stop
                @update:model-value="selection.toggle(row)"
              />

              <div class="min-w-0 flex-1">
                <div class="flex flex-wrap items-baseline gap-x-2 gap-y-1">
                  <slot name="row" :row="row" />
                </div>

                <div class="mt-0.5 flex flex-wrap items-center gap-x-2 text-xs text-muted-color">
                  <span>{{ metaText(row) }}</span>
                  <span v-if="row.historyTruncated" class="text-orange-500">· History truncated</span>
                  <slot name="meta" :row="row" />
                </div>
              </div>

              <div class="flex shrink-0 gap-0.5" @click.stop>
                <Tooltip :content="`Restore this ${noun.one}`" placement="top">
                  <Button
                    icon="pi pi-replay"
                    :aria-label="`Restore this ${noun.one}`"
                    severity="success"
                    text
                    rounded
                    size="small"
                    :disabled="busy"
                    @click="restore(row)"
                  />
                </Tooltip>
                <Tooltip content="Forget for good" placement="top">
                  <Button
                    icon="pi pi-trash"
                    aria-label="Forget for good"
                    severity="danger"
                    text
                    rounded
                    size="small"
                    :disabled="busy"
                    @click="confirmForget(row)"
                  />
                </Tooltip>
              </div>
            </div>
          </div>

          <Paginator
            v-if="totalItems > pageSize"
            :first="offset"
            :rows="pageSize"
            :total-records="totalItems"
            :rows-per-page-options="PAGE_SIZE_OPTIONS"
            class="mt-2"
            @page="onPage"
          />
        </template>

        <template #footer>
          <div class="flex flex-wrap justify-end gap-2">
            <Button label="Close" severity="secondary" @click="showDialog = false" />
            <Button
              v-if="rows.length > 0"
              :label="actionCount === 0 ? 'Forget for good' : `Forget ${formatNumber(actionCount)} for good`"
              icon="pi pi-trash"
              severity="danger"
              outlined
              :disabled="actionCount === 0 || busy"
              @click="confirmForget()"
            />
            <Button
              v-if="rows.length > 0"
              :label="actionCount === 0 ? 'Restore' : `Restore ${formatNumber(actionCount)}`"
              icon="pi pi-replay"
              :disabled="actionCount === 0 || busy"
              :loading="busy"
              @click="restore()"
            />
          </div>
        </template>
      </Dialog>
    </template>
  </SettingsListItem>
</template>
