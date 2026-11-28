<script setup lang="ts">
  import type { ComponentGateEntryDto, ComponentGateListDto } from '~/types';
  import { SRS_TIER_CLASSES } from '~/utils/kanjiSrsControl';
  import { pluralise } from '~/utils/pluralise';

  const visible = defineModel<boolean>('visible', { default: false });

  const kanjiApi = useKanjiSrsApi();

  const list = ref<ComponentGateListDto | null>(null);
  const loadState = ref<'idle' | 'loading' | 'loaded' | 'failed'>('idle');
  let requestId = 0;

  const load = async () => {
    const id = ++requestId;
    loadState.value = 'loading';
    try {
      const result = await kanjiApi.getComponentGate();
      if (id !== requestId) return;
      list.value = result;
      loadState.value = 'loaded';
    } catch {
      if (id !== requestId) return;
      loadState.value = 'failed';
    }
  };

  watch(visible, (open) => {
    if (open) void load();
  });

  const summary = computed(() => {
    if (!list.value) return '';
    const { lockedWords, totalComponents } = list.value;
    return `${lockedWords} new ${pluralise(lockedWords, 'word is', 'words are')} locked behind ${totalComponents} component ${pluralise(totalComponents, 'word', 'words')}.`;
  });

  function moreWords(entry: ComponentGateEntryDto): string {
    const more = entry.wordCount - entry.words.length;
    return more > 0 ? `and ${more} more` : '';
  }
</script>

<template>
  <Dialog v-model:visible="visible" modal header="Component Words for Locked Words" :draggable="false" class="w-[32rem] max-w-[calc(100vw-2rem)]">
    <div v-if="loadState === 'loading' || loadState === 'idle'" class="flex justify-center py-12">
      <i class="pi pi-spin pi-spinner text-2xl text-surface-400" aria-label="Loading the component words" />
    </div>

    <div v-else-if="loadState === 'failed'" class="flex flex-col items-center gap-3 py-6 text-center">
      <p class="m-0 text-sm text-surface-500 dark:text-surface-400">The component words did not load.</p>
      <Button label="Retry" icon="pi pi-refresh" size="small" severity="secondary" @click="load" />
    </div>

    <p v-else-if="list && list.components.length === 0" class="m-0 py-6 text-center text-sm text-surface-600 dark:text-surface-300">
      No words are locked. Every new word in the active decks is built from words that are already learned.
    </p>

    <div v-else-if="list" class="flex flex-col gap-3">
      <p class="m-0 text-sm text-surface-700 dark:text-surface-200">{{ summary }}</p>

      <ul class="m-0 flex list-none flex-col divide-y divide-surface-200 p-0 dark:divide-surface-700">
        <li v-for="entry in list.components" :key="`${entry.wordId}-${entry.readingIndex}`" class="flex items-center gap-3 py-2">
          <NuxtLink
            :to="`/vocabulary/${entry.wordId}/${entry.readingIndex}`"
            target="_blank"
            class="flex min-h-11 w-24 shrink-0 items-center justify-center rounded-md px-1 text-center text-lg text-surface-900 no-underline hover:bg-surface-100 focus-visible:outline-2 focus-visible:outline-primary-500 dark:text-surface-0 dark:hover:bg-surface-800"
            v-bind="japaneseTextAttrs(entry.text)"
            :aria-label="`Open the page of ${entry.text}`"
            >{{ entry.text }}</NuxtLink
          >
          <div class="min-w-0 flex-1">
            <div class="text-sm text-surface-900 dark:text-surface-0">
              <span v-bind="japaneseTextAttrs(entry.words.join('、'))">{{ entry.words.join('、') }}</span>
              {{ ' ' }}
              <span v-if="moreWords(entry)" class="text-xs text-surface-600 dark:text-surface-400">{{ moreWords(entry) }}</span>
            </div>
            <div class="text-xs" :class="entry.state === 'learning' ? SRS_TIER_CLASSES.learning : 'text-surface-600 dark:text-surface-400'">
              {{ entry.state === 'learning' ? 'Learning' : 'Not started' }}
            </div>
          </div>
        </li>
      </ul>

      <p v-if="list.totalComponents > list.components.length" class="m-0 text-xs text-surface-600 dark:text-surface-400">
        Showing the first {{ list.components.length }} of {{ list.totalComponents }} component words.
      </p>
    </div>
  </Dialog>
</template>
