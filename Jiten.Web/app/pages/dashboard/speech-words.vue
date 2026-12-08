<script setup lang="ts">
  import { useDebounceFn } from '@vueuse/core';
  import { useToast } from 'primevue/usetoast';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { formatDateLong } from '~/utils/dateFormat';
  import { formatNumber } from '~/utils/formatNumber';
  import { japaneseTextAttrs } from '~/utils/japaneseTextAttrs';
  import { formatRelativeTime } from '~/utils/relativeTime';

  useHead({ title: 'Audio word overrides' });
  definePageMeta({ middleware: ['auth-admin'] });

  type Form = 'kana' | 'kanji';

  interface WordInput {
    text: string;
    reading: string;
    form: Form;
    source: 'manual' | 'scan';
    revision: string | null;
    createdAt: string;
  }

  interface Page {
    items: WordInput[];
    hasMore: boolean;
    manualCount: number;
    scanCount: number;
    scanRevision: string | null;
  }

  const FORMS: { label: string; value: Form }[] = [
    { label: 'Kana', value: 'kana' },
    { label: 'Kanji', value: 'kanji' },
  ];

  const { $api } = useNuxtApp();
  const toast = useToast();

  const words = ref<WordInput[] | null>(null);
  const hasMore = ref(false);
  const counts = ref<Pick<Page, 'manualCount' | 'scanCount' | 'scanRevision'> | null>(null);
  const loadFailed = ref(false);
  const showScan = ref(false);
  const search = ref('');
  let latestLoad = 0;

  async function load(append = false) {
    const id = ++latestLoad;
    try {
      const page = await $api<Page>('admin/speech-word-inputs', {
        query: { scan: showScan.value, search: search.value.trim() || undefined, offset: append ? (words.value?.length ?? 0) : 0 },
      });
      if (id !== latestLoad) return;
      words.value = append ? [...(words.value ?? []), ...page.items] : page.items;
      hasMore.value = page.hasMore;
      counts.value = { manualCount: page.manualCount, scanCount: page.scanCount, scanRevision: page.scanRevision };
      loadFailed.value = false;
    } catch {
      if (id === latestLoad) loadFailed.value = words.value === null;
    }
  }

  const searchLater = useDebounceFn(() => load(), 250);
  watch(search, searchLater);
  watch(showScan, () => load());

  const newText = ref('');
  const newReading = ref('');
  const newForm = ref<Form>('kana');
  const adding = ref(false);
  const formError = ref('');
  const canAdd = computed(() => newText.value.trim() !== '' && newReading.value.trim() !== '');

  const setForm = (text: string, reading: string, form: Form) => $api<WordInput>('admin/speech-word-inputs', { method: 'POST', body: { text, reading, form } });

  async function add() {
    if (!canAdd.value || adding.value) return;
    adding.value = true;
    formError.value = '';
    try {
      const saved = await setForm(newText.value, newReading.value, newForm.value);
      toast.add({
        severity: 'success',
        summary: `${saved.text} added`,
        detail: `Spoken from ${saved.form} from its next play.`,
        life: 5000,
      });
      newText.value = '';
      newReading.value = '';
      document.getElementById('overrideWord')?.focus();
      await load();
    } catch (error) {
      formError.value = apiErrorMessage(error, 'The word was not added. Try again in a moment.');
    } finally {
      adding.value = false;
    }
  }

  const busyKey = ref<string | null>(null);
  const keyOf = (word: WordInput) => `${word.text}\n${word.reading}`;
  const otherForm = (form: Form): Form => (form === 'kana' ? 'kanji' : 'kana');

  async function act(word: WordInput, action: () => Promise<unknown>, done: string, undo: () => Promise<unknown>, failure: string) {
    busyKey.value = keyOf(word);
    try {
      await action();
      await load();
      showUndoToast(toast, done, async () => {
        try {
          await undo();
        } catch (error) {
          toast.add({ severity: 'error', summary: 'Change not undone', detail: apiErrorMessage(error, 'Try again in a moment.'), life: 6000 });
        }
        await load();
      });
    } catch (error) {
      toast.add({ severity: 'error', summary: failure, detail: apiErrorMessage(error, 'Try again in a moment.'), life: 6000 });
    } finally {
      busyKey.value = null;
    }
  }

  /** A scan row is replaced by the hand-made one, so undoing puts the word back on kana by hand; the effect is the same. */
  const switchForm = (word: WordInput) => {
    const target = otherForm(word.form);
    return act(
      word,
      () => setForm(word.text, word.reading, target),
      `${word.text} is now spoken from ${target}`,
      () => setForm(word.text, word.reading, word.form),
      'Spoken form not changed'
    );
  };

  const remove = (word: WordInput) =>
    act(
      word,
      () => $api('admin/speech-word-inputs/remove', { method: 'POST', body: { text: word.text, reading: word.reading } }),
      `${word.text} removed`,
      () => setForm(word.text, word.reading, word.form),
      'Word not removed'
    );

  const scanInput = ref<HTMLInputElement | null>(null);
  const importing = ref(false);

  async function onScanPicked(event: Event) {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file) return;

    importing.value = true;
    try {
      let scan: { revision?: unknown; words?: unknown };
      try {
        scan = JSON.parse(await file.text());
      } catch {
        scan = {};
      }
      if (typeof scan?.revision !== 'string' || !Array.isArray(scan.words)) {
        toast.add({ severity: 'error', summary: 'Scan not imported', detail: 'The file is not a scan export.', life: 6000 });
        return;
      }

      const result = await $api<{ imported: number; keptManual: number }>('admin/speech-word-inputs/import', {
        method: 'POST',
        body: { revision: scan.revision, words: scan.words },
      });
      toast.add({
        severity: 'success',
        summary: 'Scan imported',
        detail: `Words imported: ${formatNumber(result.imported)}. Kept as added by hand: ${formatNumber(result.keptManual)}.`,
        life: 8000,
      });
      await load();
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Scan not imported', detail: apiErrorMessage(error, 'Try again in a moment.'), life: 6000 });
    } finally {
      importing.value = false;
    }
  }

  const sourceLabel = (word: WordInput) => (word.source === 'manual' ? 'Added by hand' : word.revision ? `Scan, revision ${word.revision}` : 'Scan');
  const emptyMessage = computed(() => {
    if (search.value.trim()) return 'No word matches the search.';
    return showScan.value ? 'No words yet. Add one above or import a scan.' : 'No words added by hand. Add one above, or from a word in Audio reports.';
  });

  onMounted(() => load());
