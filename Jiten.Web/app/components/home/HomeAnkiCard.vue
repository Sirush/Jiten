<script setup lang="ts">
  const highlights = [
    { icon: 'material-symbols-light:sync', label: 'Anki → Jiten sync' },
    { icon: 'material-symbols-light:bar-chart', label: 'Deck screen coverage' },
    { icon: 'material-symbols-light:download', label: 'Deck imports' },
    { icon: 'material-symbols-light:auto-awesome-motion', label: 'Frequency, sentences & audio' },
  ];
</script>

<template>
  <div class="rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm p-5">
    <div class="flex flex-col md:flex-row items-start gap-5">
      <div class="flex-1">
        <div class="flex items-center gap-2 mb-1">
          <Icon name="material-symbols-light:style" class="text-primary" size="1.5em" />
          <h2 class="text-lg font-bold">Jiten Suite</h2>
          <span class="px-2 py-0.5 text-xs font-bold rounded-full bg-emerald-500 text-white">NEW</span>
        </div>
        <p class="text-xs text-gray-500 dark:text-gray-400 mb-2">
          Community add-on by <a href="https://github.com/nerenar" target="_blank" rel="noopener noreferrer">Nerenar</a>
        </p>
        <p class="text-sm text-gray-600 dark:text-gray-300 mb-2">
          A free add-on for <strong>Anki</strong> that brings Jiten into your daily reviews. Automatically send your reviews to Jiten, see your media coverage on
          the deck screen, and import Jiten decks without leaving Anki.
        </p>
        <p class="text-sm text-gray-600 dark:text-gray-300 mb-4">
          Get frequency ranks, example sentences from real media, and audio right on your cards, and suspend new cards for words you already know. With
          <NuxtLink to="/jiten-plus">Jiten+</NuxtLink>, you get sentence coverage, sentence unlock order, and custom frequency lists.
        </p>
        <div class="flex flex-wrap gap-2 mb-4">
          <span
            v-for="highlight in highlights"
            :key="highlight.label"
            class="inline-flex items-center gap-1.5 px-2.5 py-1 rounded-full text-xs font-medium bg-primary-50 dark:bg-primary-950/40 text-primary-700 dark:text-primary-300"
          >
            <Icon :name="highlight.icon" size="1.1em" />
            {{ highlight.label }}
          </span>
        </div>
        <HomeGetButton to="https://ankiweb.net/shared/info/1125348728" />
      </div>
      <div class="w-full md:w-80 shrink-0 rounded-lg overflow-hidden">
        <Image
          src="/img/jiten_suite_anki.webp"
          alt="Jiten Suite for Anki screenshot"
          class="block w-full"
          image-class="w-full h-auto rounded-lg"
          preview
          width="320"
          height="282"
        />
      </div>
    </div>
  </div>
</template>
