<script setup lang="ts">
  import type { CardLayoutBlock, CardNoteBlockOptions } from '~/types';
  import { cardNoteDefaults, resolveOptions } from './cardBlockOptions';
  import { useCardContext } from './useCardContext';
  import CardBlockSpoiler from './CardBlockSpoiler.vue';
  import SrsCardNote from '~/components/srs/SrsCardNote.vue';

  const props = defineProps<{ block: CardLayoutBlock; side: 'front' | 'back' }>();
  const opts = computed(() => resolveOptions<CardNoteBlockOptions>(cardNoteDefaults, props.block.options));

  const { card, isPreview, sample, compact, openCardNoteEditor } = useCardContext();

  const note = computed(() => (isPreview ? sample!.cardNote : card.value?.cardNote));
  const sizeClass = computed(() => (opts.value.size === 'small' ? 'text-sm' : opts.value.size === 'large' ? 'text-lg' : 'text-base'));
</script>

<template>
  <CardBlockSpoiler :enabled="opts.spoiler && !!note" class="w-full">
    <SrsCardNote :note="note" :editable="!isPreview" :class="[note ? sizeClass : undefined, { '!mt-1': compact }]" @edit="openCardNoteEditor" />
  </CardBlockSpoiler>
</template>
