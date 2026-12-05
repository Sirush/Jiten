<script setup lang="ts">
  import type { TtsClip } from '~/utils/ttsPrewarm';

  defineOptions({ inheritAttrs: false });

  const props = withDefaults(
    defineProps<{
      text?: string;
      wordId?: number;
      readingIndex?: number;
      sentenceId?: number;
      customSentenceId?: number;
      size?: 'sm' | 'md' | 'lg';
      type?: TtsType;
    }>(),
    { size: 'sm', type: 'word' }
  );

  const iconSizeClass = computed(() => (props.size === 'sm' ? 'text-sm' : props.size === 'lg' ? '!text-3xl' : 'text-base'));
  const flagSizeClass = computed(() => (props.size === 'lg' ? 'text-base' : 'text-xs'));

  const textRef = computed(() => props.text ?? '');
  const { speakWord, speakSentence, speakCustomSentence, speak, isSpeaking, isSupported, isLoading, reportableVoice, reportClip, isReporting } = useTts(
    textRef,
    props.type
  );

  const clip = computed<TtsClip | null>(() => {
    if (props.customSentenceId) return { kind: 'customSentence', id: props.customSentenceId };
    if (props.sentenceId) return { kind: 'sentence', sentenceId: props.sentenceId };
    if (props.wordId !== undefined && props.readingIndex !== undefined) return { kind: 'word', wordId: props.wordId, readingIndex: props.readingIndex };
    return null;
  });
  const authStore = useAuthStore();
  /** The flag's space is held from the start, so it never appears under a pointer that was aiming at something else. */
  const holdsReportSlot = computed(() => clip.value !== null && authStore.isAuthenticated);
  const canReport = computed(() => clip.value !== null && reportableVoice(clip.value) !== undefined);
  const reporting = computed(() => clip.value !== null && isReporting(clip.value));

  const confirmation = useTemplateRef('confirmation');

  function sendReport() {
    confirmation.value?.hide();
    if (clip.value) void reportClip(clip.value);
  }

  function handleClick() {
    if (props.customSentenceId) {
      speakCustomSentence(props.customSentenceId, props.text);
    } else if (props.sentenceId) {
      speakSentence(props.sentenceId, props.text);
    } else if (props.wordId !== undefined && props.readingIndex !== undefined) {
      speakWord(props.wordId, props.readingIndex, props.text);
    } else if (props.text) {
      speak(props.text);
    }
  }
</script>

<template>
  <span v-if="isSupported" class="inline-flex items-center gap-1.5">
    <button
      v-bind="$attrs"
      type="button"
      class="inline-flex items-center justify-center text-surface-400 hover:text-primary-500 transition-colors cursor-pointer"
      :class="{ '!text-primary-500': isSpeaking }"
      title="Play audio"
      @click.stop="handleClick"
    >
      <i v-if="isLoading" class="pi pi-spin pi-spinner" :class="iconSizeClass" />
      <i v-else class="pi pi-volume-up" :class="iconSizeClass" />
    </button>
    <span v-if="holdsReportSlot" class="inline-flex" :class="{ invisible: !canReport }">
      <Tooltip content="Report bad audio">
        <button
          type="button"
          class="-m-1 inline-flex cursor-pointer items-center justify-center rounded p-1 text-surface-400 transition-colors hover:text-primary-500 focus-visible:outline-2 focus-visible:outline-offset-1 focus-visible:outline-primary-500 disabled:cursor-default"
          aria-label="Report bad audio"
          :disabled="reporting || !canReport"
          aria-haspopup="dialog"
          @click.stop="confirmation?.toggle($event)"
        >
          <i :class="[reporting ? 'pi pi-spin pi-spinner' : 'pi pi-flag', flagSizeClass]" aria-hidden="true" />
        </button>
      </Tooltip>
      <Popover v-if="canReport" ref="confirmation" aria-label="Report audio">
        <div class="flex max-w-64 flex-col gap-3">
          <p class="text-sm text-surface-900 dark:text-surface-0">Report & regenerate bad audio?</p>
          <div class="flex justify-end gap-2">
            <Button label="Cancel" size="small" severity="secondary" outlined @click="confirmation?.hide()" />
            <Button label="Report" size="small" @click="sendReport" />
          </div>
        </div>
      </Popover>
    </span>
  </span>
</template>
