<script setup lang="ts">
  import { storeToRefs } from 'pinia';
  import type { Kanji } from '~/types';
  import { useJitenStore } from '~/stores/jitenStore';
  import type { WritingKanji } from '~/utils/kanjiWriting/reference';
  import type { BoxResult, LearnStep } from '~/utils/kanjiWriting/session';

  const props = defineProps<{
    kanji: WritingKanji;
    /** Following the stroke order is left out for a kanji without stroke data. */
    steps: LearnStep[];
    /** "Kanji 1 of 2" when several kanji are learned in a row. */
    position: string | null;
  }>();

  const emit = defineEmits<{ done: [] }>();

  const MAX_WORDS = 3;
  const TITLES: Record<LearnStep, string> = {
    meet: 'Learn the kanji',
    watch: 'Follow the stroke order',
    trace: 'Trace it',
    write: 'Write it from memory',
  };

  const { kanjiStrokeSpeed } = storeToRefs(useJitenStore());

  const prompt = computed(() => props.kanji.prompt);
  const drawnSteps = props.kanji.prompt.reference ? props.steps : props.steps.filter((s) => s !== 'watch');
  const { meaningsOf } = useKanjiKeywords();
  const meanings = computed(() => meaningsOf(prompt.value.character, prompt.value.meanings).join(', '));
  const writing = useWritingAttempt();

  const stepIndex = ref(0);
  const step = computed(() => drawnSteps[stepIndex.value]!);
  const last = computed(() => stepIndex.value === drawnSteps.length - 1);

  const { data: detail } = useApiFetch<Kanji>(() => `kanji/${encodeURIComponent(prompt.value.character)}`, { immediate: props.steps.includes('meet') });
  const playKey = ref(1);
  const finished = shallowRef<BoxResult | null>(null);
  const primary = ref<{ $el: HTMLElement } | null>(null);

  const components = computed(() => detail.value?.components ?? []);
  const words = computed(() => (detail.value?.topWords ?? []).slice(0, MAX_WORDS));

  const focusForward = () => nextTick(() => primary.value?.$el.focus());

  const openStep = () => {
    finished.value = null;
    if (step.value === 'trace') writing.openTrace(props.kanji);
    else if (step.value === 'write') writing.open(props.kanji, 'strict');
    else writing.close();
  };
  openStep();

  const finish = (result: BoxResult) => {
    finished.value = result;
    focusForward();
  };

  const go = (index: number) => {
    stepIndex.value = index;
    openStep();
    playKey.value++;
    focusForward();
  };

  const FORWARD = {
    done: { label: 'Done', icon: 'pi pi-arrow-right' },
    next: { label: 'Next', icon: 'pi pi-arrow-right' },
  };

  const answerPending = computed(() => step.value === 'write' && !prompt.value.reference && !finished.value);
  const forwardAction = computed<keyof typeof FORWARD>(() => (last.value ? 'done' : 'next'));

  const forward = () => {
    if (last.value) emit('done');
    else go(stepIndex.value + 1);
  };
</script>

<template>
  <section class="flex flex-col gap-3" :aria-label="`Learn ${prompt.character}`">
    <header class="flex items-baseline justify-between gap-2">
      <h2 class="m-0 text-lg font-semibold">{{ TITLES[step] }}</h2>
      <p class="m-0 text-sm tabular-nums text-surface-600 dark:text-surface-300">
        <template v-if="position">{{ position }}<template v-if="drawnSteps.length > 1">, </template></template>
        <template v-if="drawnSteps.length > 1">step {{ stepIndex + 1 }} of {{ drawnSteps.length }}</template>
      </p>
    </header>

    <div class="learn-body mx-auto flex w-full flex-col gap-3">
      <div
        v-if="step === 'meet'"
        class="flex flex-col gap-4 rounded-lg border border-surface-300 bg-surface-0 p-4 dark:border-surface-600 dark:bg-surface-900"
      >
        <div class="flex items-center gap-4">
          <p class="m-0 text-7xl leading-none" lang="ja">{{ prompt.character }}</p>
          <div class="flex min-w-0 flex-col gap-1">
            <p class="m-0 text-lg font-medium">{{ meanings || 'No meaning listed' }}</p>
            <KanjiPracticeReadings :prompt="prompt" aligned class="flex flex-col gap-0.5" />
          </div>
        </div>

        <KanjiNote :character="prompt.character" :dictionary-meaning="prompt.meanings[0]" editable hide-keyword />

        <div v-if="components.length" class="flex flex-col gap-1">
          <h3 class="m-0 text-sm font-medium">Components</h3>
          <KanjiComponentTiles :components="components" :nested-radical="null" new-tab />
        </div>

        <div v-if="words.length" class="flex flex-col gap-1">
          <h3 class="m-0 text-sm font-medium">Common words</h3>
          <div class="flex flex-col">
            <KanjiWordRow v-for="word in words" :key="`${word.wordId}:${word.readingIndex}`" :word="word" compact new-tab />
          </div>
        </div>
      </div>

      <template v-else-if="step === 'watch' && prompt.reference">
        <div class="aspect-square rounded-lg border border-surface-300 bg-surface-0 dark:border-surface-600 dark:bg-surface-900">
          <KanjiStrokeOrder
            :key="playKey"
            class="h-full w-full"
            :strokes="prompt.reference"
            :character="prompt.character"
            :show-numbers="true"
            :speed="kanjiStrokeSpeed"
            :play-key="playKey"
            enlarged
          />
        </div>
        <div>
          <Button label="Replay" icon="pi pi-replay" severity="secondary" outlined @click="playKey++" />
        </div>
      </template>

      <template v-else-if="step === 'trace'">
        <p class="m-0 text-sm text-surface-700 dark:text-surface-200">
          {{ prompt.reference ? 'Trace each stroke in order, starting at the dot.' : 'Trace the printed kanji. Its stroke order is not available.' }}
        </p>
        <KanjiWritingPad :writing="writing" :permissive="false" :self-graded="!prompt.reference" :disabled="finished !== null" @finish="finish">
          <template #controls>
            <Button v-if="finished" label="Try Again" icon="pi pi-replay" severity="secondary" outlined @click="openStep" />
          </template>
        </KanjiWritingPad>
      </template>

      <template v-else>
        <template v-if="finished">
          <KanjiPracticeComparison :box="finished" :reference="prompt.reference" start-overlaid />
          <div>
            <Button label="Try Again" icon="pi pi-replay" severity="secondary" outlined @click="openStep" />
          </div>
        </template>
        <template v-else>
          <p class="m-0 text-sm text-surface-700 dark:text-surface-200">
            {{ meanings || prompt.character }}
          </p>
          <KanjiWritingPad :writing="writing" :permissive="false" :self-graded="!prompt.reference" :disabled="false" @finish="finish" />
        </template>
      </template>
    </div>

    <footer class="learn-body mx-auto flex w-full flex-wrap items-center gap-2">
      <Button v-if="stepIndex > 0" label="Back" icon="pi pi-arrow-left" severity="secondary" outlined @click="go(stepIndex - 1)" />
      <Button
        ref="primary"
        :label="FORWARD[forwardAction].label"
        :icon="FORWARD[forwardAction].icon"
        icon-pos="right"
        :severity="answerPending ? 'secondary' : undefined"
        @click="forward"
      />
      <Button v-if="!last" label="Skip" severity="secondary" text class="ml-auto" @click="emit('done')" />
    </footer>
  </section>
</template>

<style scoped>
  .learn-body {
    max-width: 420px;
  }
</style>
