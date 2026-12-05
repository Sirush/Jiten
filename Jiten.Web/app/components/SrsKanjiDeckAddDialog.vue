<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { formatNumber } from '~/utils/formatNumber';
  import { customKanji, isKanjiTextTooLong, MAX_KANJI_DECK_TEXT } from '~/utils/srsKanjiDeckForm';

  const MAX_BATCH = 10_000;

  const props = defineProps<{ deckId: number }>();
  const visible = defineModel<boolean>('visible', { default: false });
  const emit = defineEmits<{ added: [] }>();

  const kanjiApi = useKanjiSrsApi();
  const toast = useToast();

  const text = ref('');
  const adding = ref(false);
  const error = ref<string | null>(null);

  const tooLong = computed(() => isKanjiTextTooLong(text.value));
  const found = computed(() => customKanji(text.value));
  const tooMany = computed(() => found.value.length > MAX_BATCH);
  const canAdd = computed(() => found.value.length > 0 && !tooLong.value && !tooMany.value);

  watch(text, () => {
    error.value = null;
  });

  async function add() {
    if (!canAdd.value) return;
    adding.value = true;
    error.value = null;
    try {
      const result = await kanjiApi.addDeckKanjiBatch(props.deckId, { text: text.value });
      const notes: string[] = [];
      if (result.skipped > 0) notes.push(`${formatNumber(result.skipped)} already in the list`);
      if (result.unknown > 0) notes.push(`${formatNumber(result.unknown)} not recognised`);
      toast.add({
        severity: result.added > 0 ? 'success' : 'info',
        summary: result.added > 0 ? `${formatNumber(result.added)} kanji added` : 'No kanji added',
        detail: notes.join(', ') || undefined,
        life: 3000,
      });
      text.value = '';
      visible.value = false;
      emit('added');
    } catch (e) {
      error.value = apiErrorMessage(e, 'Could not add the kanji.');
    } finally {
      adding.value = false;
    }
  }
</script>

<template>
  <Dialog v-model:visible="visible" header="Add Kanji" modal :style="{ width: '30rem', maxWidth: '95vw' }" :pt="{ content: { class: 'p-4' } }">
    <label for="kanjiDeckAddText" class="block text-sm font-medium mb-1">Kanji to add</label>
    <Textarea id="kanjiDeckAddText" v-model="text" rows="5" lang="ja" placeholder="日月火水木金土" class="w-full" autofocus />
    <p v-if="tooLong" class="mt-1 mb-0 text-xs text-red-600 dark:text-red-400">
      The text is over the limit of {{ formatNumber(MAX_KANJI_DECK_TEXT) }} characters.
    </p>
    <p v-else-if="tooMany" class="mt-1 mb-0 text-xs text-red-600 dark:text-red-400">At most {{ formatNumber(MAX_BATCH) }} kanji can be added at once.</p>
    <p v-else class="mt-1 mb-0 text-xs text-gray-500 dark:text-gray-400">Any text works. Its kanji will be added to the end of the list, without repeats.</p>
    <div class="mt-3 min-h-5 text-sm text-gray-600 dark:text-gray-300" aria-live="polite">
      <span v-if="found.length > 0"
        ><span class="font-bold text-gray-900 dark:text-gray-100">{{ formatNumber(found.length) }}</span> kanji found</span
      >
    </div>
    <Message v-if="error" severity="error" :closable="false" class="mt-3">{{ error }}</Message>

    <template #footer>
      <Button label="Cancel" severity="secondary" text :disabled="adding" @click="visible = false" />
      <Button :label="found.length > 0 ? `Add ${formatNumber(found.length)} kanji` : 'Add'" :loading="adding" :disabled="!canAdd" @click="add" />
    </template>
  </Dialog>
</template>
