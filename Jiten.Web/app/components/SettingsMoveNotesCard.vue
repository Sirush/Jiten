<script setup lang="ts">
  import type { MovableWordNoteDto, MovableWordNotesResponse, WordNoteField } from '~/types';
  import { showUndoToast } from '~/composables/useMediaListSync';
  import { layoutHasBlock, resolveCardLayout } from '~/utils/cardLayout';
  import { formatNumber } from '~/utils/formatNumber';
  import { foldKana } from '~/utils/kana';
  import { readingKana } from '~/utils/pitchAccent';
  import { pluralise } from '~/utils/pluralise';

  const PAGE_SIZE = 50;

  const { $api } = useNuxtApp();
  const toast = useToast();
  const srsStore = useSrsStore();
  const convertToRuby = useConvertToRuby();

  type NoteRow = MovableWordNoteDto & { word: string; searchText: string };

  const targets: { label: string; value: WordNoteField }[] = [
    { label: 'Meaning → Card note', value: 'cardNote' },
    { label: 'Card note → Meaning', value: 'meaning' },
  ];

  const visible = ref(false);
  const target = ref<WordNoteField>('cardNote');
  const rows = ref<NoteRow[] | null>(null);
  const bothFilled = ref(0);
  const search = ref('');
  const first = ref(0);
  const loading = ref(false);
  const moving = ref(false);
  const layoutKnown = ref(false);
  let latestLoad = 0;

  const matching = computed(() => {
    const query = foldKana(search.value.trim().toLowerCase());
    const all = rows.value ?? [];
    return query ? all.filter((row) => row.searchText.includes(query)) : all;
  });
  const page = computed(() => matching.value.slice(first.value, first.value + PAGE_SIZE));
  const selection = usePageSelection(matching, (row) => row.wordId, { keepOffPage: true });
  const selectedCount = computed(() => selection.selected.value.size);

  const noteHidden = computed(() => target.value === 'cardNote' && layoutKnown.value && !layoutHasBlock(resolveCardLayout(srsStore.studySettings), 'cardNote'));
  const nounOf = (field: WordNoteField, count: number) => pluralise(count, field === 'cardNote' ? 'card note' : 'custom meaning');
  const oppositeOf = (field: WordNoteField): WordNoteField => (field === 'cardNote' ? 'meaning' : 'cardNote');
  const source = computed(() => oppositeOf(target.value));
  const moveLabel = computed(() => {
    const count = selectedCount.value;
    return count ? `Move ${formatNumber(count)} to ${nounOf(target.value, count)}` : `Move to ${nounOf(target.value, 2)}`;
  });

  watch(search, () => (first.value = 0));

  function toRow(note: MovableWordNoteDto): NoteRow {
    const word = note.reading ? stripRuby(note.reading) : `#${note.wordId}`;
    const kana = note.reading ? readingKana(note.reading) : '';
    return { ...note, word, searchText: foldKana(`${word}\n${kana}\n${note.text}`.toLowerCase()) };
  }

  async function load() {
    const request = ++latestLoad;
    loading.value = true;
    try {
      const data = await $api<MovableWordNotesResponse>('user/custom-meanings/movable', { query: { to: target.value } });
      if (request !== latestLoad) return;
      rows.value = data.notes.map(toRow);
      bothFilled.value = data.bothFilled;
      first.value = 0;
      selection.clear();
    } catch (e) {
      if (request !== latestLoad) return;
      visible.value = false;
      toast.add({ severity: 'error', summary: 'Could not load notes', detail: extractApiError(e, 'Check the connection and try again.'), life: 5000 });
    } finally {
      if (request === latestLoad) loading.value = false;
    }
  }

  function open() {
    rows.value = null;
    search.value = '';
    target.value = 'cardNote';
    visible.value = true;
    void load();
    srsStore
      .fetchSettings()
      .then(() => (layoutKnown.value = true))
      .catch(() => {});
  }

  function setTarget(value: WordNoteField) {
    target.value = value;
    rows.value = null;
    void load();
  }

  async function requestMove(to: WordNoteField, wordIds: number[]) {
    const { moved } = await $api<{ moved: number[] }>('user/custom-meanings/move', { method: 'POST', body: { to, wordIds } });
    srsStore.invalidateSession();
    return moved;
  }

  function reportFailure(e: unknown) {
    toast.add({ severity: 'error', summary: 'Could not move notes', detail: extractApiError(e, 'Nothing was moved. Try again.'), life: 5000 });
  }

  async function undo(to: WordNoteField, wordIds: number[]) {
    try {
      await requestMove(to, wordIds);
      if (visible.value) await load();
    } catch (e) {
      reportFailure(e);
    }
  }

  async function move() {
    const to = target.value;
    const back = oppositeOf(to);
    moving.value = true;
    try {
      const moved = await requestMove(to, [...selection.selected.value]);
      const summary = `${formatNumber(moved.length)} ${nounOf(back, moved.length)} moved to ${nounOf(to, moved.length)}`;
      showUndoToast(toast, summary, moved.length ? () => undo(back, moved) : undefined);
      await load();
    } catch (e) {
      reportFailure(e);
    } finally {
      moving.value = false;
    }
  }
