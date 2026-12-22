<script setup lang="ts">
  import type { CardLayoutBlock, PitchAccentBlockOptions } from '~/types';
  import { pitchAccentDefaults, resolveOptions } from './cardBlockOptions';
  import { useCardContext } from './useCardContext';
  import CardBlockSpoiler from './CardBlockSpoiler.vue';
  import { cardReading } from '~/utils/srsWriteIn';

  const props = defineProps<{ block: CardLayoutBlock; side: 'front' | 'back' }>();
  const opts = computed(() => resolveOptions<PitchAccentBlockOptions>(pitchAccentDefaults, props.block.options));

  const { card, wordData, isPreview, sample, compact, writeInInputPhase } = useCardContext();

  const pitchReadingText = computed(() => {
    if (isPreview) return sample!.reading;
    if (wordData.value) return wordData.value.mainReading.text;
    return card.value ? cardReading(card.value) : '';
  });

  const pitchAccents = computed<number[] | null>(() => {
    if (isPreview) return [sample!.pitchAccent];
    const accents = wordData.value?.pitchAccents || card.value?.pitchAccents;
    return accents && accents.length > 0 ? accents : null;
  });

  // Reveals the reading: hidden while a write-in reading answer is being typed (front placements only;
  // back placements never render during the input phase).
  const masked = computed(() => writeInInputPhase.value);
</script>

<template>
  <ClientOnly v-if="!masked">
    <div v-if="pitchAccents" :class="{ 'mb-3': !compact }">
      <h3 v-if="!opts.hideHeading" class="text-gray-500 dark:text-gray-300 text-sm" :class="compact ? 'mb-1' : 'mb-2'">Pitch accent</h3>
      <CardBlockSpoiler :enabled="opts.spoiler">
        <PitchAccentView :reading="pitchReadingText" :accents="pitchAccents" when-hidden="graph" />
      </CardBlockSpoiler>
    </div>
  </ClientOnly>
</template>
