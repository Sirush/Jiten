<script setup lang="ts">
  import type { KanjiWritingSentence } from '~/types';
  import type { Stroke } from '~/utils/kanjiWriting/geometry';
  import { addFetched, canReroll, currentSentence, showNextLoaded, startRotation, type SentenceRotation } from '~/utils/kanjiWriting/sentences';
  import {
    blankedKanji,
    boxResult,
    firstAttempts,
    FULL_LEARN_STEPS,
    itemOutcome,
    kanjiToLearn,
    nextOpenBox,
    parseKanjiList,
    passedCount,
    PRACTICE_STEPS,
    type BoxResult,
    type ItemResult,
    type LearnStep,
    type PracticeMode,
    type WritingItem,
  } from '~/utils/kanjiWriting/session';
  import type { CarriedMistakes } from '~/utils/kanjiWriting/writer';
  import { isTypingTarget } from '~/utils/keyboard';

  useSeoMeta({
    title: 'Kanji Writing Practice',
    description:
      'Write kanji from memory and have the shape or the stroke order checked. Pick kanji by JLPT level, school grade, Kanken level, or your own list.',
  });

  const SESSION_QUERY = 'session';

  const route = useRoute();
  const router = useRouter();
  const { $api } = useNuxtApp();
  const { setup, field } = useKanjiPracticeSetup();
  const showInk = field('showInk');
  const set = useKanjiPracticeSet();
  const { kanji, items, upcomingCount } = set;
  const writing = useWritingAttempt();
  const { view, feedback } = writing;

  const phase = ref<'setup' | 'test' | 'summary'>('setup');
  const advancing = ref(false);
  const advanceFailed = ref(false);
  const results = shallowRef<ItemResult[]>([]);
  const itemIndex = ref(0);
  const boxIndex = ref(0);
  const boxResults = shallowRef<(BoxResult | undefined)[]>([]);
  const rewritten = new Map<number, CarriedMistakes>();
  const sentenceMode = ref(false);
  const sentences = ref(new Map<string, SentenceRotation>());
  const mode = ref<PracticeMode>('strict');
  const paperRevealed = ref(false);
  const learning = ref<{ characters: string[]; index: number; steps: LearnStep[] } | null>(null);
  const learned = new Set<string>();

  const canvas = ref<{ showRejected: (stroke: Stroke) => void } | null>(null);
  const nextButton = ref<{ $el: HTMLElement } | null>(null);
  const gotItButton = ref<{ $el: HTMLElement } | null>(null);

  const item = computed(() => items.value[itemIndex.value] ?? null);
  const activeCharacter = computed(() => item.value?.boxes[boxIndex.value]?.character ?? null);
  const itemPrompt = computed(() => (item.value ? (kanji.value.get(item.value.boxes[0]!.character)?.prompt ?? null) : null));
  const currentResult = computed(() => results.value[itemIndex.value] ?? null);
  const resultShown = computed(() => currentResult.value !== null);
  const rotation = computed(() => (item.value ? sentences.value.get(item.value.key) : undefined));
  const scored = computed(() => firstAttempts(results.value));
  const comesBack = computed(() => !!currentResult.value && !currentResult.value.item.retry && itemOutcome(currentResult.value) === 'fail');
  const learningPrompt = computed(() => (learning.value ? (kanji.value.get(learning.value.characters[learning.value.index]!)?.prompt ?? null) : null));
  const boxInks = computed(() => (item.value ? item.value.boxes.map((_, i) => boxResults.value[i]?.ink) : []));
  const severalBoxes = computed(() => mode.value !== 'paper' && set.hasWords.value);

  const openBox = (index: number) => {
    boxIndex.value = index;
    const character = item.value?.boxes[index]?.character;
    writing.open(character ? kanji.value.get(character) : undefined, mode.value, rewritten.get(index));
  };

  const fetchSentences = async (target: WritingItem, exclude: number[]): Promise<KanjiWritingSentence[]> => {
    if (!target.word) return [];
    try {
      return await $api<KanjiWritingSentence[]>('kanji/writing/sentences', {
        query: {
          wordId: target.word.wordId,
          readingIndex: target.word.readingIndex,
          kanji: blankedKanji(target),
          deckId: set.deckId.value ?? undefined,
          exclude: exclude.length ? exclude.join(',') : undefined,
        },
      });
    } catch {
      return [];
    }
  };

  const loadSentences = async (target: WritingItem | undefined) => {
    if (!sentenceMode.value || !target?.word || sentences.value.has(target.key)) return;
    sentences.value.set(target.key, { list: [], index: 0, exhausted: true, loading: true });
    sentences.value.set(target.key, startRotation(await fetchSentences(target, [])));
  };

  const reroll = async () => {
    const target = item.value;
    const current = rotation.value;
    if (!target || !current || current.loading || resultShown.value || !canReroll(current)) return;
    if (showNextLoaded(current)) return;

    current.loading = true;
    const fetched = await fetchSentences(
      target,
      current.list.map((s) => s.sentenceId)
    );
    current.loading = false;
    addFetched(current, fetched);
  };

  const openItem = (index: number) => {
    itemIndex.value = index;
    boxResults.value = [];
    rewritten.clear();
    paperRevealed.value = false;
    openBox(0);
    loadSentences(items.value[index]);
    loadSentences(items.value[index + 1]);
    set.loadAheadOf(index);

    const opened = items.value[index];
    const toLearn = opened && setup.value.learnFirst && !opened.retry ? kanjiToLearn(opened, learned) : [];
    learning.value = toLearn.length > 0 ? { characters: toLearn, index: 0, steps: FULL_LEARN_STEPS } : null;
  };

  const practice = (character: string) => {
    learning.value = { characters: [character], index: 0, steps: PRACTICE_STEPS };
  };

  const finishLearning = () => {
    const current = learning.value;
    if (!current) return;
    learned.add(current.characters[current.index]!);
    learning.value = current.index < current.characters.length - 1 ? { ...current, index: current.index + 1 } : null;
  };

  /** Opens the first item of a set the loader has just made ready. */
  const run = async (ready: Promise<boolean>) => {
    if (!(await ready)) {
      phase.value = 'setup';
      return;
    }
    results.value = [];
    advanceFailed.value = false;
    mode.value = setup.value.mode;
    sentenceMode.value = setup.value.promptKind === 'sentence';
    sentences.value = new Map();
    await loadSentences(items.value[0]);
    openItem(0);
    phase.value = 'test';
  };

  const queryWithoutSession = () => Object.fromEntries(Object.entries(route.query).filter(([key]) => key !== SESSION_QUERY));

  /** Starting from setup pushes a history entry so the browser's back button returns to setup. */
  const start = async () => {
    await run(set.start());
    if (phase.value === 'test' && !route.query[SESSION_QUERY]) router.push({ query: { ...route.query, [SESSION_QUERY]: '1' } });
  };
  const retryMissed = () => run(set.restart(scored.value.filter((r) => itemOutcome(r) === 'fail').map((r) => r.item)));

  const resetToSetup = () => {
    phase.value = 'setup';
    writing.close();
    learning.value = null;
  };

  const backToSetup = () => {
    if (route.query[SESSION_QUERY]) {
      router.back();
      return;
    }
    resetToSetup();
    if (route.query.characters) router.replace({ query: {} });
  };

  /** A session lives only in memory, so a session entry reached by reload or forward falls back to setup. */
  watch(
    () => route.query[SESSION_QUERY],
    (marked) => {
      if (!marked && phase.value !== 'setup') resetToSetup();
      else if (marked && phase.value === 'setup') router.replace({ query: queryWithoutSession() });
    }
  );

  const addResult = (boxes: BoxResult[]) => {
    results.value = [...results.value, { item: item.value!, boxes, overridden: false }];
  };

  const finishBox = (written: BoxResult) => {
    if (!item.value) return;
    const boxes = [...boxResults.value];
    boxes[boxIndex.value] = written;
    boxResults.value = boxes;

    const open = nextOpenBox(item.value.boxes.length, boxes);
    if (!written.revealed && open >= 0) {
      openBox(open);
      return;
    }

    const finished = item.value.boxes.map((box, i) => boxes[i] ?? boxResult(box.character, 'fail', { revealed: true }));
    boxResults.value = finished;
    addResult(finished);
    feedback.value = '';
    nextTick(() => nextButton.value?.$el.focus());
  };

  const reopenBox = (index: number) => {
    const written = boxResults.value[index];
    if (resultShown.value || !written || index === boxIndex.value) return;
    rewritten.set(index, { mistakes: written.mistakes, hintsUsed: written.hintsUsed });
    boxResults.value = boxResults.value.map((box, i) => (i === index ? undefined : box));
    openBox(index);
  };

  const onStroke = (stroke: Stroke) => {
    if (resultShown.value) return;
    const { result, refused } = writing.submit(stroke);
    if (refused) canvas.value?.showRejected(stroke);
    if (result) finishBox(result);
  };

  const undoStroke = () => {
    if (!resultShown.value) writing.undo();
  };

  const clearStrokes = () => {
    if (!resultShown.value) writing.clear();
  };

  const checkDrawing = () => {
    const graded = resultShown.value ? null : writing.check();
    if (graded) finishBox(graded);
  };

  const showAnswer = () => {
    if (resultShown.value) return;
    if (mode.value === 'paper') {
      paperRevealed.value = true;
      nextTick(() => gotItButton.value?.$el.focus());
      return;
    }
    const revealed = writing.reveal();
    if (revealed) finishBox(revealed);
  };

  const next = async () => {
    if (!resultShown.value || advancing.value) return;
    const shown = itemIndex.value;
    advancing.value = true;
    advanceFailed.value = false;
    try {
      while (shown >= items.value.length - 1 && set.hasMore()) await set.loadMore();
    } catch {
      advanceFailed.value = true;
      return;
    } finally {
      advancing.value = false;
    }
    if (phase.value !== 'test' || itemIndex.value !== shown) return;

    if (comesBack.value) set.retryLater(shown);
    if (shown < items.value.length - 1) openItem(shown + 1);
    else phase.value = 'summary';
  };

  const gradePaper = (passed: boolean) => {
    if (!item.value || !paperRevealed.value || resultShown.value) return;
    addResult(item.value.boxes.map((b) => boxResult(b.character, passed ? 'pass' : 'fail')));
    next();
  };

  const setOverride = (overridden: boolean) => {
    results.value = results.value.map((result, i) => (i === results.value.length - 1 ? { ...result, overridden } : result));
  };

  const shortcutsActive = () => phase.value === 'test' && !learning.value;

  useCheckKeyboard(shortcutsActive, () => ({
    Escape: clearStrokes,
    h: showAnswer,
    r: reroll,
    g: () => gradePaper(true),
    m: () => gradePaper(false),
    Enter: () => {
      if (resultShown.value) next();
      else if (mode.value !== 'paper') checkDrawing();
      else if (paperRevealed.value) gradePaper(true);
      else showAnswer();
    },
  }));

  /** A held Enter must not click the button a shortcut has just focused, or it grades and skips the result unseen. */
  const onKeydown = (event: KeyboardEvent) => {
    if (!shortcutsActive() || event.altKey || isTypingTarget(event.target)) return;

    if (event.repeat && event.key === 'Enter') {
      event.preventDefault();
    } else if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'z') {
      event.preventDefault();
      undoStroke();
    }
  };

  onMounted(async () => {
    window.addEventListener('keydown', onKeydown);

    if (route.query[SESSION_QUERY]) await router.replace({ query: queryWithoutSession() });
    const requested = typeof route.query.characters === 'string' ? parseKanjiList(route.query.characters) : [];
    if (requested.length > 0) run(set.startKanji(requested));
  });
  onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown));
