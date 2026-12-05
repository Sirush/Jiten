<script setup lang="ts">
  const { form } = useSrsSettingsForm();

  const exampleSentenceSourceOptions = [
    { label: 'Study decks', value: 'StudyDecks', help: 'a sentence from one of your active study decks. Extra sentences show your study decks first.' },
    { label: 'Random', value: 'Random', help: 'ignores your decks entirely, for the card and the extra sentences.' },
  ];

  const exampleSentenceSortingOptions = [
    { label: 'Random', value: 'Random', help: 'random sentences.' },
    { label: 'Easiest', value: 'EasiestFirst', help: 'prefer simpler sentences.' },
    { label: 'Hardest', value: 'HardestFirst', help: 'prefer more complex sentences.' },
  ];
</script>

<template>
  <SettingsRow
    label="Sentence origin"
    description="The card prefers i+1 sentences. Custom sentences always win."
    :choices="exampleSentenceSourceOptions"
    :choice="form.exampleSentenceSource"
    keywords="example source"
  >
    <SelectButton
      v-model="form.exampleSentenceSource"
      :options="exampleSentenceSourceOptions"
      option-label="label"
      option-value="value"
      :allow-empty="false"
      aria-label="Sentence origin"
    />
  </SettingsRow>
  <SettingsRow
    label="Sentence sorting"
    description='Order of the sentences under "See more sentences".'
    :choices="exampleSentenceSortingOptions"
    :choice="form.exampleSentenceSorting"
    keywords="example sorting easiest hardest"
  >
    <SelectButton
      v-model="form.exampleSentenceSorting"
      :options="exampleSentenceSortingOptions"
      option-label="label"
      option-value="value"
      :allow-empty="false"
      aria-label="Sentence sorting"
    />
  </SettingsRow>
</template>
