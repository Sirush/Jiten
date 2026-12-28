<script setup lang="ts">
  import type { CardLayoutBlock, ExampleSentenceBlockOptions, SentenceFuriganaMode, UserExampleSentenceDto } from '~/types';
  import { getMediaTypeText } from '~/utils/mediaTypeMapper';
  import { sanitiseHtml } from '~/utils/sanitiseHtml';
  import { sentenceRubyHtml, visibleFurigana } from '~/utils/sentenceRuby';
  import ExampleSentenceEntry from '~/components/ExampleSentenceEntry.vue';
  import InlineSentenceEditor from '~/components/InlineSentenceEditor.vue';
  import { useToast } from 'primevue/usetoast';
  import { exampleSentenceDefaults, resolveOptions } from './cardBlockOptions';
  import { useCardContext } from './useCardContext';
  import { buildMarkedText } from '~/utils/parseCustomSentence';

  const props = defineProps<{ block: CardLayoutBlock; side: 'front' | 'back' }>();
  const opts = computed(() => resolveOptions<ExampleSentenceBlockOptions>(exampleSentenceDefaults, props.block.options));

  const { card, isFlipped, isPreview, sample, compact, cardExample, exampleLoading, exampleRevealed, revealExample } = useCardContext();

  const { $api } = useNuxtApp();
  const authStore = useAuthStore();
  const jitenStore = useJitenStore();
  const localiseTitle = useLocaliseTitle();
  const srsStore = useSrsStore();
  const toast = useToast();
  const { limits: planLimits } = useJitenPlus();

  const stateHex = useWordStateHex();

  const blurred = computed(() => opts.value.blur && !exampleRevealed.value && !(opts.value.unblurOnFlip && isFlipped.value));

  const actionClass = computed(() =>
    compact.value ? 'h-11 w-7 md:h-8 md:w-8 rounded focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary-500' : ''
  );
  const saveIcon = computed(() => {
    if (compact.value) return exampleIsCustom.value ? 'pi-bookmark-fill' : 'pi-bookmark';
    return exampleIsCustom.value ? 'pi-star-fill' : 'pi-star';
  });

  const sizeClass = computed(() => (opts.value.size === 'small' ? 'text-sm' : opts.value.size === 'large' ? 'text-lg' : 'text-base'));

  const hiddenWordId = computed(() => (isFlipped.value ? undefined : card.value?.wordId));

  const furiganaMode = computed<SentenceFuriganaMode>(() => (opts.value.furigana === 'inherit' ? jitenStore.sentenceFurigana : opts.value.furigana));
  const readingHiddenWordId = computed(() => hiddenWordId.value ?? (furiganaMode.value === 'exceptTarget' ? card.value?.wordId : undefined));

  const previewHtml = computed(() => {
    if (!isPreview) return '';
    const { text, word } = sample!.example;
    const idx = text.indexOf(word);
    if (idx < 0) return text;
    return text.slice(0, idx) + `<span class="text-primary-500 dark:text-primary-500 font-bold">${word}</span>` + text.slice(idx + word.length);
  });

  const exampleSentenceHtml = computed(() => {
    const ex = cardExample.value;
    if (!ex) return null;
    if (ex.isCustom && ex.customText) {
      return parseCustomSentenceHtml(ex.customText);
    }
    const { text, wordPosition, wordLength } = ex;
    const shown = new Set(visibleFurigana(ex.furigana, furiganaMode.value, readingHiddenWordId.value));
    const peek = jitenStore.furiganaOnHover;
    const coloured = jitenStore.colourWordsByState && authStore.isAuthenticated && !!ex.words?.length;
    if (coloured || (ex.furigana?.length && (shown.size > 0 || peek))) {
      return sanitiseHtml(
        sentenceRubyHtml(text, wordPosition, wordLength, ex.furigana ?? [], {
          showReading: (g) => shown.has(g),
          revealOnHover: peek ? (g) => g.wordId !== hiddenWordId.value : undefined,
          words: ex.words ?? undefined,
          colourOf: coloured ? (w) => (w.wordId === hiddenWordId.value ? null : stateHex(w.states)) : undefined,
        })
      );
    }
    if (wordPosition < 0 || wordLength <= 0 || wordPosition >= text.length) {
      return text;
    }
    const before = text.substring(0, wordPosition);
    const word = text.substring(wordPosition, wordPosition + wordLength);
    const after = text.substring(wordPosition + wordLength);
    const html = `${before}<span class="text-primary-500 dark:text-primary-500 font-bold">${word}</span>${after}`;
    return sanitiseHtml(html);
  });

  const editingExample = ref(false);
  const detailsRevealed = ref(false);
  const exampleHasSource = computed(() => !!(cardExample.value?.isCustom ? cardExample.value.customSource : cardExample.value?.sourceDeck));
  const canRevealDetails = computed(() => !opts.value.showActions || (!opts.value.showSource && exampleHasSource.value));
  const actionsVisible = computed(() => opts.value.showActions || detailsRevealed.value);
  const sourceVisible = computed(() => opts.value.showSource || detailsRevealed.value);
  const favouriting = ref(false);
  const exampleIsCustom = computed(() => !!cardExample.value?.isCustom);
  // Custom examples encode a negated UserExampleSentenceId in sentenceId (see BuildCustomStudyExample).
  const exampleUserSentenceId = computed(() => (cardExample.value?.isCustom ? -cardExample.value.sentenceId : null));

  function buildSource(ex: NonNullable<typeof cardExample.value>): string {
    if (ex.isCustom) return ex.customSource ?? '';
    let source = '';
    if (ex.sourceParent) source += localiseTitle(ex.sourceParent) + ' - ';
    if (ex.sourceDeck) source += localiseTitle(ex.sourceDeck);
    return clampSentenceSource(source);
  }

  const editInitialText = computed(() => (cardExample.value ? buildMarkedText(cardExample.value) : ''));
  const editInitialSource = computed(() => (cardExample.value ? buildSource(cardExample.value) : ''));

  function applyCustomDto(dto: UserExampleSentenceDto) {
    if (!card.value) return;
    srsStore.setCardExample(card.value.wordId, card.value.readingIndex, {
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
    if (!ex || ex.isCustom || favouriting.value || !card.value) return;
    favouriting.value = true;
    try {
      const dto = await $api<UserExampleSentenceDto>(`user/example-sentences/${card.value.wordId}/${card.value.readingIndex}/favourite`, {
        method: 'POST',
        body: { text: buildMarkedText(ex), source: buildSource(ex) || undefined },
      });
      applyCustomDto(dto);
      toast.add({ severity: 'success', summary: 'Saved as custom sentence', life: 2000 });
    } catch {
      toast.add({ severity: 'error', summary: `Maximum of ${planLimits.value.customSentencesPerWord} custom sentences reached`, life: 3000 });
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
    if (card.value) await srsStore.refreshCardExample(card.value.wordId, card.value.readingIndex);
  }

  const {
    sentences: extraSentences,
    expanded: extraSentencesExpanded,
    canLoadMore: canLoadMoreSentences,
    isLoading: isLoadingMoreSentences,
    loadMore: loadMoreSentences,
    toggle: toggleExtraSentences,
  } = useExtraExampleSentences(card);

  watch(
    () => (card.value ? `${card.value.wordId}-${card.value.readingIndex}` : ''),
    () => {
      editingExample.value = false;
      detailsRevealed.value = false;
    }
  );
</script>

<template>
  <div v-if="isPreview" class="my-4 w-full" @click.stop>
    <blockquote
      class="relative inline-block border-l-4 border-primary-500 pl-5 pr-3 py-3 bg-surface-50 dark:bg-surface-800 rounded-r shadow-sm overflow-hidden w-full"
      :class="{ 'blur-md grayscale select-none cursor-pointer': blurred }"
      @click.stop="revealExample(side)"
    >
      <div class="float-right ml-2 mt-0.5 flex items-center gap-1">
        <template v-if="opts.showActions">
          <i class="pi pi-volume-up text-sm text-surface-400" />
          <i class="pi pi-star text-sm text-surface-400" />
          <i class="pi pi-pencil text-sm text-surface-400" />
        </template>
        <i v-if="!opts.showActions || !opts.showSource" class="pi pi-ellipsis-v text-[0.65rem] text-surface-400" />
      </div>
      <div class="leading-relaxed" :class="sizeClass" lang="ja" v-html="previewHtml" />
    </blockquote>
    <div v-if="opts.showSource" class="flex items-baseline mt-1">
      <span class="text-xs italic mr-2 ml-4 shrink-0">Source:</span>
      <span class="text-xs text-primary-600 min-w-0 [overflow-wrap:anywhere]">{{ sample!.example.source }}</span>
    </div>
  </div>
  <div v-else-if="exampleSentenceHtml || exampleLoading || editingExample || side === 'back'" class="w-full" :class="compact ? 'my-3' : 'my-4'" @click.stop>
    <InlineSentenceEditor
      v-if="editingExample && card"
      :word-id="card.wordId"
      :reading-index="card.readingIndex"
      :initial-text="editInitialText"
      :initial-source="editInitialSource"
      :user-sentence-id="exampleUserSentenceId"
      @saved="onExampleSaved"
      @deleted="onExampleDeleted"
      @cancel="editingExample = false"
    />
    <template v-else>
      <template v-if="exampleSentenceHtml">
        <blockquote
          class="relative overflow-hidden w-full"
          :class="[
            compact
              ? 'flow-root rounded bg-surface-100 py-2 pl-3 pr-1 dark:bg-surface-800'
              : [
                  'inline-block border-l-4 pl-5 pr-3 py-3 bg-surface-50 dark:bg-surface-800 rounded-r shadow-sm',
                  cardExample?.isCustom ? 'border-yellow-500' : 'border-primary-500',
                ],
            { 'blur-md grayscale select-none cursor-pointer': blurred },
          ]"
          @click.stop="revealExample(side)"
        >
          <!-- Floated so long sentences wrap under the actions instead of staying in a narrow column. -->
          <div
            v-if="cardExample?.isIPlusOne || actionsVisible || canRevealDetails"
            class="float-right ml-2 flex items-center"
            :class="compact ? '-my-2 md:-my-0.5' : 'mt-0.5 gap-1'"
          >
            <span v-if="cardExample?.isIPlusOne" class="h-5 inline-flex items-center"><IPlusOneBadge /></span>
            <div v-if="actionsVisible || canRevealDetails" class="flex items-center" :class="[{ 'gap-1': !compact }, { 'pointer-events-none': blurred }]">
              <TtsButton
                v-if="cardExample && actionsVisible"
                :text="cardExample.text"
                :sentence-id="cardExample.isCustom ? undefined : cardExample.sentenceId"
                :custom-sentence-id="cardExample.isCustom ? -cardExample.sentenceId : undefined"
                type="sentence"
                size="sm"
                :class="actionClass"
              />
              <button
                v-if="authStore.isAuthenticated && cardExample && actionsVisible"
                class="inline-flex items-center justify-center transition-colors"
                :class="[actionClass, exampleIsCustom ? 'text-yellow-500' : 'text-surface-400 hover:text-yellow-500']"
                :disabled="exampleIsCustom || favouriting"
                :title="exampleIsCustom ? 'Saved as custom sentence' : 'Save as custom sentence'"
                @pointerdown.stop
                @click.stop="favouriteExample"
              >
                <i class="pi text-sm" :class="saveIcon" />
              </button>
              <button
                v-if="authStore.isAuthenticated && cardExample && actionsVisible"
                class="inline-flex items-center justify-center text-surface-400 hover:text-primary-500 transition-colors cursor-pointer"
                :class="actionClass"
                title="Edit sentence"
                @pointerdown.stop
                @click.stop="editingExample = true"
              >
                <i class="pi pi-pencil text-sm" />
              </button>
              <SentenceDetailsToggle v-if="canRevealDetails" v-model="detailsRevealed" />
            </div>
          </div>
          <div class="leading-relaxed" :class="sizeClass" lang="ja" v-html="exampleSentenceHtml" />
        </blockquote>
      </template>
      <div
        v-else-if="exampleLoading"
        role="status"
        aria-label="Loading example sentence"
        :class="
          compact
            ? 'rounded bg-surface-100 py-2 pl-3 pr-1 dark:bg-surface-800'
            : 'inline-block w-full overflow-hidden border-l-4 border-surface-300 bg-surface-50 py-3 pl-5 pr-3 rounded-r shadow-sm dark:border-surface-600 dark:bg-surface-800'
        "
      >
        <div class="flex items-center leading-relaxed" :class="sizeClass">
          &nbsp;
          <div class="h-4 w-3/4 rounded bg-surface-200 motion-safe:animate-pulse dark:bg-surface-700" />
        </div>
      </div>

      <div :class="{ 'flex items-center justify-between gap-3': compact }">
        <template v-if="exampleSentenceHtml && sourceVisible">
          <div v-if="cardExample?.isCustom && cardExample.customSource" class="flex min-w-0 items-baseline" :class="{ 'mt-1': !compact }">
            <span class="text-xs italic mr-2 shrink-0" :class="{ 'ml-4': !compact }">Source:</span>
            <span class="text-xs min-w-0 [overflow-wrap:anywhere]">{{ cardExample.customSource }}</span>
          </div>
          <div v-else-if="cardExample?.sourceDeck" class="flex min-w-0 items-baseline" :class="{ 'mt-1': !compact }">
            <span class="text-xs italic mr-2 shrink-0" :class="{ 'ml-4': !compact }">Source:</span>
            <div class="inline-flex items-center text-xs flex-wrap min-w-0 [overflow-wrap:anywhere]">
              <NuxtLink
                v-if="cardExample.sourceParent"
                :to="`/decks/media/${cardExample.sourceParent.deckId}/detail`"
                target="_blank"
                class="hover:underline text-primary-600"
              >
                {{ localiseTitle(cardExample.sourceParent) }}
              </NuxtLink>
              <span v-if="cardExample.sourceParent" class="mx-1">-</span>
              <NuxtLink :to="`/decks/media/${cardExample.sourceDeck.deckId}/detail`" target="_blank" class="hover:underline text-primary-600">
                {{ localiseTitle(cardExample.sourceDeck) }}
              </NuxtLink>
              &nbsp; ({{ getMediaTypeText(cardExample.sourceDeck.mediaType) }})
            </div>
          </div>
        </template>
        <button
          class="text-xs text-gray-400 hover:text-gray-500 dark:text-gray-400 dark:hover:text-gray-400 flex shrink-0 items-center gap-1 cursor-pointer"
          :class="compact ? 'ml-auto max-md:min-h-11' : 'mt-1 ml-1'"
          @pointerdown.stop
          @click="toggleExtraSentences"
        >
          <i :class="extraSentencesExpanded ? 'pi pi-chevron-up' : 'pi pi-plus'" class="text-[0.6rem]" />
          {{ extraSentencesExpanded ? 'Hide extra sentences' : 'See more sentences' }}
        </button>
      </div>

      <div v-if="extraSentencesExpanded" class="mt-2 space-y-2">
        <ExampleSentenceEntry
          v-for="(sentence, i) in extraSentences"
          :key="`${card?.wordId}-${card?.readingIndex}-${i}`"
          :example-sentence="sentence"
          :show-source="opts.showSource"
          :show-actions="opts.showActions"
          revealable
          :furigana-mode="furiganaMode"
          :hidden-word-id="hiddenWordId"
        />
        <div v-if="extraSentences.length === 0 && !isLoadingMoreSentences" class="text-xs text-gray-500 dark:text-gray-400 ml-1">
          No other sentences for this word.
        </div>
        <div v-if="isLoadingMoreSentences" class="border-l-4 border-surface-300 dark:border-surface-600 pl-5 pr-3 py-3 bg-gray-50 dark:bg-gray-900 rounded-r">
          <div class="h-5 w-3/4 bg-surface-200 dark:bg-surface-700 rounded animate-pulse" />
        </div>
        <button
          v-if="extraSentences.length > 0 && canLoadMoreSentences"
          class="text-xs text-gray-400 hover:text-gray-500 dark:text-gray-400 dark:hover:text-gray-400 ml-1 flex items-center gap-1 cursor-pointer"
          :disabled="isLoadingMoreSentences"
          @pointerdown.stop
          @click="loadMoreSentences"
        >
          <i class="pi pi-plus text-[0.6rem]" />
          Load more
        </button>
        <div v-else-if="extraSentences.length > 0 && !isLoadingMoreSentences" class="text-xs text-gray-500 dark:text-gray-400 ml-1">No more sentences.</div>
      </div>
    </template>
  </div>
</template>
