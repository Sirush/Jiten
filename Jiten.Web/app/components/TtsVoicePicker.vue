<script setup lang="ts">
  import { SYSTEM_TTS_VOICE, ttsVoiceGroup, type TtsVoiceGroup } from '~/utils/ttsVoices';

  const LEADING_SECTIONS: { id: TtsVoiceGroup; title: string }[] = [
    { id: 'free', title: 'Free voices' },
    { id: 'plus', title: 'Jiten+ voices' },
  ];
  const TRAILING_SECTIONS: { id: TtsVoiceGroup; title: string }[] = [{ id: 'standard', title: 'Legacy voices' }];

  const kinds = useTtsVoiceChoices();
  const words = kinds[0].choice;
  const upsell = useTemplateRef('upsell');

  const toSections = (sections: { id: TtsVoiceGroup; title: string }[]) =>
    sections
      .map((section) => ({
        ...section,
        columns: [
          { id: 'female', title: 'Female', voices: words.female.filter((v) => ttsVoiceGroup(v) === section.id) },
          { id: 'male', title: 'Male', voices: words.male.filter((v) => ttsVoiceGroup(v) === section.id) },
        ],
      }))
      .filter((section) => section.columns.some((column) => column.voices.length > 0));
  const leading = computed(() => toSections(LEADING_SECTIONS));
  const trailing = computed(() => toSections(TRAILING_SECTIONS));
  const anyLocked = computed(() => [...words.female, ...words.male].some((voice) => words.isLocked(voice)));

  await words.load();
</script>

<template>
  <div class="flex flex-col">
    <TtsVoiceSection
      v-for="(section, index) in leading"
      :key="section.id"
      v-bind="section"
      :kinds="kinds"
      :any-locked="anyLocked"
      :bordered="index > 0"
      :show-kind-headers="index === 0"
      @locked="upsell?.open($event)"
    />

    <section aria-labelledby="tts-voices-own" class="pb-4" :class="{ 'border-t border-surface-200 pt-4 dark:border-surface-700': leading.length > 0 }">
      <TtsOwnVoices heading-id="tts-voices-own" title="My voices" />
    </section>

    <TtsVoiceSection
      v-for="(section, index) in trailing"
      :key="section.id"
      v-bind="section"
      :kinds="kinds"
      :any-locked="anyLocked"
      bordered
      :show-kind-headers="leading.length === 0 && index === 0"
      :with-system-voice="index === trailing.length - 1"
      @locked="upsell?.open($event)"
    />

    <div v-if="trailing.length === 0" class="border-t border-surface-200 pt-3 pb-4 dark:border-surface-700">
      <div class="-mx-2 grid max-w-[22rem] min-w-0 grid-cols-[minmax(0,1fr)_5rem_5rem]">
        <TtsVoiceRow :voice-id="SYSTEM_TTS_VOICE" voice-label="the system voice" :kinds="kinds">
          <span class="min-w-0 truncate text-sm text-surface-900 dark:text-surface-0">System voice</span>
        </TtsVoiceRow>
      </div>
    </div>

    <TtsVoiceUpsellDialog ref="upsell" />
  </div>
</template>
