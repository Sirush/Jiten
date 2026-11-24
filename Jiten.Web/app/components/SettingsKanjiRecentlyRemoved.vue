<script setup lang="ts">
  import { useConfirm } from 'primevue/useconfirm';
  import { useToast } from 'primevue/usetoast';
  import type { ArchivedKanjiCardDto } from '~/types';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { formatDateShort } from '~/utils/dateFormat';
  import { formatNumber } from '~/utils/formatNumber';
  import { kanjiArchiveMeta, pluralise } from '~/utils/srsKanjiCards';

  const PAGE_SIZE = 50;
  const PAGE_SIZE_OPTIONS = [50, 100, 200];

  const toast = useToast();
  const confirm = useConfirm();
  const kanjiApi = useKanjiSrsApi();

  const countLoading = ref(true);
  const archivedCount = ref(0);
  const loading = ref(false);
  const busy = ref(false);
  const showDialog = ref(false);
  const rows = ref<ArchivedKanjiCardDto[]>([]);
  const selectedKeys = ref(new Set<string>());
  const totalItems = ref(0);
  const offset = ref(0);
  const pageSize = ref(PAGE_SIZE);
  const selectAllMatching = ref(false);

  const selected = computed(() => rows.value.filter((r) => selectedKeys.value.has(r.character)));
  const pageFullySelected = computed(() => rows.value.length > 0 && selected.value.length === rows.value.length);
  const hasMorePages = computed(() => totalItems.value > rows.value.length);
  const actionCount = computed(() => (selectAllMatching.value ? totalItems.value : selected.value.length));

  watch(pageFullySelected, (full) => {
    if (!full) selectAllMatching.value = false;
  });

  function toggle(character: string) {
    const next = new Set(selectedKeys.value);
    if (!next.delete(character)) next.add(character);
    selectedKeys.value = next;
  }

  function togglePage() {
    selectedKeys.value = pageFullySelected.value ? new Set() : new Set(rows.value.map((r) => r.character));
  }

  function selectEverything() {
    selectedKeys.value = new Set(rows.value.map((r) => r.character));
    selectAllMatching.value = true;
  }

  function selectPageOnly() {
    selectAllMatching.value = false;
  }

  function metaText(row: ArchivedKanjiCardDto): string {
    return kanjiArchiveMeta(row, formatDateShort(row.archivedAt), formatNumber);
  }

  async function loadCount() {
    countLoading.value = true;
    try {
      const result = await kanjiApi.getArchivedKanji({ limit: 1 });
      archivedCount.value = result.totalItems;
    } catch {
      archivedCount.value = 0;
    } finally {
      countLoading.value = false;
    }
  }

  onMounted(loadCount);

  async function load(newOffset = 0, keepSelectAll = false) {
    const wasSelectAll = keepSelectAll && selectAllMatching.value;
    loading.value = true;
    try {
      const result = await kanjiApi.getArchivedKanji({ offset: newOffset, limit: pageSize.value });
      if (newOffset > 0 && result.data.length === 0 && result.totalItems > 0) {
        await load(0);
        return;
      }

      rows.value = result.data;
      totalItems.value = result.totalItems;
      archivedCount.value = result.totalItems;
      offset.value = newOffset;
      selectedKeys.value = wasSelectAll ? new Set(rows.value.map((r) => r.character)) : new Set();
      selectAllMatching.value = wasSelectAll;
      showDialog.value = true;
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Could not load', detail: apiErrorMessage(error, 'Could not load removed kanji.'), life: 5000 });
    } finally {
      loading.value = false;
    }
  }

  function onPage(event: { first: number; rows: number }) {
    pageSize.value = event.rows;
    load(event.first, true);
  }

  async function restore(row?: ArchivedKanjiCardDto) {
    busy.value = true;
    try {
      const result = await kanjiApi.restoreArchivedKanji(
        row ? { characters: [row.character] } : selectAllMatching.value ? { all: true } : { characters: selected.value.map((r) => r.character) }
      );

      const restored = result.restored;
      const failures = result.results.filter((r) => r.error);

      if (restored === 0) {
        toast.add({
          severity: 'warn',
          summary: 'Nothing restored',
          detail: failures[0]?.error ?? (row ? 'This kanji could not be restored.' : 'These kanji could not be restored.'),
          life: 5000,
        });
        return;
      }

      const notes: string[] = [];
      if (failures.length > 0) notes.push(`${formatNumber(failures.length)} could not be restored.`);
      if (result.remaining > 0) notes.push(`${formatNumber(result.remaining)} still to go. Run it again to continue.`);

      toast.add({
        severity: 'success',
        summary: 'Kanji restored',
        detail: row ? row.character : `Restored ${formatNumber(restored)} kanji with their review history. ${notes.join(' ')}`.trim(),
        life: row ? 2500 : 6000,
      });

      await load(result.remaining > 0 ? 0 : offset.value);
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Restore failed', detail: apiErrorMessage(error, 'Could not restore these kanji.'), life: 5000 });
    } finally {
      busy.value = false;
    }
  }

  function confirmForget(row?: ArchivedKanjiCardDto) {
    const count = actionCount.value;
    const reviews = row ? `Its ${formatNumber(row.reviewCount)} kept ${pluralise(row.reviewCount, 'review')} will be` : 'The kept review history will be';
    const subject = row ? 'the kanji' : 'these kanji';

    confirm.require({
      header: row ? `Forget ${row.character}` : `Forget ${formatNumber(count)} ${pluralise(count, 'entry', 'entries')}`,
      message: `This is permanent. ${reviews} deleted, ${subject} can no longer be restored, and your heatmap, streaks and retention will be rebuilt without those reviews.`,
      icon: 'pi pi-exclamation-triangle',
      acceptLabel: 'Forget for good',
      rejectLabel: 'Cancel',
      acceptProps: { severity: 'danger' },
      accept: () => forget(row),
    });
  }

  async function forget(row?: ArchivedKanjiCardDto) {
    busy.value = true;
    try {
      const result = await kanjiApi.forgetArchivedKanji(
        row ? { characters: [row.character] } : selectAllMatching.value ? {} : { characters: selected.value.map((r) => r.character) }
      );
      toast.add({
        severity: 'success',
        summary: row ? 'Entry forgotten' : 'Entries forgotten',
        detail: row ? row.character : `Removed ${formatNumber(result.removed)} ${pluralise(result.removed, 'entry', 'entries')} from the list.`,
        life: row ? 2500 : 5000,
      });
      await load(offset.value);
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Failed', detail: apiErrorMessage(error, 'Could not remove these entries.'), life: 5000 });
    } finally {
      busy.value = false;
    }
  }
