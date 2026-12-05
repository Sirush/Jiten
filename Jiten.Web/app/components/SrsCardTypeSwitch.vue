<script setup lang="ts">
  import { CardType } from '~/types';

  const { cardType, hasKanji: showSwitch } = useSrsCardType();

  const options = [
    { label: 'Words', value: CardType.Word },
    { label: 'Kanji', value: CardType.Kanji },
  ];
</script>

<template>
  <SelectButton
    v-if="showSwitch"
    v-model="cardType"
    :options="options"
    option-label="label"
    option-value="value"
    :allow-empty="false"
    size="small"
    aria-label="Show words or kanji"
  />
</template>
