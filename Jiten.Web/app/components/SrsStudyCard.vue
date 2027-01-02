<script setup lang="ts">
  import type { CardBlockType, CardLayoutBlock, CardMediaDto, ExampleSentenceBlockOptions, StudyCardDto, Word } from '~/types';
  import { useSrsStore } from '~/stores/srsStore';
  import { stripRubyMarkup } from '~/utils/stripRubyMarkup';
  import { DETAIL_BLOCKS, layoutHasBlock, resolveCardLayout, splitAnswerColumns } from '~/utils/cardLayout';
  import { CARD_NOTE_PLACEHOLDER } from '~/utils/cardNote';
  import { buildCardAudioPlan, resolveSentenceAudioSource } from '~/utils/cardAudioPlan';
  import { isTtsMuted } from '~/utils/ttsVolume';
  import { cardBlockRegistry } from '~/components/srs/card-blocks/cardBlockRegistry';
  import { exampleSentenceDefaults, resolveOptions } from '~/components/srs/card-blocks/cardBlockOptions';
  import type { StudyCardHandle, StudyCardMenuItem } from '~/utils/studyCard';
  import { COMPACT_FILL_CLASS, studyCardFrameClass, studyFrontClass } from '~/utils/studyScreen';
  import { provideCardContext, type CardContext } from '~/components/srs/card-blocks/useCardContext';
  import { buildMarkedText } from '~/utils/parseCustomSentence';

  const wordRankLabel = useWordRankLabel();

  const props = defineProps<{
    card: StudyCardDto;
    isFlipped: boolean;
    // Write-in review: this card asks the user to type the answer. During the input phase the card
    // front is not click-to-flip and shows the inline input (when inline placement is used).
    writeInActive?: boolean;
    // Furigana override for the front in write-in mode: 'hide' (reading mode), 'show' (meaning mode
    // with reading shown), or 'default' (honour the user's furigana settings).
    frontFurigana?: 'default' | 'hide' | 'show';
    // The tested dimension for the current write-in card; drives which front blocks are masked during
    // the input phase (see frontBlockMasked).
    writeInMode?: 'srs' | 'reading' | 'meaning' | null;
    // After reveal, tint the headword reading green/red to echo whether the typed reading was correct.
    writeInOutcome?: 'correct' | 'wrong' | null;
    compact?: boolean;
  }>();

  const emit = defineEmits<{
    flip: [];
  }>();

  const srsStore = useSrsStore();
  const jitenStore = useJitenStore();
  const authStore = useAuthStore();
  const localiseTitle = useLocaliseTitle();
  const { $api } = useNuxtApp();

  // Write-in input phase: a write-in card that hasn't been revealed yet.
  const inputPhase = computed(() => !!props.writeInActive && !props.isFlipped);
  const canTapToReveal = computed(() => !props.isFlipped && !inputPhase.value && srsStore.studySettings.tapCardToReveal);

  const layout = computed(() => resolveCardLayout(srsStore.studySettings));
  // The frequency rank is rendered as top-bar chrome (see template), so it is filtered out of the
  // content loops even though the layout model carries it as a block.
  const frontBlocks = computed(() => layout.value.front.filter((b) => b.type !== 'frequencyRank'));
  const backBlocks = computed(() => layout.value.back.filter((b) => b.type !== 'frequencyRank'));
  const frontHasSentence = computed(() => layout.value.front.some((b) => b.type === 'exampleSentence'));

  // The rank is chrome, not a body block: its presence and its onlyAfterFlip option come from the
  // layout, not the legacy toggle, so an advanced-added block still shows.
  const frequencyRankBlock = computed(
    () => layout.value.front.find((b) => b.type === 'frequencyRank') ?? layout.value.back.find((b) => b.type === 'frequencyRank')
  );
  const rankLabel = computed(() => wordRankLabel(props.card.frequencyRank, !!props.card.deckOccurrences?.length));
  const rankAfterFlip = computed(() => frequencyRankBlock.value?.options?.onlyAfterFlip ?? true);
  const showFrequencyRankChrome = computed(() => !!frequencyRankBlock.value && (!rankAfterFlip.value || props.isFlipped));

  // A front block is collapsed to a placeholder chip while its tested dimension is being typed in a
  // write-in card: reading-revealing blocks during reading input, meaning-revealing blocks during
  // meaning input. The headword is exempt — it is the prompt and masks its own furigana instead.
  function frontBlockMasked(block: CardLayoutBlock): boolean {
    if (!inputPhase.value || block.type === 'headword') return false;
    const def = cardBlockRegistry[block.type];
    if (props.writeInMode === 'reading') return def.revealsReading;
    if (props.writeInMode === 'meaning') return def.revealsMeaning;
    return false;
  }

  const wordData = ref<Word | null>(null);
  const wordLoadFailed = ref(false);
  const wordLoading = computed(() => !wordData.value && !wordLoadFailed.value);
  const backgroundMediaRef = ref<{ openPreview: () => void } | null>(null);
  const cardKey = computed(() => `${props.card.wordId}-${props.card.readingIndex}`);
  let abortController: AbortController | null = null;

  async function fetchWordData() {
    abortController?.abort();
    const controller = new AbortController();
    abortController = controller;
    wordLoadFailed.value = false;

    try {
      wordData.value = await $api<Word>(`vocabulary/${props.card.wordId}/${props.card.readingIndex}/info`, { signal: controller.signal });
    } catch (error) {
      if ((error as { name?: string })?.name === 'AbortError') return;
      wordLoadFailed.value = true;
    }
  }

  watch(
    cardKey,
    () => {
      wordData.value = null;
      fetchWordData();
    },
    { immediate: true }
  );

  onUnmounted(() => abortController?.abort());

  const wideScreen = ref(false);
  let wideQuery: MediaQueryList | null = null;
  const updateWideScreen = () => (wideScreen.value = !!wideQuery?.matches);
  onMounted(() => {
    wideQuery = window.matchMedia('(min-width: 1024px)');
    updateWideScreen();
    wideQuery.addEventListener('change', updateWideScreen);
  });
  onUnmounted(() => wideQuery?.removeEventListener('change', updateWideScreen));

  const splitsAnswer = computed(() => !!props.compact && wideScreen.value);

  function sideBlockHasContent(type: CardBlockType): boolean {
    switch (type) {
      case 'pitchAccent':
        return !!(wordData.value?.pitchAccents ?? props.card.pitchAccents)?.length;
      case 'kanjiBreakdown':
        return /[㐀-鿿豈-﫿]/.test(props.card.wordTextPlain);
      case 'wordComposition':
        return !!wordData.value?.composedOf?.length;
      default:
        return !!wordData.value?.usedInTotal;
    }
  }

  const columns = computed(() => (splitsAnswer.value ? splitAnswerColumns(backBlocks.value) : { main: backBlocks.value, side: [], foot: [] }));
  const sideBlocks = computed(() => columns.value.side.filter((b) => sideBlockHasContent(b.type)));

  /** In compact mode, neighbouring detail blocks share a row without leaving their place. */
  const mainSections = computed(() => {
    if (!props.compact) return [{ key: 'main', details: false, blocks: columns.value.main }];
    const sections: { key: string; details: boolean; blocks: CardLayoutBlock[] }[] = [];
    for (const block of columns.value.main) {
      const details = DETAIL_BLOCKS.includes(block.type);
      if (details && !sideBlockHasContent(block.type)) continue;
      const last = sections.at(-1);
      if (last?.details === details) last.blocks.push(block);
      else sections.push({ key: block.id, details, blocks: [block] });
    }
    return sections;
  });

  function detailBlockClass(type: CardBlockType): string {
    if (type === 'pitchAccent') return 'max-w-full flex-none';
    return type === 'kanjiBreakdown' ? 'min-w-0 flex-1 basis-36' : 'min-w-0 basis-full';
  }

  const addCustomMeaning = shallowRef<(() => void) | null>(null);
  const editMeanings = shallowRef<(() => void) | null>(null);

  const editItems = computed<StudyCardMenuItem[]>(() => {
    if (!authStore.isAuthenticated) return [];
    const items: StudyCardMenuItem[] = [];
    if (layoutHasBlock(layout.value, 'cardNote')) {
      items.push({
        key: 'note',
        label: props.card.cardNote ? 'Edit note…' : 'Add note…',
        icon: 'material-symbols:sticky-note-2-outline',
        run: () => (showCardNoteEditor.value = true),
      });
    }
    if (canEditMedia.value) {
      items.push({
        key: 'media',
        label: hasCardMedia.value ? 'Edit image or audio…' : 'Add image or audio…',
        icon: 'material-symbols:add-photo-alternate-outline',
        run: () => (showMediaEditor.value = true),
      });
    }
    if (addCustomMeaning.value) {
      items.push({ key: 'meaning', label: 'Add custom meaning…', icon: 'material-symbols:edit-outline', run: addCustomMeaning.value });
    }
    if (editMeanings.value) {
      items.push({ key: 'shown-meanings', label: 'Edit shown meanings…', icon: 'material-symbols:visibility-outline', run: editMeanings.value });
    }
    return items;
  });

  const linkItems = computed<StudyCardMenuItem[]>(() => {
    const page = `/vocabulary/${props.card.wordId}/${props.card.readingIndex}`;
    return [
      { key: 'page', label: 'Open vocabulary page', icon: 'material-symbols:open-in-new', to: page },
      { key: 'history', label: 'Review history', icon: 'material-symbols:history', to: `${page}/reviews` },
    ];
  });

  const dictCycler = ref<((direction: 1 | -1) => void) | null>(null);
  function registerDictCycler(fn: ((direction: 1 | -1) => void) | null) {
    dictCycler.value = fn;
  }
  // Dictionary cycling is driven by the study page's rebindable keybinds (dictPrev/dictNext); the
  // definitions block registers its cycler here so this delegation survives the block extraction.
  defineExpose<StudyCardHandle>({
    get editItems() {
      return editItems.value;
    },
    get linkItems() {
      return linkItems.value;
    },
    cycleDictionary: (direction) => dictCycler.value?.(direction),
    replayAudio: () => startAutoAudio(props.isFlipped ? 'flip' : 'front', true),
    unfinishedAnswer: () => null,
    onKey: () => false,
  });

  const cardExample = computed(() => srsStore.getCardExample(props.card.wordId, props.card.readingIndex));
  const exampleLoading = computed(() => srsStore.isCardExampleLoading(props.card.wordId, props.card.readingIndex));

  const exampleRevealed = ref(false);
  const occExpanded = ref(false);

  const sentenceBlock = computed(
    () => layout.value.front.find((b) => b.type === 'exampleSentence') ?? layout.value.back.find((b) => b.type === 'exampleSentence') ?? null
  );

  const sentenceBlurred = computed(() => {
    const opts = resolveOptions<ExampleSentenceBlockOptions>(exampleSentenceDefaults, sentenceBlock.value?.options);
    return opts.blur && !exampleRevealed.value && !(opts.unblurOnFlip && props.isFlipped);
  });

  // Favourite / inline-edit of the displayed example sentence.
  const editingExample = ref(false);
  const favouriting = ref(false);
  const exampleIsCustom = computed(() => !!cardExample.value?.isCustom);
  // Custom examples encode a negated UserExampleSentenceId in sentenceId (see BuildCustomStudyExample).
  const exampleUserSentenceId = computed(() => (cardExample.value?.isCustom ? -cardExample.value.sentenceId : null));

  function buildSource(ex: NonNullable<typeof cardExample.value>): string {
    if (ex.isCustom) return ex.customSource ?? '';
    let source = '';
    if (ex.sourceParent) source += localiseTitle(ex.sourceParent) + ' - ';
    if (ex.sourceDeck) source += localiseTitle(ex.sourceDeck);
    return source;
  }

  const editInitialText = computed(() => (cardExample.value ? buildMarkedText(cardExample.value) : ''));
  const editInitialSource = computed(() => (cardExample.value ? buildSource(cardExample.value) : ''));

  function applyCustomDto(dto: UserExampleSentenceDto) {
    srsStore.setCardExample(props.card.wordId, props.card.readingIndex, {
      sentenceId: -dto.userExampleSentenceId,
      text: dto.text.replace(/\*\*/g, ''),
      wordPosition: 0,
      wordLength: 0,
      isCustom: true,
      customText: dto.text,
      customSource: dto.source,
    });
  }

  async function favouriteExample() {
    const ex = cardExample.value;
    if (!ex || ex.isCustom || favouriting.value) return;
    favouriting.value = true;
    try {
      const dto = await $api<UserExampleSentenceDto>(`user/example-sentences/${props.card.wordId}/${props.card.readingIndex}/favourite`, {
        method: 'POST',
        body: { text: buildMarkedText(ex), source: buildSource(ex) || undefined },
      });
      applyCustomDto(dto);
      toast.add({ severity: 'success', summary: 'Saved as custom sentence', life: 2000 });
    } catch {
      toast.add({ severity: 'error', summary: 'Maximum of 3 custom sentences reached', life: 3000 });
    } finally {
      favouriting.value = false;
    }
  }

  function onExampleSaved(dto: UserExampleSentenceDto) {
    applyCustomDto(dto);
    editingExample.value = false;
  }

  async function onExampleDeleted() {
    editingExample.value = false;
    await srsStore.refreshCardExample(props.card.wordId, props.card.readingIndex);
  }

  watch(
    cardKey,
    () => {
      exampleRevealed.value = false;
      occExpanded.value = false;
      editingExample.value = false;
    }
  );

  const {
    sentences: extraSentences,
    expanded: extraSentencesExpanded,
    canLoadMore: canLoadMoreSentences,
    isLoading: isLoadingMoreSentences,
    loadMore: loadMoreSentences,
    toggle: toggleExtraSentences,
  } = useExtraExampleSentences(() => props.card);

  const headWordTtsText = computed(() => {
    const raw = wordData.value?.mainReading?.text || props.card.wordText || props.card.wordTextPlain;
    return stripRubyMarkup(raw);
  });

  const tts = useTts();

  const cardMedia = useCardMedia();
  const wordAudio = useCardWordAudio();
  const cardMediaEntry = computed(() => cardMedia.get(props.card.wordId, props.card.readingIndex));
  const cardImage = computed(() => cardMediaEntry.value?.image ?? null);
  const cardAudio = computed(() => cardMediaEntry.value?.audio ?? null);

  const hasCardMedia = computed(() => !!cardImage.value || !!cardAudio.value);
  const showMediaEditor = ref(false);
  const showCardNoteEditor = ref(false);
  const imageRetried = ref(false);
  const imageManuallyRevealed = ref(false);

  const cardImageUrl = computed(() => cardImage.value?.url ?? '');
  // The card-image block, if present anywhere, drives image rendering: its list decides the side, its
  // options decide beside/below and blur. An absent block means no image is shown at all.
  const cardImageBlock = computed(
    () => layout.value.front.find((b) => b.type === 'cardImage') ?? layout.value.back.find((b) => b.type === 'cardImage') ?? null
  );
  const imageBesideLayout = computed(() => (cardImageBlock.value?.options?.layout ?? 'beside') === 'beside');
  const imageOnFront = computed(() => layout.value.front.some((b) => b.type === 'cardImage'));
  const imageBlurEnabled = computed(() => cardImageBlock.value?.options?.blur ?? true);

  const imageBlurred = computed(() => imageOnFront.value && imageBlurEnabled.value && !props.isFlipped && !imageManuallyRevealed.value);
  const showBesideImage = computed(() => !!cardImage.value && !!cardImageBlock.value && imageBesideLayout.value && (imageOnFront.value || props.isFlipped));

  const showBackgroundImage = computed(
    () => !!cardImage.value && cardImageBlock.value?.options?.layout === 'background' && (imageOnFront.value || props.isFlipped)
  );

  function playCustomAudio() {
    wordAudio.playWord({
      wordId: props.card.wordId,
      readingIndex: props.card.readingIndex,
      fallbackText: headWordTtsText.value,
      media: cardAudio.value,
      onExpired: async () => (await cardMedia.refreshOne(props.card.wordId, props.card.readingIndex))?.audio ?? null,
    });
  }

  function playHeadwordAudio() {
    wordAudio.stop();
    tts.speakWord(props.card.wordId, props.card.readingIndex, headWordTtsText.value);
  }

  function playCustomToEnd(media: CardMediaDto) {
    return wordAudio.playCustomToEnd({
      media,
      onExpired: async () => (await cardMedia.refreshOne(props.card.wordId, props.card.readingIndex))?.audio ?? null,
    });
  }

  let audioGeneration = 0;

  function afterCardMediaEntry(timeoutMs = 3000): Promise<void> {
    if (cardMediaEntry.value) return Promise.resolve();
    return new Promise((resolve) => {
      const stopWatch = watch(cardMediaEntry, (entry) => {
        if (entry) {
          stopWatch();
          clearTimeout(timer);
          resolve();
        }
      });
      const timer = setTimeout(() => {
        stopWatch();
        resolve();
      }, timeoutMs);
    });
  }

  function afterExampleLoaded(timeoutMs = 3000): Promise<void> {
    if (!exampleLoading.value) return Promise.resolve();
    return new Promise((resolve) => {
      const finish = () => {
        stopWatch();
        clearTimeout(timer);
        resolve();
      };
      const stopWatch = watch(exampleLoading, (loading) => {
        if (!loading) finish();
      });
      const timer = setTimeout(finish, timeoutMs);
    });
  }

  function wait(ms: number): Promise<void> {
    return new Promise((resolve) => setTimeout(resolve, ms));
  }

  // `forced` is the manual replay: the autoplay on/off toggles and the front/back position are ignored,
  // but the custom-audio-replaces-* composition rules still decide what the clip stands in for.
  async function startAutoAudio(mode: 'front' | 'flip', forced = false) {
    const generation = ++audioGeneration;
    const current = () => generation === audioGeneration;

    const onFront = mode === 'front';
    if (onFront && props.isFlipped) return;
    await afterCardMediaEntry();
    if (!current()) return;
    if (onFront && props.isFlipped) return;
    const media = cardAudio.value;

    const plan = buildCardAudioPlan(srsStore.studySettings, {
      onFront,
      forced,
      hasClip: !!media?.url,
      hasSentence: exampleLoading.value || !!cardExample.value?.sentenceId,
      isNewCard: props.card.isNewCard,
      frontHasSentence: frontHasSentence.value,
      sentenceBlurred: sentenceBlurred.value,
      ttsMuted: isTtsMuted(jitenStore.ttsVolume),
    });

    const slots = [...plan.slots];
    for (let i = 0; i < slots.length; i++) {
      if (i > 0) {
        await wait(150);
        if (!current()) return;
      }
      const slot = slots[i];
      if (slot === 'clip') {
        await playCustomToEnd(media!);
        if (!current()) return;
      } else if (slot === 'headword') {
        playHeadwordAudio();
        await afterPlayback(wordAudio.isWordPlaying);
        if (!current()) return;
      } else {
        await afterExampleLoaded();
        if (!current()) return;
        if (cardExample.value?.sentenceId) playExample(cardExample.value);
      }
    }
  }

  async function onImageError() {
    if (imageRetried.value) return;
    imageRetried.value = true;
    await cardMedia.refreshOne(props.card.wordId, props.card.readingIndex);
  }

  const { hasFeature } = useJitenPlus();
  const canEditMedia = computed(() => hasFeature('card-media'));

  const mediaReadings = computed(() => toMediaReadings(wordData.value?.alternativeReadings));

  const droppedFile = ref<File | null>(null);

  const { dragOver: fileDragOver } = useWindowFileDrop({
    enabled: () => authStore.isAuthenticated && canEditMedia.value && !showMediaEditor.value,
    onFile: (file) => {
      droppedFile.value = file;
      showMediaEditor.value = true;
    },
  });

  watch(showMediaEditor, (open) => {
    if (!open) droppedFile.value = null;
  });

  watch(
    cardKey,
    () => {
      wordAudio.stop();
      imageRetried.value = false;
      imageManuallyRevealed.value = false;
      showMediaEditor.value = false;
      showCardNoteEditor.value = false;
      exampleRevealed.value = false;
      startAutoAudio('front');
    },
    { immediate: true }
  );

  onUnmounted(() => {
    audioGeneration++;
    wordAudio.stop();
  });

  function playExample(ex: NonNullable<typeof cardExample.value>) {
    // Custom sentences are encoded with a negated UserExampleSentenceId (see BuildCustomStudyExample).
    if (ex.isCustom) tts.speakCustomSentence(-ex.sentenceId, ex.text);
    else tts.speakSentence(ex.sentenceId, ex.text);
  }

  function revealExample(side: 'front' | 'back' = props.isFlipped ? 'back' : 'front') {
    exampleRevealed.value = true;
    const example = cardExample.value;
    const source = resolveSentenceAudioSource(srsStore.studySettings, {
      onFront: side === 'front',
      hasClip: !!cardAudio.value?.url,
      hasSentence: !!example?.sentenceId,
      ttsMuted: isTtsMuted(jitenStore.ttsVolume),
    });
    if (source === 'tts') playExample(example!);
  }

  const { backRef, answerAnnouncement } = useAnswerReveal(() => props.isFlipped);

  watch(
    () => props.isFlipped,
    (flipped) => {
      if (flipped) startAutoAudio('flip');
    }
  );

  const context: CardContext = {
    card: computed(() => props.card),
    settings: computed(() => srsStore.studySettings),
    isFlipped: toRef(props, 'isFlipped'),
    isPreview: false,
    sample: null,
    compact: computed(() => !!props.compact),
    wordData,
    wordLoading,
    wordLoadFailed,
    writeInActive: computed(() => !!props.writeInActive),
    writeInFrontFurigana: computed(() => props.frontFurigana ?? 'default'),
    writeInOutcome: computed(() => props.writeInOutcome ?? null),
    writeInInputPhase: inputPhase,
    cardImage,
    cardImageUrl,
    cardAudio,
    customAudioPlaying: wordAudio.customPlaying,
    imageBlurred,
    showBesideImage,
    imageBesideLayout,
    showBackgroundImage,
    hasCardMedia,
    canEditCardMedia: computed(() => authStore.isAuthenticated && canEditMedia.value),
    openMediaEditor: () => {
      showMediaEditor.value = true;
    },
    openCardNoteEditor: () => {
      showCardNoteEditor.value = true;
    },
    headWordTtsText,
    playCustomAudio,
    onImageError,
    revealImage: () => {
      imageManuallyRevealed.value = true;
    },
    cardExample,
    exampleLoading,
    exampleRevealed,
    revealExample,
    registerDictCycler,
    registerAddCustomMeaning: (fn) => {
      addCustomMeaning.value = fn;
    },
    registerEditMeanings: (fn) => {
      editMeanings.value = fn;
    },
  };
  provideCardContext(context);
