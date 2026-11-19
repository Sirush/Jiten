<script setup lang="ts">
  import type { KanjiWritingPrompt } from '~/types';
  import type { Stroke } from '~/utils/kanjiWriting/geometry';
  import { confusableOfAccepted, gradeDrawing, type PermissiveVerdict } from '~/utils/kanjiWriting/permissiveMatcher';
  import { buildConfusables, buildReferences } from '~/utils/kanjiWriting/reference';
  import {
    chunk,
    countOutcomes,
    kanjiItem,
    parseKanjiList,
    permissiveErrorKinds,
    permissiveOutcome,
    pickCharacters,
    shapeNotes,
    strictOutcome,
    type BoxResult,
    type ItemResult,
    type PracticeOrder,
    type WritingItem,
  } from '~/utils/kanjiWriting/session';
  import { localSourceCharacters, MAX_PRACTICE_COUNT } from '~/utils/kanjiWriting/sources';
  import { StrictAttempt, type StrokeVerdict } from '~/utils/kanjiWriting/strictMatcher';
  import type { WritingMode } from '~/utils/kanjiWriting/tolerance';

  const PROMPTS_PER_REQUEST = 40;

  useSeoMeta({
    title: 'Kanji Writing Practice',
    description:
      'Write kanji from memory and have the shape or the stroke order checked. Pick kanji by JLPT level, school grade, Kanken level, or your own list.',
  });

  const route = useRoute();
  const router = useRouter();
  const { $api } = useNuxtApp();
  const { setup, field } = useKanjiPracticeSetup();
  const showInk = field('showInk');

  const phase = ref<'setup' | 'test' | 'summary'>('setup');
  const loading = ref(false);
  const setupError = ref<string | null>(null);

  const prompts = shallowRef(new Map<string, KanjiWritingPrompt>());
  const items = shallowRef<WritingItem[]>([]);
  const results = ref<ItemResult[]>([]);
  const itemIndex = ref(0);
  const boxIndex = ref(0);
  const boxResults = ref<BoxResult[]>([]);
  const resultShown = ref(false);
  const feedback = ref('');
  const mode = ref<WritingMode>('strict');
  const freeStrokes = ref<Stroke[]>([]);

  const canvas = ref<{ showRejected: (stroke: Stroke) => void } | null>(null);
  const nextButton = ref<{ $el: HTMLElement } | null>(null);

  /** The attempt mutates in place, so reads go through this counter to stay reactive. */
  const attemptVersion = ref(0);
  let attempt: StrictAttempt | null = null;

  const item = computed(() => items.value[itemIndex.value] ?? null);
  const activeCharacter = computed(() => item.value?.boxes[boxIndex.value]?.character ?? null);
  const itemPrompt = computed(() => (item.value ? (prompts.value.get(item.value.boxes[0]!.character) ?? null) : null));
  const currentResult = computed(() => (resultShown.value ? (results.value[results.value.length - 1] ?? null) : null));
  const passedCount = computed(() => {
    const counts = countOutcomes(results.value);
    return counts.perfect + counts.pass;
  });

  const drawing = computed(() => {
    void attemptVersion.value;
    if (mode.value === 'permissive') {
      return { acceptedPaths: [] as string[], hintPath: null as string | null, strokes: freeStrokes.value.length, ink: [] as Stroke[] };
    }
    if (!attempt) return { acceptedPaths: [] as string[], hintPath: null as string | null, strokes: 0, ink: [] as Stroke[] };
    const count = attempt.acceptedCount;
    return {
      acceptedPaths: attempt.shown.paths.slice(0, count),
      hintPath: attempt.hintVisible ? (attempt.shown.paths[count] ?? null) : null,
      strokes: count,
      ink: [...attempt.ink],
    };
  });

  const activePrompt = () => (activeCharacter.value ? prompts.value.get(activeCharacter.value) : undefined);

  const openBox = () => {
    const prompt = activePrompt();
    attempt = prompt && mode.value === 'strict' ? new StrictAttempt(buildReferences(prompt.reference, prompt.variants)) : null;
    freeStrokes.value = [];
    feedback.value = '';
    attemptVersion.value++;
  };

  const openItem = (index: number) => {
    itemIndex.value = index;
    boxIndex.value = 0;
    boxResults.value = [];
    resultShown.value = false;
    openBox();
  };

  const loadPrompts = async (characters: string[]) => {
    const missing = characters.filter((c) => !prompts.value.has(c));
    if (missing.length === 0) return;

    const loaded = await Promise.all(
      chunk(missing, PROMPTS_PER_REQUEST).map((group) => $api<KanjiWritingPrompt[]>('kanji/writing/prompts', { query: { characters: group.join('') } }))
    );
    const next = new Map(prompts.value);
    for (const prompt of loaded.flat()) next.set(prompt.character, prompt);
    prompts.value = next;
  };

  const sourceCharacters = async (): Promise<string[]> => {
    const local = localSourceCharacters(setup.value);
    if (local) return local;
    return setup.value.source === 'known' ? await $api<string[]>('kanji/writing/known') : await $api<string[]>(`kanji/writing/grade/${setup.value.group}`);
  };

  const emptySourceMessage = () =>
    setup.value.source === 'known'
      ? 'No known kanji yet. Kanji appear here once the words that use them are learned.'
      : 'None of these kanji have stroke data. Choose other kanji.';

  const begin = async (characters: string[], count: number, order: PracticeOrder) => {
    loading.value = true;
    setupError.value = null;
    try {
      const picked = pickCharacters(characters, count, order);
      await loadPrompts(picked);
      const ready = picked.filter((c) => prompts.value.has(c));
      if (ready.length === 0) {
        setupError.value = emptySourceMessage();
        phase.value = 'setup';
        return;
      }

      items.value = ready.map((c) => kanjiItem(prompts.value.get(c)!, setup.value.promptKind));
      results.value = [];
      mode.value = setup.value.mode;
      openItem(0);
      phase.value = 'test';
    } catch {
      setupError.value = 'Could not load the kanji. Check the connection and try again.';
      phase.value = 'setup';
    } finally {
      loading.value = false;
    }
  };

  const start = async () => {
    loading.value = true;
    setupError.value = null;
    try {
      const characters = await sourceCharacters();
      await begin(characters, setup.value.count, setup.value.order);
    } catch {
      setupError.value = 'Could not load the kanji. Check the connection and try again.';
      loading.value = false;
    }
  };

  const retryMissed = () => {
    const missed = results.value.filter((r) => countOutcomes([r]).fail > 0).flatMap((r) => r.item.boxes.map((b) => b.character));
    begin([...new Set(missed)], MAX_PRACTICE_COUNT, 'source');
  };

  const backToSetup = () => {
    phase.value = 'setup';
    attempt = null;
    if (route.query.characters) router.replace({ query: {} });
  };

  const strictResult = (character: string, revealed: boolean): BoxResult | null => {
    if (!attempt) return null;
    const lookAlikes = revealed ? [] : buildConfusables(prompts.value.get(character)?.confusables ?? []);
    const confusable = revealed ? null : confusableOfAccepted(attempt.ink, attempt.shown, lookAlikes);
    return {
      character,
      mode: 'strict',
      outcome: strictOutcome(attempt.mistakes, attempt.hintsUsed, revealed, confusable),
      mistakes: attempt.mistakes,
      hintsUsed: attempt.hintsUsed,
      errorKinds: confusable ? [...attempt.errorKinds, 'confusable'] : attempt.errorKinds,
      revealed,
      alternative: revealed ? null : attempt.alternative,
      confusable,
      shape: null,
      ink: [...attempt.ink],
    };
  };

  const permissiveResult = (character: string, verdict: PermissiveVerdict | null): BoxResult => ({
    character,
    mode: 'permissive',
    outcome: verdict ? permissiveOutcome(verdict) : 'fail',
    mistakes: 0,
    hintsUsed: 0,
    errorKinds: verdict ? permissiveErrorKinds(verdict) : [],
    revealed: verdict === null,
    alternative: verdict?.match.reference.name ?? null,
    confusable: verdict?.confusable ?? null,
    shape: verdict ? shapeNotes(verdict) : null,
    ink: [...freeStrokes.value],
  });

  const finishBox = (revealed: boolean, verdict: PermissiveVerdict | null = null) => {
    if (!activeCharacter.value || !item.value) return;
    const written = mode.value === 'strict' ? strictResult(activeCharacter.value, revealed) : permissiveResult(activeCharacter.value, verdict);
    if (!written) return;
    boxResults.value.push(written);

    if (!revealed && boxIndex.value < item.value.boxes.length - 1) {
      boxIndex.value++;
      openBox();
      return;
    }

    for (const box of item.value.boxes.slice(boxResults.value.length)) {
      boxResults.value.push({
        character: box.character,
        mode: mode.value,
        outcome: 'fail',
        mistakes: 0,
        hintsUsed: 0,
        errorKinds: [],
        revealed: true,
        alternative: null,
        confusable: null,
        shape: null,
        ink: [],
      });
    }
    results.value.push({ item: item.value, boxes: boxResults.value, overridden: false });
    resultShown.value = true;
    feedback.value = '';
    nextTick(() => nextButton.value?.$el.focus());
  };

  const describe = (verdict: Extract<StrokeVerdict, { accepted: false }>): string => {
    if (attempt?.hintVisible) return 'The expected stroke is shown in grey. It starts at the dot.';
    switch (verdict.mistake) {
      case 'backwards':
        return 'Wrong direction. Draw this stroke the other way.';
      case 'wrongOrder':
        return `That is stroke ${(verdict.drawnIndex ?? 0) + 1}. Stroke ${verdict.strokeIndex + 1} comes first.`;
      case 'merged':
        return 'These are two strokes. Lift the pen between them.';
      default:
        return 'That stroke does not match. Try again.';
    }
  };

  const onStroke = (stroke: Stroke) => {
    if (resultShown.value) return;
    if (mode.value === 'permissive') {
      freeStrokes.value = [...freeStrokes.value, stroke];
      return;
    }
    if (!attempt) return;
    const verdict = attempt.submit(stroke);
    attemptVersion.value++;

    if (!verdict.accepted) {
      canvas.value?.showRejected(stroke);
      feedback.value = describe(verdict);
      return;
    }

    feedback.value = '';
    if (verdict.complete) finishBox(false);
  };

  const undoStroke = () => {
    if (resultShown.value) return;
    if (mode.value === 'permissive') {
      freeStrokes.value = freeStrokes.value.slice(0, -1);
      return;
    }
    if (!attempt || !attempt.undo()) return;
    feedback.value = '';
    attemptVersion.value++;
  };

  const clearStrokes = () => {
    if (resultShown.value) return;
    freeStrokes.value = [];
    if (!attempt) return;
    attempt.clear();
    feedback.value = '';
    attemptVersion.value++;
  };

  const showAnswer = () => {
    if (!resultShown.value) finishBox(true);
  };

  const checkDrawing = () => {
    const prompt = activePrompt();
    if (resultShown.value || mode.value !== 'permissive' || !prompt || freeStrokes.value.length === 0) return;
    const verdict = gradeDrawing(freeStrokes.value, buildReferences(prompt.reference, prompt.variants), buildConfusables(prompt.confusables));
    finishBox(false, verdict);
  };

  const next = () => {
    if (!resultShown.value) return;
    if (itemIndex.value < items.value.length - 1) openItem(itemIndex.value + 1);
    else phase.value = 'summary';
  };

  const setOverride = (overridden: boolean) => {
    const last = results.value[results.value.length - 1];
    if (last) last.overridden = overridden;
  };

  const onKeydown = (event: KeyboardEvent) => {
    if (phase.value !== 'test' || event.altKey) return;
    const target = event.target instanceof Element ? event.target : null;
    if (target?.closest('input, textarea, select, [contenteditable="true"]')) return;

    const key = event.key.toLowerCase();
    if ((event.ctrlKey || event.metaKey) && key === 'z') {
      event.preventDefault();
      undoStroke();
    } else if (event.ctrlKey || event.metaKey) {
      return;
    } else if (key === 'escape') {
      clearStrokes();
    } else if (key === 'h') {
      showAnswer();
    } else if (key === 'enter' && !target?.closest('button, a')) {
      event.preventDefault();
      if (resultShown.value) next();
      else checkDrawing();
    }
  };

  onMounted(() => {
    window.addEventListener('keydown', onKeydown);

    const requested = typeof route.query.characters === 'string' ? parseKanjiList(route.query.characters) : [];
    if (requested.length > 0) begin(requested, MAX_PRACTICE_COUNT, 'source');
  });
  onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown));
