<script setup lang="ts">
  import type { CardBlockType, CardImageLayout, CardImagePosition, CardLayout, HeadwordFurigana } from '~/types';
  import {
    getCardImageBlock,
    getCardImagePosition,
    getHeadwordFurigana,
    getSentencePosition,
    hasCustomArrangement,
    layoutHasBlock,
    resolveCardLayout,
    setBlockPresence,
    setCardImageOption,
    setCardImagePosition,
    setHeadwordFurigana,
    setSentenceBlur,
    setSentencePosition,
  } from '~/utils/cardLayout';

  const { form, inline, gridClass } = useSrsSettingsForm();

  function storedFlag(key: string) {
    const flag = ref(false);
    onMounted(() => {
      try {
        flag.value = localStorage.getItem(key) === '1';
      } catch {
        return;
      }
    });
    watch(flag, (on) => {
      try {
        localStorage.setItem(key, on ? '1' : '0');
      } catch {
        return;
      }
    });
    return flag;
  }

  const advancedLayout = storedFlag('srs-card-layout-advanced');
  const advancedPreview = storedFlag('srs-card-layout-preview');

  /** Setters mirror the legacy field so a client with a null cardLayout still derives the same card. */
  const resolvedLayout = computed<CardLayout>(() => resolveCardLayout(form));
  const layoutIsCustom = computed(() => !!form.cardLayout && hasCustomArrangement(form.cardLayout));

  type PresenceKey =
    'showCardStatus' | 'showConfusableReadings' | 'showPitchAccent' | 'showFrequencyRank' | 'showKanjiBreakdown' | 'showWordComposition' | 'showWordUsedIn';

  interface PresenceRow {
    key: PresenceKey;
    type: CardBlockType;
    label: string;
    description: string;
    keywords?: string;
  }

  const frontRows: PresenceRow[] = [
    {
      key: 'showCardStatus',
      type: 'cardStatus',
      label: 'Show card learning status',
      description: 'Display the card status (New, Review, Again) at the top of the card.',
      keywords: 'card status',
    },
    {
      key: 'showConfusableReadings',
      type: 'confusableReadings',
      label: 'Show confusable readings',
      description: 'When a kanji has multiple dictionary entries with different readings (e.g. 音 → おと/おん), show the other readings to help avoid mix-ups.',
    },
  ];

  const backRows: PresenceRow[] = [
    { key: 'showPitchAccent', type: 'pitchAccent', label: 'Pitch accent', description: 'Show the pitch accent pattern on the card back.' },
    {
      key: 'showFrequencyRank',
      type: 'frequencyRank',
      label: 'Frequency rank',
      description: 'Show how common the word is in Japanese, based on overall word frequency data.',
    },
    {
      key: 'showKanjiBreakdown',
      type: 'kanjiBreakdown',
      label: 'Kanji breakdown',
      description: 'Show the individual kanji that make up the word along with their usual meaning.',
    },
    { key: 'showWordComposition', type: 'wordComposition', label: 'Word composition', description: 'Show the component words that compose this word.' },
    { key: 'showWordUsedIn', type: 'wordUsedIn', label: 'Word used in', description: 'Show other words that contain this word.' },
  ];

  function setPresence(row: PresenceRow, on: boolean) {
    form[row.key] = on;
    if (form.cardLayout) form.cardLayout = setBlockPresence(form.cardLayout, row.type, on);
  }

  const furiganaOptions: { label: string; value: 'off' | 'newOnly' | 'shown'; help?: string }[] = [
    { label: 'Hidden', value: 'off' },
    { label: 'New cards only', value: 'newOnly', help: "only show furigana on cards you haven't seen before. Review cards will show plain kanji." },
    { label: 'Shown', value: 'shown' },
  ];

  const frontFurigana = computed<'off' | 'newOnly' | 'shown'>({
    get: () => {
      const furigana = getHeadwordFurigana(resolvedLayout.value);
      return furigana === 'shown' || furigana === 'newOnly' ? furigana : 'off';
    },
    set: (value) => {
      const furigana: HeadwordFurigana = value === 'off' ? 'afterFlip' : value;
      form.showFuriganaOnFront = value !== 'off';
      form.furiganaOnFrontNewOnly = value === 'newOnly';
      if (form.cardLayout) form.cardLayout = setHeadwordFurigana(form.cardLayout, furigana);
    },
  });

  const exampleSentenceOptions = [
    { label: 'Hidden', value: 'Hidden', help: 'no sentence shown.' },
    { label: 'Front', value: 'Front', help: 'sentence visible before you flip the card (sentence card).' },
    { label: 'Back', value: 'Back', help: 'sentence shown only after you flip.' },
  ];

  const exampleSentencePosition = computed<'Hidden' | 'Front' | 'Back'>({
    get: () => getSentencePosition(resolvedLayout.value),
    set: (pos) => {
      form.exampleSentencePosition = pos;
      if (form.cardLayout) form.cardLayout = setSentencePosition(form.cardLayout, pos, form.blurExampleSentence);
    },
  });

  const blurExampleSentence = computed<boolean>({
    get: () => {
      if (!form.cardLayout) return form.blurExampleSentence;
      const sentence = [...form.cardLayout.front, ...form.cardLayout.back].find((b) => b.type === 'exampleSentence');
      return !!sentence?.options?.blur;
    },
    set: (v) => {
      form.blurExampleSentence = v;
      if (form.cardLayout) form.cardLayout = setSentenceBlur(form.cardLayout, v);
    },
  });

  const cardImageLayoutOptions = [
    { label: 'Beside word', value: 'beside', help: 'to the right of the word on wider screens (stacks below on mobile).' },
    { label: 'Below word', value: 'below', help: 'centred under the word.' },
    { label: 'In background', value: 'background', help: 'fills the card behind its content.' },
  ];

  const cardImagePositionOptions = [
    { label: 'Front', value: 'Front', help: 'image visible before you flip the card.' },
    { label: 'Back', value: 'Back', help: 'image shown only after you flip.' },
  ];

  const cardImageLayout = computed<CardImageLayout>({
    get: () => (getCardImageBlock(resolvedLayout.value)?.options?.layout ?? 'beside') as CardImageLayout,
    set: (v) => {
      form.cardImageLayout = v;
      if (form.cardLayout) form.cardLayout = setCardImageOption(form.cardLayout, 'layout', v);
    },
  });

  const cardImagePosition = computed<CardImagePosition>({
    get: () => getCardImagePosition(resolvedLayout.value),
    set: (pos) => {
      form.cardImagePosition = pos;
      if (form.cardLayout) form.cardLayout = setCardImagePosition(form.cardLayout, pos);
    },
  });

  const blurCardImage = computed<boolean>({
    get: () => getCardImageBlock(resolvedLayout.value)?.options?.blur ?? true,
    set: (v) => {
      form.blurCardImage = v;
      if (form.cardLayout) form.cardLayout = setCardImageOption(form.cardLayout, 'blur', v);
    },
  });

  const previewColumn = 'md:order-2 md:w-80 lg:w-96 xl:w-[30rem] md:shrink-0 md:sticky md:top-16 min-[1580px]:top-4';
