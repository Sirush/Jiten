<script setup lang="ts">
  import type { ArchivedKanjiCardDto } from '~/types';
  import { ARCHIVE_NOUNS, archiveReasonText, type ArchiveTarget, type ArchivedCardsAdapter } from '~/utils/srsCardArchive';
  import { kanjiPageLink } from '~/utils/studyCard';

  const kanjiApi = useKanjiSrsApi();

  const countLoading = ref(true);
  const archivedCount = ref(0);

  async function loadCount() {
    try {
      archivedCount.value = (await kanjiApi.getArchivedKanji({ limit: 1 })).totalItems;
    } catch {
      archivedCount.value = 0;
    } finally {
      countLoading.value = false;
    }
  }

  onMounted(loadCount);

  const charactersOf = (target: ArchiveTarget<ArchivedKanjiCardDto>) => ('rows' in target ? { characters: target.rows.map((r) => r.character) } : null);

  const adapter: ArchivedCardsAdapter<ArchivedKanjiCardDto> = {
    keyOf: (row) => row.character,
    labelOf: (row) => row.character,
    reasonText: (row) => archiveReasonText(row.reason, 'kanji'),
    load: (page) => kanjiApi.getArchivedKanji(page),
    restore: (target) => kanjiApi.restoreArchivedKanji(charactersOf(target) ?? { all: true }),
    forget: (target) => kanjiApi.forgetArchivedKanji(charactersOf(target) ?? {}),
  };
</script>

<template>
  <SettingsArchivedCardsPanel
    :adapter="adapter"
    :noun="ARCHIVE_NOUNS.kanji"
    :archived-count="archivedCount"
    :count-loading="countLoading"
    description="Kanji that left your collection keep their review history here. Restoring one brings its schedule and every review back."
    empty-text="Nothing has been removed."
    @loaded="archivedCount = $event"
  >
    <template #row="{ row }">
      <NuxtLink
        :to="kanjiPageLink(row.character)"
        target="_blank"
        class="text-2xl leading-none text-blue-500 hover:underline"
        v-bind="japaneseTextAttrs(row.character)"
        @click.stop
      >
        {{ row.character }}
      </NuxtLink>
      <span class="text-xs" :class="fsrsStateTone(row.state).tone">{{ fsrsStateTone(row.state).label }}</span>
      <span class="min-w-0 truncate text-xs text-muted-color">{{ row.meanings.slice(0, 3).join(', ') || '-' }}</span>
    </template>
  </SettingsArchivedCardsPanel>
</template>
