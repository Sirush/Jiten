<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import { useSrsStore } from '~/stores/srsStore';
  import type { AddToListResult, AddToListTarget } from '~/composables/useAddToListTargets';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { formatNumber } from '~/utils/formatNumber';
  import { pluralise } from '~/utils/pluralise';

  const props = defineProps<{ target: AddToListTarget }>();
  const visible = defineModel<boolean>('visible', { default: false });

  const emit = defineEmits<{ added: [] }>();

  const srsStore = useSrsStore();
  const toast = useToast();

  const loadingDecks = ref(false);
  const addingTo = ref<number | null>(null);
  const creating = ref(false);
  const showCreate = ref(false);
  const newName = ref('');

  const decks = computed(() => srsStore.studyDecks.filter(props.target.deckFilter));
  const count = computed(() => props.target.count);
  const nounFor = (n: number) => pluralise(n, props.target.noun, props.target.nounPlural);

  watch(visible, async (open) => {
    if (!open) return;
    showCreate.value = false;
    newName.value = '';
    if (srsStore.studyDecks.length === 0) {
      loadingDecks.value = true;
      await srsStore.fetchStudyDecks();
      loadingDecks.value = false;
    }
  });

  function announce({ added, skipped }: AddToListResult) {
    if (added === 0 && skipped > 0) {
      toast.add({
        severity: 'info',
        summary: count.value === 1 ? 'Already in the list' : 'Nothing to add',
        detail: count.value === 1 ? undefined : `Every selected ${props.target.noun} is already in the list.`,
        life: 3000,
      });
    } else {
      toast.add({
        severity: 'success',
        summary: count.value === 1 ? 'Added to list' : `Added ${formatNumber(added)} ${nounFor(added)}`,
        detail: skipped > 0 ? `${formatNumber(skipped)} already in the list.` : undefined,
        life: 2000,
      });
    }
    emit('added');
    visible.value = false;
  }

  async function addToList(deckId: number) {
    addingTo.value = deckId;
    try {
      announce(await props.target.add(deckId));
    } catch (error) {
      toast.add({ severity: 'error', summary: 'Failed to add', detail: apiErrorMessage(error, `Could not add to the ${props.target.listName}`), life: 4000 });
    } finally {
      addingTo.value = null;
    }
  }

  async function createAndAdd() {
    const name = newName.value.trim();
    if (!name || creating.value) return;
    creating.value = true;
    try {
      announce(await props.target.create(name));
    } catch (error) {
      toast.add({
        severity: 'error',
        summary: 'Failed to create list',
        detail: apiErrorMessage(error, `Could not create the ${props.target.listName}`),
        life: 4000,
      });
    } finally {
      creating.value = false;
    }
  }
</script>

<template>
  <Dialog
    v-model:visible="visible"
    modal
    :header="count === 1 ? `Add to ${target.listName}` : `Add ${formatNumber(count)} ${nounFor(count)} to ${target.listName}`"
    :style="{ width: '28rem' }"
    :breakpoints="{ '500px': '95vw' }"
    :dismissable-mask="addingTo === null && !creating"
  >
    <div class="flex flex-col gap-3">
      <div v-if="loadingDecks" class="flex justify-center py-6">
        <i class="pi pi-spin pi-spinner text-2xl text-surface-400" />
      </div>

      <template v-else>
        <p class="text-sm text-surface-500 dark:text-surface-400">
          {{ count === 1 ? `Choose a list to add this ${target.noun} to.` : `Choose a list to add the ${formatNumber(count)} selected ${nounFor(count)} to.` }}
        </p>

        <div v-if="decks.length > 0" class="flex flex-col gap-1 max-h-64 overflow-y-auto">
          <button
            v-for="deck in decks"
            :key="deck.userStudyDeckId"
            class="flex items-center gap-2 rounded-lg border border-surface-200 dark:border-surface-700 px-3 py-2.5 text-sm text-left hover:bg-surface-100 dark:hover:bg-surface-800 transition-colors disabled:opacity-60"
            :disabled="addingTo !== null || creating"
            @click="addToList(deck.userStudyDeckId)"
          >
            <i v-if="addingTo === deck.userStudyDeckId" class="pi pi-spin pi-spinner shrink-0" />
            <i v-else class="pi pi-list text-surface-400 shrink-0" />
            <span class="flex-1 truncate font-medium" v-bind="japaneseTextAttrs(deck.name)">{{ deck.name }}</span>
            <span class="text-xs text-surface-400 tabular-nums shrink-0">{{ formatNumber(deck.totalWords) }}</span>
          </button>
        </div>
        <p v-else class="text-sm text-surface-400 italic">You don't have any {{ target.listName }}s yet.</p>

        <div class="border-t border-surface-200 dark:border-surface-700 pt-3">
          <Button
            v-if="!showCreate"
            label="New list"
            icon="pi pi-plus"
            severity="secondary"
            text
            size="small"
            :disabled="addingTo !== null"
            @click="showCreate = true"
          />
          <div v-else class="flex flex-col gap-2">
            <InputText v-model="newName" placeholder="List name (e.g. Mining)" class="w-full" :maxlength="200" autofocus @keyup.enter="createAndAdd" />
            <div class="flex justify-end gap-2">
              <Button label="Cancel" severity="secondary" text size="small" :disabled="creating" @click="showCreate = false" />
              <Button label="Create & add" icon="pi pi-check" size="small" :loading="creating" :disabled="!newName.trim()" @click="createAndAdd" />
            </div>
          </div>
        </div>
      </template>
    </div>
  </Dialog>
</template>
