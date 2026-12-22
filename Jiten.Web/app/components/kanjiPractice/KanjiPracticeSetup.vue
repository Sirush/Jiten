<script setup lang="ts">
  import { useAuthStore } from '~/stores/authStore';
  import type { KanjiWritingDeck } from '~/types';
  import type { PracticeMode, PracticeOrder, PromptKind } from '~/utils/kanjiWriting/session';
  import {
    isWordSource,
    localSourceCharacters,
    MAX_SET_COUNT,
    practiceGroupOptions,
    practiceSourceOptions,
  } from '~/utils/kanjiWriting/sources';

  defineProps<{ loading: boolean; error: string | null }>();
  const emit = defineEmits<{ start: [] }>();

  const auth = useAuthStore();
  const { $api } = useNuxtApp();
  const localiseTitle = useLocaliseTitle();
  const { setup, field } = useKanjiPracticeSetup();
  const source = field('source');
  const group = field('group');
  const groupTo = field('groupTo');
  const showPreview = field('showPreview');
  const customText = field('customText');
  const deckId = field('deckId');
  const includeUnknown = field('includeUnknown');
  const count = field('count');
  const order = field('order');
  const promptKind = field('promptKind');
  const mode = field('mode');
  const learnFirst = field('learnFirst');

  const sourceOptions = computed(() => practiceSourceOptions.filter((o) => !o.signedInOnly || auth.isAuthenticated));
  const groupOptions = computed(() => practiceGroupOptions(source.value));
  const groupToOptions = computed(() => groupOptions.value.slice(Math.max(0, groupOptions.value.findIndex((o) => o.value === group.value))));
  const wordSource = computed(() => isWordSource(source.value));
  const orderOptions = computed<{ label: string; value: PracticeOrder }[]>(() => [
    { label: 'Random', value: 'random' },
    { label: wordSource.value ? 'Most Frequent' : 'List Order', value: 'source' },
  ]);
  const modeOptions: { label: string; value: PracticeMode; note: string }[] = [
    { label: 'Strict', value: 'strict', note: 'Draw a stroke and get immediate feedback. Must follow the standard order and direction.' },
    { label: 'Permissive', value: 'permissive', note: 'Draw the whole kanji, then get feedback on each stroke.' },
    { label: 'Self-graded', value: 'selfGraded', note: 'Draw the whole kanji, then grade it yourself against the model. Always used for kanji without stroke data.' },
    { label: 'Paper', value: 'paper', note: 'Get the prompt and write it on paper, then fully self-assess.' },
  ];
  const promptOptions = computed<{ label: string; value: PromptKind; note: string }[]>(() => [
    { label: 'Sentence', value: 'sentence', note: 'A sentence with the target word in kana.' },
    { label: 'Word', value: 'word', note: 'A single word with the reading and meaning.' },
    ...(wordSource.value ? [] : [{ label: 'Meaning', value: 'meaning' as const, note: 'The meanings and readings of the kanji alone.' }]),
  ]);

  const decks = ref<KanjiWritingDeck[] | null>(null);
  const decksFailed = ref(false);
  const deckOptions = computed(() => (decks.value ?? []).map((deck) => ({ label: localiseTitle(deck), value: deck.deckId })));

  const loadDecks = async () => {
    decksFailed.value = false;
    try {
      decks.value = await $api<KanjiWritingDeck[]>('kanji/writing/decks');
      if (!decks.value.some((deck) => deck.deckId === deckId.value)) deckId.value = decks.value[0]?.deckId ?? null;
    } catch {
      decksFailed.value = true;
    }
  };

  watch(
    [source, sourceOptions, group],
    () => {
      if (!sourceOptions.value.some((o) => o.value === source.value)) source.value = 'jlpt';
      if (groupOptions.value.length > 0 && !groupOptions.value.some((o) => o.value === group.value)) {
        group.value = groupOptions.value[0]!.value;
      }
      if (!promptOptions.value.some((o) => o.value === promptKind.value)) promptKind.value = 'sentence';
      if (source.value === 'deck' && decks.value === null) loadDecks();
    },
    { immediate: true }
  );

  watch(group, (now, before) => {
    if (groupTo.value === before) groupTo.value = now;
  });
  watch(
    [group, groupTo, groupToOptions],
    () => {
      if (groupToOptions.value.length > 0 && !groupToOptions.value.some((o) => o.value === groupTo.value)) groupTo.value = group.value;
    },
    { immediate: true }
  );

  const localCharacters = computed(() =>
    localSourceCharacters({ source: source.value, group: group.value, groupTo: groupTo.value, customText: customText.value })
  );
  const localCount = computed(() => localCharacters.value?.length ?? null);
  const previewText = computed(() => localCharacters.value?.join('') ?? '');
  const customEmpty = computed(() => setup.value.source === 'custom' && localCount.value === 0);

  const deckMissing = computed(() => setup.value.source === 'deck' && setup.value.deckId === null);

  const sourceNote = computed(() => {
    if (setup.value.source === 'known') return 'Kanji known through the words in your vocabulary.';
    if (setup.value.source === 'words') return 'Learned words, written whole.';
    if (setup.value.source === 'deck') return decks.value?.length ? 'Words of the deck, written whole.' : null;
    if (customEmpty.value) return 'Enter at least one kanji.';
    if (localCount.value === null) return null;
    return localCount.value === 1 ? '1 kanji' : `${localCount.value} kanji`;
  });

  const setSummary = computed(() => {
    if (customEmpty.value || deckMissing.value) return null;
    const unit = wordSource.value ? 'words' : 'kanji';
    const total = localCount.value;
    const size =
      total === null ? `Up to ${setup.value.count} ${unit}` : total <= setup.value.count ? `All ${total} ${unit}` : `${setup.value.count} of ${total} ${unit}`;
    const orderText = setup.value.order === 'random' ? 'random order' : wordSource.value ? 'most frequent first' : 'list order';
    return `${size}, ${orderText}`;
  });
