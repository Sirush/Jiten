<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import { CARD_NOTE_MAX_LENGTH } from '~/utils/cardNote';
  import { extractApiError } from '~/utils/toast';

  const props = defineProps<{ subject: string; note: string | null | undefined; placeholder: string; saveNote: (text: string) => Promise<unknown> }>();
  const visible = defineModel<boolean>('visible', { required: true });

  const toast = useToast();

  const draft = ref('');
  const saving = ref(false);

  const current = computed(() => props.note ?? '');
  const trimmed = computed(() => draft.value.trim());
  const removes = computed(() => !!current.value && !trimmed.value);
  const canSave = computed(() => !saving.value && trimmed.value !== current.value);

  watch(visible, (open) => {
    if (open) draft.value = current.value;
  });
  useNoteEditorOpen(visible);

  async function save() {
    if (!canSave.value) return;
    saving.value = true;
    try {
      await props.saveNote(trimmed.value);
      visible.value = false;
    } catch (e) {
      toast.add({
        severity: 'error',
        summary: 'Could not save card note',
        detail: extractApiError(e, 'Check the connection and try again.'),
        life: 6000,
      });
    } finally {
      saving.value = false;
    }
  }
</script>

<template>
  <Dialog v-model:visible="visible" modal :header="current ? 'Edit card note' : 'Add card note'" :style="{ width: '28rem' }" :breakpoints="{ '640px': '94vw' }">
    <form class="flex flex-col gap-2" @submit.prevent="save">
      <label for="card-note-text" class="text-sm text-surface-600 dark:text-surface-400">
        Shown on the study cards for
        <span lang="ja" class="font-noto-sans">{{ subject }}</span>
      </label>
      <Textarea
        id="card-note-text"
        v-model="draft"
        rows="3"
        auto-resize
        autofocus
        class="w-full"
        :maxlength="CARD_NOTE_MAX_LENGTH"
        :placeholder="placeholder"
        @keydown.enter.ctrl.prevent="save"
        @keydown.enter.meta.prevent="save"
      />
      <NoteFormattingHint class="text-surface-500 dark:text-surface-400" :length="draft.length" :max-length="CARD_NOTE_MAX_LENGTH" />
      <NotePreview :text="draft" />
      <div class="flex items-center justify-end gap-2">
        <div class="flex gap-2">
          <Button type="button" text size="small" label="Cancel" @click="visible = false" />
          <Button
            type="submit"
            size="small"
            :severity="removes ? 'danger' : undefined"
            :label="removes ? 'Delete note' : 'Save'"
            :loading="saving"
            :disabled="!canSave"
          />
        </div>
      </div>
    </form>
  </Dialog>
</template>
