<script setup lang="ts">
  import { CardArchiveReason, type FsrsState } from '~/types/enums';
  import { ARCHIVE_NOUNS, archiveReasonText, type ArchiveTarget, type ArchivedCardsAdapter } from '~/utils/srsCardArchive';

  const wordRankLabel = useWordRankLabel();

  withDefaults(defineProps<{ archivedCount?: number; countLoading?: boolean }>(), {
    archivedCount: 0,
    countLoading: false,
  });

  const emit = defineEmits<{ changed: [] }>();

  const { $api } = useNuxtApp();
  const convertToRuby = useConvertToRuby();

  interface ArchivedCard {
    wordId: number;
    readingIndex: number;
    reading: string;
    mainDefinition: string | null;
    frequencyRank: number;
    archivedAt: string;
    reason: CardArchiveReason;
    coveringReadingIndex: number | null;
    coveringReading: string | null;
    state: FsrsState;
    reviewCount: number;
    firstReview: string | null;
    lastReview: string | null;
    lapses: number;
    historyTruncated: boolean;
    autoRestores: boolean;
  }

  type ArchivedRow = ArchivedCard & { key: string; rubyHtml: string; plainReading: string };

  const reasonFilter = ref<CardArchiveReason | null>(null);

  const reasonOptions = [
    { label: 'Every reason', value: null },
    { label: 'Replaced by another spelling', value: CardArchiveReason.KanaRedundancy },
    { label: 'Tidied up after an import', value: CardArchiveReason.FormPrune },
    { label: 'Removed from the redundant forms list', value: CardArchiveReason.RedundancyResolve },
    { label: 'You clicked forget on it', value: CardArchiveReason.Forget },
    { label: 'Bulk forget', value: CardArchiveReason.BulkForget },
    { label: 'Mass action delete', value: CardArchiveReason.MassAction },
    { label: 'Merged into another dictionary entry', value: CardArchiveReason.WordReplacementMerge },
    { label: 'Import undone', value: CardArchiveReason.ImportUndo },
  ];

  const formOf = (row: ArchivedRow) => ({ wordId: row.wordId, readingIndex: row.readingIndex });
  const reason = () => reasonFilter.value ?? undefined;

  /** Every matching entry is `all` for a restore but an empty form list for a forget, as the two endpoints expect. */
  function bodyOf(target: ArchiveTarget<ArchivedRow>, everything: 'all' | 'emptyForms') {
    if ('rows' in target) return { forms: target.rows.map(formOf) };
    return everything === 'all' ? { all: true, reason: reason() } : { forms: [], reason: reason() };
  }

  const adapter: ArchivedCardsAdapter<ArchivedRow> = {
    keyOf: (row) => row.key,
    labelOf: (row) => row.plainReading,
    reasonText: (row) => archiveReasonText(row.reason, 'card', row.coveringReading ? stripRuby(row.coveringReading) : null),
    async load({ offset, limit }) {
      const query: Record<string, string | number> = { offset, limit };
      if (reasonFilter.value !== null) query.reason = reasonFilter.value;
      const data = await $api<{ data: ArchivedCard[]; totalItems: number }>('user/vocabulary/archive', { query });
      return {
        totalItems: data?.totalItems ?? 0,
        data: (data?.data ?? []).map((r) => ({
          ...r,
          key: `${r.wordId}:${r.readingIndex}`,
          rubyHtml: convertToRuby(r.reading),
          plainReading: stripRuby(r.reading),
        })),
      };
    },
    async restore(target) {
      const result = await $api<{ restored: number; remaining: number; results: { error: string | null }[] }>('user/vocabulary/archive/restore', {
        method: 'POST',
        body: bodyOf(target, 'all'),
      });
      return { restored: result?.restored ?? 0, remaining: result?.remaining ?? 0, results: result?.results ?? [] };
    },
    async forget(target) {
      const result = await $api<{ removed: number }>('user/vocabulary/archive', { method: 'DELETE', body: bodyOf(target, 'emptyForms') });
      return { removed: result?.removed ?? 0 };
    },
  };
</script>

<template>
  <SettingsArchivedCardsPanel
    :adapter="adapter"
    :noun="ARCHIVE_NOUNS.card"
    :archived-count="archivedCount"
    :count-loading="countLoading"
    filtered
    description="Cards that left your collection keep their review history here, whether you removed them yourself or they were replaced automatically with another form of the same word. Restoring one brings its schedule and every review back. You can also restore them individually on vocabulary pages."
    empty-text="Nothing here for this filter."
    @changed="emit('changed')"
  >
    <template #filters="{ reload }">
      <div class="flex flex-wrap items-center gap-2 mb-3">
        <span class="text-sm text-muted-color">Show</span>
        <Select
          v-model="reasonFilter"
          :options="reasonOptions"
          option-label="label"
          option-value="value"
          placeholder="Every reason"
          size="small"
          class="w-full sm:w-72"
          @change="reload"
        />
      </div>
    </template>

    <template #row="{ row }">
      <NuxtLink :to="`/vocabulary/${row.wordId}/${row.readingIndex}`" target="_blank" class="font-noto-sans text-base text-blue-500 hover:underline" @click.stop>
        <span lang="ja" v-html="row.rubyHtml" />
      </NuxtLink>
      <span class="text-xs" :class="fsrsStateTone(row.state).tone">{{ fsrsStateTone(row.state).label }}</span>
      <span v-if="wordRankLabel(row.frequencyRank)" class="text-xs text-muted-color tabular-nums">{{ wordRankLabel(row.frequencyRank) }}</span>
      <span class="min-w-0 truncate text-xs text-muted-color">{{ row.mainDefinition || '—' }}</span>
    </template>

    <template #meta="{ row }">
      <Tooltip v-if="row.autoRestores" content="Comes back on its own if you add this form again" placement="top">
        <span class="text-emerald-600 dark:text-emerald-400">· Auto-restores</span>
      </Tooltip>
    </template>
  </SettingsArchivedCardsPanel>
</template>
