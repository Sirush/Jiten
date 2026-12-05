<script setup lang="ts">
  import type { TtsVoiceKindChoices } from '~/composables/useTtsVoiceChoice';
  import { SYSTEM_TTS_VOICE, ttsVoiceSupports, type TtsVoice, type TtsVoiceGroup } from '~/utils/ttsVoices';

  const props = defineProps<{
    id: TtsVoiceGroup;
    title: string;
    columns: { id: string; title: string; voices: TtsVoice[] }[];
    kinds: TtsVoiceKindChoices;
    anyLocked: boolean;
    bordered: boolean;
    showKindHeaders?: boolean;
    withSystemVoice?: boolean;
  }>();
  const emit = defineEmits<{ locked: [voice: TtsVoice] }>();

  const isLocked = (voice: TtsVoice) => props.kinds[0].choice.isLocked(voice);
</script>

<template>
  <section :aria-labelledby="`tts-voices-${id}`" class="pb-4" :class="{ 'border-t border-surface-200 pt-4 dark:border-surface-700': bordered }">
    <h3 :id="`tts-voices-${id}`" class="flex items-center gap-1.5 text-sm font-semibold text-surface-900 dark:text-surface-0">
      <template v-if="id === 'plus'">
        <JitenPlusBadge :link="false" />
        voices
      </template>
      <template v-else>{{ title }}</template>
    </h3>

    <p v-if="id === 'plus' && anyLocked" class="mt-0.5 text-xs text-surface-600 dark:text-surface-400">
      Samples are free to play. Using these voices needs Jiten+.
    </p>
    <div class="mt-3 grid grid-cols-1 gap-x-12 gap-y-4 sm:grid-cols-[repeat(2,minmax(0,21rem))]">
      <div
        v-for="(column, columnIndex) in columns"
        :key="column.id"
        role="group"
        :aria-label="`${column.title}, ${title}`"
        class="-mx-2 grid min-w-0 grid-cols-[minmax(0,1fr)_5rem_5rem] content-start gap-y-0.5 self-start"
        :class="{ 'hidden sm:grid': column.voices.length === 0 }"
      >
        <div v-if="column.voices.length > 0" class="col-span-full grid grid-cols-subgrid items-end px-2 pb-1">
          <span class="text-xs font-semibold tracking-wider text-surface-500 uppercase dark:text-surface-400">{{ column.title }}</span>
          <template v-if="showKindHeaders">
            <span class="text-center text-xs text-surface-600 dark:text-surface-400">Words</span>
            <span class="text-center text-xs text-surface-600 dark:text-surface-400">Sentences</span>
          </template>
        </div>
        <TtsVoiceRow
          v-for="voice in column.voices"
          :key="voice.id"
          :voice-id="voice.id"
          :voice-label="voice.label"
          :kinds="kinds"
          :selectable="!isLocked(voice)"
          :supports="(kind) => ttsVoiceSupports(voice, kind)"
        >
          <button
            v-if="isLocked(voice)"
            type="button"
            class="flex min-h-11 min-w-0 cursor-pointer items-center gap-2 rounded text-left text-sm text-surface-600 hover:text-surface-900 focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500 sm:pointer-fine:min-h-9 dark:text-surface-400 dark:hover:text-surface-0"
            :aria-label="`Unlock ${voice.label} with Jiten+`"
            @click="emit('locked', voice)"
          >
            <i class="pi pi-lock text-xs" aria-hidden="true" />
            <span class="min-w-0 truncate">{{ voice.label }}</span>
          </button>
          <span v-else class="min-w-0 truncate text-sm text-surface-900 dark:text-surface-0">{{ voice.label }}</span>
        </TtsVoiceRow>
        <TtsVoiceRow v-if="withSystemVoice && columnIndex === 0" :voice-id="SYSTEM_TTS_VOICE" voice-label="the system voice" :kinds="kinds">
          <span class="min-w-0 truncate text-sm text-surface-900 dark:text-surface-0">System voice</span>
        </TtsVoiceRow>
      </div>
    </div>
  </section>
</template>
