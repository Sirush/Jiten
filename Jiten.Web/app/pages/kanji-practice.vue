<script setup lang="ts">
  import type { KanjiWritingSentence } from '~/types';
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
    selfGraded,
    type BoxResult,
    type ItemResult,
    type LearnStep,
    type PracticeMode,
    type WritingItem,
  } from '~/utils/kanjiWriting/session';
  import { modeFor, type CarriedMistakes } from '~/utils/kanjiWriting/writer';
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

  const phase = ref<'setup' | 'test' | 'summary'>('setup');
  const advancing = ref(false);
  const advanceFailed = ref(false);
  const results = shallowRef<ItemResult[]>([]);
  const itemIndex = ref(0);
  const boxIndex = ref(0);
  const boxResults = shallowRef<(BoxResult | undefined)[]>([]);
  const rewritten = new Map<number, CarriedMistakes>();
  const sentenceMode = ref(false);
  const mode = ref<PracticeMode>('strict');
  const paperRevealed = ref(false);
  const learning = ref<{ characters: string[]; index: number; steps: LearnStep[] } | null>(null);
  const learned = new Set<string>();

  const nextButton = ref<{ $el: HTMLElement } | null>(null);
  const gotItButton = ref<{ $el: HTMLElement } | null>(null);

  const item = computed(() => items.value[itemIndex.value] ?? null);
  /** Every kanji is drawn and at least one waits for the learner's verdict. */
  const comparing = ref(false);
  const answerShown = computed(() => resultShown.value || paperRevealed.value || comparing.value);
  const activeCharacter = computed(() => item.value?.boxes[boxIndex.value]?.character ?? null);
  const itemPrompt = computed(() => (item.value ? (kanji.value.get(item.value.boxes[0]!.character)?.prompt ?? null) : null));
  const currentResult = computed(() => results.value[itemIndex.value] ?? null);
  const resultShown = computed(() => currentResult.value !== null);
  const sentenceTargets = new Map<string, WritingItem>();
  const sentences = useSentenceRotations<KanjiWritingSentence>((key, exclude) => {
    const target = sentenceTargets.get(key);
    if (!target?.word) return Promise.resolve([]);
    return $api<KanjiWritingSentence[]>('kanji/writing/sentences', {
      query: {
        wordId: target.word.wordId,
        readingIndex: target.word.readingIndex,
        kanji: blankedKanji(target),
        deckId: set.deckId.value ?? undefined,
        exclude: exclude.length ? exclude.join(',') : undefined,
      },
    });
  });
  const rotation = computed(() => (item.value ? sentences.stateOf(item.value.key) : null));
  const scored = computed(() => firstAttempts(results.value));
  const comesBack = computed(() => !!currentResult.value && !currentResult.value.item.retry && itemOutcome(currentResult.value) === 'fail');
  const learningKanji = computed(() => (learning.value ? (kanji.value.get(learning.value.characters[learning.value.index]!) ?? null) : null));
  const boxInks = computed(() => (item.value ? item.value.boxes.map((_, i) => boxResults.value[i]?.ink) : []));
  const boxMode = computed(() => modeFor(mode.value, activeCharacter.value ? kanji.value.get(activeCharacter.value) : null));
  const moreToDraw = computed(() => !!item.value?.boxes.some((_, i) => i !== boxIndex.value && !boxResults.value[i]));
  const hasStrokeData = (character: string) => !!kanji.value.get(character)?.prompt.reference;
  const severalBoxes = computed(() => mode.value !== 'paper' && set.hasWords.value);

  const openBox = (index: number) => {
    boxIndex.value = index;
    const character = item.value?.boxes[index]?.character;
    writing.open(character ? kanji.value.get(character) : undefined, mode.value, rewritten.get(index));
  };

  const loadSentences = async (target: WritingItem | undefined) => {
    if (!sentenceMode.value || !target?.word || sentences.has(target.key)) return;
    sentenceTargets.set(target.key, target);
    await sentences.load(target.key);
  };

  const reroll = () => {
    if (item.value && !answerShown.value) sentences.reroll(item.value.key);
  };

  const openItem = (index: number) => {
    itemIndex.value = index;
    boxResults.value = [];
    rewritten.clear();
    paperRevealed.value = false;
    comparing.value = false;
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
    sentences.reset();
    sentenceTargets.clear();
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

  /** `endItem` leaves the kanji of the word that are not drawn yet as failed. */
  const finishBox = (written: BoxResult, endItem = false) => {
    if (!item.value) return;
    const boxes = [...boxResults.value];
    boxes[boxIndex.value] = written;
    boxResults.value = boxes;

    const open = nextOpenBox(item.value.boxes.length, boxes);
    if (!endItem && !written.revealed && open >= 0) {
      openBox(open);
      return;
    }

    const finished = item.value.boxes.map((box, i) => boxes[i] ?? boxResult(box.character, 'fail', { revealed: true }));
    boxResults.value = finished;
    if (finished.some((box) => box.ungraded)) {
      comparing.value = true;
      nextTick(() => gotItButton.value?.$el.focus());
      return;
    }
    addResult(finished);
    nextTick(() => nextButton.value?.$el.focus());
  };

  const reopenBox = (index: number) => {
    const written = boxResults.value[index];
    if (answerShown.value || !written || index === boxIndex.value) return;
    rewritten.set(index, { mistakes: written.mistakes, hintsUsed: written.hintsUsed, stumbles: written.stumbles });
    boxResults.value = boxResults.value.map((box, i) => (i === index ? undefined : box));
    openBox(index);
  };

  const clearStrokes = () => {
    if (!answerShown.value) writing.clear();
  };

  const checkDrawing = () => {
    const graded = answerShown.value ? null : writing.check();
    if (graded) finishBox(graded);
  };

  const showAnswer = () => {
    if (answerShown.value) return;
    if (mode.value === 'paper') {
      paperRevealed.value = true;
      nextTick(() => gotItButton.value?.$el.focus());
      return;
    }
    const revealed = writing.reveal();
    if (revealed) finishBox(revealed, true);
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

  const gradeYourself = (passed: boolean) => {
    if (!item.value || resultShown.value || !(paperRevealed.value || comparing.value)) return;
    const boxes = comparing.value
      ? selfGraded(boxResults.value as BoxResult[], passed)
      : item.value.boxes.map((b) => boxResult(b.character, passed ? 'pass' : 'fail'));
    addResult(boxes);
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
    g: () => gradeYourself(true),
    m: () => gradeYourself(false),
    Enter: () => {
      if (resultShown.value) next();
      else if (answerShown.value) gradeYourself(true);
      else if (mode.value !== 'paper') checkDrawing();
      else showAnswer();
    },
  }));

  /** A held Enter must not click the button a shortcut has just focused, or it grades and skips the result unseen. */
  const onKeydown = (event: KeyboardEvent) => {
    if (!shortcutsActive() || event.altKey || isTypingTarget(event.target)) return;

    if (event.repeat && event.key === 'Enter') event.preventDefault();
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
      <p class="m-0 text-sm text-surface-600 dark:text-surface-300">Write each kanji from memory, then have it checked or grade it yourself.</p>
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
        v-if="learning && learningKanji"
        :key="`${learning.characters[learning.index]}:${learning.steps.length}`"
        :kanji="learningKanji"
        :steps="learning.steps"
        :position="learning.characters.length > 1 ? `Kanji ${learning.index + 1} of ${learning.characters.length}` : null"
        @done="finishLearning"
      />

      <KanjiPracticePrompt
        v-else
        class="prompt"
        :item="item"
        :prompt="itemPrompt"
        :active-box="answerShown || mode === 'paper' ? -1 : boxIndex"
        :thumbnails="mode !== 'paper'"
        :class="{ 'with-sentence': sentenceMode, 'with-boxes': severalBoxes }"
        :inks="boxInks"
        :answer-shown="answerShown"
        :sentence="rotation?.sentence ?? null"
        :can-reroll="rotation?.canReroll ?? false"
        :rerolling="rotation?.rerolling ?? false"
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

        <template v-else-if="answerShown">
          <ul v-if="comparing" class="m-0 flex list-none flex-col gap-3 p-0">
            <li v-for="(box, i) in item.boxes" :key="i" class="flex flex-col gap-2">
              <template v-if="boxResults[i]">
                <KanjiPracticeComparison
                  :box="boxResults[i]"
                  :reference="kanji.get(box.character)?.prompt.reference"
                  :show-outcome="item.boxes.length > 1"
                  kanji-page-link
                />
                <div v-if="boxResults[i].ungraded || boxResults[i].outcome === 'fail'">
                  <Button
                    label="Practice This Kanji"
                    icon="pi pi-pencil"
                    size="small"
                    severity="secondary"
                    outlined
                    class="max-sm:min-h-11"
                    @click="practice(box.character)"
                  />
                </div>
              </template>
            </li>
          </ul>
          <ul v-else class="m-0 flex list-none flex-wrap justify-center gap-3 p-0">
            <li v-for="(box, i) in item.boxes" :key="i" class="paper-model">
              <KanjiPracticeModel
                :label="hasStrokeData(box.character) ? `Model of ${box.character} with numbered strokes` : `${box.character} as printed`"
                :reference="kanji.get(box.character)?.prompt.reference"
                :glyph="hasStrokeData(box.character) ? undefined : box.character"
              />
            </li>
          </ul>
          <div class="flex flex-wrap gap-2">
            <Button ref="gotItButton" label="Got It" icon="pi pi-check" class="flex-1" @click="gradeYourself(true)" />
            <Button label="Missed" icon="pi pi-times" severity="secondary" outlined class="flex-1" @click="gradeYourself(false)" />
          </div>
        </template>

        <template v-else-if="mode === 'paper'">
          <p class="m-0 text-sm text-surface-700 dark:text-surface-200">Write it on paper, then compare with the model.</p>
          <Button label="Show Answer" icon="pi pi-eye" class="w-full" @click="showAnswer" />
        </template>

        <template v-else-if="activeCharacter">
          <KanjiWritingPad
            :writing="writing"
            :permissive="boxMode === 'permissive'"
            :self-graded="boxMode === 'selfGraded'"
            :note="
              hasStrokeData(activeCharacter) ? null : 'There is no stroke data for this kanji. Draw it, then compare it with the answer and grade it yourself.'
            "
            :disabled="resultShown"
            :show-own-ink="showInk"
            :more-to-draw="moreToDraw"
            @finish="finishBox($event)"
          >
            <template #controls>
              <Button v-if="boxMode !== 'selfGraded' || moreToDraw" label="Show Answer" icon="pi pi-eye" severity="secondary" outlined @click="showAnswer" />
            </template>
          </KanjiWritingPad>
          <div v-if="boxMode === 'strict'" class="flex min-h-11 items-center gap-2">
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
  }
</style>
