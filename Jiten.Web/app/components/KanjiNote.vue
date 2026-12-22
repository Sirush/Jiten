<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import { KANJI_KEYWORD_MAX_LENGTH, KANJI_NOTE_MAX_LENGTH, useKanjiNoteStore } from '~/stores/kanjiNoteStore';
  import { CARD_NOTE_MAX_LENGTH, KANJI_CARD_NOTE_PLACEHOLDER } from '~/utils/cardNote';
  import { extractApiError } from '~/utils/toast';

  const props = defineProps<{
    character: string;
    editable?: boolean;
    hideKeyword?: boolean;
    hideCardNote?: boolean;
    /** The page offers adding a note elsewhere, through the exposed `add`. */
    hideAddPrompt?: boolean;
    dictionaryMeaning?: string | null;
  }>();

  const emit = defineEmits<{ editingChange: [editing: boolean] }>();

  const authStore = useAuthStore();
  const store = useKanjiNoteStore();
  const toast = useToast();

  const keywordId = useId();
  const keywordHelpId = useId();
  const notesId = useId();
  const cardNoteId = useId();
  const cardNoteHelpId = useId();

  const editing = ref(false);
  const keywordDraft = ref('');
  const textDraft = ref('');
  const cardNoteDraft = ref('');
  const saving = ref(false);
  const deleting = ref(false);
  const confirmingDelete = ref(false);

  watch(editing, (value) => emit('editingChange', value));
  onBeforeUnmount(() => emit('editingChange', false));

  const loaded = computed(() => props.character in store.notes);
  const note = computed(() => store.notes[props.character] ?? null);
  const shownKeyword = computed(() => (props.hideKeyword ? null : (note.value?.keyword ?? null)));
  const shownCardNote = computed(() => (props.hideCardNote ? null : (note.value?.cardNote ?? null)));
  const shownText = computed(() => note.value?.text ?? null);
  const hasShownNote = computed(() => !!(shownKeyword.value || shownCardNote.value || shownText.value));

  const canSave = computed(() => {
    const keyword = keywordDraft.value.trim();
    const text = textDraft.value.trim();
    const cardNote = cardNoteDraft.value.trim();
    if (saving.value || (!keyword && !text && !cardNote)) return false;
    return keyword !== (note.value?.keyword ?? '') || text !== (note.value?.text ?? '') || cardNote !== (note.value?.cardNote ?? '');
  });

  const textPreview = computed(() => parseCustomMeaningHtml(textDraft.value));

  watch(
    () => props.character,
    () => {
      editing.value = false;
    }
  );
  onMounted(() =>
    watch(
      () => [props.character, authStore.isAuthenticated] as const,
      ([character, authenticated]) => {
        if (authenticated) void store.loadNote(character);
      },
      { immediate: true }
    )
  );

  function startEditing() {
    keywordDraft.value = note.value?.keyword ?? '';
    textDraft.value = note.value?.text ?? '';
    cardNoteDraft.value = note.value?.cardNote ?? '';
    confirmingDelete.value = false;
    editing.value = true;
  }

  async function save() {
    if (!canSave.value) return;
    saving.value = true;
    try {
      await store.save(props.character, keywordDraft.value.trim(), textDraft.value.trim(), cardNoteDraft.value.trim());
      editing.value = false;
    } catch (e) {
      toast.add({
        severity: 'error',
        summary: 'Could not save',
        detail: extractApiError(e, 'The changes were not saved. Try again.'),
        life: 6000,
      });
    } finally {
      saving.value = false;
    }
  }

  async function remove() {
    deleting.value = true;
    try {
      await store.save(props.character, '', '', '');
      editing.value = false;
    } catch (e) {
      toast.add({
        severity: 'error',
        summary: 'Could not delete',
        detail: extractApiError(e, 'Nothing was deleted. Try again.'),
        life: 6000,
      });
    } finally {
      deleting.value = false;
      confirmingDelete.value = false;
    }
  }

  const canAdd = computed(() => !!props.editable && authStore.isAuthenticated && loaded.value && !editing.value && !hasShownNote.value);
  defineExpose({ canAdd, add: startEditing });
</script>

