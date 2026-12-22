<script setup lang="ts">
  import type { UserCustomMeaningDto } from '~/types';
  import Button from 'primevue/button';
  import Textarea from 'primevue/textarea';
  import { useToast } from 'primevue/usetoast';
  import { CARD_NOTE_MAX_LENGTH, CARD_NOTE_PLACEHOLDER } from '~/utils/cardNote';
  import { extractApiError } from '~/utils/toast';

  const props = defineProps<{
    wordId: number;
    // When true, shows controls to add/edit/delete (used on the vocabulary page and study card).
    editable?: boolean;
    // Also shows and edits the word's short card note; the study card has a separate block for it.
    withCardNote?: boolean;
    /** The page offers adding a meaning elsewhere, through the exposed `add`. */
    hideAddPrompt?: boolean;
  }>();

  const emit = defineEmits<{ editingChange: [editing: boolean] }>();

  const MAX_LENGTH = 500;

  const { $api } = useNuxtApp();
  const authStore = useAuthStore();
  const srsStore = useSrsStore();
  const toast = useToast();

  const cardNoteId = useId();
  const cardNoteHelpId = useId();
  const meaningId = useId();

  const meaning = ref<string | null>(null);
  const cardNote = ref<string | null>(null);
  const loaded = ref(false);
  const editing = ref(false);
  const draft = ref('');
  const cardNoteDraft = ref('');
  const saving = ref(false);
  const deleting = ref(false);
  const confirmingDelete = ref(false);
  const meaningInput = ref();

  watch(editing, (value) => emit('editingChange', value));

  const shownCardNote = computed(() => (props.withCardNote ? cardNote.value : null));
  const hasNotes = computed(() => meaning.value != null || shownCardNote.value != null);

  const canSave = computed(() => {
    const text = draft.value.trim();
    const note = props.withCardNote ? cardNoteDraft.value.trim() : '';
    if (saving.value || (!text && !note) || text.length > MAX_LENGTH || note.length > CARD_NOTE_MAX_LENGTH) return false;
    return text !== (meaning.value ?? '') || note !== (shownCardNote.value ?? '');
  });

  const deletePrompt = computed(() => {
    if (!shownCardNote.value) return 'Delete custom meaning?';
    return meaning.value ? 'Delete card note and custom meaning?' : 'Delete card note?';
  });

  const draftPreview = computed(() => parseCustomMeaningHtml(draft.value));

  function apply(dto: UserCustomMeaningDto | null) {
    meaning.value = dto?.text ?? null;
    cardNote.value = dto?.cardNote ?? null;
  }

  async function load() {
    if (!authStore.isAuthenticated) {
      loaded.value = true;
      return;
    }
    try {
      const dto = await $api<UserCustomMeaningDto | null>(`user/custom-meanings/${props.wordId}`);
      apply(dto);
    } catch {
      apply(null);
    } finally {
      loaded.value = true;
    }
  }

  watch(
    () => props.wordId,
    () => {
      apply(null);
      loaded.value = false;
      editing.value = false;
      load();
    }
  );

  onMounted(load);

  function startEditing() {
    draft.value = meaning.value ?? '';
    cardNoteDraft.value = cardNote.value ?? '';
    editing.value = true;
    confirmingDelete.value = false;
    if (meaning.value == null) nextTick(() => meaningInput.value?.$el?.focus());
  }

  async function save() {
    if (!canSave.value) return;
    saving.value = true;
    try {
      apply(
        await srsStore.saveWordNotes(props.wordId, {
          text: draft.value.trim(),
          cardNote: props.withCardNote ? cardNoteDraft.value.trim() : undefined,
        })
      );
      editing.value = false;
    } catch (e) {
      // Editor stays open so the unsaved draft isn't lost.
      toast.add({
        severity: 'error',
        summary: props.withCardNote ? 'Could not save' : 'Could not save custom meaning',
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
      if (props.withCardNote) apply(await srsStore.saveWordNotes(props.wordId, { text: '', cardNote: '' }));
      else {
        await $api(`user/custom-meanings/${props.wordId}`, { method: 'DELETE' });
        meaning.value = null;
      }
      editing.value = false;
      confirmingDelete.value = false;
    } catch (e) {
      confirmingDelete.value = false;
      toast.add({
        severity: 'error',
        summary: props.withCardNote ? 'Could not delete' : 'Could not delete custom meaning',
        detail: extractApiError(e, 'Nothing was deleted. Try again.'),
        life: 6000,
      });
    } finally {
      deleting.value = false;
    }
  }

  const canAdd = computed(() => !!props.editable && authStore.isAuthenticated && loaded.value && !editing.value && !hasNotes.value);
  defineExpose({ canAdd, add: startEditing });
</script>

<template>
  <ClientOnly>
    <div v-if="authStore.isAuthenticated && loaded && (editing || hasNotes || (editable && !hideAddPrompt))">
      <!-- Edit form -->
      <div
        v-if="editing"
        class="flex flex-col rounded-xl border border-primary-300 dark:border-primary-700 bg-surface-0 dark:bg-surface-900 shadow-sm p-3 w-full text-left"
        @click.stop
        @pointerdown.stop
      >
        <div v-if="withCardNote" class="mb-3">
          <label :for="cardNoteId" class="text-xs text-surface-400 block mb-1">Card note (front)</label>
          <Textarea
            :id="cardNoteId"
            v-model="cardNoteDraft"
            rows="2"
            class="w-full"
            :maxlength="CARD_NOTE_MAX_LENGTH"
            :aria-describedby="cardNoteHelpId"
            :placeholder="CARD_NOTE_PLACEHOLDER"
          />
          <div class="flex justify-between gap-3 text-xs text-surface-400">
            <p :id="cardNoteHelpId" class="m-0">A short reminder shown on study cards, before the flip by default.</p>
            <span class="tabular-nums">{{ cardNoteDraft.length }}/{{ CARD_NOTE_MAX_LENGTH }}</span>
          </div>
        </div>
        <label :for="meaningId" class="text-xs text-surface-400 block mb-1">Custom meaning (back)</label>
        <Textarea
          :id="meaningId"
          ref="meaningInput"
          v-model="draft"
          rows="4"
          class="w-full"
          :maxlength="MAX_LENGTH"
          placeholder="A note or definition that will always be shown for this word"
        />
        <div class="flex gap-2 justify-end items-center mt-2 md:order-last">
          <template v-if="hasNotes">
            <template v-if="confirmingDelete">
              <span class="text-xs text-surface-500 dark:text-surface-400 mr-auto">{{ deletePrompt }}</span>
              <Button severity="danger" size="small" icon="pi pi-trash" label="Delete" :loading="deleting" @click="remove" />
              <Button text size="small" label="Keep" :disabled="deleting" @click="confirmingDelete = false" />
            </template>
            <Button v-else severity="danger" text size="small" icon="pi pi-trash" label="Delete" @click="confirmingDelete = true" />
          </template>
          <template v-if="!confirmingDelete">
            <Button text size="small" label="Cancel" @click="editing = false" />
            <Button size="small" icon="pi pi-check" label="Save" :loading="saving" :disabled="!canSave" @click="save" />
          </template>
        </div>
        <div class="flex justify-between items-center mt-2 md:mt-1">
          <div class="text-xs text-surface-400">
            Formatting:
            <code class="bg-surface-100 dark:bg-surface-800 px-1 rounded">**bold**</code>
            <code class="bg-surface-100 dark:bg-surface-800 px-1 rounded ml-1">*italic*</code>
            <code class="bg-surface-100 dark:bg-surface-800 px-1 rounded ml-1">- list</code>
          </div>
          <div class="text-xs text-surface-400">{{ draft.length }}/{{ MAX_LENGTH }}</div>
        </div>
        <div v-if="draft.trim()" class="mt-2 md:mb-1">
          <label class="text-xs text-surface-400 block mb-1">Preview</label>
          <div class="border-l-4 border-primary-500 pl-3 py-2 bg-primary-50 dark:bg-primary-950/40 rounded-r text-sm break-words max-md:max-h-24 max-md:overflow-y-auto" v-html="draftPreview" />
        </div>
      </div>

      <!-- Display -->
      <template v-else>
        <div v-if="hasNotes" class="group relative border-l-4 border-primary-500 pl-3 pr-2 py-2 bg-primary-50 dark:bg-primary-950/40 rounded-r">
          <div class="flex items-start gap-2">
            <span class="text-xs tracking-wide text-primary-600 dark:text-primary-400 font-semibold mt-0.5">{{ shownCardNote ? 'Card note' : 'Custom meaning' }}</span>
            <button
              v-if="editable"
              class="ml-auto inline-flex items-center justify-center text-surface-400 hover:text-primary-500 transition-colors shrink-0 cursor-pointer"
              :title="withCardNote ? 'Edit card note and custom meaning' : 'Edit custom meaning'"
              @click.stop="startEditing"
              @pointerdown.stop
            >
              <i class="pi pi-pencil text-sm" />
            </button>
          </div>
          <p v-if="shownCardNote" class="m-0 whitespace-pre-line break-words text-sm md:text-base">{{ shownCardNote }}</p>
          <template v-if="meaning != null">
            <p v-if="shownCardNote" class="m-0 mt-2 text-xs tracking-wide text-primary-600 dark:text-primary-400 font-semibold">Custom meaning</p>
            <div class="break-words text-sm md:text-base" v-html="parseCustomMeaningHtml(meaning)" />
          </template>
        </div>
        <button
          v-else-if="editable"
          class="text-xs text-surface-400 hover:text-primary-500 transition-colors inline-flex items-center gap-1 cursor-pointer"
          @click.stop="startEditing"
          @pointerdown.stop
        >
          <i class="pi pi-plus text-xs" />
          {{ withCardNote ? 'Add a card note or custom meaning' : 'Add custom meaning' }}
        </button>
      </template>
    </div>
  </ClientOnly>
</template>