</script>

<template>
  <div class="container mx-auto flex flex-col gap-4 p-2 md:p-4">
    <div>
      <h1 class="m-0 text-2xl font-bold">Audio word overrides</h1>
      <p class="max-w-[68ch] text-sm text-surface-600 dark:text-surface-400">
        A word listed here is always spoken from the chosen written form, on every voice. Use kana for a word the voices misread from its kanji. A change
        applies from the word's next play.
      </p>
    </div>

    <div v-if="loadFailed" class="flex flex-wrap items-center gap-3 text-sm" role="alert">
      <span>The words could not be loaded.</span>
      <Button label="Try again" size="small" severity="secondary" outlined @click="load()" />
    </div>

    <template v-else>
      <dl class="m-0 flex flex-wrap gap-x-8 gap-y-3" aria-label="Totals">
        <div>
          <dt class="text-sm text-surface-600 dark:text-surface-400">Added by hand</dt>
          <dd class="m-0 font-semibold tabular-nums">
            <Skeleton v-if="!counts" width="3rem" height="1.5rem" /><template v-else>{{ formatNumber(counts.manualCount) }}</template>
          </dd>
        </div>
        <div>
          <dt class="text-sm text-surface-600 dark:text-surface-400">From the scan</dt>
          <dd class="m-0 font-semibold tabular-nums">
            <Skeleton v-if="!counts" width="3rem" height="1.5rem" /><template v-else>{{ formatNumber(counts.scanCount) }}</template>
          </dd>
        </div>
        <div v-if="counts?.scanRevision">
          <dt class="text-sm text-surface-600 dark:text-surface-400">Scan revision</dt>
          <dd class="m-0 font-semibold tabular-nums">{{ counts.scanRevision }}</dd>
        </div>
      </dl>

      <div>
        <form class="flex flex-wrap items-end gap-3" @submit.prevent="add">
          <div class="flex flex-col gap-1">
            <label for="overrideWord" class="text-sm font-medium">Word</label>
            <InputText id="overrideWord" v-model="newText" lang="ja" placeholder="械" autocomplete="off" class="w-40" />
          </div>
          <div class="flex flex-col gap-1">
            <label for="overrideReading" class="text-sm font-medium">Reading</label>
            <InputText id="overrideReading" v-model="newReading" lang="ja" placeholder="かせ" autocomplete="off" class="w-48" />
          </div>
          <div class="flex flex-col gap-1">
            <span id="overrideFormLabel" class="text-sm font-medium">Speak from</span>
            <SelectButton
              v-model="newForm"
              :options="FORMS"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              aria-labelledby="overrideFormLabel"
            />
          </div>
          <Button type="submit" label="Add" aria-label="Add word override" :loading="adding" :disabled="!canAdd" />
        </form>
        <p class="m-0 mt-1 min-h-5 text-sm text-red-700 dark:text-red-300" role="alert">{{ formError }}</p>
      </div>

      <div class="flex flex-wrap items-center gap-x-4 gap-y-2">
        <IconField class="w-full sm:w-64">
          <InputIcon class="pi pi-search" />
          <InputText v-model="search" placeholder="Search words" aria-label="Search words" class="w-full" />
        </IconField>
        <div class="flex items-center gap-2">
          <Checkbox v-model="showScan" input-id="showScan" binary />
          <label for="showScan" class="cursor-pointer text-sm">Show words from the scan</label>
        </div>
        <Button
          label="Import scan…"
          icon="pi pi-upload"
          size="small"
          severity="secondary"
          outlined
          class="sm:ml-auto"
          :loading="importing"
          @click="scanInput?.click()"
        />
        <input ref="scanInput" type="file" accept=".json,application/json" class="hidden" @change="onScanPicked" />
      </div>

      <DataTable :value="words ?? []" :loading="!words" :data-key="keyOf" size="small" striped-rows scrollable>
        <template #empty>{{ emptyMessage }}</template>
        <Column header="Word">
          <template #body="{ data }">
            <span v-bind="japaneseTextAttrs(data.text)" class="text-base">{{ data.text }}</span>
          </template>
        </Column>
        <Column header="Reading">
          <template #body="{ data }">
            <span v-bind="japaneseTextAttrs(data.reading)">{{ data.reading }}</span>
          </template>
        </Column>
        <Column header="Spoken from">
          <template #body="{ data }">{{ data.form === 'kana' ? 'Kana' : 'Kanji' }}</template>
        </Column>
        <Column header="Source">
          <template #body="{ data }">{{ sourceLabel(data) }}</template>
        </Column>
        <Column header="Added">
          <template #body="{ data }">
            <Tooltip :content="formatDateLong(data.createdAt)">
              <span>{{ formatRelativeTime(data.createdAt) }}</span>
            </Tooltip>
          </template>
        </Column>
        <Column header="">
          <template #body="{ data }">
            <div class="flex justify-end gap-1 whitespace-nowrap">
              <Button
                :label="data.form === 'kana' ? 'Use kanji' : 'Use kana'"
                :aria-label="`Speak ${data.text} from ${otherForm(data.form)}`"
                size="small"
                severity="secondary"
                text
                :loading="busyKey === keyOf(data)"
                :disabled="busyKey !== null"
                @click="switchForm(data)"
              />
              <Button
                v-if="data.source === 'manual'"
                label="Remove"
                :aria-label="`Remove the override of ${data.text}`"
                size="small"
                severity="secondary"
                text
                :disabled="busyKey !== null"
                @click="remove(data)"
              />
            </div>
          </template>
        </Column>
      </DataTable>

      <div v-if="hasMore" class="flex justify-center">
        <Button label="Show more" severity="secondary" outlined size="small" @click="load(true)" />
      </div>
    </template>
  </div>
</template>