</script>

<template>
  <div class="mx-auto flex w-full max-w-5xl flex-col gap-3 px-4 py-3 sm:gap-4 sm:py-4">
    <div v-if="phase !== 'test'">
      <h1 class="m-0 text-2xl font-bold">Kanji Writing Practice</h1>
      <p class="m-0 text-sm text-surface-600 dark:text-surface-300">Write each kanji from memory and have it checked.</p>
    </div>

    <Card v-if="phase === 'setup'">
      <template #content>
        <KanjiPracticeSetup :loading="set.loading.value" :error="set.error.value" @start="start" />
      </template>
    </Card>

    <template v-else-if="phase === 'test' && item && itemPrompt">
      <div class="flex items-center justify-between gap-2">
        <p class="m-0 text-sm tabular-nums text-surface-700 dark:text-surface-200" aria-live="off">
          <span class="font-semibold">{{ itemIndex + 1 }} / {{ items.length + upcomingCount }}</span>
          <span class="ml-3 text-surface-600 dark:text-surface-300">{{ passedCount(scored) }} passed</span>
          <span v-if="item.retry" class="ml-3 font-medium text-amber-700 dark:text-amber-400">Once more</span>
        </p>
        <Button label="End Set" icon="pi pi-times" size="small" severity="secondary" text @click="backToSetup" />
      </div>

      <KanjiPracticeLearn
        v-if="learning && learningPrompt"
        :key="`${learning.characters[learning.index]}:${learning.steps.length}`"
        :prompt="learningPrompt"
        :steps="learning.steps"
        :position="learning.characters.length > 1 ? `Kanji ${learning.index + 1} of ${learning.characters.length}` : null"
        @done="finishLearning"
      />

      <KanjiPracticePrompt
        v-else
        class="prompt"
        :item="item"
        :prompt="itemPrompt"
        :active-box="resultShown || mode === 'paper' ? -1 : boxIndex"
        :thumbnails="mode !== 'paper'"
        :class="{ 'with-sentence': sentenceMode, 'with-boxes': severalBoxes }"
        :inks="boxInks"
        :answer-shown="resultShown || paperRevealed"
        :sentence="currentSentence(rotation)"
        :can-reroll="canReroll(rotation)"
        :rerolling="rotation?.loading ?? false"
        @reroll="reroll"
        @reopen="reopenBox"
      />

      <div v-if="!learning" class="stage mx-auto flex w-full flex-col gap-3">
        <template v-if="currentResult">
          <KanjiPracticeResult :key="itemIndex" :result="currentResult" :kanji="kanji" @override="setOverride" @practice="practice" />
          <div>
            <Button
              ref="nextButton"
              :label="itemIndex < items.length - 1 || upcomingCount > 0 || comesBack ? 'Next' : 'Finish'"
              :loading="advancing"
              icon="pi pi-arrow-right"
              icon-pos="right"
              class="w-full sm:w-auto"
              @click="next"
            />
            <p v-if="advanceFailed" role="alert" class="m-0 mt-2 text-sm text-red-700 dark:text-red-400">
              Could not load the next kanji. Check the connection and try again.
            </p>
          </div>
        </template>

        <template v-else-if="mode === 'paper'">
          <template v-if="paperRevealed">
            <ul class="m-0 flex list-none flex-wrap justify-center gap-3 p-0">
              <li v-for="(box, i) in item.boxes" :key="i" class="paper-model">
                <KanjiPracticeModel :label="`Model of ${box.character} with numbered strokes`" :reference="kanji.get(box.character)?.prompt.reference" />
              </li>
            </ul>
            <div class="flex flex-wrap gap-2">
              <Button ref="gotItButton" label="Got It" icon="pi pi-check" class="flex-1" @click="gradePaper(true)" />
              <Button label="Missed" icon="pi pi-times" severity="secondary" outlined class="flex-1" @click="gradePaper(false)" />
            </div>
          </template>
          <template v-else>
            <p class="m-0 text-sm text-surface-700 dark:text-surface-200">Write it on paper, then compare with the model.</p>
            <Button label="Show Answer" icon="pi pi-eye" class="w-full" @click="showAnswer" />
          </template>
        </template>

        <template v-else-if="activeCharacter">
          <KanjiPracticeCanvas
            ref="canvas"
            :accepted-paths="view.acceptedPaths"
            :hint="view.hint"
            :own-ink="showInk ? view.ownInk : []"
            :free-strokes="view.freeStrokes"
            :disabled="resultShown"
            @stroke="onStroke"
          />
          <Button v-if="mode === 'permissive'" label="Check" icon="pi pi-check" class="w-full" :disabled="view.strokeCount === 0" @click="checkDrawing" />
          <p v-else class="feedback m-0 text-sm text-surface-700 dark:text-surface-200" role="status">{{ feedback }}</p>
          <div class="controls flex flex-wrap gap-2">
            <Button label="Undo" icon="pi pi-undo" severity="secondary" outlined class="compact" :disabled="view.strokeCount === 0" @click="undoStroke" />
            <Button label="Clear" icon="pi pi-eraser" severity="secondary" outlined class="compact" :disabled="view.strokeCount === 0" @click="clearStrokes" />
            <Button label="Show Answer" icon="pi pi-eye" severity="secondary" outlined class="ml-auto" @click="showAnswer" />
          </div>
          <div v-if="mode === 'strict'" class="flex min-h-11 items-center gap-2">
            <Checkbox v-model="showInk" input-id="practice-show-ink" binary />
            <label for="practice-show-ink" class="cursor-pointer text-sm">Show my strokes under the model</label>
          </div>
        </template>
      </div>

      <KanjiVgCredit />
    </template>

    <Card v-else-if="phase === 'summary'">
      <template #content>
        <KanjiPracticeSummary :results="scored" @retry="retryMissed" @restart="backToSetup" />
      </template>
    </Card>
  </div>
</template>

<style scoped>
  .stage {
    max-width: 420px;
    min-height: calc(min(100vw - 2rem, 420px) + 8.75rem);
  }

  .prompt {
    --prompt-base: 7.5rem;
    --prompt-sentence: 0rem;
    --prompt-boxes: 0rem;
    min-height: calc(var(--prompt-base) + var(--prompt-sentence) + var(--prompt-boxes));
    justify-content: center;
  }

  .prompt.with-sentence {
    --prompt-sentence: 2.5rem;
  }

  .prompt.with-boxes {
    --prompt-boxes: 3.25rem;
  }

  .feedback {
    min-height: 1.25rem;
  }

  .paper-model {
    width: calc(50% - 0.375rem);
  }

  @media (max-width: 420px) {
    .prompt {
      --prompt-base: 6.5rem;
    }

    .prompt.with-sentence {
      --prompt-sentence: 3.5rem;
    }

    .controls :deep(.compact) {
      min-width: 2.75rem;
    }

    .controls :deep(.compact .p-button-label) {
      display: none;
    }
  }
</style>
