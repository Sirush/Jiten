<script setup lang="ts">
  import { storeToRefs } from 'pinia';
  import type { KanjiDrawSentenceState, StudyKanjiCardDto } from '~/types';
  import { useJitenStore } from '~/stores/jitenStore';
  import { useSrsStore } from '~/stores/srsStore';
  import { useKanjiNoteStore } from '~/stores/kanjiNoteStore';
  import { KANJI_CARD_NOTE_PLACEHOLDER } from '~/utils/cardNote';
  import { kanjiCardKey, kanjiPageLink, type StudyCardHandle, type StudyCardMenuItem } from '~/utils/studyCard';
  import { COMPACT_FILL_CLASS, studyCardFrameClass, studyFrontClass } from '~/utils/studyScreen';
  import type { KanjiScale } from '~/data/kanjiGroupings';
  import { type KanjiScaleBadge, kanjiScaleBadge } from '~/utils/kanjiScaleBadge';
  import type { WritingKanji } from '~/utils/kanjiWriting/reference';
  import type { BoxResult } from '~/utils/kanjiWriting/session';
  import type { StudyCardMode } from '~/utils/srsWriteIn';
  import { displayReadings, readingMatches } from '~/utils/kanjiReadings';
  import { canonReading } from '~/utils/srsWriteIn';
  import { pluralise } from '~/utils/pluralise';
  import { isTtsMuted } from '~/utils/ttsVolume';
  import { kanjiSentenceAudioIds } from '~/utils/kanjiWriting/sentences';
  import SrsKanjiDrawPlaceholder from '~/components/SrsKanjiDrawPlaceholder.vue';

  /** Only cards asked to be drawn load the drawing code; until it lands the canvas placeholder holds its place. */
  const SrsKanjiDrawInput = defineAsyncComponent({
    loader: () => import('~/components/SrsKanjiDrawInput.vue'),
    loadingComponent: { render: () => h('div', { class: 'mx-auto flex w-full flex-col gap-2' }, [h(SrsKanjiDrawPlaceholder)]) },
    delay: 0,
  });

  const props = defineProps<{
    card: StudyKanjiCardDto;
    isFlipped: boolean;
    mode: StudyCardMode;
    drawPhase: boolean;
    /** The typed answer, once checked; null when nothing was typed. */
    typedAnswer: { ok: boolean; text: string; matched: string[] } | null;
    drawing: BoxResult | null;
    drawReference: WritingKanji | null | undefined;
    drawLoadFailed: boolean;
    /** Null when the drawing prompt is a word. */
    drawSentence: KanjiDrawSentenceState | null;
    shake: boolean;
    message: string | null;
    disabled: boolean;
    compact?: boolean;
  }>();

  const emit = defineEmits<{
    flip: [];
    rerollSentence: [];
    finishDrawing: [result: BoxResult];
    inputChange: [];
    retryDraw: [];
    practice: [];
    suspend: [];
  }>();

  const historyVisible = defineModel<boolean>('historyVisible', { default: false });

  const srsStore = useSrsStore();
  const { kanjiStudyStrokeNumbers: showStrokeNumbers, kanjiScale, kanjiStrokeSpeed, ttsVolume } = storeToRefs(useJitenStore());
  const kanjiStrokes = useKanjiStrokes();
  const { meaningsOf } = useKanjiKeywords();
  const kanjiNotes = useKanjiNoteStore();

  const inputPhase = computed(() => props.mode !== 'srs' && !props.isFlipped);
  const canTapToReveal = computed(() => !props.isFlipped && !inputPhase.value && srsStore.studySettings.tapCardToReveal);
  const paper = computed(() => props.mode === 'draw' && srsStore.kanjiReviewStyles.drawMode === 'Paper');
  const canPractice = computed(
    () =>
      props.mode === 'draw' &&
      !paper.value &&
      props.isFlipped &&
      !!props.drawReference &&
      (!props.drawing || props.drawing.ungraded || props.drawing.outcome === 'fail')
  );
  const comparedDrawing = computed(() => (props.drawing?.ink.length && props.drawReference ? props.drawing : null));

  const promptSentence = computed(() => (props.mode === 'draw' ? (props.drawSentence?.sentence ?? null) : null));
  const promptWord = computed(() => (props.mode === 'draw' ? (promptSentence.value?.word ?? props.drawReference?.prompt.exampleWord ?? null) : null));
  const answerSentence = computed(() => (props.isFlipped ? promptSentence.value : null));

  const tts = useTts();
  let audioRun = 0;

  function stopAudio() {
    audioRun++;
    tts.stop();
  }

  /** `forced` is the replay key: the auto-play settings are ignored. */
  async function playPromptAudio(forced: boolean) {
    const run = ++audioRun;
    const word = promptWord.value;
    if (!word || isTtsMuted(ttsVolume.value)) return;
    const sentence = promptSentence.value;
    const settings = srsStore.studySettings;
    const wordWanted = forced || settings.autoPlayWord;
    const sentenceWanted = !!sentence && (forced || settings.autoPlaySentence);

    if (wordWanted) {
      tts.speakWord(word.wordId, word.readingIndex, word.text);
      if (sentenceWanted) await afterPlayback(tts.isAnyPlaying);
    }
    if (!sentence || !sentenceWanted || run !== audioRun) return;
    const { sentenceId, customSentenceId } = kanjiSentenceAudioIds(sentence);
    if (customSentenceId) tts.speakCustomSentence(customSentenceId, sentence.text);
    else if (sentenceId) tts.speakSentence(sentenceId, sentence.text);
  }

  watch(
    () => props.isFlipped,
    (flipped) => {
      if (flipped) void playPromptAudio(false);
      else stopAudio();
    }
  );
  watch(() => props.card.character, stopAudio);
  onUnmounted(stopAudio);

  const layout = computed(() => srsStore.kanjiCardLayout);
  const kanji = computed(() => props.card.kanji);
  const meanings = computed(() => meaningsOf(props.card.character, kanji.value.meanings));

  onMounted(() => watch(() => props.card.character, (character) => void kanjiNotes.loadNote(character), { immediate: true }));
  const noteEditing = ref(false);
  useNoteEditorOpen(noteEditing);

  const cardKey = computed(() => kanjiCardKey(props.card.character));

  const showCardNoteEditor = ref(false);
  /** The batch carries the note so the front never shifts; the store wins once loaded, as it has this session's edits. */
  const cardNote = computed(() => {
    const character = props.card.character;
    return character in kanjiNotes.notes ? (kanjiNotes.notes[character]?.cardNote ?? null) : (props.card.cardNote ?? null);
  });
  watch(cardKey, () => {
    showCardNoteEditor.value = false;
  });
  watch(
    () => [props.card.character, cardNote.value] as const,
    ([character, note]) => srsStore.syncKanjiCardNote(character, note),
    { immediate: true }
  );

  const kanjiNoteRef = ref<{ canAdd: boolean; add: () => void } | null>(null);

  const editItems = computed<StudyCardMenuItem[]>(() => {
    if (props.drawPhase) return [];
    const items: StudyCardMenuItem[] = [
      {
        key: 'note',
        label: cardNote.value ? 'Edit note…' : 'Add note…',
        icon: 'material-symbols:sticky-note-2-outline',
        run: () => (showCardNoteEditor.value = true),
      },
    ];
    if (kanjiNoteRef.value?.canAdd) {
      items.push({ key: 'mnemonic', label: 'Add keyword or mnemonic…', icon: 'material-symbols:edit-outline', run: () => kanjiNoteRef.value?.add() });
    }
    return items;
  });
  const linkItems = computed<StudyCardMenuItem[]>(() => [
    { key: 'page', label: 'Open kanji page', icon: 'material-symbols:open-in-new', to: kanjiPageLink(props.card.character) },
    { key: 'history', label: 'Review history', icon: 'material-symbols:history', run: () => (historyVisible.value = true) },
  ]);

  const badges = computed(() => {
    const k = kanji.value;
    const scales: KanjiScale[] = kanjiScale.value === 'none' || kanjiScale.value === 'kanken' ? ['kanken'] : [kanjiScale.value, 'kanken'];
    const list: KanjiScaleBadge[] = scales.map((scale) => kanjiScaleBadge(props.card.character, scale, k.grade)).filter((b): b is KanjiScaleBadge => b != null);
    if (k.strokeCount > 0) list.push({ text: `${k.strokeCount} ${pluralise(k.strokeCount, 'stroke', 'strokes')}`, severity: 'secondary' });
    return list;
  });

  const showReadings = computed(() => (layout.value.showReadings || props.mode === 'reading') && (kanji.value.onReadings.length > 0 || kanji.value.kunReadings.length > 0));
  const showComponents = computed(() => layout.value.showComponents && kanji.value.components.length > 0);
  const showKnownWords = computed(() => layout.value.showKnownWords && kanji.value.knownWords.some((g) => g.words.length > 0));

  const commonWords = computed(() => (layout.value.showKnownWords ? (kanji.value.commonWords ?? []) : []));

  const askedFor = computed(() => (props.mode === 'reading' ? 'Reading' : props.mode === 'meaning' ? 'Meaning' : null));
  const matched = computed(() => new Set(props.typedAnswer?.matched));
  const isMatchedMeaning = (meaning: string) => props.mode === 'meaning' && matched.value.has(meaning);
  const readingRows = computed(() =>
    [
      { label: "On'yomi", severity: 'primary', readings: displayReadings(kanji.value.onReadings) },
      { label: "Kun'yomi", severity: 'secondary', readings: displayReadings(kanji.value.kunReadings) },
    ]
      .filter((row) => row.readings.length > 0)
      .map((row) => ({
        ...row,
        readings: row.readings.map((reading) => ({ reading, matched: props.mode === 'reading' && readingMatches(reading, matched.value) })),
      }))
  );
  const matchedStems = computed(
    () =>
      new Set(
        readingRows.value.flatMap((row) => row.readings.filter((entry) => entry.matched).map((entry) => canonReading(entry.reading.stem)))
      )
  );
  const isMatchedWordReading = (reading: string) =>
    props.mode === 'reading' && (matched.value.has(canonReading(reading)) || matchedStems.value.has(canonReading(reading)));
  const knownWordGroups = computed(() => {
    const groups = kanji.value.knownWords.filter((g) => g.words.length > 0);
    return [...groups.filter((g) => isMatchedWordReading(g.reading)), ...groups.filter((g) => !isMatchedWordReading(g.reading))];
  });

  const hasSeveralReadings = computed(() => kanji.value.onReadings.length + kanji.value.kunReadings.length > 1);

  const strokePlayKey = ref(0);
  const strokeZoomVisible = ref(false);

  const referenceStrokes = computed(() => (props.mode === 'draw' && props.drawReference ? props.drawReference.prompt.reference : null));
  const fetchedDiagram = computed(() => kanjiStrokes.diagramOf(props.card.character));
  const strokes = computed(() => {
    const diagram = referenceStrokes.value ?? fetchedDiagram.value;
    return diagram?.paths.length ? diagram : null;
  });
  /** A kanji written on paper is checked against the diagram, whatever the card layout hides. */
  const wantsStrokeOrder = computed(() => layout.value.showStrokeOrder || paper.value);
  const strokeState = computed(() => {
    if (!wantsStrokeOrder.value) return 'none';
    if (props.mode === 'draw' && props.drawReference) return strokes.value ? 'ready' : 'none';
    if (fetchedDiagram.value !== undefined) return strokes.value ? 'ready' : 'none';
    return kanjiStrokes.hasFailed(props.card.character) ? 'failed' : 'loading';
  });
  const needsFetch = computed(() => wantsStrokeOrder.value && (props.mode !== 'draw' || (props.isFlipped && !props.drawReference)));
  const loadStrokes = () => kanjiStrokes.load([props.card.character]);

  watch(
    () => [props.card.character, needsFetch.value] as const,
    ([, needed]) => {
      strokePlayKey.value = 0;
      if (needed) void loadStrokes();
    },
    { immediate: true }
  );

  const showStrokeOrder = computed(() => wantsStrokeOrder.value && strokeState.value !== 'none' && !comparedDrawing.value);
  const hasDetails = computed(() => showReadings.value || showComponents.value);
  const showCredit = computed(() => showComponents.value || strokeState.value === 'ready' || (!!comparedDrawing.value && !!referenceStrokes.value));

  const { backRef, answerAnnouncement } = useAnswerReveal(() => props.isFlipped);

  const drawInputRef = ref<{ check: () => void; reveal: () => BoxResult | null } | null>(null);

  /** Enter checks the drawing and never reveals it; a focused button keeps its own Enter and Space. */
  function onKey(e: KeyboardEvent): boolean {
    if (!props.drawPhase || paper.value) return false;
    if ((e.key === 'Enter' || e.key === ' ') && (e.target as Element | null)?.closest?.('button, a, [role="button"]')) return true;
    if (e.key !== 'Enter') return false;
    drawInputRef.value?.check();
    e.preventDefault();
    return true;
  }

  defineExpose<StudyCardHandle>({
    get editItems() {
      return editItems.value;
    },
    get linkItems() {
      return linkItems.value;
    },
    replayAudio: () => {
      if (props.drawPhase && props.drawSentence?.canReroll) emit('rerollSentence');
      else void playPromptAudio(true);
    },
    cycleDictionary: () => {},
    unfinishedAnswer: () => drawInputRef.value?.reveal() ?? null,
    onKey,
  });