</script>

<template>
  <SettingsSrsSection
    :title="form.kanjiStudyEnabled ? 'Word Cards' : undefined"
    :inline="inline"
    keywords="card appearance layout preset customise front back preview display"
  >
    <template v-if="!advancedLayout">
      <SrsCardLayoutPresetBar v-model:layout="form.cardLayout" v-model:presets="form.cardLayoutPresets" :settings="form" compact />

      <div :class="inline ? 'flex flex-col gap-4' : 'flex flex-col md:flex-row md:items-start md:gap-8'">
        <div :class="inline ? 'mb-2' : ['mb-4 md:mb-0', previewColumn]">
          <SrsCardPreview :settings="form" />
          <p v-if="layoutIsCustom" class="mt-2 text-xs text-surface-600 dark:text-surface-400">
            Your card arrangement has been customised. Reordering and per-block options are managed in the advanced editor.
          </p>
          <Button type="button" outlined icon="pi pi-sliders-h" label="Customise layout (advanced)" class="mt-3 w-full" @click="advancedLayout = true" />
        </div>

        <div class="flex min-w-0 flex-1 flex-col gap-6 md:order-1">
          <SettingsSubsection title="Front">
            <div class="grid grid-cols-1 gap-y-4">
              <SettingsRow
                label="Show furigana"
                description="Display furigana (reading hints) above kanji on the card front."
                :choices="furiganaOptions"
                :choice="frontFurigana"
                keywords="front ruby kana"
              >
                <SelectButton
                  v-model="frontFurigana"
                  :options="furiganaOptions"
                  option-label="label"
                  option-value="value"
                  :allow-empty="false"
                  aria-label="Furigana on the front"
                  class="flex-wrap"
                />
              </SettingsRow>
              <SettingsRow
                v-for="row in frontRows"
                :key="row.key"
                :label="row.label"
                :for="row.key"
                :description="row.description"
                :keywords="row.keywords"
                inline
              >
                <ToggleSwitch :model-value="layoutHasBlock(resolvedLayout, row.type)" :input-id="row.key" @update:model-value="setPresence(row, $event)" />
              </SettingsRow>
            </div>
          </SettingsSubsection>

          <SettingsSubsection title="Back">
            <div class="grid grid-cols-1 gap-y-4">
              <SettingsRow
                v-for="row in backRows"
                :key="row.key"
                :label="row.label"
                :for="row.key"
                :description="row.description"
                :keywords="row.keywords"
                inline
              >
                <ToggleSwitch :model-value="layoutHasBlock(resolvedLayout, row.type)" :input-id="row.key" @update:model-value="setPresence(row, $event)" />
              </SettingsRow>
            </div>
          </SettingsSubsection>

          <SettingsSubsection title="Example Sentence">
            <div class="grid grid-cols-1 gap-y-4">
              <SettingsRow
                label="Sentence position"
                description="Show an example sentence from the media where the word appears."
                :choices="exampleSentenceOptions"
                :choice="exampleSentencePosition"
                keywords="example position hidden"
              >
                <SelectButton
                  v-model="exampleSentencePosition"
                  :options="exampleSentenceOptions"
                  option-label="label"
                  option-value="value"
                  :allow-empty="false"
                  aria-label="Sentence position"
                />
              </SettingsRow>
              <SettingsRow
                label="Blur until clicked"
                for="blurExampleSentence"
                description="Example sentence is blurred by default. Click it to reveal."
                keywords="example"
                inline
              >
                <ToggleSwitch v-model="blurExampleSentence" input-id="blurExampleSentence" :disabled="exampleSentencePosition === 'Hidden'" />
              </SettingsRow>
              <SettingsSrsSentenceSources />
            </div>
          </SettingsSubsection>

          <SettingsSubsection title="Card Image" keywords="picture photo">
            <p class="mb-4 text-sm text-surface-600 dark:text-surface-400">
              Card images are a
              <NuxtLink to="/jiten-plus" class="font-medium underline">Jiten+</NuxtLink>
              feature.
            </p>
            <div class="grid grid-cols-1 gap-y-4">
              <SettingsRow
                label="Image layout"
                description="Where your uploaded card image appears."
                :choices="cardImageLayoutOptions"
                :choice="cardImageLayout"
                keywords="card"
              >
                <SelectButton
                  v-model="cardImageLayout"
                  :options="cardImageLayoutOptions"
                  option-label="label"
                  option-value="value"
                  :allow-empty="false"
                  aria-label="Image layout"
                  class="flex-wrap"
                />
              </SettingsRow>
              <SettingsRow label="Image position" :choices="cardImagePositionOptions" :choice="cardImagePosition" keywords="card position front">
                <SelectButton
                  v-model="cardImagePosition"
                  :options="cardImagePositionOptions"
                  option-label="label"
                  option-value="value"
                  :allow-empty="false"
                  aria-label="Image position"
                />
              </SettingsRow>
              <SettingsRow
                label="Blur image before reveal"
                for="blurCardImage"
                description="Image is blurred until you flip the card or click it."
                keywords="card reveal"
                inline
              >
                <ToggleSwitch v-model="blurCardImage" input-id="blurCardImage" :disabled="cardImagePosition !== 'Front'" />
              </SettingsRow>
            </div>
          </SettingsSubsection>
        </div>
      </div>
    </template>

    <div v-else class="flex flex-col gap-3">
      <div class="flex flex-wrap items-center justify-between gap-2">
        <Button type="button" severity="secondary" size="small" icon="pi pi-arrow-left" label="Back to simple settings" @click="advancedLayout = false" />
        <Button
          type="button"
          severity="secondary"
          size="small"
          :icon="advancedPreview ? 'pi pi-eye-slash' : 'pi pi-eye'"
          :label="advancedPreview ? 'Hide preview' : 'Show preview'"
          @click="advancedPreview = !advancedPreview"
        />
      </div>
      <div :class="advancedPreview ? (inline ? 'flex flex-col gap-4' : 'flex flex-col md:flex-row md:items-start md:gap-6') : ''">
        <div :class="inline ? 'min-w-0' : 'min-w-0 flex-1 md:order-1'">
          <SrsCardLayoutEditor v-model:layout="form.cardLayout" :settings="form">
            <template #presetBar>
              <SrsCardLayoutPresetBar v-model:layout="form.cardLayout" v-model:presets="form.cardLayoutPresets" :settings="form" />
            </template>
          </SrsCardLayoutEditor>
        </div>
        <div v-if="advancedPreview" :class="inline ? 'order-first' : ['mt-4 md:mt-0', previewColumn]">
          <SrsCardPreview :settings="form" />
        </div>
      </div>
    </div>

    <SettingsSubsection v-if="advancedLayout" title="Example Sentence">
      <div :class="gridClass">
        <SettingsSrsSentenceSources />
      </div>
    </SettingsSubsection>
  </SettingsSrsSection>

  <SettingsSrsSection
    v-if="form.kanjiStudyEnabled"
    id="study-settings-kanji"
    class="scroll-mt-14"
    title="Kanji Cards"
    description="Choose what appears on the back of a kanji card."
    :inline="inline"
  >
    <SettingsSrsKanjiCardOptions v-model:layout="form.kanjiCardLayout" />
  </SettingsSrsSection>
</template>
