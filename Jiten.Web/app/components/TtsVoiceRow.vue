<script setup lang="ts">
  import type { TtsVoiceKindChoices } from '~/composables/useTtsVoiceChoice';
  import { SYSTEM_TTS_VOICE, type TtsKind } from '~/utils/ttsVoices';

  type KindChoice = TtsVoiceKindChoices[number];

  const props = withDefaults(
    defineProps<{
      voiceId: string;
      voiceLabel: string;
      kinds: TtsVoiceKindChoices;
      selectable?: boolean;
      controls?: boolean;
      supports?: (kind: TtsKind) => boolean;
    }>(),
    { selectable: true, controls: true, supports: undefined }
  );

  const isSystem = computed(() => props.voiceId === SYSTEM_TTS_VOICE);
  const isOn = (kind: KindChoice) => (isSystem.value ? kind.choice.systemOn : kind.choice.isTicked(props.voiceId));
  const isFixed = (kind: KindChoice) => (isSystem.value ? kind.choice.systemOn : kind.choice.isOnlyVoice(props.voiceId));
  const selected = computed(() => props.controls && props.selectable && props.kinds.some(isOn));
</script>

<template>
  <div
    class="col-span-full grid min-h-11 grid-cols-subgrid items-center rounded-md px-2 transition-colors sm:pointer-fine:min-h-9"
    :class="selected ? 'bg-primary-50 dark:bg-primary-400/10' : 'hover:bg-surface-100 dark:hover:bg-surface-800'"
  >
    <slot />
    <span v-for="kind in kinds" :key="kind.id" class="flex items-center justify-center">
      <template v-if="controls && (!supports || supports(kind.id))">
        <span class="flex w-5 shrink-0 items-center justify-center">
          <Checkbox
            v-if="selectable"
            :model-value="isOn(kind)"
            binary
            :aria-label="`Use ${voiceLabel} for ${kind.label}`"
            :disabled="isFixed(kind)"
            @update:model-value="kind.choice.toggle(voiceId)"
          />
        </span>
        <TtsSampleButton :voice-id="voiceId" :voice-label="voiceLabel" :kind="kind.id" />
      </template>
    </span>
    <slot name="after" />
  </div>
</template>
