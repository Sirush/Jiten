<script setup lang="ts">
  import { useSrsStore } from '~/stores/srsStore';
  import { DeckOrder, StudyDeckType, type StudyDeckDto } from '~/types';
  import { formatNumber } from '~/utils/formatNumber';
  import { coverUrl } from '~/utils/coverImage';
  import { formatRelativeTime } from '~/utils/relativeTime';
  import { groupFilterSummary } from '~/utils/mediaGroup';
  import { studyDeckPresentation } from '~/utils/studyDeckPresentation';
  import { defaultFrequencySourceName } from '~/utils/frequencySource';

  const props = defineProps<{
    deck: StudyDeckDto;
    index: number;
    total: number;
    feedsNewCards?: boolean;
  }>();

  const emit = defineEmits<{
    dragStart: [event: PointerEvent];
    move: [to: number];
    edit: [];
    download: [];
    remove: [];
  }>();

  const srsStore = useSrsStore();
  const router = useRouter();
  const localiseTitle = useLocaliseTitle();
  const { fetched: planFetched, hasFeature } = useJitenPlus();

  const presentation = computed(() => studyDeckPresentation(props.deck, localiseTitle));
  const deckTitle = computed(() => presentation.value.title);
  const parentTitle = computed(() =>
    localiseTitle({ originalTitle: props.deck.parentTitle ?? '', romajiTitle: props.deck.parentRomajiTitle, englishTitle: props.deck.parentEnglishTitle })
  );
  const isKanjiDeck = computed(() => props.deck.deckType === StudyDeckType.KanjiDynamic);

  const wordProgressColours = {
    learningBar: 'bg-purple-500/30 dark:bg-purple-400/25',
    youngBar: 'bg-purple-500/60 dark:bg-purple-300/50',
    matureBar: 'bg-purple-600',
    barLabel: 'bg-black/25',
    matureText: 'text-purple-800 dark:text-purple-400',
    youngText: 'text-purple-700 dark:text-purple-300',
    learningText: 'text-purple-600 dark:text-purple-200',
  };
  const kanjiProgressColours: typeof wordProgressColours = {
    learningBar: 'bg-teal-500/30 dark:bg-teal-400/20',
    youngBar: 'bg-teal-500/60 dark:bg-teal-400/30',
    matureBar: 'bg-teal-600 dark:bg-teal-500',
    barLabel: 'bg-black/40',
    matureText: 'text-teal-900 dark:text-teal-400',
    youngText: 'text-teal-800 dark:text-teal-300',
    learningText: 'text-teal-700 dark:text-teal-200',
  };
  const progressColours = computed(() => (isKanjiDeck.value ? kanjiProgressColours : wordProgressColours));

  const kanjiMediaCover = computed(() => {
    const source = isKanjiDeck.value ? props.deck.kanjiSourceDecks?.[0] : undefined;
    const url = getCoverUrl(source?.coverName ?? undefined);
    return source && url ? { deckId: source.deckId, url } : null;
  });

  function getCoverUrl(coverName?: string) {
    if (!coverName || coverName === 'nocover.jpg') return null;
    return coverUrl(coverName, 'sm');
  }

  function openDeckList() {
    router.push(`/srs/decks/${props.deck.userStudyDeckId}/${isKanjiDeck.value ? 'kanji' : 'vocabulary'}`);
  }

  const orderLabels: Record<number, string> = {
    [DeckOrder.Chronological]: 'Chronological',
    [DeckOrder.GlobalFrequency]: 'Global frequency',
    [DeckOrder.DeckFrequency]: 'Deck frequency',
    [DeckOrder.ImportOrder]: 'Import order',
    [DeckOrder.Random]: 'Random',
    [DeckOrder.SentenceUnlock]: 'Sentence unlock',
  };

  function pct(count: number, total: number) {
    return total > 0 ? ((count / total) * 100).toFixed(1) : '0.0';
  }

  function effectiveTotal(deck: StudyDeckDto) {
    return Math.max(0, deck.totalWords - deck.blacklistedCount - deck.suspendedCount);
  }

  function knownPct(deck: StudyDeckDto) {
    return pct(deck.masteredCount + deck.reviewCount, effectiveTotal(deck));
  }

  function maturePct(deck: StudyDeckDto) {
    return pct(deck.masteredCount + deck.matureCount, effectiveTotal(deck));
  }

  function combinedPct(deck: StudyDeckDto) {
    return pct(deck.masteredCount + deck.reviewCount + deck.learningCount, effectiveTotal(deck));
  }

  function deckOrderLabel(deck: StudyDeckDto): string | undefined {
    if (deck.deckType === StudyDeckType.GlobalDynamic && deck.order === DeckOrder.GlobalFrequency) return undefined;
    if (deck.order === DeckOrder.SentenceUnlock && planFetched.value && !hasFeature('sentence-order')) return 'Deck frequency (sentence unlock needs Jiten+)';
    if (deck.order === DeckOrder.GlobalFrequency && deck.deckType !== StudyDeckType.Smart)
      return `${defaultFrequencySourceName(srsStore.studySettings) ?? 'Global'} frequency`;
    return orderLabels[deck.order];
  }

  function frequencyDeckLabel(deck: StudyDeckDto): string {
    const source = deck.frequencyMediaType ? getMediaTypeText(deck.frequencyMediaType) : deck.frequencySourceName;
    const min = formatNumber(deck.minGlobalFrequency ?? 1);
    const range = deck.maxGlobalFrequency ? `${min}-${formatNumber(deck.maxGlobalFrequency)}` : `${min}+`;
    return source ? `Rank ${range} in ${source}` : `Rank ${range}, global`;
  }
