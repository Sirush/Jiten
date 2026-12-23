<script setup lang="ts">
  import type { VocabularyOption } from '~/components/VocabularyOptionGrid.vue';

  definePageMeta({ middleware: ['auth'] });
  useHead({ title: 'Vocabulary - Settings' });

  const route = useRoute();
  const router = useRouter();

  const {
    vocabStatsLoading,
    vocabStatsRefreshing,
    youngWordsAmount,
    matureWordsAmount,
    masteredWordsAmount,
    blacklistedWordsAmount,
    youngFormsAmount,
    matureFormsAmount,
    masteredFormsAmount,
    blacklistedFormsAmount,
    totalWordsAmount,
    totalFormsAmount,
    wordSetMasteredWords,
    wordSetMasteredForms,
    wordSetBlacklistedWords,
    wordSetBlacklistedForms,
    hasWordSetContributions,
    redundantForms,
    derivationCoveredWords,
    derivationCoveredForms,
    archivedCards,
    fetchKnownWordsAmount,
  } = useVocabularyStats();

  const sections = [
    { id: 'overview', label: 'Overview' },
    { id: 'add', label: 'Import & Export' },
    { id: 'related', label: 'Related Words' },
    { id: 'frequency', label: 'Frequency Ranks' },
    { id: 'cards', label: 'Edit & Restore Cards' },
    { id: 'reset', label: 'Danger Zone', danger: true },
  ];

  const layout = useTemplateRef('layout');

  const importOptions: VocabularyOption[] = [
    { key: 'anki-connect', label: 'AnkiConnect', desc: 'Import directly from Anki', icon: 'pi pi-sync' },
    { key: 'anki-media', label: 'Anki Sentences & Media', desc: 'Import example sentences, images and audio', icon: 'pi pi-images' },
    { key: 'jpdb', label: 'JPDB', desc: 'Import from JPDB API', icon: 'pi pi-cloud-download' },
    { key: 'anki-file', label: 'Anki File', desc: 'Upload .txt or .csv', icon: 'pi pi-file' },
    { key: 'frequency', label: 'Frequency Range', desc: 'Add words by frequency rank', icon: 'pi pi-chart-bar' },
    { key: 'wanikani', label: 'WaniKani', desc: 'Import by level or from your account', icon: 'pi pi-graduation-cap' },
    { key: 'complete-vocabulary', label: 'Complete Backup', desc: 'Restore a full vocabulary backup', icon: 'pi pi-database' },
  ];

  const option = computed<string | null>({
    get: () => {
      const raw = route.query.option as string | undefined;
      return raw && importOptions.some((o) => o.key === raw) ? raw : null;
    },
    set: (v: string | null) => router.replace({ query: { ...route.query, option: v ?? undefined }, hash: route.hash }),
  });

  const exportOptions: VocabularyOption[] = [
    { key: 'word-list', label: 'Word List', desc: 'Export as text file by state', icon: 'pi pi-file-export' },
    { key: 'complete-vocabulary', label: 'Complete Backup', desc: 'Export full vocabulary backup', icon: 'pi pi-database' },
  ];

  const exportOption = computed<string | null>({
    get: () => {
      const raw = route.query.export as string | undefined;
      return raw && exportOptions.some((o) => o.key === raw) ? raw : null;
    },
    set: (v: string | null) => router.replace({ query: { ...route.query, export: v ?? undefined }, hash: route.hash }),
  });

  async function openBackupExport() {
    await router.replace({ query: { ...route.query, export: 'complete-vocabulary' } });
    await nextTick();
    layout.value?.goTo('export');
  }

  onMounted(async () => {
    if (route.query.mode === 'export') {
      const legacyOption = route.query.option === 'complete-vocabulary' ? 'complete-vocabulary' : 'word-list';
      await router.replace({ query: { export: legacyOption } });
      await nextTick();
      layout.value?.goTo('export');
    }

    await fetchKnownWordsAmount();
  });

  const importHistoryReloadKey = ref(0);

  const { refresh: refreshOnboarding } = useOnboarding();

  function onHistoryChanged() {
    fetchKnownWordsAmount();
    refreshOnboarding().catch(() => {});
  }

  function onPanelChanged() {
    fetchKnownWordsAmount();
    importHistoryReloadKey.value++;
    refreshOnboarding().catch(() => {});
  }
</script>

