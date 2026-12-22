<script setup lang="ts">
  import { STUDY_CARD_WIDTHS, STUDY_THEMES } from '~/utils/studyScreen';

  const { inline, gridClass } = useSrsSettingsForm();
  const { compact, cardWidth, theme, setMode, setCardWidth, setTheme } = useStudyScreen();

  const compactModel = computed({
    get: () => compact.value,
    set: (on: boolean) => setMode(on ? 'compact' : 'standard', 'settings'),
  });

  const widthOptions = STUDY_CARD_WIDTHS.map((label, value) => ({ label, value }));
  const themeOptions = STUDY_THEMES.map(({ id, label }) => ({ label, value: id }));
</script>

<template>
  <SettingsSrsSection title="Layout" description="Saved on this device only." :inline="inline" keywords="study screen device phone mobile">
    <div :class="gridClass">
      <SettingsRow
        label="Compact layout"
        for="compactLayout"
        description="Fit more of each card on screen, with slimmer buttons and tighter spacing."
        keywords="compact bar dense small phone"
        inline
      >
        <ToggleSwitch v-model="compactModel" input-id="compactLayout" />
      </SettingsRow>
      <SettingsRow label="Card width" description="For wide screens." keywords="size small medium large">
        <SelectButton
          :model-value="cardWidth"
          :options="widthOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Card width"
          @update:model-value="setCardWidth"
        />
      </SettingsRow>
      <SettingsRow label="Grade colours" keywords="theme rainbow mono monochrome buttons progress">
        <SelectButton
          :model-value="theme"
          :options="themeOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Grade colours"
          @update:model-value="setTheme"
        />
      </SettingsRow>
    </div>
  </SettingsSrsSection>
</template>
