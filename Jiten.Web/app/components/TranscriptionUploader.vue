<script setup lang="ts">
  import type { UploadStage } from '~/composables/useTranscriptions';
  import { formatBytes } from '~/utils/formatBytes';
  import { titleFromFileName, type TranscriptionRefusal } from '~/utils/transcription';

  const props = defineProps<{
    stage: UploadStage;
    progress: number;
    refusal: TranscriptionRefusal | null;
    titleMaxLength?: number;
  }>();

  const emit = defineEmits<{
    upload: [file: File, title: string];
    cancel: [];
    clearRefusal: [];
  }>();

  const fileInput = ref<HTMLInputElement | null>(null);
  const file = ref<File | null>(null);
  const title = ref('');
  const dragging = ref(false);
  const showUpsell = ref(false);

  const busy = computed(() => props.stage !== 'idle');
  const percent = computed(() => Math.round(Math.min(1, Math.max(0, props.progress)) * 100));
  const stageLabel = computed(() => (props.stage === 'preparing' ? 'Extracting the audio on this device' : 'Uploading the audio'));

  function choose(picked: File | undefined | null) {
    if (!picked || busy.value) return;
    file.value = picked;
    title.value = titleFromFileName(picked.name, props.titleMaxLength);
    emit('clearRefusal');
  }

  function onFilePicked(event: Event) {
    const input = event.target as HTMLInputElement;
    choose(input.files?.[0]);
    input.value = '';
  }

  function onDrop(event: DragEvent) {
    dragging.value = false;
    choose(event.dataTransfer?.files?.[0]);
  }

  function clearFile() {
    file.value = null;
    title.value = '';
    emit('clearRefusal');
  }

  function start() {
    if (!file.value) return;
    emit('upload', file.value, title.value.trim() || titleFromFileName(file.value.name, props.titleMaxLength));
  }

  defineExpose({ clear: clearFile });
</script>

<template>
  <div class="flex flex-col gap-3">
    <div
      v-if="!file"
      class="flex flex-col items-center gap-2 rounded-lg border border-dashed px-6 py-10 text-center transition-colors"
      :class="
        dragging ? 'border-primary-500 bg-primary-50 dark:bg-primary-950' : 'border-surface-300 bg-surface-50 dark:border-surface-600 dark:bg-surface-800/40'
      "
      @dragenter.prevent="dragging = true"
      @dragover.prevent="dragging = true"
      @dragleave.prevent="dragging = false"
      @drop.prevent="onDrop"
    >
      <input
        ref="fileInput"
        type="file"
        accept="audio/*,video/*,.mkv,.mka,.m4a,.opus,.flac"
        class="hidden"
        tabindex="-1"
        aria-hidden="true"
        @change="onFilePicked"
      />
      <Button label="Choose File…" icon="pi pi-upload" @click="fileInput?.click()" />
      <span class="text-sm text-surface-600 dark:text-surface-400">or drop an audio or video file here</span>
    </div>

    <div v-else class="flex flex-col gap-3 rounded-lg border border-surface-200 p-4 dark:border-surface-700">
      <div class="flex min-w-0 items-center gap-2 text-sm text-surface-600 dark:text-surface-400">
        <i class="pi pi-file shrink-0" aria-hidden="true" />
        <span class="min-w-0 truncate" :title="file.name">{{ file.name }}</span>
        <span class="shrink-0 tabular-nums">{{ formatBytes(file.size) }}</span>
      </div>

      <div class="flex flex-col gap-1">
        <label for="transcription-title" class="text-sm font-medium">Title</label>
        <InputText
          id="transcription-title"
          v-model="title"
          :maxlength="titleMaxLength"
          :disabled="busy"
          class="w-full max-w-xl"
          @keydown.enter.prevent="start"
        />
      </div>

      <div v-if="busy" class="flex flex-col gap-2" role="status" aria-live="polite">
        <span class="text-sm">{{ stageLabel }}, {{ percent }}%</span>
        <ProgressBar :value="percent" :show-value="false" class="!h-2 max-w-xl" :pt="{ value: { class: '!duration-150' } }" :aria-label="stageLabel" />
      </div>

      <div class="flex flex-wrap gap-2">
        <Button v-if="!busy" label="Transcribe" icon="pi pi-align-left" @click="start" />
        <Button v-if="!busy" label="Remove" severity="secondary" text aria-label="Remove the chosen file" @click="clearFile" />
        <Button v-if="busy" label="Cancel" severity="secondary" outlined aria-label="Cancel the upload" @click="emit('cancel')" />
      </div>
    </div>

    <Message v-if="refusal" severity="error" :closable="false" role="alert">
      <div class="flex flex-wrap items-center gap-x-3 gap-y-1">
        <span>{{ refusal.message }}</span>
        <Button v-if="refusal.code === 'jiten-plus'" label="See Jiten+" size="small" severity="secondary" outlined @click="showUpsell = true" />
        <NuxtLink v-else-if="refusal.code === 'signed-out'" :to="{ path: '/login', query: { redirect: '/transcribe' } }" class="underline">Sign In</NuxtLink>
      </div>
    </Message>

    <JitenPlusUpsellDialog v-model:visible="showUpsell" feature="transcription" feature-label="Transcription" />
  </div>
</template>
