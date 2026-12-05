<script setup lang="ts">
  const { form, inline, gridClass } = useSrsSettingsForm();
  const { readingChecked, answersChecked } = useSrsAnswerStyles(form);

  const writeInPlacementOptions = [
    { label: 'Bottom bar', value: false, help: 'the input replaces the Show Answer bar at the bottom.' },
    { label: 'Inline in card', value: true, help: 'the input sits inside the card, under the word or kanji.' },
  ];

  const writeInWrongOptions = [
    { label: 'Reveal answer', value: 'Reveal', help: 'flip to the answer and suggest Again.' },
    { label: 'Shake & retry', value: 'Retry', help: 'keep the input open to try again. A Strict drawing always reveals the answer.' },
  ];

  const keywords = computed(() => ['modalities modality write-in typing', answersChecked.value ? null : 'typed drawn answers romaji auto-advance'].filter(Boolean).join(' '));
</script>

<template>
  <SettingsSrsSection
    title="Review Styles"
    description="Choose how cards are reviewed. When multiple styles are enabled, one is picked at random for each card."
    :inline="inline"
    :keywords="keywords"
  >
    <div class="grid grid-cols-1 items-stretch gap-4" :class="{ 'md:grid-cols-2': form.kanjiStudyEnabled && !inline }">
      <div
        role="group"
        aria-label="Word cards"
        :class="form.kanjiStudyEnabled || inline ? 'grid auto-rows-min grid-cols-1 gap-y-4' : gridClass"
        class="rounded-lg"
        :style="form.kanjiStudyEnabled ? { border: '1px solid var(--p-content-border-color)', padding: '1rem' } : undefined"
      >
        <h4 v-if="form.kanjiStudyEnabled" class="m-0 text-sm font-semibold">Word Cards</h4>
        <SettingsRow
          label="Standard cards"
          for="writeInSrs"
          description="The classic flashcard: see the word, flip to reveal, grade your recall."
          keywords="word flashcard"
          inline
        >
          <Checkbox v-model="form.writeInReview.modalitySrs" :binary="true" input-id="writeInSrs" />
        </SettingsRow>
        <SettingsRow
          label="Write-in reading"
          for="writeInReading"
          description="See the word with its reading hidden, then type the reading (romaji, kana, or kanji)."
          keywords="word type"
          inline
        >
          <Checkbox v-model="form.writeInReview.modalityReading" :binary="true" input-id="writeInReading" />
        </SettingsRow>
        <SettingsRow
          label="Write-in meaning"
          for="writeInMeaning"
          description="See the word, then type a key word from its definition."
          keywords="word type"
          inline
        >
          <Checkbox v-model="form.writeInReview.modalityMeaning" :binary="true" input-id="writeInMeaning" />
        </SettingsRow>
        <SettingsRow
          label="Show the reading"
          for="writeInMeaningReading"
          description="Display furigana on the front during Write-in meaning so only the meaning is tested. Turn off to test both reading and meaning."
          keywords="furigana word"
          inline
        >
          <ToggleSwitch v-model="form.writeInReview.meaningShowReading" input-id="writeInMeaningReading" :disabled="!form.writeInReview.modalityMeaning" />
        </SettingsRow>
      </div>
      <SettingsSrsKanjiReviewStyles v-if="form.kanjiStudyEnabled" v-model:styles="form.kanjiReviewStyles" />
    </div>

    <SettingsSubsection v-if="answersChecked" title="Typed & Drawn Answers" keywords="write-in typing">
      <div :class="gridClass">
        <SettingsRow label="Input placement" :choices="writeInPlacementOptions" :choice="form.writeInReview.inlineInput" keywords="write-in position">
          <SelectButton
            v-model="form.writeInReview.inlineInput"
            :options="writeInPlacementOptions"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            aria-label="Input placement"
          />
        </SettingsRow>
        <SettingsRow label="When the answer is wrong" :choices="writeInWrongOptions" :choice="form.writeInReview.wrongBehavior" keywords="write-in retry">
          <SelectButton
            v-model="form.writeInReview.wrongBehavior"
            :options="writeInWrongOptions"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            aria-label="When the answer is wrong"
            class="flex-wrap"
          />
        </SettingsRow>
        <SettingsRow
          label="Convert romaji to kana as you type"
          for="writeInRomaji"
          description="A built-in IME for the reading input: typing 'neko' becomes ねこ. Turn off to type kana directly."
          keywords="ime write-in"
          inline
        >
          <ToggleSwitch v-model="form.writeInReview.romajiInput" input-id="writeInRomaji" :disabled="!readingChecked" />
        </SettingsRow>
        <SettingsRow
          label="Disable for new cards"
          for="writeInSkipNew"
          description="New cards you haven't learned yet just reveal normally (standard card) instead of asking you to answer."
          keywords="disable skip write-in"
          inline
        >
          <ToggleSwitch v-model="form.writeInReview.skipNewCards" input-id="writeInSkipNew" />
        </SettingsRow>
        <SettingsRow
          label="Play a sound on correct / wrong"
          for="writeInSound"
          description="A short chime when your answer is right, and a low tone when it's wrong."
          keywords="audio correct wrong"
          inline
        >
          <ToggleSwitch v-model="form.writeInReview.sound" input-id="writeInSound" />
        </SettingsRow>
        <SettingsRow
          label="Auto-advance after answering"
          for="writeInAutoAdvance"
          description="The suggested grade will be submitted automatically after a delay. You can override by choosing a different grade."
          keywords="automatic"
          inline
        >
          <ToggleSwitch v-model="form.writeInReview.autoAdvance" input-id="writeInAutoAdvance" />
        </SettingsRow>
        <SettingsRow
          label="Also auto-advance wrong answers"
          for="writeInAutoAdvanceWrong"
          description="When off, only correct answers auto-advance; wrong answers wait for you to grade. When on, wrong answers will be graded Again after the delay."
          keywords="automatic"
          inline
        >
          <ToggleSwitch v-model="form.writeInReview.autoAdvanceWrong" input-id="writeInAutoAdvanceWrong" :disabled="!form.writeInReview.autoAdvance" />
        </SettingsRow>
        <SettingsRow label="Auto-advance delay (seconds)" for="writeInAutoAdvanceSeconds" keywords="automatic">
          <InputNumber
            v-model="form.writeInReview.autoAdvanceSeconds"
            input-id="writeInAutoAdvanceSeconds"
            :min="0"
            :max="60"
            :step="0.5"
            :min-fraction-digits="0"
            :max-fraction-digits="1"
            show-buttons
            :disabled="!form.writeInReview.autoAdvance"
            class="w-full [&_input]:w-full"
          />
        </SettingsRow>
      </div>
    </SettingsSubsection>
  </SettingsSrsSection>
</template>
