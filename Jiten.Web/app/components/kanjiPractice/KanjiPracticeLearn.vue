<script setup lang="ts">
  import { storeToRefs } from 'pinia';
  import type { Kanji, KanjiWritingPrompt } from '~/types';
  import { useJitenStore } from '~/stores/jitenStore';
  import type { Stroke } from '~/utils/kanjiWriting/geometry';
  import type { LearnStep } from '~/utils/kanjiWriting/session';

  const props = defineProps<{
    prompt: KanjiWritingPrompt;
    steps: LearnStep[];
    /** "Kanji 1 of 2" when several kanji are learned in a row. */
    position: string | null;
  }>();

  const emit = defineEmits<{ done: [] }>();

  const MAX_WORDS = 3;
  const TITLES: Record<LearnStep, string> = {
    meet: 'Meet the Kanji',
    watch: 'Watch the Strokes',
    write: 'Write From Memory',
  };

  const { $api } = useNuxtApp();
  const convertToRuby = useConvertToRuby();
  const { kanjiStrokeSpeed } = storeToRefs(useJitenStore());

  const stepIndex = ref(0);
  const step = computed(() => props.steps[stepIndex.value]!);
  const last = computed(() => stepIndex.value === props.steps.length - 1);

  const detail = ref<Kanji | null>(null);
  const playKey = ref(1);
  const strokes = shallowRef<Stroke[]>([]);
  const compared = ref(false);
  const primary = ref<{ $el: HTMLElement } | null>(null);

  const components = computed(() => detail.value?.components ?? []);
  const words = computed(() => (detail.value?.topWords ?? []).slice(0, MAX_WORDS));

  onMounted(async () => {
    if (!props.steps.includes('meet')) return;
    try {
      detail.value = await $api<Kanji>(`kanji/${encodeURIComponent(props.prompt.character)}`);
    } catch {
      detail.value = null;
    }
  });

  const go = (index: number) => {
    stepIndex.value = index;
    strokes.value = [];
    compared.value = false;
    playKey.value++;
    nextTick(() => primary.value?.$el.focus());
  };

  const FORWARD = {
    compare: { label: 'Compare', icon: 'pi pi-clone' },
    done: { label: 'Done', icon: 'pi pi-arrow-right' },
    next: { label: 'Next', icon: 'pi pi-arrow-right' },
  };

  const forwardAction = computed<keyof typeof FORWARD>(() => {
    if (step.value === 'write' && !compared.value && strokes.value.length > 0) return 'compare';
    return last.value ? 'done' : 'next';
  });

  const forward = () => {
    if (forwardAction.value === 'compare') compared.value = true;
    else if (forwardAction.value === 'done') emit('done');
    else go(stepIndex.value + 1);
  };

  const tryAgain = () => {
    strokes.value = [];
    compared.value = false;
  };
</script>

