<script setup lang="ts">
  import { formatLearningSteps, parseLearningSteps } from '~/utils/learningSteps';

  const { form, inline, gridClass } = useSrsSettingsForm();

  const learningStepsText = ref(formatLearningSteps(form.learningSteps));
  const relearningStepsText = ref(formatLearningSteps(form.relearningSteps));
  const learningStepsError = ref<string | null>(null);
  const relearningStepsError = ref<string | null>(null);

  /** The form only receives a list that parses, so a half-typed value never reaches the server. */
  function applyStepsText(kind: 'learningSteps' | 'relearningSteps') {
    const text = kind === 'learningSteps' ? learningStepsText : relearningStepsText;
    const error = kind === 'learningSteps' ? learningStepsError : relearningStepsError;
    const parsed = parseLearningSteps(text.value);
    if (!parsed.ok) {
      error.value = parsed.error;
      return;
    }
    error.value = null;
    const current = form[kind] ?? [];
    if (current.length !== parsed.minutes.length || current.some((m, i) => m !== parsed.minutes[i])) form[kind] = parsed.minutes;
    text.value = formatLearningSteps(parsed.minutes);
  }

  const stepsHint = computed(() => {
    const learning = form.learningSteps ?? [];
    const relearning = form.relearningSteps ?? [];
    if (learning.length === 0 && relearning.length === 0) return 'FSRS schedules every card straight into review.';
    if (learning.length === 0) return 'New cards go straight to review; lapses repeat before they return.';
    if (relearning.length === 0) return 'New cards repeat before graduating; lapses go straight back to review.';
    return null;
  });
</script>

<template>
  <SettingsSrsSection
    title="Learning Steps"
    description="Optional fixed steps that cards will go through when they're new or when they lapsed before having the normal FSRS scheduling. Leave a field blank to deactivate it."
    :inline="inline"
    keywords="relearning lapse interval minutes"
  >
    <div :class="gridClass">
      <SettingsRow
        label="New cards"
        for="learningSteps"
        description="Steps for a card you see for the first time. Good skips to the next step, Again restarts from the first one. With a single step, Good sends the card straight to the normal schedule and the step only applies after Again or Hard."
        keywords="learning"
      >
        <InputText
          id="learningSteps"
          v-model="learningStepsText"
          placeholder="10m"
          class="w-full"
          :invalid="!!learningStepsError"
          :aria-describedby="learningStepsError ? 'learningSteps-error' : undefined"
          @blur="applyStepsText('learningSteps')"
          @keydown.enter.prevent="applyStepsText('learningSteps')"
        />
        <p v-if="learningStepsError" id="learningSteps-error" class="text-xs text-red-600 dark:text-red-400">{{ learningStepsError }}</p>
      </SettingsRow>
      <SettingsRow
        label="Lapsed cards"
        for="relearningSteps"
        description="Steps for a review card you failed. Good skips to the next step, Again restarts from the first one. With a single step, Good sends the card straight back to the normal schedule and the step only applies after Again or Hard."
        keywords="relearning lapsed lapse"
      >
        <InputText
          id="relearningSteps"
          v-model="relearningStepsText"
          placeholder="10m"
          class="w-full"
          :invalid="!!relearningStepsError"
          :aria-describedby="relearningStepsError ? 'relearningSteps-error' : undefined"
          @blur="applyStepsText('relearningSteps')"
          @keydown.enter.prevent="applyStepsText('relearningSteps')"
        />
        <p v-if="relearningStepsError" id="relearningSteps-error" class="text-xs text-red-600 dark:text-red-400">{{ relearningStepsError }}</p>
      </SettingsRow>
      <SettingsRow
        label="Learn ahead limit (minutes)"
        for="learnAheadMinutes"
        description="If a step falls inside this minute limit, the card comes back in the current session instead of waiting. Set to 0 to show cards only once a step is due."
      >
        <InputNumber v-model="form.learnAheadMinutes" input-id="learnAheadMinutes" :min="0" :max="120" show-buttons class="w-full [&_input]:w-full" />
      </SettingsRow>
    </div>
    <p class="text-xs text-surface-600 dark:text-surface-400">
      Write steps in minutes or hours, separated by spaces: <span class="font-mono">10m</span>, <span class="font-mono">5m 30m</span>,
      <span class="font-mono">10m 1h</span>. Up to 4 steps, each under 12 hours.
      <template v-if="stepsHint"> {{ stepsHint }}</template>
    </p>
    <p v-if="form.dayBoundaryScheduling" class="text-xs text-amber-700 dark:text-amber-400">
      Group reviews by day is on, so cards do not wait for these delays. They come back in your next batch, for the amount of steps you set.
    </p>
  </SettingsSrsSection>
</template>
