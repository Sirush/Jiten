<script setup lang="ts">
  import type { CardLayoutBlock, HeadwordBlockOptions } from '~/types';
  import { headwordDefaults, resolveOptions } from './cardBlockOptions';
  import { useCardContext } from './useCardContext';
  import { pitchColourClasses } from '~/utils/pitchAccent';
  import { compactHeadwordSize } from '~/utils/studyScreen';

  const props = defineProps<{ block: CardLayoutBlock; side: 'front' | 'back' }>();
  const opts = computed(() => resolveOptions<HeadwordBlockOptions>(headwordDefaults, props.block.options));

  const {
    card,
    isFlipped,
    isPreview,
    sample,
    compact,
    wordData,
    writeInFrontFurigana,
    writeInOutcome,
    headWordTtsText,
    cardAudio,
    customAudioPlaying,
    playCustomAudio,
    cardImage,
    showBesideImage,
    showBackgroundImage,
    imageBlurred,
    cardImageUrl,
    onImageError,
    revealImage,
  } = useCardContext();

  const convertToRuby = useConvertToRuby();
  const jitenStore = useJitenStore();

  const COMPACT_SIZES = {
    small: { phone: 32, wideClass: 'md:text-4xl' },
    default: { phone: 40, wideClass: 'md:text-5xl' },
    large: { phone: 48, wideClass: 'md:text-6xl' },
  } as const;
  const compactSize = computed(() => COMPACT_SIZES[opts.value.size === 'small' || opts.value.size === 'large' ? opts.value.size : 'default']);
  const audioButtonCount = computed(() => (showAudioButton.value && card.value ? 1 : 0) + (cardAudio.value ? 1 : 0));
  const wordLength = computed(() => Array.from(frontPlain.value).length);
  /** Longer words share the row with the audio buttons; shorter ones stay centred with the buttons hanging off their side. */
  const audioInline = computed(() => audioBelow.value || wordLength.value > 5);
  const compactStyle = computed(() =>
    compact.value ? { '--compact-word-size': compactHeadwordSize(wordLength.value, compactSize.value.phone, audioButtonCount.value) } : undefined
  );

  const sizeClass = computed(() => {
    if (compact.value) return ['compact-word', compactSize.value.wideClass];
    switch (opts.value.size) {
      case 'small':
        return 'text-3xl md:text-4xl';
      case 'large':
        return 'text-5xl md:text-6xl';
      default:
        return 'text-4xl md:text-5xl';
    }
  });

  const isNewCard = computed(() => (isPreview ? sample!.isNew : !!card.value?.isNewCard));

  const showRubyOnFront = computed(() => {
    if (isFlipped.value) return false;
    const wf = writeInFrontFurigana.value;
    if (wf === 'hide') return false;
    if (wf === 'show') return true;
    switch (opts.value.furigana) {
      case 'shown':
        return true;
      case 'newOnly':
        return isNewCard.value;
      default:
        return false;
    }
  });

  const showAudioButton = computed(() => opts.value.showAudioButton && !isPreview);

  const headwordWrapRef = ref<HTMLElement | null>(null);
  const audioButtonsRef = ref<HTMLElement | null>(null);
  const audioBelow = ref(false);

  function measureAudioPlacement() {
    const wrap = headwordWrapRef.value;
    const btns = audioButtonsRef.value;
    const column = wrap?.parentElement?.parentElement;
    if (!wrap || !btns || !column) return;
    const sides = compact.value ? 2 : 1;
    const wordWidth = compact.value ? (wrap.firstElementChild as HTMLElement).offsetWidth : wrap.offsetWidth;
    audioBelow.value = wordWidth + sides * btns.offsetWidth + 14 > column.clientWidth + (compact.value ? 24 : 0);
  }

  let audioObserver: ResizeObserver | null = null;
  onMounted(() => {
    audioObserver = new ResizeObserver(measureAudioPlacement);
    watch(
      [headwordWrapRef, audioButtonsRef],
      () => {
        audioObserver?.disconnect();
        const wrap = headwordWrapRef.value;
        const column = wrap?.parentElement?.parentElement;
        for (const el of [column, wrap, audioButtonsRef.value]) {
          if (el) audioObserver?.observe(el);
        }
        measureAudioPlacement();
      },
      { immediate: true, flush: 'post' }
    );
  });
  onUnmounted(() => audioObserver?.disconnect());

  // Back only: before the flip the colour would give away the pitch.
  const backPitchClass = computed(() => {
    if (!jitenStore.pitchAccentColours || writeInOutcome.value) return '';
    const reading = isPreview ? sample!.wordRuby : wordData.value?.mainReading?.text || card.value?.wordText || '';
    const accents = isPreview ? [sample!.pitchAccent] : wordData.value?.pitchAccents || card.value?.pitchAccents;
    return pitchColourClasses(reading, accents);
  });

  const frontPlain = computed(() => (isPreview ? sample!.wordPlain : (card.value?.wordTextPlain ?? '')));
  const frontRubyHtml = computed(() => convertToRuby(isPreview ? sample!.wordRuby : card.value?.wordText || card.value?.wordTextPlain || '', true));
  const backRubyHtml = computed(() =>
    convertToRuby(isPreview ? sample!.wordRuby : wordData.value?.mainReading?.text || card.value?.wordText || card.value?.wordTextPlain || '', true)
  );
