<script setup lang="ts">
  import { useAuthStore } from '~/stores/authStore';
  import type { PracticeOrder, PromptKind } from '~/utils/kanjiWriting/session';
  import type { WritingMode } from '~/utils/kanjiWriting/tolerance';
  import { localSourceCharacters, MAX_PRACTICE_COUNT, PRACTICE_COUNTS, practiceGroupOptions, practiceSourceOptions } from '~/utils/kanjiWriting/sources';

  defineProps<{ loading: boolean; error: string | null }>();
  const emit = defineEmits<{ start: [] }>();

  const auth = useAuthStore();
  const { setup, field } = useKanjiPracticeSetup();
  const source = field('source');
  const group = field('group');
  const customText = field('customText');
  const count = field('count');
  const order = field('order');
  const promptKind = field('promptKind');
  const mode = field('mode');

  const sourceOptions = computed(() => practiceSourceOptions.filter((o) => !o.signedInOnly || auth.isAuthenticated));
  const groupOptions = computed(() => practiceGroupOptions(setup.value.source));
  const countOptions = PRACTICE_COUNTS.map((count) => ({ label: String(count), value: count }));
  const orderOptions: { label: string; value: PracticeOrder }[] = [
    { label: 'Random', value: 'random' },
    { label: 'List Order', value: 'source' },
  ];
  const modeOptions: { label: string; value: WritingMode }[] = [
    { label: 'Strict', value: 'strict' },
    { label: 'Permissive', value: 'permissive' },
  ];
  const promptOptions: { label: string; value: PromptKind }[] = [
    { label: 'Word', value: 'word' },
    { label: 'Meaning', value: 'meaning' },
  ];

  watch(
    [() => setup.value.source, sourceOptions],
    () => {
      if (!sourceOptions.value.some((o) => o.value === source.value)) source.value = 'jlpt';
      if (groupOptions.value.length > 0 && !groupOptions.value.some((o) => o.value === group.value)) {
        group.value = groupOptions.value[0]!.value;
      }
    },
    { immediate: true }
  );

  const localCount = computed(() => localSourceCharacters(setup.value)?.length ?? null);
  const customEmpty = computed(() => setup.value.source === 'custom' && localCount.value === 0);

  const sourceNote = computed(() => {
    if (setup.value.source === 'known') return 'Kanji known through the words in your vocabulary.';
    if (customEmpty.value) return 'Enter at least one kanji.';
    if (localCount.value === null) return null;
    return localCount.value === 1 ? '1 kanji' : `${localCount.value} kanji`;
  });
</script>

<template>
  <form class="flex flex-col gap-5" @submit.prevent="emit('start')">
    <div class="flex flex-col gap-3 sm:flex-row">
      <div class="flex flex-1 flex-col gap-1.5">
        <label for="practice-source" class="text-sm font-medium">Kanji from</label>
        <Select v-model="source" input-id="practice-source" :options="sourceOptions" option-label="label" option-value="value" class="w-full" />
      </div>
      <div v-if="groupOptions.length > 1" class="flex flex-1 flex-col gap-1.5">
        <label for="practice-group" class="text-sm font-medium">Level</label>
        <Select v-model="group" input-id="practice-group" :options="groupOptions" option-label="label" option-value="value" class="w-full" />
      </div>
    </div>

    <div v-if="setup.source === 'custom'" class="flex flex-col gap-1.5">
      <label for="practice-custom" class="text-sm font-medium">Kanji to practise</label>
      <Textarea id="practice-custom" v-model="customText" rows="3" auto-resize placeholder="日月火水木金土" lang="ja" class="w-full" />
    </div>

    <p v-if="sourceNote" class="m-0 -mt-3 text-sm text-surface-600 dark:text-surface-300">{{ sourceNote }}</p>

    <div class="flex flex-col gap-1.5">
      <span id="practice-count-label" class="text-sm font-medium">Kanji per set</span>
      <SelectButton
        v-model="count"
        :options="countOptions"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        aria-labelledby="practice-count-label"
      />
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

    <div class="flex flex-col gap-1.5">
      <span id="practice-mode-label" class="text-sm font-medium">Mode</span>
      <SelectButton
        v-model="mode"
        :options="modeOptions"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        aria-labelledby="practice-mode-label"
      />
      <p class="mode-note m-0 text-sm text-surface-600 dark:text-surface-300">
        {{
          setup.mode === 'permissive'
            ? 'The finished kanji is checked. Stroke order and direction are only noted.'
            : 'Every stroke is checked as it is drawn, in the standard order.'
        }}
      </p>
    </div>

    <div class="flex flex-col gap-1.5">
      <span id="practice-prompt-label" class="text-sm font-medium">Prompt</span>
      <SelectButton
        v-model="promptKind"
        :options="promptOptions"
        option-label="label"
        option-value="value"
        :allow-empty="false"
        aria-labelledby="practice-prompt-label"
      />
      <p class="m-0 text-sm text-surface-600 dark:text-surface-300">
        {{ setup.promptKind === 'word' ? 'A word with the kanji blanked out, its reading and its meaning.' : 'The meanings and readings of the kanji alone.' }}
      </p>
    </div>

    <Message v-if="error" severity="error" :closable="false">{{ error }}</Message>

    <div>
      <Button type="submit" label="Start" icon="pi pi-pencil" :loading="loading" :disabled="customEmpty" />
    </div>

    <p v-if="setup.source === 'custom' && (localCount ?? 0) > MAX_PRACTICE_COUNT" class="m-0 -mt-2 text-sm text-surface-600 dark:text-surface-300">
      A set holds up to {{ MAX_PRACTICE_COUNT }} kanji. The rest stay in the list for the next set.
    </p>
  </form>
</template>

<style scoped>
  @media (max-width: 480px) {
    .mode-note {
      min-height: 2.5rem;
    }
  }
</style>