</script>

<template>
  <form class="flex flex-col gap-5" @submit.prevent="emit('start')">
    <div class="grid gap-5 lg:grid-cols-2 lg:gap-8">
      <div class="flex min-w-0 flex-col gap-5">
        <div class="flex flex-col gap-1.5">
          <label for="practice-source" class="text-sm font-medium">Kanji from</label>
          <Select v-model="source" input-id="practice-source" :options="sourceOptions" option-label="label" option-value="value" class="w-full" />
        </div>

        <div v-if="groupOptions.length > 1" class="grid grid-cols-2 gap-3">
          <div class="flex min-w-0 flex-col gap-1.5">
            <label for="practice-group" class="text-sm font-medium">From</label>
            <Select v-model="group" input-id="practice-group" :options="groupOptions" option-label="label" option-value="value" class="w-full" />
          </div>
          <div class="flex min-w-0 flex-col gap-1.5">
            <label for="practice-group-to" class="text-sm font-medium">To</label>
            <Select v-model="groupTo" input-id="practice-group-to" :options="groupToOptions" option-label="label" option-value="value" class="w-full" />
          </div>
        </div>

        <div v-if="setup.source === 'custom'" class="flex flex-col gap-1.5">
          <label for="practice-custom" class="text-sm font-medium">Kanji to practice</label>
          <Textarea id="practice-custom" v-model="customText" rows="3" auto-resize placeholder="日月火水木金土" lang="ja" class="w-full" />
        </div>

        <template v-if="setup.source === 'deck'">
          <Message v-if="decksFailed" severity="error" :closable="false">
            <div class="flex flex-wrap items-center gap-2">
              <span>Could not load the decks.</span>
              <Button label="Try Again" size="small" severity="secondary" outlined @click="loadDecks" />
            </div>
          </Message>
          <p v-else-if="decks && decks.length === 0" class="m-0 text-sm text-surface-700 dark:text-surface-200">
            No media deck in the study decks yet. Add one from a media page to practice its words.
          </p>
          <div v-else class="flex flex-col gap-3">
            <div class="flex flex-col gap-1.5">
              <label for="practice-deck" class="text-sm font-medium">Deck</label>
              <Select
                v-model="deckId"
                input-id="practice-deck"
                :options="deckOptions"
                option-label="label"
                option-value="value"
                :loading="decks === null"
                :filter="deckOptions.length > 8"
                placeholder="Select a deck"
                class="w-full"
              />
            </div>
            <div class="flex min-h-11 items-center gap-2">
              <Checkbox v-model="includeUnknown" input-id="practice-include-unknown" binary />
              <label for="practice-include-unknown" class="cursor-pointer text-sm">Include words not learned yet</label>
            </div>
          </div>
        </template>

        <p v-if="sourceNote" class="m-0 -mt-3 text-sm text-surface-600 dark:text-surface-300">{{ sourceNote }}</p>

        <div class="flex flex-col gap-1.5">
          <label for="practice-count" class="text-sm font-medium">{{ wordSource ? 'Words per set' : 'Kanji per set' }}</label>
          <InputNumber v-model="count" input-id="practice-count" :min="1" :max="MAX_SET_COUNT" :allow-empty="false" show-buttons class="count" />
        </div>

        <div class="flex flex-col gap-1.5">
          <span id="practice-order-label" class="text-sm font-medium">Order</span>
          <SelectButton
            v-model="order"
            :options="orderOptions"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            aria-labelledby="practice-order-label"
          />
        </div>

        <div v-if="localCharacters && localCharacters.length > 0" class="flex flex-col items-start gap-2">
          <Button
            :label="showPreview ? 'Hide kanji list' : 'Show kanji list'"
            :icon="showPreview ? 'pi pi-eye-slash' : 'pi pi-eye'"
            severity="secondary"
            outlined
            size="small"
            class="min-h-11"
            :aria-expanded="showPreview"
            aria-controls="practice-preview"
            @click="showPreview = !showPreview"
          />
          <div
            v-if="showPreview"
            id="practice-preview"
            role="region"
            aria-label="Kanji in this list"
            tabindex="0"
            lang="ja"
            class="preview w-full overflow-y-auto rounded-lg border border-surface-200 p-3 text-xl text-surface-900 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500 dark:border-surface-700 dark:text-surface-0"
          >
            {{ previewText }}
          </div>
        </div>
      </div>

      <div class="flex min-w-0 flex-col gap-5">
        <div class="flex flex-col gap-1.5">
          <span id="practice-mode-label" class="text-sm font-medium">Mode</span>
          <KanjiPracticeOptionList v-model="mode" name="practice-mode" labelledby="practice-mode-label" :options="modeOptions" />
        </div>

        <div class="flex flex-col gap-1.5">
          <span id="practice-prompt-label" class="text-sm font-medium">Prompt</span>
          <KanjiPracticeOptionList v-model="promptKind" name="practice-prompt" labelledby="practice-prompt-label" :options="promptOptions" />
        </div>

        <div class="flex flex-col gap-1">
          <div class="flex min-h-11 items-center gap-2">
            <Checkbox v-model="learnFirst" input-id="practice-learn-first" binary />
            <label for="practice-learn-first" class="cursor-pointer text-sm font-medium">Learn each kanji first</label>
          </div>
          <p class="m-0 text-sm text-surface-600 dark:text-surface-300">
            Preview the kanji with its stroke order before you start writing it.
          </p>
        </div>
      </div>
    </div>

    <Message v-if="error" severity="error" :closable="false">{{ error }}</Message>

    <div class="flex flex-col gap-3 border-t border-surface-200 pt-4 sm:flex-row sm:items-center sm:justify-between dark:border-surface-700">
      <p class="summary m-0 text-sm text-surface-700 dark:text-surface-200">{{ setSummary }}</p>
      <Button type="submit" label="Start" icon="pi pi-pencil" class="w-full sm:w-auto" :loading="loading" :disabled="customEmpty || deckMissing" />
    </div>
  </form>
</template>

<style scoped>
  .preview {
    max-height: 11rem;
    line-height: 1.8125rem;
    letter-spacing: 0.375rem;
    line-break: anywhere;
  }

  .count {
    width: 8rem;
  }

  .count :deep(input) {
    width: 100%;
  }

  .summary {
    min-height: 1.25rem;
  }
</style>