</script>

<template>
  <div
    class="flex flex-col sm:flex-row sm:items-center gap-2 sm:gap-4 p-4 bg-surface-0 dark:bg-surface-900 rounded-xl shadow-sm border border-surface-200 dark:border-surface-700 transition-opacity"
  >
    <div class="flow-root sm:flex sm:items-center sm:gap-4 flex-1 min-w-0">
      <div
        v-if="total > 1"
        class="hidden sm:block flex-shrink-0 cursor-grab active:cursor-grabbing text-gray-400 hover:text-gray-600 dark:hover:text-gray-300"
        style="touch-action: none"
        @pointerdown="emit('dragStart', $event)"
      >
        <Icon name="material-symbols:drag-indicator" size="20" />
      </div>

      <NuxtLink
        v-if="deck.deckType === StudyDeckType.MediaDeck && deck.deckId"
        :to="`/decks/media/${deck.deckId}/detail`"
        class="w-12 h-16 sm:w-16 sm:h-20 float-left mr-3 mb-1 sm:float-none sm:mr-0 sm:mb-0 flex-shrink-0 rounded overflow-hidden bg-surface-100 dark:bg-surface-700"
      >
        <img
          v-if="getCoverUrl(deck.coverName) || getCoverUrl(deck.parentCoverName)"
          :src="(getCoverUrl(deck.coverName) || getCoverUrl(deck.parentCoverName))!"
          :alt="deck.title"
          class="w-full h-full object-cover"
        />
        <div v-else class="w-full h-full flex items-center justify-center text-gray-400">
          <Icon name="material-symbols:book-2" size="24" />
        </div>
      </NuxtLink>
      <NuxtLink
        v-else-if="deck.deckType === StudyDeckType.MediaGroup && deck.groupCoverNames?.length && presentation.link"
        :to="presentation.link!"
        class="w-12 h-16 sm:w-16 sm:h-20 float-left mr-3 mb-1 sm:float-none sm:mr-0 sm:mb-0 flex-shrink-0"
      >
        <StackedCover :covers="deck.groupCoverNames" :alt="deckTitle" />
      </NuxtLink>
      <NuxtLink
        v-else-if="kanjiMediaCover"
        :to="`/decks/media/${kanjiMediaCover.deckId}/detail`"
        class="relative w-12 h-16 sm:w-16 sm:h-20 float-left mr-3 mb-1 sm:float-none sm:mr-0 sm:mb-0 flex-shrink-0 rounded overflow-hidden bg-surface-100 dark:bg-surface-700"
      >
        <img :src="kanjiMediaCover.url" :alt="deckTitle" class="w-full h-full object-cover" />
        <span
          class="absolute bottom-0 right-0 flex size-6 items-center justify-center rounded-tl bg-teal-600 text-white sm:size-7 dark:bg-teal-500"
          aria-hidden="true"
        >
          <Icon name="mdi:ideogram-cjk" size="18" />
        </span>
      </NuxtLink>
      <div
        v-else
        class="w-12 h-16 sm:w-16 sm:h-20 float-left mr-3 mb-1 sm:float-none sm:mr-0 sm:mb-0 flex-shrink-0 rounded overflow-hidden bg-surface-100 dark:bg-surface-700"
      >
        <div v-if="deck.deckType === StudyDeckType.GlobalDynamic" class="w-full h-full flex items-center justify-center text-blue-400">
          <Icon name="material-symbols:language" size="28" />
        </div>
        <div v-else-if="deck.deckType === StudyDeckType.MediaDeck">
          <img
            v-if="getCoverUrl(deck.coverName) || getCoverUrl(deck.parentCoverName)"
            :src="(getCoverUrl(deck.coverName) || getCoverUrl(deck.parentCoverName))!"
            :alt="deck.title"
            class="w-full h-full object-cover"
          />
          <div v-else class="w-full h-full flex items-center justify-center text-gray-400">
            <Icon name="material-symbols:book-2" size="24" />
          </div>
        </div>
        <div v-else-if="deck.deckType === StudyDeckType.Smart" class="w-full h-full flex items-center justify-center text-primary-500">
          <Icon name="material-symbols:track-changes" size="28" />
        </div>
        <div v-else-if="deck.deckType === StudyDeckType.MediaGroup" class="w-full h-full flex items-center justify-center text-purple-500 dark:text-purple-400">
          <Icon name="material-symbols:collections-bookmark" size="28" />
        </div>
        <div v-else-if="isKanjiDeck" class="w-full h-full flex items-center justify-center text-teal-500 dark:text-teal-400">
          <Icon name="mdi:ideogram-cjk" size="28" />
        </div>
        <div v-else class="w-full h-full flex items-center justify-center text-green-400">
          <Icon name="material-symbols:list-alt" size="28" />
        </div>
      </div>

      <div class="flex-1 min-w-0">
        <div v-if="deck.parentTitle" class="text-xs text-surface-400 dark:text-surface-400 truncate" v-bind="japaneseTextAttrs(parentTitle)">
          {{ parentTitle }}
        </div>
        <div class="font-semibold truncate" v-bind="japaneseTextAttrs(deckTitle)">
          <NuxtLink v-if="presentation.link" :to="presentation.link!" class="hover:text-primary-500 transition-colors">
            {{ deckTitle }}
          </NuxtLink>
          <template v-else>{{ deckTitle }}</template>
        </div>
        <div class="text-sm text-gray-500 dark:text-gray-400">
          <LazySrsKanjiDeckLabel v-if="isKanjiDeck" :deck="deck" />
          <template v-else>
            <template v-if="deck.deckType === StudyDeckType.MediaDeck">{{ getMediaTypeText(deck.mediaType) }}</template>
            <template v-else-if="deck.deckType === StudyDeckType.GlobalDynamic">{{ frequencyDeckLabel(deck) }}</template>
            <template v-else-if="deck.deckType === StudyDeckType.Smart">Your current immersion</template>
            <template v-else-if="deck.deckType === StudyDeckType.MediaGroup">{{
              groupFilterSummary(deck.groupMediaTypes, deck.groupExcludedDeckIds)
            }}</template>
            <template v-else>Word List</template>
            <span v-if="deck.totalWords"> · {{ deck.totalWords }} words</span>
            <span v-else-if="deck.building"> · Building</span>
            <span v-else-if="deck.deckType === StudyDeckType.Smart"> · No words matched</span>
            <span v-if="deck.deckType === StudyDeckType.Smart && deck.totalWords && deck.building"> · Rebuild in progress</span>
            <span v-else-if="deck.deckType === StudyDeckType.Smart && deck.lastRebuiltAt"> · Rebuilt {{ formatRelativeTime(deck.lastRebuiltAt) }}</span>
            <span v-if="deckOrderLabel(deck)"> · {{ deckOrderLabel(deck) }}</span>
          </template>
          <span v-if="deck.description"> · {{ deck.description }}</span>
          <span v-if="feedsNewCards" class="text-green-400 dark:text-green-600 font-medium"> · New cards from here</span>
        </div>
        <div v-if="deck.totalWords > 0" class="mt-2 clear-left sm:clear-none">
          <Tooltip :content="`${maturePct(deck)}% mature<br>${knownPct(deck)}% known (young + mature)`" placement="top">
            <div class="relative w-full bg-surface-200 dark:bg-surface-700 rounded-lg h-6 overflow-hidden">
              <div
                class="absolute h-6 rounded-lg transition-all duration-700"
                :class="progressColours.learningBar"
                :style="{ width: combinedPct(deck) + '%' }"
              />
              <div
                class="absolute h-6 rounded-lg transition-all duration-700"
                :class="progressColours.youngBar"
                :style="{ width: knownPct(deck) + '%' }"
              />
              <div
                class="absolute h-6 rounded-lg transition-all duration-700"
                :class="progressColours.matureBar"
                :style="{ width: maturePct(deck) + '%' }"
              />
              <span class="absolute inset-0 flex items-center justify-between px-2 z-10 pointer-events-none">
                <span class="text-xs font-bold text-white rounded px-1 py-0.5 leading-none" :class="progressColours.barLabel">{{ maturePct(deck) }}% mature</span>
                <span class="text-[10px] font-semibold text-white/90 rounded px-1 py-0.5 leading-none" :class="progressColours.barLabel">{{ knownPct(deck) }}% known</span>
              </span>
            </div>
          </Tooltip>
          <div class="flex gap-3 mt-1 text-xs text-gray-500 dark:text-gray-400 flex-wrap">
            <span :class="progressColours.matureText">{{ deck.matureCount + deck.masteredCount }} mature</span>
            <span :class="progressColours.youngText">{{ deck.youngCount }} young</span>
            <span :class="progressColours.learningText">{{ deck.learningCount }} learning</span>
            <span>{{ deck.unseenCount }} unknown</span>
            <span v-if="deck.suspendedCount > 0" class="text-amber-500">{{ deck.suspendedCount }} suspended</span>
            <span v-if="deck.blacklistedCount > 0" class="text-gray-500 dark:text-gray-400">{{ deck.blacklistedCount }} blacklisted</span>
            <span v-if="deck.dueReviewCount > 0" class="text-blue-500 font-semibold">{{ deck.dueReviewCount }} due</span>
          </div>
          <div v-if="deck.warning" class="text-xs text-yellow-500 mt-1">{{ deck.warning }}</div>
        </div>
      </div>
    </div>

    <div class="flex gap-1 flex-shrink-0 items-center justify-end sm:justify-start">
      <div v-if="total > 1" class="flex items-center gap-1">
        <SrsDeckPositionControl :index="index" :total="total" @move="emit('move', $event)" />
        <div class="flex flex-col">
          <Tooltip content="Move up" placement="top">
            <Button icon="pi pi-chevron-up" text size="small" :disabled="index === 0" @click="emit('move', index - 1)" />
          </Tooltip>
          <Tooltip content="Move down" placement="top">
            <Button icon="pi pi-chevron-down" text size="small" :disabled="index === total - 1" @click="emit('move', index + 1)" />
          </Tooltip>
        </div>
      </div>
      <slot name="toggle" />
      <Tooltip :content="isKanjiDeck ? 'Kanji list' : 'Vocabulary'" placement="top">
        <Button icon="pi pi-eye" severity="secondary" text size="small" @click="openDeckList" />
      </Tooltip>
      <Tooltip content="Edit" placement="top">
        <Button icon="pi pi-pencil" severity="secondary" text size="small" @click="emit('edit')" />
      </Tooltip>
      <Tooltip v-if="!isKanjiDeck" content="Download" placement="top">
        <Button icon="pi pi-download" severity="secondary" text size="small" @click="emit('download')" />
      </Tooltip>
      <Button v-else icon="pi pi-download" text size="small" class="invisible" tabindex="-1" aria-hidden="true" />
      <Tooltip content="Remove" placement="top">
        <Button icon="pi pi-trash" severity="danger" text size="small" @click="emit('remove')" />
      </Tooltip>
    </div>
  </div>
</template>
