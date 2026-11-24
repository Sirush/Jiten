<script setup lang="ts">
  const enabled = defineModel<boolean | undefined>('enabled', { required: true });
  const newCardsPerDay = defineModel<number>('newCardsPerDay', { required: true });
  const maxReviewsPerDay = defineModel<number>('maxReviewsPerDay', { required: true });
</script>

<template>
  <SettingsRow
    class="md:col-span-2 md:max-w-[calc(50%-1rem)]"
    label="Study kanji"
    for="kanjiStudyEnabled"
    description="Adds kanji decks and kanji reviews to the SRS."
    keywords="kanji cards"
    inline
  >
    <ToggleSwitch v-model="enabled" input-id="kanjiStudyEnabled" />
  </SettingsRow>
  <template v-if="enabled">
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
  </template>
</template>