<template>
  <ClientOnly>
    <div v-if="authStore.isAuthenticated && loaded && (editing || hasShownNote || (editable && !hideAddPrompt))">
      <form
        v-if="editing"
        class="flex w-full flex-col gap-3 rounded-xl border border-primary-300 bg-surface-0 p-3 text-left shadow-sm dark:border-primary-700 dark:bg-surface-900"
        @submit.prevent="save"
        @click.stop
        @pointerdown.stop
        @keydown.esc.stop="editing = false"
      >
        <div>
          <label :for="keywordId" class="mb-1 block text-xs text-surface-600 dark:text-surface-300">Keyword</label>
          <InputText
            :id="keywordId"
            v-model="keywordDraft"
            class="w-full"
            :maxlength="KANJI_KEYWORD_MAX_LENGTH"
            :placeholder="dictionaryMeaning ?? undefined"
            :aria-describedby="keywordHelpId"
            autofocus
          />
          <p :id="keywordHelpId" class="m-0 mt-1 text-xs text-surface-600 dark:text-surface-300">Shown alongside the dictionary meaning.</p>
        </div>

        <div>
          <label :for="cardNoteId" class="mb-1 block text-xs text-surface-600 dark:text-surface-300">Card note (front)</label>
          <Textarea
            :id="cardNoteId"
            v-model="cardNoteDraft"
            rows="2"
            class="w-full"
            :maxlength="CARD_NOTE_MAX_LENGTH"
            :placeholder="KANJI_CARD_NOTE_PLACEHOLDER"
            :aria-describedby="cardNoteHelpId"
          />
          <div class="flex justify-between gap-3 text-xs text-surface-600 dark:text-surface-300">
            <p :id="cardNoteHelpId" class="m-0">A short reminder shown on the front of the study card.</p>
            <span class="tabular-nums">{{ cardNoteDraft.length }}/{{ CARD_NOTE_MAX_LENGTH }}</span>
          </div>
        </div>

        <div>
          <label :for="notesId" class="mb-1 block text-xs text-surface-600 dark:text-surface-300">Mnemonic (back)</label>
          <Textarea
            :id="notesId"
            v-model="textDraft"
            rows="4"
            class="w-full"
            :maxlength="KANJI_NOTE_MAX_LENGTH"
            placeholder="A mnemonic or something that will help you remember this kanji"
          />
          <div class="flex flex-wrap items-center justify-between gap-x-3 gap-y-1 text-xs text-surface-600 dark:text-surface-300">
            <div>
              Formatting:
              <code class="rounded bg-surface-100 px-1 dark:bg-surface-800">**bold**</code>
              <code class="ml-1 rounded bg-surface-100 px-1 dark:bg-surface-800">*italic*</code>
              <code class="ml-1 rounded bg-surface-100 px-1 dark:bg-surface-800">- list</code>
            </div>
            <div class="tabular-nums">{{ textDraft.length }}/{{ KANJI_NOTE_MAX_LENGTH }}</div>
          </div>
        </div>

        <div v-if="textDraft.trim()">
          <p class="m-0 mb-1 text-xs text-surface-600 dark:text-surface-300">Preview</p>
          <div
            class="break-words rounded-r border-l-4 border-primary-500 bg-primary-50 py-2 pl-3 text-sm max-md:max-h-24 max-md:overflow-y-auto dark:bg-primary-950/40"
            v-html="textPreview"
          />
        </div>

        <div class="flex flex-wrap items-center justify-end gap-2">
          <template v-if="note">
            <template v-if="confirmingDelete">
              <span class="mr-auto text-xs text-surface-600 dark:text-surface-300">Delete keyword, card note, and mnemonic?</span>
              <Button class="max-sm:min-h-11" type="button" severity="danger" size="small" icon="pi pi-trash" label="Delete" :loading="deleting" @click="remove" />
              <Button class="max-sm:min-h-11" type="button" text size="small" label="Keep" :disabled="deleting" @click="confirmingDelete = false" />
            </template>
            <Button v-else type="button" severity="danger" text size="small" icon="pi pi-trash" label="Delete" class="mr-auto max-sm:min-h-11" @click="confirmingDelete = true" />
          </template>
          <template v-if="!confirmingDelete">
            <Button class="max-sm:min-h-11" type="button" text size="small" label="Cancel" @click="editing = false" />
            <Button class="max-sm:min-h-11" type="submit" size="small" icon="pi pi-check" label="Save" :loading="saving" :disabled="!canSave" />
          </template>
        </div>
      </form>

      <template v-else>
        <div
          v-if="hasShownNote"
          class="flex items-start gap-2 rounded-r border-l-4 border-primary-500 bg-primary-50 py-2 pl-3 pr-2 text-left dark:bg-primary-950/40"
        >
          <div class="flex min-w-0 flex-1 flex-col gap-1.5">
            <p v-if="shownKeyword" class="m-0 flex flex-wrap items-baseline gap-x-2 break-words">
              <span class="text-xs font-semibold text-primary-700 dark:text-primary-300">Your keyword</span>
              <span class="min-w-0 font-medium">{{ shownKeyword }}</span>
            </p>
            <div v-if="shownCardNote">
              <p class="m-0 text-xs font-semibold text-primary-700 dark:text-primary-300">Card note</p>
              <p class="m-0 whitespace-pre-line break-words text-sm md:text-base">{{ shownCardNote }}</p>
            </div>
            <div v-if="shownText">
              <p class="m-0 text-xs font-semibold text-primary-700 dark:text-primary-300">Mnemonic</p>
              <div class="break-words text-sm md:text-base" v-html="parseCustomMeaningHtml(shownText)" />
            </div>
          </div>
          <Tooltip v-if="editable" content="Edit keyword, card note, and mnemonic">
            <button
              type="button"
              class="-m-2 inline-flex h-11 w-11 shrink-0 cursor-pointer items-center justify-center rounded-lg text-surface-600 transition-colors hover:text-primary-600 focus-visible:outline-2 focus-visible:outline-primary-500 dark:text-surface-300 dark:hover:text-primary-400"
              aria-label="Edit keyword, card note, and mnemonic"
              @click.stop="startEditing"
              @pointerdown.stop
            >
              <i class="pi pi-pencil text-sm" aria-hidden="true" />
            </button>
          </Tooltip>
        </div>
        <button
          v-else-if="editable"
          type="button"
          class="inline-flex cursor-pointer items-center gap-1 rounded text-xs text-surface-600 transition-colors hover:text-primary-600 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500 max-sm:min-h-11 dark:text-surface-300 dark:hover:text-primary-400"
          @click.stop="startEditing"
          @pointerdown.stop
        >
          <i :class="note ? 'pi pi-pencil' : 'pi pi-plus'" class="text-xs" aria-hidden="true" />
          {{ note ? 'Edit keyword, card note, and mnemonic' : 'Add a keyword, card note, or mnemonic' }}
        </button>
      </template>
    </div>
  </ClientOnly>
</template>
