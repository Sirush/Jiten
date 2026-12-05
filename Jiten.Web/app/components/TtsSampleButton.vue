<script setup lang="ts">
  import type { TtsKind } from '~/utils/ttsVoices';

  const props = defineProps<{ voiceId: string; voiceLabel: string; kind: TtsKind; compact?: boolean }>();

  const { previewState, togglePreview, previewIcon } = useTts(undefined, 'word');

  const sample = computed(() => `${props.kind} sample`);
  const state = computed(() => previewState(props.voiceId, props.kind));
</script>

<template>
  <Tooltip :content="state ? 'Stop' : `Play ${sample}`">
    <Button
      :icon="previewIcon(voiceId, kind)"
      text
      rounded
      severity="secondary"
      :class="[compact ? '!size-9' : '!size-11 sm:pointer-fine:!size-9', { '!text-primary-500': state === 'playing' }]"
      :aria-label="state ? `Stop the ${sample} of ${voiceLabel}` : `Play a ${sample} of ${voiceLabel}`"
      @click="togglePreview(voiceId, kind)"
    />
  </Tooltip>
</template>
