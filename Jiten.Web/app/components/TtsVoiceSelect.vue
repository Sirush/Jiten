<script setup lang="ts">
  import { SYSTEM_TTS_VOICE, isStandardTtsVoice, type TtsKind, type TtsVoice } from '~/utils/ttsVoices';

  const props = defineProps<{ inputId: string; kind: TtsKind }>();
  const emit = defineEmits<{ show: []; hide: []; locked: [voice: TtsVoice] }>();

  const { load, ticked, playable, systemOn, female, male, own, voiceById, isLocked, canSay, isOnlyVoice, toggle } = useTtsVoiceChoice(props.kind);

  interface VoiceOption {
    label: string;
    value: string;
    voice: TtsVoice | null;
    locked: boolean;
    disabled: boolean;
  }

  const labelOf = (voice: TtsVoice) => (isStandardTtsVoice(voice.id) ? `${voice.label} (legacy)` : voice.label);

  const toOption = (voice: TtsVoice): VoiceOption => ({
    label: labelOf(voice),
    value: voice.id,
    voice,
    locked: isLocked(voice),
    disabled: isOnlyVoice(voice.id),
  });

  const options = computed(() => [
    { label: 'Female', items: female.value.filter(canSay).map(toOption) },
    { label: 'Male', items: male.value.filter(canSay).map(toOption) },
    ...(own.value.length > 0 ? [{ label: 'My voices', items: own.value.map(toOption) }] : []),
    { label: 'Other', items: [{ label: 'System voice', value: SYSTEM_TTS_VOICE, voice: null, locked: false, disabled: systemOn.value }] },
  ]);

  const summary = computed(() => {
    if (systemOn.value) return 'System voice';
    if (playable.value.length > 1) return `${playable.value.length} voices`;
    const id = playable.value[0] ?? ticked.value[0]!;
    const voice = voiceById.value.get(id);
    return voice ? labelOf(voice) : id;
  });

  function onChange(next: string[]) {
    const changed = next.find((id) => !ticked.value.includes(id)) ?? ticked.value.find((id) => !next.includes(id));
    if (!changed) return;
    const voice = voiceById.value.get(changed);
    if (voice && isLocked(voice)) emit('locked', voice);
    else toggle(changed);
  }

  onMounted(() => load());
</script>

<template>
  <MultiSelect
    :model-value="ticked"
    :options="options"
    option-label="label"
    option-value="value"
    option-disabled="disabled"
    option-group-label="label"
    option-group-children="items"
    :input-id="props.inputId"
    :show-toggle-all="false"
    scroll-height="20rem"
    class="w-full"
    :pt="{ option: ({ context }) => ({ class: context.disabled ? '!opacity-100 [&_.p-checkbox]:opacity-60' : '' }) }"
    @update:model-value="onChange"
    @show="emit('show')"
    @hide="emit('hide')"
  >
    <template #value>{{ summary }}</template>
    <template #optiongroup="{ option }">
      <span class="text-xs font-semibold">{{ option.label }}</span>
    </template>
    <template #option="{ option }">
      <span class="flex min-w-0 flex-1 items-center gap-2">
        <span class="flex min-w-0 items-center gap-2" :class="{ 'opacity-60': option.disabled }">
          <i v-if="option.locked" class="pi pi-lock text-xs" aria-hidden="true" />
          <span class="min-w-0 truncate">{{ option.label }}</span>
          <JitenPlusBadge v-if="option.voice?.requiresPlus && !option.voice.own" :link="false" />
        </span>
        <span class="-my-2 ml-auto shrink-0 [&_*]:!pointer-events-auto [&_button]:!cursor-pointer" @click.stop @keydown.stop>
          <TtsSampleButton :voice-id="option.value" :voice-label="option.voice ? option.label : 'the system voice'" :kind="props.kind" compact />
        </span>
      </span>
    </template>
  </MultiSelect>
</template>
