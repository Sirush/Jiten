<script setup lang="ts">
  import { useJitenStore } from '~/stores/jitenStore';
  import { useAuthStore } from '~/stores/authStore';
  import { useAudioSettingsStore } from '~/stores/audioSettingsStore';
  import { applyTtsVolume } from '~/composables/useTts';
  import { DEFAULT_TTS_VOLUME, resolveTtsVolume } from '~/utils/ttsVolume';

  useHead({ title: 'Audio - Settings' });
  useSeoMeta({ robots: 'noindex' });

  const store = useJitenStore();
  const auth = useAuthStore();
  const audio = useAudioSettingsStore();

  const volumeIsDefault = computed(() => resolveTtsVolume(store.ttsVolume) === DEFAULT_TTS_VOLUME);
  const resetVolume = () => {
    store.ttsVolume = DEFAULT_TTS_VOLUME;
    applyTtsVolume(DEFAULT_TTS_VOLUME);
  };
</script>

<template>
  <div class="container mx-auto flex flex-col gap-4 p-2 md:p-4">
    <div class="flex flex-wrap items-center gap-2">
      <NuxtLink v-if="auth.isAuthenticated" to="/settings" aria-label="Back to settings" class="rounded-full">
        <Button icon="pi pi-arrow-left" severity="secondary" text rounded tabindex="-1" />
      </NuxtLink>
      <div class="min-w-0 flex-1">
        <h1 class="text-2xl font-bold">Audio</h1>
        <p class="text-sm text-surface-600 dark:text-surface-400">Text-to-speech voices and volume</p>
      </div>
    </div>

    <DisplaySection
      icon="pi pi-volume-up"
      title="Voices"
      description="You can select different voices for words and example sentences. With multiple selected, one of them will be played at random each time."
    >
      <TtsVoicePicker />
      <div role="status" class="flex min-h-8 flex-wrap items-center gap-x-3 gap-y-1 text-xs text-surface-600 dark:text-surface-400">
        <template v-if="!auth.isAuthenticated">Saved.</template>
        <template v-else-if="audio.saveState === 'saving'">Saving…</template>
        <template v-else-if="audio.saveState === 'error'">
          <span class="flex items-center gap-1.5 text-red-700 dark:text-red-300">
            <i class="pi pi-exclamation-triangle" aria-hidden="true" />
            Error saving the voices.
          </span>
          <Button label="Retry" size="small" severity="secondary" outlined @click="audio.saveNow()" />
        </template>
      </div>
    </DisplaySection>

    <DisplaySection
      icon="pi pi-mobile"
      title="This device"
      :resettable="!volumeIsDefault"
      @reset="resetVolume"
    >
      <div class="grid grid-cols-1 gap-x-8 gap-y-5 md:grid-cols-2">
        <SettingsRow label="Text-to-speech volume">
          <TtsVolumeControl unlabelled />
        </SettingsRow>
      </div>
    </DisplaySection>

    <section v-if="auth.isAuthenticated" aria-labelledby="audio-related">
      <h2 id="audio-related" class="mb-2 text-xs font-semibold uppercase tracking-wider text-surface-500 dark:text-surface-400">Related</h2>
      <div class="grid grid-cols-1 gap-3 sm:grid-cols-2">
        <SettingsTile icon="pi pi-sliders-h" title="Review Audio" to="/settings/srs#srs-audio" description="Auto-play on flip and custom card audio." />
        <SettingsTile icon="pi pi-image" title="Card Media" to="/settings/card-media" description="Images and audio on your cards." plus />
      </div>
    </section>
  </div>
</template>