</script>

<template>
  <div class="w-full mx-auto" :class="compact && COMPACT_FILL_CLASS">
    <div
      class="relative bg-surface-0 dark:bg-transparent"
      :class="[studyCardFrameClass(!!compact), compact && COMPACT_FILL_CLASS, { isolate: showBackgroundImage }]"
    >
      <SrsCardBackgroundImage
        v-if="showBackgroundImage"
        ref="backgroundMediaRef"
        :url="cardImageUrl"
        :content-type="cardImage?.contentType"
        :blurred="imageBlurred"
        @error="onImageError"
        @reveal="imageManuallyRevealed = true"
      />

      <!-- Screen-reader announcement when the answer is revealed -->
      <div class="sr-only" role="status" aria-live="polite">{{ answerAnnouncement }}</div>

      <div :class="[{ 'background-top-area relative z-40': showBackgroundImage }, compact && !isFlipped && COMPACT_FILL_CLASS]">
        <!-- Top bar: frequency rank + menu -->
        <div
          class="z-40 flex items-center justify-end gap-2"
          :class="!compact ? 'relative min-h-[1.25rem]' : showBackgroundImage ? 'absolute right-2 top-2' : 'md:absolute md:right-5 md:top-3'"
        >
          <div
            v-if="showFrequencyRankChrome && rankLabel"
            class="text-xs"
            :class="[compact ? ['text-surface-600 dark:text-surface-400', { 'max-md:hidden': rankAfterFlip }] : 'text-gray-400', { 'dark:!text-white': showBackgroundImage }]"
          >
            {{ rankLabel }}
          </div>
          <button
            v-if="showBackgroundImage"
            type="button"
            class="inline-flex h-9 w-9 items-center justify-center rounded-xl transition-colors cursor-pointer text-surface-600 hover:bg-black/5 focus-visible:bg-black/5 dark:text-white dark:hover:bg-white/10 dark:focus-visible:bg-white/10"
            aria-label="Open card media preview"
            title="Open card media preview"
            @pointerdown.stop
            @click.stop="backgroundMediaRef?.openPreview()"
          >
            <i class="pi pi-image text-sm" />
          </button>
          <SrsCardOptionsMenu v-if="!compact" v-slot="{ close }" :card-key="cardKey" :background-image="showBackgroundImage">
            <SrsCardMenuItems :items="editItems" @select="close" />
            <SrsCardMenuItems :items="linkItems" @select="close" />
          </SrsCardOptionsMenu>
        </div>

        <!-- Front (always visible) -->
        <div
          class="relative z-30 flex flex-col items-center"
          :class="[{ 'cursor-pointer': canTapToReveal }, !isFlipped && studyFrontClass(!!compact)]"
          :role="canTapToReveal ? 'button' : undefined"
          :tabindex="canTapToReveal ? 0 : undefined"
          :aria-label="canTapToReveal ? 'Reveal answer' : undefined"
          @click="canTapToReveal && emit('flip')"
        >
          <template v-for="block in frontBlocks" :key="block.id">
            <div
              v-if="frontBlockMasked(block)"
              class="my-2 inline-flex items-center gap-1.5 rounded-full bg-surface-100 px-3 py-1 text-xs text-surface-400 dark:bg-surface-800 dark:text-surface-400"
            >
              <i class="pi pi-eye-slash text-[0.7rem]" />
              Hidden during write-in
            </div>
            <component :is="cardBlockRegistry[block.type].component" v-else :block="block" side="front" />
            <!-- Inline write-in input (sits directly under the word during the input phase) -->
            <div v-if="block.type === 'headword' && inputPhase && $slots.writeInput" class="mt-5 w-full" @click.stop>
              <slot name="writeInput" />
            </div>
          </template>

          <SrsRevealHint v-if="canTapToReveal" :key="cardKey" :class="{ 'max-md:my-auto': compact }" />
        </div>
      </div>

      <!-- Back (shown when flipped) -->
      <Transition name="srs-reveal">
        <div
          v-if="isFlipped"
          ref="backRef"
          role="region"
          aria-label="Answer"
          tabindex="-1"
          class="relative z-30 border-t border-surface-200 dark:border-surface-700 focus:outline-none"
          :class="[compact ? 'mt-3 pt-2.5' : 'mt-6 pt-6', { 'background-answer-area': showBackgroundImage }]"
        >
          <div :class="{ 'grid grid-cols-[minmax(0,1fr)_13.75rem] gap-x-10': sideBlocks.length }">
            <div class="min-w-0">
              <div
                v-if="compact && rankAfterFlip && showFrequencyRankChrome && rankLabel"
                class="float-right ml-3 text-xs leading-5 text-surface-600 dark:text-surface-400 md:hidden"
                :class="{ 'dark:!text-white': showBackgroundImage }"
              >
                {{ rankLabel }}
              </div>
              <template v-for="section in mainSections" :key="section.key">
                <div v-if="section.details" class="mt-4 flex flex-wrap gap-x-6 gap-y-4 first:mt-0">
                  <div v-for="block in section.blocks" :key="block.id" :class="detailBlockClass(block.type)">
                    <component :is="cardBlockRegistry[block.type].component" :block="block" side="back" />
                  </div>
                </div>
                <template v-else>
                  <component :is="cardBlockRegistry[block.type].component" v-for="block in section.blocks" :key="block.id" :block="block" side="back" />
                </template>
              </template>
            </div>
            <div v-if="sideBlocks.length" class="flex min-w-0 flex-col gap-4">
              <div v-for="block in sideBlocks" :key="block.id">
                <component :is="cardBlockRegistry[block.type].component" :block="block" side="back" />
              </div>
            </div>
          </div>
          <component :is="cardBlockRegistry[block.type].component" v-for="block in columns.foot" :key="block.id" :block="block" side="back" />
        </div>
      </Transition>

      <div
        v-if="fileDragOver"
        class="pointer-events-none absolute inset-0 z-40 border-2 border-dashed border-primary-500 bg-primary-50/90 dark:bg-surface-900/90"
        :class="compact ? 'md:rounded-xl' : 'rounded-2xl'"
      >
        <div class="sticky top-0 flex flex-col items-center gap-2 px-4 pt-16 text-center text-primary-700 dark:text-primary-200">
          <i class="pi pi-cloud-upload !text-3xl" aria-hidden="true" />
          <span class="text-lg font-medium">Drop an image or audio clip to add it to this card</span>
        </div>
      </div>
    </div>

    <SrsCardNoteDialog
      v-model:visible="showCardNoteEditor"
      :subject="card.wordTextPlain"
      :note="card.cardNote"
      :placeholder="CARD_NOTE_PLACEHOLDER"
      :save-note="(cardNote) => srsStore.saveWordNotes(card.wordId, { cardNote })"
    />
    <Dialog v-model:visible="showMediaEditor" modal header="Card media" :style="{ width: '32rem' }" :breakpoints="{ '640px': '94vw' }">
      <CardMediaEditor :word-id="card.wordId" :reading-index="card.readingIndex" :readings="mediaReadings" :dropped-file="droppedFile" />
    </Dialog>
  </div>
</template>

<style scoped src="../assets/css/srsCardBackground.css" />