</script>

<template>
  <div class="w-full mx-auto" :class="compact && COMPACT_FILL_CLASS">
    <div
      class="relative bg-surface-0 dark:bg-transparent"
      :class="[studyCardFrameClass(!!compact), compact && COMPACT_FILL_CLASS, { 'max-md:!p-4': drawPhase && !compact }]"
    >
      <div class="sr-only" role="status" aria-live="polite">{{ answerAnnouncement }}</div>

      <div v-if="!compact" class="relative z-40 flex justify-end items-center gap-2 min-h-[1.25rem]" :class="{ '-mb-7': drawPhase }">
        <SrsCardOptionsMenu v-slot="{ close }" :card-key="cardKey">
          <SrsCardMenuItems :items="editItems" @select="close" />
          <SrsCardMenuItems :items="linkItems" @select="close" />
        </SrsCardOptionsMenu>
      </div>

      <div
        class="relative z-30 flex flex-col items-center"
        :class="[{ 'cursor-pointer': canTapToReveal }, !isFlipped && !drawPhase && studyFrontClass(!!compact)]"
        :role="canTapToReveal ? 'button' : undefined"
        :tabindex="canTapToReveal ? 0 : undefined"
        :aria-label="canTapToReveal ? 'Reveal answer' : undefined"
        @click="canTapToReveal && emit('flip')"
      >
        <SrsCardStatusLine
          :class="compact ? 'mb-1' : drawPhase ? 'mb-2' : 'mb-4'"
          :compact="compact"
          :again="srsStore.againCardKeys.has(cardKey)"
          :learning="srsStore.learningCardKeys.has(cardKey)"
          :is-new="card.isNewCard"
          :leech="!!card.isLeech"
        >
          <span class="text-xs font-medium px-1.5 py-0.5 rounded bg-primary-100 dark:bg-primary-900/40 text-primary-700 dark:text-primary-300">Kanji</span>
        </SrsCardStatusLine>

        <SrsKanjiDrawPrompt
          v-if="drawPhase"
          :kanji="kanji"
          :example-word="drawReference?.prompt.exampleWord ?? null"
          :draw-sentence="drawSentence"
          @reroll="emit('rerollSentence')"
        />
        <div v-else class="text-center font-noto-sans" :class="compact ? 'text-7xl leading-tight md:text-8xl' : 'mb-2 text-8xl leading-tight md:text-9xl'" lang="ja">{{ card.character }}</div>

        <SrsCardNote :note="cardNote" :editable="!drawPhase" @edit="showCardNoteEditor = true" />

        <p v-if="askedFor && !isFlipped" class="m-0 mt-1 text-base font-medium text-surface-600 dark:text-surface-300">{{ askedFor }}</p>

        <div v-if="inputPhase && (drawPhase || $slots.input)" class="w-full" :class="drawPhase ? 'mt-3' : 'mt-5'">
          <p v-if="drawPhase && paper" class="m-0 py-6 text-center text-sm text-surface-700 dark:text-surface-200">
            Write the kanji on paper, then show the answer.
          </p>
          <SrsKanjiDrawInput
            v-else-if="drawPhase"
            ref="drawInputRef"
            :card-key="cardKey"
            :kanji="drawReference"
            :load-failed="drawLoadFailed"
            :mode="srsStore.kanjiReviewStyles.drawMode"
            :show-own-ink="srsStore.kanjiReviewStyles.drawShowInk"
            :shake="shake"
            :message="message"
            :disabled="disabled"
            @finish="emit('finishDrawing', $event)"
            @change="emit('inputChange')"
            @retry-load="emit('retryDraw')"
            @suspend="emit('suspend')"
          />
          <slot v-else name="input" />
        </div>

        <SrsRevealHint v-if="canTapToReveal" :key="cardKey" :class="{ 'max-md:my-auto': compact }" />
      </div>

      <Transition name="srs-reveal">
        <div
          v-if="isFlipped"
          ref="backRef"
          role="region"
          aria-label="Answer"
          tabindex="-1"
          class="relative z-30 border-t border-surface-200 dark:border-surface-700 focus:outline-none"
          :class="compact ? 'mt-3 pt-3' : 'mt-6 pt-6'"
        >
          <p
            v-if="typedAnswer"
            class="m-0 mb-3 flex items-center justify-center gap-2 text-sm font-medium"
            :class="typedAnswer.ok ? 'text-green-700 dark:text-green-400' : 'text-red-700 dark:text-red-400'"
          >
            <i :class="typedAnswer.ok ? 'pi pi-check-circle' : 'pi pi-times-circle'" aria-hidden="true" />
            <span>{{ typedAnswer.ok ? 'Correct:' : 'Not a match:' }} <span :lang="mode === 'reading' ? 'ja' : 'en'" class="break-all">{{ typedAnswer.text }}</span></span>
          </p>

          <p class="m-0 text-center text-xl md:text-2xl font-medium text-surface-800 dark:text-surface-100 break-words">
            <template v-for="(meaning, i) in meanings" :key="i"><span :class="isMatchedMeaning(meaning) ? 'text-green-700 dark:text-green-400' : undefined">{{ meaning }}</span>{{ i < meanings.length - 1 ? ', ' : '' }}</template>
          </p>

          <KanjiNote
            ref="kanjiNoteRef"
            hide-add-prompt
            class="mt-4"
            :character="card.character"
            :dictionary-meaning="kanji.meanings[0]"
            editable
            hide-keyword
            hide-card-note
            @editing-change="noteEditing = $event"
          />

          <div v-if="answerSentence" class="mt-5 flex flex-col items-center gap-1 text-center">
            <div class="flex items-center justify-center gap-1.5">
              <Tooltip v-if="answerSentence.isSaved" content="Custom sentence">
                <i class="pi pi-star-fill shrink-0 text-sm text-yellow-600 dark:text-yellow-500" role="img" aria-label="Custom sentence" />
              </Tooltip>
              <KanjiPracticeSentence :sentence="answerSentence" answer-shown />
              <KanjiSentenceAudioButton :sentence="answerSentence" />
            </div>
            <div class="flex max-w-full items-center gap-1.5">
              <NuxtLink
                :to="`/vocabulary/${answerSentence.word.wordId}/${answerSentence.word.readingIndex}`"
                target="_blank"
                class="flex min-w-0 items-baseline gap-3 rounded-lg px-2 py-1 text-surface-700 transition-colors hover:bg-surface-100 dark:text-surface-200 dark:hover:bg-surface-800"
              >
                <span class="shrink-0 text-lg font-medium" lang="ja">{{ answerSentence.word.text }}</span>
                <span class="shrink-0 text-base" lang="ja">{{ answerSentence.word.reading }}</span>
                <span v-if="answerSentence.word.gloss" class="min-w-0 truncate text-sm text-surface-600 dark:text-surface-300">{{
                  answerSentence.word.gloss
                }}</span>
              </NuxtLink>
              <TtsButton
                :text="answerSentence.word.text"
                :word-id="answerSentence.word.wordId"
                :reading-index="answerSentence.word.readingIndex"
                size="md"
                class="-mx-2.5 -my-1.5 shrink-0 p-3.5"
                aria-label="Play word audio"
              />
            </div>
          </div>

          <KanjiPracticeComparison
            v-if="comparedDrawing"
            class="mx-auto mt-5 w-full max-w-md"
            :box="comparedDrawing"
            :reference="drawReference?.prompt.reference"
            show-outcome
            @click.stop
          />

          <div v-if="canPractice" class="mt-3 flex justify-center">
            <Button
              label="Practice This Kanji"
              icon="pi pi-pencil"
              size="small"
              severity="secondary"
              outlined
              class="max-sm:min-h-11"
              @click.stop="emit('practice')"
            />
          </div>

          <div v-if="layout.showBadges && badges.length" class="mt-3 flex flex-wrap justify-center gap-2">
            <Tag v-for="badge in badges" :key="badge.text" :severity="badge.severity" :class="badge.cls">{{ badge.text }}</Tag>
          </div>

          <div
            v-if="hasDetails || showStrokeOrder"
            class="grid"
            :class="[compact ? 'mt-4 gap-4' : 'mt-6 gap-6', hasDetails && showStrokeOrder ? 'sm:grid-cols-[minmax(0,1fr)_auto]' : undefined]"
          >
            <div v-if="hasDetails" class="min-w-0 flex flex-col gap-5">
              <div v-if="showReadings" class="grid grid-cols-1 sm:grid-cols-2 gap-4">
                <div v-for="row in readingRows" :key="row.label" class="min-w-0">
                  <h3 class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm mb-2">{{ row.label }}</h3>
                  <div class="flex flex-wrap gap-2">
                    <Tag v-for="(entry, i) in row.readings" :key="i" :severity="entry.matched ? 'success' : row.severity">
                      <i v-if="entry.matched" class="pi pi-check !text-xs" aria-label="Matched" role="img" />
                      <KanjiReadingText :reading="entry.reading" />
                    </Tag>
                  </div>
                </div>
              </div>

              <div v-if="showComponents" class="min-w-0">
                <h3 class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm mb-2">Composed of</h3>
                <KanjiComponentTiles :components="kanji.components" :nested-radical="kanji.nestedRadical" highlight-known new-tab />
              </div>
            </div>

            <div v-if="showStrokeOrder" class="flex flex-col items-center">
              <h3 class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm mb-2">Stroke order</h3>
              <div class="w-28 h-28 sm:w-32 sm:h-32">
                <button
                  v-if="strokes"
                  type="button"
                  class="relative block h-full w-full cursor-zoom-in rounded-lg border-0 bg-transparent p-0 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500"
                  aria-label="Enlarge stroke order"
                  title="Enlarge"
                  @click.stop="strokeZoomVisible = true"
                >
                  <KanjiStrokeOrder
                    class="w-full h-full"
                    :strokes="strokes"
                    :character="card.character"
                    :show-numbers="showStrokeNumbers"
                    :speed="kanjiStrokeSpeed"
                    :play-key="strokePlayKey"
                  />
                  <i class="pi pi-search-plus pointer-events-none absolute bottom-0 right-0 text-xs text-surface-500 dark:text-surface-400" aria-hidden="true" />
                </button>
                <div
                  v-else-if="strokeState === 'failed'"
                  class="flex h-full w-full flex-col items-center justify-center gap-1 text-center text-sm text-surface-600 dark:text-surface-300"
                  role="status"
                >
                  <span>Could not load the diagram.</span>
                  <Button label="Retry" size="small" severity="secondary" text @click.stop="loadStrokes" />
                </div>
                <div v-else class="w-full h-full rounded-lg bg-surface-100 dark:bg-surface-800 animate-pulse" />
              </div>
              <div class="mt-1 flex flex-row sm:flex-col">
                <Button icon="pi pi-replay" label="Replay" size="small" severity="secondary" text :disabled="!strokes" @click.stop="strokePlayKey++" />
                <Button
                  icon="pi pi-sort-numeric-down"
                  label="Numbers"
                  size="small"
                  text
                  :severity="showStrokeNumbers ? 'primary' : 'secondary'"
                  :aria-pressed="showStrokeNumbers"
                  :disabled="!strokes"
                  @click.stop="showStrokeNumbers = !showStrokeNumbers"
                />
              </div>
            </div>
          </div>

          <div v-if="showKnownWords" :class="compact ? 'mt-4' : 'mt-6'">
            <h3 class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm mb-2">Words you know</h3>
            <div class="flex flex-col gap-3">
              <div v-for="group in knownWordGroups" :key="group.reading" class="min-w-0">
                <div
                  v-if="hasSeveralReadings"
                  class="mb-1 px-2 text-xs font-medium"
                  :class="isMatchedWordReading(group.reading) ? 'text-green-700 dark:text-green-400' : 'text-surface-500 dark:text-surface-400'"
                  lang="ja"
                >
                  {{ group.reading }}
                </div>
                <KanjiWordRow v-for="word in group.words" :key="`${word.wordId}-${word.readingIndex}`" :word="word" compact new-tab />
              </div>
            </div>
          </div>

          <div v-if="commonWords.length" :class="compact ? 'mt-4' : 'mt-6'">
            <h3 class="text-gray-500 dark:text-gray-300 font-noto-sans text-sm mb-2">Common words</h3>
            <KanjiWordRow v-for="word in commonWords" :key="`${word.wordId}-${word.readingIndex}`" :word="word" compact new-tab />
          </div>

          <KanjiVgCredit v-if="showCredit" />

          <div
            v-if="card.isNewCard && card.neededFor"
            class="mt-4 pt-3 border-t border-surface-200 dark:border-surface-700 text-xs text-surface-400 dark:text-surface-400"
          >
            Needed for <span v-bind="japaneseTextAttrs(card.neededFor)">{{ card.neededFor }}</span>
          </div>
          <div
            v-else-if="card.isNewCard && card.sourceDeckName"
            class="mt-4 pt-3 border-t border-surface-200 dark:border-surface-700 text-xs text-surface-400 dark:text-surface-400"
          >
            <span v-bind="japaneseTextAttrs(card.sourceDeckName)">{{ card.sourceDeckName }}</span>
            <span v-if="card.componentOf"> · Part of <span v-bind="japaneseTextAttrs(card.componentOf)">{{ card.componentOf }}</span></span>
          </div>
        </div>
      </Transition>
    </div>

    <SrsCardNoteDialog
      v-model:visible="showCardNoteEditor"
      :subject="card.character"
      :note="cardNote"
      :placeholder="KANJI_CARD_NOTE_PLACEHOLDER"
      :save-note="(text) => kanjiNotes.saveCardNote(card.character, text)"
    />
    <KanjiSrsHistoryDialog v-model:visible="historyVisible" :character="card.character" />
    <KanjiStrokeOrderDialog
      v-if="strokes"
      v-model:visible="strokeZoomVisible"
      v-model:show-numbers="showStrokeNumbers"
      :strokes="strokes"
      :character="card.character"
    />
  </div>
</template>
