<script setup lang="ts">
  import type { KanjiGate } from '~/types';

  const { inline, gridClass } = useSrsSettingsForm();
  const gate = defineModel<KanjiGate | undefined>('gate', { required: true });

  const gateOptions: { label: string; value: KanjiGate; help: string }[] = [
    { label: 'Off', value: 'Off', help: 'new words are offered whatever kanji they use.' },
    { label: 'Young', value: 'Young', help: 'a new word stays locked until each of its kanji has left its learning steps.' },
    { label: 'Mature', value: 'Mature', help: 'a new word stays locked until each of its kanji has become mature.' },
  ];
  const enabled = defineModel<boolean | undefined>('enabled', { required: true });
  const newCardsPerDay = defineModel<number>('newCardsPerDay', { required: true });
  const maxReviewsPerDay = defineModel<number>('maxReviewsPerDay', { required: true });
</script>

<template>
  <SettingsSrsSection title="Study Kanji" description="Adds kanji decks and kanji reviews to the SRS." :inline="inline" keywords="kanji cards">
    <template #action>
      <ToggleSwitch v-model="enabled" input-id="kanjiStudyEnabled" aria-label="Study kanji" />
    </template>
    <template v-if="enabled" #default>
      <div :class="gridClass">
        <SettingsRow
          label="New kanji per day"
          for="kanjiNewCardsPerDay"
          description="Maximum number of new kanji introduced each day. Set to 0 to pause learning new kanji while still reviewing."
          keywords="limit daily"
        >
          <InputNumber v-model="newCardsPerDay" input-id="kanjiNewCardsPerDay" :min="0" :max="9999" show-buttons class="w-full [&_input]:w-full" />
        </SettingsRow>
        <SettingsRow
          label="Max kanji reviews per day"
          for="kanjiMaxReviewsPerDay"
          description="Maximum number of kanji reviews shown each day. Reviews that exceed this limit carry over to the next day. This does not count towards your daily word limit."
          keywords="limit daily maximum"
        >
          <InputNumber v-model="maxReviewsPerDay" input-id="kanjiMaxReviewsPerDay" :min="0" :max="9999" show-buttons class="w-full [&_input]:w-full" />
        </SettingsRow>
        <SettingsRow
          label="Lock new words until their kanji are learned"
          description="Words that contain kanji you haven't learned yet will be locked, and kanji cards to unlock them will be automatically added to your studies. Mastered, blacklisted, and suspended kanji will never lock a word."
          :choices="gateOptions"
          :choice="gate ?? 'Off'"
          keywords="kanji gate prerequisite hold wait unlock"
        >
          <SelectButton
            :model-value="gate ?? 'Off'"
            :options="gateOptions"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            aria-label="Lock new words until their kanji are learned"
            class="flex-wrap"
            @update:model-value="gate = $event"
          />
        </SettingsRow>
      </div>
    </template>
  </SettingsSrsSection>
</template>