</script>

<template>
  <SettingsListItem
    title="Card notes & custom meanings"
    description="Move custom meanings to the card note on the front of study cards, or the other way around."
  >
    <template #action>
      <Button label="Move notes…" icon="pi pi-arrow-right-arrow-left" severity="secondary" outlined size="small" @click="open" />

      <Dialog v-model:visible="visible" modal header="Move notes" :style="{ width: '720px', maxWidth: '95vw' }">
        <div class="mb-3 flex flex-wrap items-center gap-3">
          <SelectButton
            :model-value="target"
            :options="targets"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            :disabled="moving"
            size="small"
            class="max-sm:w-full sm:whitespace-nowrap max-sm:[&_button]:flex-1 max-sm:[&_button]:!px-1 max-sm:[&_button]:!text-xs"
            aria-label="Move direction"
            @update:model-value="setTarget"
          />
          <InputText v-model="search" size="small" class="min-w-48 flex-1" placeholder="Search words and notes" aria-label="Search words and notes" />
        </div>

        <Message v-if="noteHidden" severity="warn" size="small" class="mb-3">
          The current card layout has no card note block, so moved notes will not show during reviews.
          <NuxtLink to="/settings/srs#srs-cards" class="font-medium underline">Edit card layout</NuxtLink>
        </Message>

        <div class="mb-1 flex items-center justify-between gap-3 border-b border-surface-200 pb-2 dark:border-surface-700">
          <label class="flex cursor-pointer select-none items-center gap-2">
            <Checkbox
              :model-value="selection.allOnPage.value"
              binary
              :indeterminate="!selection.allOnPage.value && selection.selectedOnPage.value.length > 0"
              :disabled="matching.length === 0"
              @update:model-value="selection.togglePage()"
            />
            <span class="text-sm">Select all{{ search.trim() ? ' matching' : '' }}</span>
          </label>
          <span v-if="rows" class="text-xs tabular-nums text-muted-color"
            >{{ formatNumber(selectedCount) }} of {{ formatNumber(rows.length) }} {{ nounOf(source, rows.length) }} selected</span
          >
        </div>

        <div class="min-h-[45vh] pt-1.5 sm:h-[45vh] sm:overflow-y-auto">
          <div v-if="!rows" class="flex flex-col gap-3 py-3" aria-hidden="true">
            <Skeleton v-for="n in 6" :key="n" height="2.75rem" />
          </div>
          <p v-else-if="matching.length === 0" class="py-8 text-center text-sm text-muted-color">
            {{ rows.length === 0 ? `No ${nounOf(source, 0)} to move. They can be added on any word page.` : 'No matches. Try another word or part of a note.' }}
          </p>
          <div v-else class="divide-y divide-surface-200 dark:divide-surface-700">
            <div v-for="row in page" :key="row.wordId" class="row-hover flex cursor-pointer items-start gap-3 px-1 py-2.5" @click="selection.toggle(row)">
              <Checkbox
                :model-value="selection.isSelected(row)"
                binary
                class="mt-1 shrink-0"
                :aria-label="`Select ${row.word}`"
                @click.stop
                @update:model-value="selection.toggle(row)"
              />
              <div class="min-w-0 flex-1">
                <NuxtLink
                  :to="`/vocabulary/${row.wordId}/0`"
                  target="_blank"
                  lang="ja"
                  class="font-noto-sans text-base text-blue-600 hover:underline dark:text-blue-400"
                  @click.stop
                >
                  <span v-if="row.reading" v-html="convertToRuby(row.reading)" />
                  <template v-else>{{ row.word }}</template>
                </NuxtLink>
                <div class="break-words text-sm text-surface-700 dark:text-surface-200" v-html="parseCustomMeaningHtml(row.text)" />
              </div>
            </div>
          </div>
        </div>

        <Paginator v-if="matching.length > PAGE_SIZE" v-model:first="first" :rows="PAGE_SIZE" :total-records="matching.length" class="mt-2" />

        <p v-if="bothFilled > 0" class="m-0 mt-3 text-xs text-muted-color">
          {{ formatNumber(bothFilled) }} {{ pluralise(bothFilled, 'word has', 'words have') }} both a card note and a custom meaning and will not be moved. Swap
          them on the word page.
        </p>

        <template #footer>
          <Button label="Close" severity="secondary" text @click="visible = false" />
          <Button :label="moveLabel" icon="pi pi-check" :loading="moving" :disabled="selectedCount === 0 || loading" @click="move" />
        </template>
      </Dialog>
    </template>
  </SettingsListItem>
</template>