</script>

<template>
  <!-- Plain text before flip, ruby text after flip. -->
  <div class="flex items-center justify-center gap-4 md:grid md:grid-cols-[1fr_auto_1fr]" :class="{ 'mb-2': !compact }" :style="compactStyle">
    <div class="hidden md:block" aria-hidden="true" />
    <div
      ref="headwordWrapRef"
      class="relative flex items-center"
      :class="[{ 'flex-col': !compact }, showBackgroundImage ? 'background-headword dark:text-white' : undefined]"
    >
      <div v-if="showRubyOnFront" class="text-center font-noto-sans head-word" :class="sizeClass" lang="ja" v-html="frontRubyHtml" />
      <div v-else-if="!isFlipped" class="text-center font-noto-sans" :class="sizeClass" lang="ja">
        {{ frontPlain }}
      </div>
      <div
        v-else
        class="text-center font-noto-sans head-word"
        :class="[sizeClass, backPitchClass, { 'writein-correct': writeInOutcome === 'correct', 'writein-wrong': writeInOutcome === 'wrong' }]"
        lang="ja"
        v-html="backRubyHtml"
      />
      <div
        v-if="(showAudioButton && card) || cardAudio"
        ref="audioButtonsRef"
        class="flex items-center md:hidden"
        :class="(compact ? audioInline : audioBelow) ? (compact ? 'ml-1 shrink-0' : 'mt-1') : 'absolute left-full top-1/2 -translate-y-1/2 ml-1.5'"
      >
        <TtsButton
          v-if="showAudioButton && card"
          :text="headWordTtsText"
          :word-id="card.wordId"
          :reading-index="card.readingIndex"
          :size="compact ? 'md' : 'lg'"
          :class="compact ? 'h-11 w-9' : 'p-1.5'"
          @click.stop
        />
        <button
          v-if="cardAudio"
          type="button"
          class="inline-flex items-center justify-center text-surface-400 hover:text-primary-500 transition-colors cursor-pointer"
          :class="[compact ? 'h-11 w-9' : 'p-1.5', { '!text-primary-500': customAudioPlaying }]"
          title="Play custom audio"
          @click.stop="playCustomAudio"
        >
          <i class="pi pi-play-circle" :class="compact ? 'text-base' : '!text-3xl'" />
        </button>
      </div>
    </div>
    <div class="hidden min-w-0 md:flex md:items-center md:gap-3">
      <TtsButton v-if="showAudioButton && card" :text="headWordTtsText" :word-id="card.wordId" :reading-index="card.readingIndex" size="md" @click.stop />
      <button
        v-if="cardAudio"
        type="button"
        class="inline-flex items-center justify-center text-surface-400 hover:text-primary-500 transition-colors cursor-pointer"
        :class="{ '!text-primary-500': customAudioPlaying }"
        title="Play custom audio"
        @click.stop="playCustomAudio"
      >
        <i class="pi pi-play-circle text-base" />
      </button>
      <SrsCardImage
        v-if="showBesideImage"
        :url="cardImageUrl"
        :content-type="cardImage?.contentType"
        :blurred="imageBlurred"
        img-class="max-h-36 w-auto max-w-full rounded-lg object-contain border border-surface-200 dark:border-surface-700"
        @error="onImageError"
        @reveal="revealImage"
      />
    </div>
  </div>
</template>

<style scoped>
  .compact-word {
    line-height: 1.15;
  }

  @media (max-width: 767.98px) {
    .compact-word {
      font-size: var(--compact-word-size);
    }
  }

  .head-word :deep(rt) {
    font-size: calc(0.35em * var(--jiten-furigana-scale, 1)) !important;
    font-weight: 700;
    color: light-dark(var(--p-surface-700), var(--p-surface-400));
  }

  :global(.dark-mode .background-headword .head-word rt) {
    color: rgb(255 255 255 / 0.9) !important;
  }

  .head-word.pitch-coloured :deep(rt),
  .head-word.pitch-kana {
    color: var(--pitch-colour);
  }

  /* Write-in reveal: tint the furigana reading to echo whether the typed reading matched. */
  .head-word.writein-correct :deep(rt) {
    color: var(--p-green-500);
  }
  .head-word.writein-wrong :deep(rt) {
    color: var(--p-red-500);
  }
</style>
