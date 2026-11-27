<script setup lang="ts">
  definePageMeta({
    middleware: ['auth'],
  });

  useHead({ title: 'SRS Settings' });

  const sections = [
    { id: 'srs-daily', label: 'Daily Study' },
    { id: 'srs-cards', label: 'Cards' },
    { id: 'srs-audio', label: 'Audio' },
    { id: 'srs-study-screen', label: 'Study Screen' },
    { id: 'srs-shortcuts', label: 'Shortcuts' },
    { id: 'srs-deck-page', label: 'Study Deck Page' },
    { id: 'srs-scheduling', label: 'Scheduling' },
  ];

  const layout = useTemplateRef('layout');

  const search = ref('');
  const ready = ref(false);
  const anyMatch = provideSettingsSearch(search);

  function onReady() {
    ready.value = true;
    layout.value?.scrollToHash();
  }
</script>

<template>
  <div class="container mx-auto p-2 md:p-4">
    <SrsSubNav />
    <div class="flex flex-wrap items-center justify-between gap-2 mb-4 min-h-[2.5rem]">
      <div class="flex items-center gap-2">
        <SettingsBackLink />
        <h1 class="text-2xl font-bold">SRS Settings</h1>
      </div>
    </div>
    <SettingsSectionLayout ref="layout" v-model:search="search" :sections="sections" nav-label="SRS settings sections" searchable>
      <div
        v-if="ready && !anyMatch"
        role="status"
        class="flex flex-col items-start gap-2 rounded-lg border border-dashed border-surface-300 p-4 text-sm dark:border-surface-600"
      >
        <span>No SRS setting matches "{{ search.trim() }}".</span>
        <Button label="Clear Search" size="small" severity="secondary" outlined @click="search = ''" />
      </div>
      <SettingsSrsStudy @ready="onReady" />
    </SettingsSectionLayout>
  </div>
</template>
