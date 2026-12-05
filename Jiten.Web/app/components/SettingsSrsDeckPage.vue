<script setup lang="ts">
  const { form, inline, gridClass } = useSrsSettingsForm();
</script>

<template>
  <SettingsSrsSection :inline="inline">
    <div :class="gridClass">
      <SettingsRow
        label="Show review activity"
        for="showReviewActivity"
        description="Display the review activity heatmap on the study decks page."
        keywords="study deck page heatmap streak"
        inline
      >
        <ToggleSwitch v-model="form.showReviewActivity" input-id="showReviewActivity" />
      </SettingsRow>
      <SettingsRow
        label="Show review forecast"
        for="showReviewForecast"
        description="Display the 30-day review forecast chart on the study decks page."
        keywords="study deck page chart"
        inline
      >
        <ToggleSwitch v-model="form.showReviewForecast" input-id="showReviewForecast" />
      </SettingsRow>
    </div>
  </SettingsSrsSection>
</template>
