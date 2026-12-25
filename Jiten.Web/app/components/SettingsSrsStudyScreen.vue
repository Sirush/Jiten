<script setup lang="ts">
  const { form, inline, gridClass, spanClass } = useSrsSettingsForm();
  const { answersChecked } = useSrsAnswerStyles(form);

  const gradingOptions = [
    { label: '4 buttons', value: 4, help: 'Again, Hard, Good, Easy. Gives finer control over scheduling.' },
    { label: '2 buttons', value: 2, help: 'Again and Good. Simpler and faster to grade.' },
  ];

  const revealActionOptions = [
    { label: 'Reveal answer', value: 'Reveal', help: 'flips the card.' },
    { label: 'Reveal + auto-fail', value: 'FailLearn', help: 'flips, then fails using your answer-timer style.' },
    { label: 'Alert only', value: 'Nudge', help: 'just plays a sound.' },
  ];

  const answerActionOptions = [
    { label: 'Soft fail', value: 'SoftFail', help: 'highlights Again with a short grace countdown. You can press any other grade to override it.' },
    { label: 'Hard fail', value: 'HardFail', help: 'marks Again immediately and goes to the next card.' },
  ];
</script>

<template>
  <SettingsSrsStudyLayout />

  <SettingsSrsSection title="Grading" :inline="inline" keywords="study session ui interface screen">
    <div :class="gridClass">
      <SettingsRow :class="spanClass" label="Grading buttons" :choices="gradingOptions" :choice="form.gradingButtons" keywords="two four">
        <SelectButton
          v-model="form.gradingButtons"
          :options="gradingOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Grading buttons"
        />
      </SettingsRow>
      <SettingsRow
        label="Show next interval on buttons"
        for="showNextInterval"
        description="Display the next review interval (e.g. '4d', '2w') on each grading button."
        keywords="buttons"
        inline
      >
        <ToggleSwitch v-model="form.showNextInterval" input-id="showNextInterval" />
      </SettingsRow>
      <SettingsRow
        label="Show keyboard shortcuts"
        for="showKeybinds"
        description="Display keyboard shortcut hints (1, 2, 3, 4) on the grading buttons."
        keywords="keybinds hotkeys shortcuts"
        inline
      >
        <ToggleSwitch v-model="form.showKeybinds" input-id="showKeybinds" />
      </SettingsRow>
      <SettingsRow
        label="Show elapsed time"
        for="showElapsedTime"
        description="Display a timer showing how long you've spent in the study session."
        keywords="timer clock"
        inline
      >
        <ToggleSwitch v-model="form.showElapsedTime" input-id="showElapsedTime" />
      </SettingsRow>
      <SettingsRow
        label="Tap card to reveal"
        for="tapCardToReveal"
        description="Tap or click anywhere on the card to show the answer. Turn off to avoid misclicks and use only the Show Answer button or its shortcut."
        keywords="click flip misclick show answer"
        inline
      >
        <ToggleSwitch v-model="form.tapCardToReveal" input-id="tapCardToReveal" />
      </SettingsRow>
      <SettingsRow
        label="Swipe to grade"
        for="enableSwipeGesture"
        description="Swipe the card left (Again) or right (Good) to grade. Works with both mouse and touch."
        keywords="gesture"
        inline
      >
        <ToggleSwitch v-model="form.enableSwipeGesture" input-id="enableSwipeGesture" />
      </SettingsRow>
      <SettingsRow
        label="Vibrate on swipe"
        for="swipeVibration"
        description="Buzz once when a swipe passes the grading point. Android only."
        keywords="haptic gesture"
        inline
      >
        <ToggleSwitch v-model="form.swipeVibration" input-id="swipeVibration" :disabled="!form.enableSwipeGesture" />
      </SettingsRow>
    </div>
  </SettingsSrsSection>

  <SettingsSrsSection
    title="Timed Review"
    description="Focus aid mode: each card counts down and can reveal or fail itself automatically. You can toggle it per session with the stopwatch icon on the study screen and pause it with a shortcut."
    :inline="inline"
    keywords="timer countdown speed focus"
  >
    <div :class="gridClass">
      <SettingsRow
        v-if="!inline"
        label="Start each session with timed review on"
        for="timedEnabled"
        description="Turns timed review on at the start of every session. You can still flip it on or off per session with the stopwatch icon."
        keywords="enable timer"
        inline
      >
        <ToggleSwitch v-model="form.timedReview.enabled" input-id="timedEnabled" />
      </SettingsRow>
      <SettingsRow
        label="Show the countdown bar"
        for="timedShowTimer"
        description="Show the depleting bar above the card. Turn off to run the timers invisibly; they still reveal, fail, and beep."
        inline
      >
        <ToggleSwitch v-model="form.timedReview.showTimer" input-id="timedShowTimer" />
      </SettingsRow>
      <SettingsRow
        label="Don't time new cards"
        for="timedSkipNewCards"
        description="Skip the timer (front and back) on brand-new cards, so you can learn them at your own pace. Reviews are still timed."
        keywords="skip"
        inline
      >
        <ToggleSwitch v-model="form.timedReview.skipNewCards" input-id="timedSkipNewCards" />
      </SettingsRow>
      <SettingsRow
        v-if="answersChecked"
        label="Time typed and drawn answers"
        for="writeInTimed"
        description="Timed review is turned off while a card asks for an answer. Standard cards are always timed normally."
        keywords="timer write-in keep timed review"
        inline
      >
        <ToggleSwitch v-model="form.writeInReview.timed" input-id="writeInTimed" />
      </SettingsRow>
      <SettingsRow
        :class="spanClass"
        label="Question timer"
        for="timedRevealEnabled"
        description="Counts down while the question is shown, before you reveal the answer."
        inline
      >
        <ToggleSwitch v-model="form.timedReview.revealEnabled" input-id="timedRevealEnabled" />
      </SettingsRow>
      <SettingsRow label="Question time (seconds)" for="timedRevealSeconds" keywords="timer">
        <InputNumber
          v-model="form.timedReview.revealSeconds"
          input-id="timedRevealSeconds"
          :min="1"
          :max="600"
          :step="0.5"
          :max-fraction-digits="1"
          show-buttons
          :disabled="!form.timedReview.revealEnabled"
          class="w-full [&_input]:w-full"
        />
      </SettingsRow>
      <SettingsRow label="When the question timer runs out" :choices="revealActionOptions" :choice="form.timedReview.revealAction">
        <SelectButton
          v-model="form.timedReview.revealAction"
          :options="revealActionOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="!form.timedReview.revealEnabled"
          aria-label="When the question timer runs out"
          class="flex-wrap"
        />
      </SettingsRow>
      <SettingsRow
        :class="spanClass"
        label="Answer timer"
        for="timedAnswerEnabled"
        description="Counts down after the answer is shown, before you grade the card."
        inline
      >
        <ToggleSwitch v-model="form.timedReview.answerEnabled" input-id="timedAnswerEnabled" />
      </SettingsRow>
      <SettingsRow
        label="Answer time (seconds)"
        for="timedAnswerSeconds"
        description="Set to 0 to fail instantly on reveal and skip the back entirely."
        keywords="timer"
      >
        <InputNumber
          v-model="form.timedReview.answerSeconds"
          input-id="timedAnswerSeconds"
          :min="0"
          :max="600"
          :step="0.5"
          :max-fraction-digits="1"
          show-buttons
          :disabled="!form.timedReview.answerEnabled"
          class="w-full [&_input]:w-full"
        />
      </SettingsRow>
      <SettingsRow label="When the answer timer runs out" :choices="answerActionOptions" :choice="form.timedReview.answerAction">
        <SelectButton
          v-model="form.timedReview.answerAction"
          :options="answerActionOptions"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          :disabled="!form.timedReview.answerEnabled"
          aria-label="When the answer timer runs out"
        />
      </SettingsRow>
      <SettingsRow label="Play an alert sound" for="timedAlertSound" description="A short beep when a timer runs out." keywords="audio beep" inline>
        <ToggleSwitch v-model="form.timedReview.alertSound" input-id="timedAlertSound" />
      </SettingsRow>
    </div>
  </SettingsSrsSection>
</template>
