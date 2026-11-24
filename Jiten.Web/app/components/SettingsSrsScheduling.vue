<script setup lang="ts">
  const { form, inline, gridClass } = useSrsSettingsForm();

  type EasyMode = 'off' | 'weekends' | 'custom';

  const easyModeOptions: { label: string; value: EasyMode }[] = [
    { label: 'Off', value: 'off' },
    { label: 'Lighter weekends', value: 'weekends' },
    { label: 'Custom per day', value: 'custom' },
  ];
  const weekendLevelOptions = [
    { label: 'Reduced', value: 0.5 },
    { label: 'Minimum', value: 0 },
  ];
  const easyLevelOptions = [
    { label: 'Normal', value: 1 },
    { label: 'Reduced', value: 0.5 },
    { label: 'Minimum', value: 0 },
  ];
  const weekdayRows = [
    { idx: 1, label: 'Monday' },
    { idx: 2, label: 'Tuesday' },
    { idx: 3, label: 'Wednesday' },
    { idx: 4, label: 'Thursday' },
    { idx: 5, label: 'Friday' },
    { idx: 6, label: 'Saturday' },
    { idx: 0, label: 'Sunday' },
  ];

  const easyMode = ref<EasyMode>('off');
  const weekendLevel = ref(0.5);
  const customDays = ref<number[]>([1, 1, 1, 1, 1, 1, 1]);

  const stored = form.easyDays;
  if (stored?.length === 7) {
    customDays.value = [...stored];
    const weekdaysNormal = stored.slice(1, 6).every((w) => w === 1);
    if (weekdaysNormal && stored[0] === stored[6] && stored[0]! < 1) {
      easyMode.value = 'weekends';
      weekendLevel.value = stored[0]!;
    } else {
      easyMode.value = 'custom';
    }
  }

  watch(
    [easyMode, weekendLevel, customDays],
    () => {
      if (easyMode.value === 'off') form.easyDays = null;
      else if (easyMode.value === 'weekends') form.easyDays = [weekendLevel.value, 1, 1, 1, 1, 1, weekendLevel.value];
      else form.easyDays = [...customDays.value];
    },
    { deep: true }
  );

  const leechActionOptions = [
    { label: 'Suspend', value: 'Suspend', help: "the card is automatically suspended and won't appear in reviews until you unsuspend it manually." },
    { label: 'Notify only', value: 'NotifyOnly', help: "you'll see a notification but the card stays in rotation." },
  ];
</script>

<template>
  <SettingsSrsSection :inline="inline">
    <div :class="gridClass">
      <SettingsRow
        label="Group reviews by day"
        for="dayBoundaryScheduling"
        description="When enabled, all reviews scheduled for today become available at the start of the day instead of at their exact time."
        keywords="day boundary scheduling"
        inline
      >
        <ToggleSwitch v-model="form.dayBoundaryScheduling" input-id="dayBoundaryScheduling" />
      </SettingsRow>
    </div>
  </SettingsSrsSection>

  <SettingsSrsSection
    title="Easy Days"
    description="Get fewer reviews on the days you pick. Cards shift to nearby days instead, so your overall workload stays the same. Reviews are automatically balanced: each card is placed on the least-busy day within its normal scheduling window, smoothing out spike days without affecting memory or retention."
    :inline="inline"
    keywords="review scheduling load balancing weekend monday tuesday wednesday thursday friday saturday sunday"
  >
    <SelectButton
      v-model="easyMode"
      :options="easyModeOptions"
      option-label="label"
      option-value="value"
      :allow-empty="false"
      aria-label="Easy days"
      class="flex-wrap self-start"
    />
    <div v-if="easyMode === 'weekends'" :class="gridClass">
      <SettingsRow
        label="Weekend load"
        description="How much to reduce reviews on Saturday and Sunday. Reduced ≈ half the usual load; Minimum avoids them whenever possible."
      >
        <SelectButton
          v-model="weekendLevel"
          :options="weekendLevelOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Weekend load"
        />
      </SettingsRow>
    </div>
    <div v-else-if="easyMode === 'custom'" class="flex max-w-lg flex-col gap-2">
      <p class="text-xs text-surface-600 dark:text-surface-400">Normal: full load. Reduced: about half. Minimum: avoid when possible.</p>
      <div v-for="day in weekdayRows" :key="day.idx" class="flex flex-wrap items-center justify-between gap-x-3 gap-y-1">
        <span class="w-24 shrink-0 text-sm">{{ day.label }}</span>
        <SelectButton
          v-model="customDays[day.idx]"
          :options="easyLevelOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          size="small"
          :aria-label="`${day.label} load`"
        />
      </div>
    </div>
  </SettingsSrsSection>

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
