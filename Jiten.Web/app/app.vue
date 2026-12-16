<script setup lang="ts">
  import latinTextFontUrl from '@fontsource-variable/noto-sans-jp/files/noto-sans-jp-latin-wght-normal.woff2?url';
  import iconFontUrl from 'primeicons/fonts/primeicons.woff2?url';

  useSeoMeta({
    title: 'Jiten',
    description: 'Vocabulary lists and anki decks for all your Japanese media.',
    ogSiteName: 'Jiten',
    ogType: 'website',
    twitterCard: 'summary_large_image',
  });

  if (import.meta.server) {
    defineOgImage('PageOgImage', {
      title: 'Immerse yourself in Japanese media you can understand',
      description: 'The open Japanese immersion platform: choose native media at your level, measure your knowledge and study the vocabulary you need.',
    });
  }

  const jitenStore = useJitenStore();
  // On <html> so teleported popovers and dialogs pick up the Japanese font, furigana size and motion choice too; read from cookies, so SSR paints them.
  const displayClasses = computed(() =>
    [
      jitenStore.japaneseFont !== 'default' ? `font-ja-${jitenStore.japaneseFont}` : '',
      jitenStore.japaneseFontWordsOnly ? 'font-ja-words-only' : '',
      jitenStore.japaneseFontDictionaries ? 'font-ja-dictionaries' : '',
      jitenStore.reducedMotion === 'always' ? 'reduce-motion' : '',
      jitenStore.furiganaSize !== 'md' ? `furigana-${jitenStore.furiganaSize}` : '',
    ]
      .filter(Boolean)
      .join(' ')
  );

  const customFontStyle = computed(() => {
    const family = jitenStore.japaneseFont === 'custom' ? customFontFamily(jitenStore.japaneseCustomFont) : null;
    return family ? `--jiten-font-custom: ${family}` : undefined;
  });

  if (import.meta.client) watch(() => jitenStore.japaneseFont, loadJapaneseFont, { immediate: true });

  useHead({
    titleTemplate: (titleChunk) => {
      return titleChunk ? `${titleChunk} - Jiten` : 'Jiten';
    },
    htmlAttrs: { class: displayClasses, style: customFontStyle },
    link: [latinTextFontUrl, iconFontUrl].map((href) => ({ rel: 'preload', as: 'font', type: 'font/woff2', href, crossorigin: 'anonymous' })),
  });

  const route = useRoute();
  const isStudyMode = computed(() => route.path === '/srs/study');
  const isBare = computed(() => route.meta.bare === true);
  const historyDeck = useHistoryDialogDeck();
  const pinReplaceRequest = usePinReplaceRequest();
  const ratingRequest = useRatingRequest();
  const ratingDialogUsed = ref(false);
  watch(ratingRequest, (request) => {
    if (request) ratingDialogUsed.value = true;
  });
  const studyHeaderVisible = ref(false);

  watch(isStudyMode, () => {
    studyHeaderVisible.value = false;
  });

  provide('studyHeaderVisible', studyHeaderVisible);
</script>

<template>
  <div id="app" class="flex flex-col min-h-screen overflow-x-clip">
    <NuxtLoadingIndicator />
    <ClientOnly>
      <MaintenanceBanner />
      <UpdateAvailablePrompt v-if="isStudyMode" inline />
    </ClientOnly>

    <div
      v-if="!isBare"
      class="grid transition-[grid-template-rows] duration-300 ease-in-out"
      :style="{ gridTemplateRows: !isStudyMode || studyHeaderVisible ? '1fr' : '0fr' }"
    >
      <div :class="{ 'overflow-hidden': isStudyMode }">
        <AppHeader />
      </div>
    </div>

    <div
      :class="
        isStudyMode || isBare
          ? 'flex-grow flex flex-col'
          : route.meta.fullBleed
            ? 'flex-grow pb-2'
            : ['container mx-auto pl-4 pr-4 flex-grow pb-2', route.meta.wide ? 'max-w-7xl' : 'max-w-6xl']
      "
    >
      <!-- On the home page the banner renders inside HomeMember instead, below the study summary. -->
      <ClientOnly>
        <LegalUpdateBanner
          v-if="!isStudyMode && route.path !== '/'"
          class="mt-2"
          :class="route.meta.fullBleed ? 'container mx-auto mb-9 max-w-6xl px-4' : 'mb-3'"
        />
      </ClientOnly>
      <NuxtPage />
    </div>
    <AppFooter v-if="!isStudyMode && !isBare" />
    <LazyGuidesSearch />
    <LazyToast />
    <LazyToast position="bottom-center" group="bottom" />
    <LazyConfirmDialog />
    <ClientOnly>
      <UpdateAvailablePrompt v-if="!isStudyMode" />
      <BackToReviewButton v-if="!isStudyMode && !isBare" />
      <LazyCompletionRatingDialog v-if="ratingDialogUsed" />
      <LazyMediaListHistoryDialog v-if="historyDeck" :key="historyDeck.deckId" />
      <LazyProfilePinReplaceDialog v-if="pinReplaceRequest" />
      <MediaListUndoToast />
    </ClientOnly>
  </div>
</template>
