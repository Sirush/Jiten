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
</script>

<template>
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
</template>
