<script setup lang="ts">
  const { form, inline, gridClass } = useSrsSettingsForm();

  type FrontAudio = 'off' | 'new' | 'all';

  const frontAudioOptions: { label: string; value: FrontAudio; help?: string }[] = [
    { label: 'Off', value: 'off' },
    { label: 'New cards only', value: 'new', help: "only auto-play on cards you haven't seen before. Review cards will be silent." },
    { label: 'All cards', value: 'all' },
  ];

  const frontAudio = computed<FrontAudio>({
    get: () => (!form.autoPlayWordOnFront ? 'off' : form.autoPlayWordOnFrontNewOnly ? 'new' : 'all'),
    set: (value) => {
      form.autoPlayWordOnFront = value !== 'off';
      form.autoPlayWordOnFrontNewOnly = value === 'new';
    },
  });

  const cardAudioPositionOptions = [
    { label: 'Front', value: 'Front', help: 'as a prompt when the card appears.' },
    { label: 'Back', value: 'Back', help: 'after you flip.' },
    { label: 'Both', value: 'Both', help: 'on the front and again on the back.' },
  ];
</script>

<template>
  <SettingsSrsSection :inline="inline" keywords="sound tts text-to-speech voice">
    <div :class="gridClass">
      <SettingsRow
        label="Auto-play word audio on flip"
        for="autoPlayWord"
        description="Automatically play headword audio when you flip a card."
        keywords="auto-play autoplay audio back"
        inline
      >
        <ToggleSwitch v-model="form.autoPlayWord" input-id="autoPlayWord" />
      </SettingsRow>
      <SettingsRow
        label="Auto-play example sentence audio on flip"
        for="autoPlaySentence"
        description="Automatically play example sentence audio when you flip a card. Plays after word audio if both are enabled."
        keywords="auto-play autoplay audio back"
        inline
      >
        <ToggleSwitch v-model="form.autoPlaySentence" input-id="autoPlaySentence" />
      </SettingsRow>
      <SettingsRow
        label="Auto-play headword audio on front"
        description="Automatically play headword audio when a card appears, before flipping."
        :choices="frontAudioOptions"
        :choice="frontAudio"
        keywords="auto-play autoplay audio"
      >
        <SelectButton
          v-model="frontAudio"
          :options="frontAudioOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Auto-play headword audio on front"
          class="flex-wrap"
        />
      </SettingsRow>
      <SettingsRow
        label="Also play example sentence on front"
        for="autoPlaySentenceOnFront"
        description="Play example sentence audio after the headword audio finishes."
        keywords="auto-play autoplay audio"
        inline
      >
        <ToggleSwitch v-model="form.autoPlaySentenceOnFront" input-id="autoPlaySentenceOnFront" :disabled="!form.autoPlayWordOnFront" />
      </SettingsRow>
    </div>
    <p v-if="!inline" class="text-sm text-muted-color">
      Voices and volume are available in
      <NuxtLink to="/settings/audio" class="font-medium underline">Audio settings</NuxtLink>.
    </p>
  </SettingsSrsSection>

  <SettingsSrsSection title="Custom Card Audio" :inline="inline" keywords="sound tts text-to-speech voice">
    <p class="text-sm leading-relaxed text-muted-color" :class="inline ? '-mt-2' : '-mt-4'">
      Custom card audio is a
      <NuxtLink to="/jiten-plus" class="font-medium underline">Jiten+</NuxtLink>
      feature.
    </p>
    <div :class="gridClass">
      <SettingsRow
        label="Auto-play custom card audio"
        for="autoPlayCustomAudio"
        description="On cards with an uploaded audio clip, auto-play the clip. By default it replaces both the headword and the example sentence text-to-speech."
        keywords="auto-play autoplay clip"
        inline
      >
        <ToggleSwitch v-model="form.autoPlayCustomAudio" input-id="autoPlayCustomAudio" />
      </SettingsRow>
      <SettingsRow
        label="Play custom audio on"
        :choices="cardAudioPositionOptions"
        :choice="form.autoPlayCustomAudioPosition"
        keywords="front back both clip position"
      >
        <SelectButton
          v-model="form.autoPlayCustomAudioPosition"
          :options="cardAudioPositionOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="!form.autoPlayCustomAudio"
          aria-label="Play custom audio on"
        />
      </SettingsRow>
      <SettingsRow
        label="Replace the headword audio"
        for="customAudioReplacesHeadword"
        description="On cards with a clip, play it instead of the headword TTS."
        keywords="custom audio tts"
        inline
      >
        <ToggleSwitch v-model="form.customAudioReplacesHeadword" input-id="customAudioReplacesHeadword" :disabled="!form.autoPlayCustomAudio" />
      </SettingsRow>
      <SettingsRow
        label="Replace the example sentence audio"
        for="customAudioReplacesSentence"
        description="On cards with a clip, play it instead of the example sentence TTS."
        keywords="custom audio tts"
        inline
      >
        <ToggleSwitch v-model="form.customAudioReplacesSentence" input-id="customAudioReplacesSentence" :disabled="!form.autoPlayCustomAudio" />
      </SettingsRow>
    </div>
  </SettingsSrsSection>
</template>
