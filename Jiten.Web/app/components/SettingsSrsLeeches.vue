<script setup lang="ts">
  const { form, inline, gridClass } = useSrsSettingsForm();

  const leechActionOptions = [
    { label: 'Suspend', value: 'Suspend', help: "the card is automatically suspended and won't appear in reviews until you unsuspend it manually." },
    { label: 'Notify only', value: 'NotifyOnly', help: "you'll see a notification but the card stays in rotation." },
  ];
</script>

<template>
  <SettingsSrsSection
    title="Leeches & Auto Bury"
    description="Leeches are cards that you keep forgetting. A card becomes a leech when it reaches a certain number of lapses. A lapse is counted each time you fail a review card (i.e. it goes back to relearning)."
    :inline="inline"
    keywords="failed failing again"
  >
    <div :class="gridClass">
      <SettingsRow
        label="Leech threshold"
        for="leechThreshold"
        description="Number of lapses before a card is flagged as a leech. Set to 0 to disable leech detection."
        keywords="lapses"
      >
        <InputNumber v-model="form.leechThreshold" input-id="leechThreshold" :min="0" :max="99" show-buttons class="w-full [&_input]:w-full" />
      </SettingsRow>
      <SettingsRow
        label="Leech action"
        description="What happens when a card is flagged as a leech."
        :choices="leechActionOptions"
        :choice="form.leechAction"
        keywords="suspend notify"
      >
        <SelectButton
          v-model="form.leechAction"
          :options="leechActionOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="form.leechThreshold === 0"
          aria-label="Leech action"
        />
      </SettingsRow>
      <SettingsRow
        label="Auto bury threshold"
        for="againBuryThreshold"
        description="Automatically bury a card for the rest of the day if you fail it this number of times. It will come back naturally the next day. Set to 0 to disable auto bury."
        keywords="bury failures threshold"
      >
        <InputNumber v-model="form.againBuryThreshold" input-id="againBuryThreshold" :min="0" :max="99" show-buttons class="w-full [&_input]:w-full" />
      </SettingsRow>
    </div>
  </SettingsSrsSection>
</template>