<template>
  <section class="flex flex-col gap-3" :aria-label="`Learn ${prompt.character}`">
    <header class="flex items-baseline justify-between gap-2">
      <h2 class="m-0 text-lg font-semibold">{{ TITLES[step] }}</h2>
      <p class="m-0 text-sm tabular-nums text-surface-600 dark:text-surface-300">
        <template v-if="position">{{ position }}, </template>step {{ stepIndex + 1 }} of {{ steps.length }}
      </p>
    </header>

    <div class="learn-body mx-auto flex w-full flex-col gap-3">
      <template v-if="step === 'meet'">
        <div class="flex items-center gap-4">
          <p class="m-0 text-7xl leading-none" lang="ja">{{ prompt.character }}</p>
          <div class="flex min-w-0 flex-col gap-1">
            <p class="m-0 text-lg font-medium">{{ prompt.meanings.join(', ') || 'No meaning listed' }}</p>
            <KanjiPracticeReadings :prompt="prompt" aligned class="flex flex-col gap-0.5" />
          </div>
        </div>

        <div v-if="components.length" class="flex flex-col gap-1">
          <h3 class="m-0 text-sm font-medium">Components</h3>
          <ul class="m-0 flex list-none flex-wrap gap-x-4 gap-y-1 p-0">
            <li v-for="component in components" :key="component.character" class="flex items-baseline gap-1.5">
              <span class="text-2xl" lang="ja">{{ component.character }}</span>
              <span v-if="component.meaning" class="text-sm text-surface-700 dark:text-surface-200">{{ component.meaning }}</span>
            </li>
          </ul>
        </div>

        <div v-if="words.length" class="flex flex-col gap-1">
          <h3 class="m-0 text-sm font-medium">Common words</h3>
          <ul class="m-0 flex list-none flex-col gap-1 p-0">
            <li v-for="word in words" :key="`${word.wordId}:${word.readingIndex}`" class="flex items-baseline gap-2">
              <span class="shrink-0 text-xl" lang="ja" v-html="convertToRuby(word.readingFurigana)" />
              <span v-if="word.mainDefinition" class="truncate text-sm text-surface-700 dark:text-surface-200">{{ word.mainDefinition }}</span>
            </li>
          </ul>
        </div>
      </template>

      <template v-else-if="step === 'watch'">
        <div class="aspect-square rounded-lg border border-surface-300 bg-surface-0 dark:border-surface-600 dark:bg-surface-900">
          <KanjiStrokeOrder
            :key="playKey"
            class="h-full w-full"
            :strokes="prompt.reference"
            :character="prompt.character"
            :show-numbers="true"
            :speed="kanjiStrokeSpeed"
            :play-key="playKey"
          />
        </div>
        <div>
          <Button label="Replay" icon="pi pi-replay" severity="secondary" outlined @click="playKey++" />
        </div>
      </template>

      <template v-else>
        <div v-if="compared" class="grid grid-cols-2 gap-3">
          <figure class="m-0">
            <KanjiPracticeModel :label="`Your writing of ${prompt.character} over the model`" :ink="strokes" :underlay-paths="prompt.reference.paths" />
            <figcaption class="mt-1 text-center text-xs text-surface-600 dark:text-surface-300">Your writing over the model</figcaption>
          </figure>
          <figure class="m-0">
            <KanjiPracticeModel :label="`Model of ${prompt.character} with numbered strokes`" :reference="prompt.reference" />
            <figcaption class="mt-1 text-center text-xs text-surface-600 dark:text-surface-300">Model</figcaption>
          </figure>
        </div>
        <template v-else>
          <p class="m-0 text-sm text-surface-700 dark:text-surface-200">
            {{ prompt.meanings.join(', ') || prompt.character }}
          </p>
          <KanjiPracticeCanvas
            :accepted-paths="[]"
            :hint="null"
            :own-ink="[]"
            :free-strokes="strokes"
            :disabled="false"
            @stroke="strokes = [...strokes, $event]"
          />
        </template>
        <div class="flex flex-wrap gap-2">
          <Button v-if="compared" label="Try Again" icon="pi pi-replay" severity="secondary" outlined @click="tryAgain" />
          <template v-else>
            <Button label="Undo" icon="pi pi-undo" severity="secondary" outlined :disabled="strokes.length === 0" @click="strokes = strokes.slice(0, -1)" />
            <Button label="Clear" icon="pi pi-eraser" severity="secondary" outlined :disabled="strokes.length === 0" @click="strokes = []" />
          </template>
        </div>
      </template>
    </div>

    <footer class="learn-body mx-auto flex w-full flex-wrap items-center gap-2">
      <Button v-if="stepIndex > 0" label="Back" icon="pi pi-arrow-left" severity="secondary" outlined @click="go(stepIndex - 1)" />
      <Button ref="primary" :label="FORWARD[forwardAction].label" :icon="FORWARD[forwardAction].icon" icon-pos="right" @click="forward" />
      <Button v-if="!last" label="Skip" severity="secondary" text class="ml-auto" @click="emit('done')" />
    </footer>
  </section>
</template>

<style scoped>
  .learn-body {
    max-width: 420px;
  }
</style>
