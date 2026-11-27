<script setup lang="ts">
  import { useSrsStore } from '~/stores/srsStore';
  import { useToast } from 'primevue/usetoast';
  import { hasKeybindConflict } from '~/utils/studyKeybindEntries';

  const props = defineProps<{ inline?: boolean; kanjiFirst?: boolean }>();
  const emit = defineEmits<{ ready: [] }>();

  const srsStore = useSrsStore();
  const toast = useToast();

  const form = reactive({ ...srsStore.studySettings });
  provideSrsSettingsForm(form, props.inline ?? false);

  const saveState = ref<'idle' | 'saving' | 'saved' | 'error'>('idle');
  const loaded = ref(false);

  onMounted(async () => {
    await srsStore.fetchSettings(true);
    Object.assign(form, srsStore.studySettings);
    form.keybinds = { ...srsStore.studySettings.keybinds };
    form.timedReview = { ...srsStore.studySettings.timedReview };
    form.writeInReview = { ...srsStore.studySettings.writeInReview };
    /** The hydration mutations must flush through the form watcher before loaded arms autosave. */
    await nextTick();
    loaded.value = true;
    nextTick(() => {
      emit('ready');
      if (props.kanjiFirst) document.getElementById('study-settings-kanji')?.scrollIntoView({ block: 'start' });
    });
  });

  let saveTimer: ReturnType<typeof setTimeout> | undefined;
  let savedClearTimer: ReturnType<typeof setTimeout> | undefined;

  async function persist() {
    clearTimeout(saveTimer);
    saveTimer = undefined;
    saveState.value = 'saving';
    try {
      await srsStore.updateSettings({
        ...form,
        keybinds: { ...form.keybinds },
        timedReview: { ...form.timedReview },
        writeInReview: { ...form.writeInReview },
      });
      saveState.value = 'saved';
      clearTimeout(savedClearTimer);
      savedClearTimer = setTimeout(() => {
        if (saveState.value === 'saved') saveState.value = 'idle';
      }, 2500);
    } catch {
      saveState.value = 'error';
      toast.add({ severity: 'error', summary: 'Failed to save settings', life: 3000 });
    }
  }

  function save() {
    void persist();
  }

  const keybindConflicts = () => hasKeybindConflict(form.keybinds, form.gradingButtons);

  watch(
    form,
    () => {
      if (!loaded.value) return;
      clearTimeout(saveTimer);
      saveTimer = undefined;
      if (keybindConflicts()) {
        saveState.value = 'idle';
        return;
      }
      saveTimer = setTimeout(save, 700);
    },
    { deep: true }
  );

  onBeforeUnmount(() => {
    if (saveTimer !== undefined) save();
    clearTimeout(savedClearTimer);
  });

  const jumpLinks = [
    { id: 'study-settings-cards', label: 'Cards' },
    { id: 'study-settings-audio', label: 'Audio' },
    { id: 'study-settings-screen', label: 'Study Screen' },
    { id: 'study-settings-shortcuts', label: 'Shortcuts' },
  ];

  function jumpTo(id: string) {
    const reduced = window.matchMedia('(prefers-reduced-motion: reduce)').matches;
    document.getElementById(id)?.scrollIntoView({ behavior: reduced ? 'auto' : 'smooth', block: 'start' });
  }

  defineExpose({ saveState, save });
</script>

<template>
  <div>
    <div v-if="!props.inline" class="sticky top-14 z-20 h-0 pointer-events-none min-[1580px]:top-2">
      <Transition name="save-chip">
        <div
          v-if="saveState !== 'idle'"
          class="pointer-events-auto absolute right-3 top-3 flex w-max items-center rounded-full border border-surface-200 bg-surface-0 px-3 py-2 shadow-lg dark:border-surface-700 dark:bg-surface-900"
        >
          <SrsSaveStatus :state="saveState" @retry="save" />
        </div>
      </Transition>
    </div>
    <div v-if="!loaded" class="flex justify-center py-4" :class="{ 'min-h-screen': !props.inline }">
      <ProgressSpinner style="width: 24px; height: 24px" aria-label="Loading settings" />
    </div>

    <template v-else-if="props.inline">
      <nav aria-label="Study settings sections" class="study-settings-nav no-scrollbar">
        <button v-for="link in jumpLinks" :key="link.id" type="button" class="study-settings-nav__link" @click="jumpTo(link.id)">{{ link.label }}</button>
      </nav>
      <div class="flex flex-col gap-10 pt-2">
        <SettingsGroup id="study-settings-cards" title="Cards" inline><SettingsSrsCards /></SettingsGroup>
        <SettingsGroup id="study-settings-audio" title="Audio" inline><SettingsSrsAudio /></SettingsGroup>
        <SettingsGroup id="study-settings-screen" title="Study Screen" inline>
          <SettingsSrsReviewStyles />
          <SettingsSrsStudyScreen />
        </SettingsGroup>
        <SettingsGroup id="study-settings-shortcuts" title="Shortcuts" inline><SettingsSrsShortcuts /></SettingsGroup>
      </div>
    </template>

    <div v-else class="flex flex-col gap-10">
      <SettingsGroup id="srs-daily" title="Daily Study" keywords="session limits">
        <SettingsSrsDaily />
        <SettingsSrsReviewStyles />
        <SettingsSrsLearningSteps />
        <SettingsSrsEasyDays />
        <SettingsSrsLeeches />
      </SettingsGroup>
      <SettingsGroup id="srs-cards" title="Cards"><SettingsSrsCards /></SettingsGroup>
      <SettingsGroup id="srs-audio" title="Audio"><SettingsSrsAudio /></SettingsGroup>
      <SettingsGroup id="srs-study-screen" title="Study Screen"><SettingsSrsStudyScreen /></SettingsGroup>
      <SettingsGroup id="srs-shortcuts" title="Shortcuts"><SettingsSrsShortcuts /></SettingsGroup>
      <SettingsGroup id="srs-deck-page" title="Study Deck Page"><SettingsSrsDeckPage /></SettingsGroup>
      <SettingsGroup id="srs-scheduling" title="Scheduling">
        <SettingsFsrsSection />
      </SettingsGroup>
    </div>
  </div>
</template>

<style scoped>
  .save-chip-enter-active,
  .save-chip-leave-active {
    transition:
      opacity 0.2s ease,
      transform 0.2s ease;
  }
  .save-chip-enter-from,
  .save-chip-leave-to {
    opacity: 0;
    transform: translateY(0.5rem);
  }

  .study-settings-nav {
    position: sticky;
    top: 0;
    z-index: 30;
    display: flex;
    gap: 0.25rem;
    padding-block: 0.25rem;
    overflow-x: auto;
    background: var(--p-dialog-background);
  }

  .study-settings-nav__link {
    flex-shrink: 0;
    min-height: 2.75rem;
    padding: 0.25rem 0.65rem;
    border-radius: var(--radius-lg);
    font-size: 0.875rem;
    white-space: nowrap;
    cursor: pointer;
  }

  .study-settings-nav__link:hover {
    background: var(--p-content-hover-background);
  }

  .study-settings-nav__link:focus-visible {
    outline: 2px solid var(--p-primary-color);
    outline-offset: -2px;
  }
</style>