<template>
  <div class="container mx-auto p-2 md:p-4">
    <div class="flex items-center gap-2 mb-6">
      <Button as="router-link" to="/settings" aria-label="Back to settings" icon="pi pi-arrow-left" severity="secondary" text rounded />
      <h1 class="text-2xl font-bold">Vocabulary</h1>
    </div>

    <SettingsSectionLayout ref="layout" :sections="sections" nav-label="Vocabulary settings sections">
      <div class="flex flex-col gap-10">
        <section id="overview" class="settings-section" aria-label="Overview">
          <SettingsVocabularyStatsCard
            :vocab-stats-loading="vocabStatsLoading"
            :refreshing="vocabStatsRefreshing"
            :young-words-amount="youngWordsAmount"
            :mature-words-amount="matureWordsAmount"
            :mastered-words-amount="masteredWordsAmount"
            :blacklisted-words-amount="blacklistedWordsAmount"
            :young-forms-amount="youngFormsAmount"
            :mature-forms-amount="matureFormsAmount"
            :mastered-forms-amount="masteredFormsAmount"
            :blacklisted-forms-amount="blacklistedFormsAmount"
            :total-words-amount="totalWordsAmount"
            :total-forms-amount="totalFormsAmount"
            :word-set-mastered-words="wordSetMasteredWords"
            :word-set-mastered-forms="wordSetMasteredForms"
            :word-set-blacklisted-words="wordSetBlacklistedWords"
            :word-set-blacklisted-forms="wordSetBlacklistedForms"
            :has-word-set-contributions="hasWordSetContributions"
            :redundant-forms="redundantForms"
            :derivation-covered-words="derivationCoveredWords"
            :derivation-covered-forms="derivationCoveredForms"
          />
        </section>

        <section id="add" class="settings-section" aria-labelledby="vocabulary-add">
          <h2 id="vocabulary-add" class="vocabulary-group-label">Import & Export</h2>
          <div class="vocabulary-group">
            <SettingsSetupCard />
            <SettingsListItem title="Import">
              <VocabularyOptionGrid v-model="option" :options="importOptions" />
              <div v-if="option" class="embedded-panel mt-5 border-t border-surface-200 pt-5 dark:border-surface-700">
                <VocabularyImportAnkiConnectPanel v-if="option === 'anki-connect'" @changed="onPanelChanged" />
                <VocabularyImportAnkiExtrasPanel v-if="option === 'anki-media'" @changed="onPanelChanged" />
                <VocabularyImportJpdbPanel v-if="option === 'jpdb'" @changed="onPanelChanged" />
                <VocabularyImportAnkiFilePanel v-if="option === 'anki-file'" @changed="onPanelChanged" />
                <VocabularyImportFrequencyPanel v-if="option === 'frequency'" @changed="onPanelChanged" />
                <VocabularyImportWaniKaniPanel v-if="option === 'wanikani'" @changed="onPanelChanged" />
                <VocabularyCompleteVocabularyPanel v-if="option === 'complete-vocabulary'" mode="import" @changed="onPanelChanged" />
              </div>
            </SettingsListItem>
            <SettingsImportHistoryCard :reload-key="importHistoryReloadKey" @changed="onHistoryChanged" />
            <SettingsListItem id="export" title="Export" class="settings-section">
              <VocabularyOptionGrid v-model="exportOption" :options="exportOptions" />
              <div v-if="exportOption" class="embedded-panel mt-5 border-t border-surface-200 pt-5 dark:border-surface-700">
                <VocabularyExportWordListPanel v-if="exportOption === 'word-list'" @changed="onPanelChanged" />
                <VocabularyCompleteVocabularyPanel v-if="exportOption === 'complete-vocabulary'" mode="export" @changed="onPanelChanged" />
              </div>
            </SettingsListItem>
            <SettingsListItem title="Word Sets" description="Master or blacklist whole categories like names or particles.">
              <template #action>
                <NuxtLink to="/settings/word-sets" class="text-sm font-medium">Manage Word Sets</NuxtLink>
              </template>
            </SettingsListItem>
          </div>
        </section>

        <section id="related" class="settings-section" aria-labelledby="vocabulary-related">
          <h2 id="vocabulary-related" class="vocabulary-group-label">Related Words</h2>
          <div class="vocabulary-group">
            <SettingsDerivationalRedundancyCard @changed="onPanelChanged" />
            <SettingsCompositionInferenceCard @changed="onPanelChanged" />
          </div>
        </section>

        <section id="frequency" class="settings-section" aria-labelledby="vocabulary-frequency">
          <h2 id="vocabulary-frequency" class="vocabulary-group-label">Frequency Ranks</h2>
          <div class="vocabulary-group">
            <SettingsFrequencySourceCard />
          </div>
        </section>

        <section id="cards" class="settings-section" aria-labelledby="vocabulary-cards">
          <h2 id="vocabulary-cards" class="vocabulary-group-label">Edit & Restore Cards</h2>
          <div class="vocabulary-group">
            <SettingsRedundantFormsCard @changed="onPanelChanged" />
            <SettingsRecentlyRemovedCard :archived-count="archivedCards" :count-loading="vocabStatsLoading" @changed="onPanelChanged" />
            <SettingsVocabularyMassActionsCard @changed="onPanelChanged" />
            <SettingsMoveNotesCard />
          </div>
        </section>

        <section id="reset" class="settings-section" aria-labelledby="vocabulary-reset">
          <h2 id="vocabulary-reset" class="vocabulary-group-label vocabulary-group-label--danger">Danger Zone</h2>
          <div class="vocabulary-group">
            <SettingsVocabularyDangerZoneCard @changed="onPanelChanged" @backup="openBackupExport" />
          </div>
        </section>
      </div>
    </SettingsSectionLayout>
  </div>
</template>

<style scoped>
  .vocabulary-group-label {
    margin-bottom: 0.875rem;
    font-size: 1.25rem;
    font-weight: 700;
  }

  .vocabulary-group-label--danger {
    color: var(--p-red-700);
  }

  .vocabulary-group {
    display: flex;
    flex-direction: column;
    gap: 1rem;
  }

  .embedded-panel :deep(.p-card) {
    border: 0;
    background: transparent;
    box-shadow: none;
  }

  .embedded-panel :deep(.p-card-body) {
    padding: 0;
  }

  .embedded-panel :deep(.p-card-title) {
    display: none;
  }
</style>

<style>
  .dark-mode .vocabulary-group-label--danger {
    color: var(--p-red-400);
  }
</style>