</script>

<template>
  <div class="mx-auto flex w-full max-w-xl flex-col gap-3 px-4 py-3 sm:gap-4 sm:py-4">
    <div v-if="phase !== 'test'">
      <h1 class="m-0 text-2xl font-bold">Kanji Writing Practice</h1>
      <p class="m-0 text-sm text-surface-600 dark:text-surface-300">Write each kanji from memory and have it checked.</p>
    </div>

    <Card v-if="phase === 'setup'">
      <template #content>
        <KanjiPracticeSetup :loading="loading" :error="setupError" @start="start" />
      </template>
    </Card>

    <template v-else-if="phase === 'test' && item && itemPrompt">
      <div class="flex items-center justify-between gap-2">
        <p class="m-0 text-sm tabular-nums text-surface-700 dark:text-surface-200" aria-live="off">
          <span class="font-semibold">{{ itemIndex + 1 }} / {{ items.length }}</span>
          <span class="ml-3 text-surface-600 dark:text-surface-300">{{ passedCount }} passed</span>
        </p>
        <Button label="End Set" icon="pi pi-times" size="small" severity="secondary" text @click="backToSetup" />
      </div>

      <KanjiPracticePrompt
        class="prompt"
        :item="item"
        :prompt="itemPrompt"
        :active-box="resultShown ? -1 : boxIndex"
        :inks="boxResults.map((b) => b.ink)"
        :answer-shown="resultShown"
      />

      <div class="stage mx-auto flex w-full flex-col gap-3">
        <template v-if="currentResult">
          <KanjiPracticeResult :key="itemIndex" :result="currentResult" :prompts="prompts" @override="setOverride" />
          <div>
            <Button
              ref="nextButton"
              :label="itemIndex < items.length - 1 ? 'Next' : 'Finish'"
              icon="pi pi-arrow-right"
              icon-pos="right"
              class="w-full sm:w-auto"
              @click="next"
            />
          </div>
        </template>

        <template v-else-if="activeCharacter">
          <KanjiPracticeCanvas
            ref="canvas"
            :character="activeCharacter"
            :accepted-paths="drawing.acceptedPaths"
            :hint-path="drawing.hintPath"
            :own-ink="showInk ? drawing.ink : []"
            :free-strokes="freeStrokes"
            :disabled="resultShown"
            @stroke="onStroke"
          />
          <Button v-if="mode === 'permissive'" label="Check" icon="pi pi-check" class="w-full" :disabled="drawing.strokes === 0" @click="checkDrawing" />
          <p v-else class="feedback m-0 text-sm text-surface-700 dark:text-surface-200" role="status">{{ feedback }}</p>
          <div class="controls flex flex-wrap gap-2">
            <Button label="Undo" icon="pi pi-undo" severity="secondary" outlined class="compact" :disabled="drawing.strokes === 0" @click="undoStroke" />
            <Button label="Clear" icon="pi pi-eraser" severity="secondary" outlined class="compact" :disabled="drawing.strokes === 0" @click="clearStrokes" />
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
        <KanjiPracticeSummary :results="results" @retry="retryMissed" @restart="backToSetup" />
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
    min-height: 7.5rem;
    justify-content: center;
  }

  .feedback {
    min-height: 1.25rem;
  }

  @media (max-width: 420px) {
    .prompt {
      min-height: 6.5rem;
    }

    .controls :deep(.compact) {
      min-width: 2.75rem;
    }

    .controls :deep(.compact .p-button-label) {
      display: none;
    }
  }
</style>