</script>

<template>
  <SettingsListItem
    title="Recently Removed"
    description="Kanji that left your collection keep their review history here. Restoring one brings its schedule and every review back."
  >
    <template #action>
      <SrsCardTypeSwitch />
      <Skeleton v-if="countLoading" width="7rem" height="1.2rem" />
      <span v-else-if="archivedCount === 0" class="text-sm text-muted-color italic">Nothing has been removed.</span>
      <span v-else class="text-sm text-muted-color">
        <strong>{{ formatNumber(archivedCount) }}</strong>
        kanji kept
      </span>
      <Button
        label="Show Removed Kanji"
        icon="pi pi-history"
        severity="secondary"
        outlined
        size="small"
        :loading="loading"
        :disabled="!countLoading && archivedCount === 0"
        @click="load(0)"
      />

      <Dialog v-model:visible="showDialog" modal :header="`Recently removed: ${formatNumber(totalItems)} kanji`" :style="{ width: '800px', maxWidth: '95vw' }">
        <p class="text-sm text-muted-color mb-3">
          Every kanji here kept the review history it had when it left your collection, and restoring one brings its schedule and reviews back with it. Newest
          first.
          <strong>Forgetting</strong>
          an entry deletes those reviews and cannot be undone.
        </p>

        <div v-if="rows.length === 0" class="text-sm text-muted-color italic py-4 text-center">Nothing has been removed.</div>

        <template v-else>
          <div
            v-if="selectAllMatching"
            class="mb-2 rounded border border-amber-300 dark:border-amber-700/70 bg-amber-50 dark:bg-amber-900/20 px-3 py-2 text-xs text-amber-800 dark:text-amber-200"
          >
            <strong>All {{ formatNumber(totalItems) }} entries are selected,</strong>
            including the ones on other pages. Restore and Forget will act on every one of them.
          </div>

          <div class="flex items-center justify-between gap-3 border-b border-surface-200 dark:border-surface-700 pb-2 mb-1">
            <label class="flex items-center gap-2 cursor-pointer select-none">
              <Checkbox :model-value="pageFullySelected" binary :indeterminate="!pageFullySelected && selected.length > 0" @update:model-value="togglePage" />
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
              <button v-if="selectAllMatching" class="text-primary-600 dark:text-primary-400 hover:underline cursor-pointer" @click="selectPageOnly">
                Select only this page
              </button>
              <span class="text-muted-color">{{ actionCount > 0 ? `${formatNumber(actionCount)} selected` : 'Nothing selected' }}</span>
            </div>
          </div>

          <div class="max-h-[55vh] overflow-y-auto divide-y divide-surface-200 dark:divide-surface-700">
            <div v-for="row in rows" :key="row.character" class="flex items-start gap-3 px-1 py-2.5 cursor-pointer row-hover" @click="toggle(row.character)">
              <Checkbox
                :model-value="selectedKeys.has(row.character)"
                binary
                class="mt-1 shrink-0"
                :aria-label="`Select ${row.character}`"
                @click.stop
                @update:model-value="toggle(row.character)"
              />

              <div class="min-w-0 flex-1">
                <div class="flex flex-wrap items-baseline gap-x-2 gap-y-1">
                  <NuxtLink
                    :to="`/kanji/${row.character}`"
                    target="_blank"
                    class="text-2xl leading-none text-blue-500 hover:underline"
                    v-bind="japaneseTextAttrs(row.character)"
                    @click.stop
                  >
                    {{ row.character }}
                  </NuxtLink>
                  <span class="text-xs" :class="fsrsStateTone(row.state).tone">{{ fsrsStateTone(row.state).label }}</span>
                  <span class="min-w-0 truncate text-xs text-muted-color">{{ row.meanings.slice(0, 3).join(', ') || '-' }}</span>
                </div>

                <div class="mt-0.5 flex flex-wrap items-center gap-x-2 text-xs text-muted-color">
                  <span>{{ metaText(row) }}</span>
                  <span v-if="row.historyTruncated" class="text-orange-500">· History truncated</span>
                </div>
              </div>

              <div class="flex shrink-0 gap-0.5" @click.stop>
                <Tooltip content="Restore this kanji" placement="top">
                  <Button
                    icon="pi pi-replay"
                    aria-label="Restore this kanji"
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
              :label="actionCount === 0 ? 'Forget for good' : `Forget ${formatNumber(actionCount)} for good`"
              icon="pi pi-trash"
              severity="danger"
              outlined
              :disabled="actionCount === 0 || busy"
              @click="confirmForget()"
            />
            <Button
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
