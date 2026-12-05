<script setup lang="ts">
  import type { TtsKind } from '~/utils/ttsVoices';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import {
    VOICE_MAX_CLIP_SECONDS,
    VOICE_MAX_TOTAL_SECONDS,
    VOICE_MIN_TOTAL_SECONDS,
    VOICE_PROMPTS,
    VOICE_SAMPLE_RATE,
    VOICE_UPLOAD_WINDOW_SECONDS,
    VOICE_WARNING_TEXT,
    analyseVoiceClip,
    analyseVoiceRecording,
    decodeToMono,
    encodeWav,
    joinTakes,
    reduceNoise,
    speechBounds,
    splitIntoClips,
    uploadWindow,
    voiceClipWarnings,
    waveformPeaks,
    type VoiceClipStats,
    type VoiceWarning,
  } from '~/utils/voiceRecording';
  import { loadVoiceDenoiser } from '~/utils/voiceDenoiser';

  const visible = defineModel<boolean>('visible', { required: true });
  const emit = defineEmits<{ changed: [] }>();

  interface Clip {
    wav: Blob;
    seconds: number;
    warnings: VoiceWarning[];
    url: string;
    peaks: number[];
    /** The stretch kept as speech, as fractions of the waveform's width. */
    kept: [number, number];
  }

  type Step = 'record' | 'details' | 'listen';
  type Mode = 'microphone' | 'file';
  type Denoise = 'off' | 'light' | 'strong';

  const WAVEFORM_BARS = 96;
  const LIVE_BAR_MS = 50;

  const { $api } = useNuxtApp();
  const { togglePreview, previewIcon, stop: stopPreview } = useTts(undefined, 'word');

  const step = ref<Step>('record');
  const mode = ref<Mode>('microphone');
  const denoise = ref<Denoise>('strong');
  const promptClips = ref<(Clip | null)[]>(VOICE_PROMPTS.map(() => null));
  const fileClips = ref<Clip[]>([]);
  const fileName = ref('');
  const recordingIndex = ref<number | null>(null);
  const requestingMic = ref(false);
  const recordingSeconds = ref(0);
  const livePeaks = ref<number[]>([]);
  const busyIndex = ref<number | null>(null);
  const decodingFile = ref(false);
  const dragging = ref(false);
  const error = ref('');
  const name = ref('');
  const consent = ref(false);
  const uploading = ref(false);
  const deciding = ref(false);
  const draftId = ref<string | null>(null);
  const playingUrl = ref<string | null>(null);
  const fileInput = useTemplateRef<HTMLInputElement>('fileInput');

  /** The takes as they came in, so switching noise reduction reprocesses them without recording again. */
  const promptTakes: (Float32Array | null)[] = VOICE_PROMPTS.map(() => null);
  let fileTake: Float32Array | null = null;
  let recorder: MediaRecorder | null = null;
  let stream: MediaStream | null = null;
  let meter: AudioContext | null = null;
  let meterFrame = 0;
  let stopTimer: ReturnType<typeof setTimeout> | null = null;
  let player: HTMLAudioElement | null = null;

  const clips = computed<Clip[]>(() => (mode.value === 'microphone' ? promptClips.value.filter((clip): clip is Clip => clip !== null) : fileClips.value));
  const seconds = computed(() => clips.value.reduce((sum, clip) => sum + clip.seconds, 0));
  const warnings = computed(() => [...new Set(clips.value.flatMap((clip) => clip.warnings))]);
  const enough = computed(() => seconds.value >= VOICE_MIN_TOTAL_SECONDS && seconds.value <= VOICE_MAX_TOTAL_SECONDS);
  const progress = computed(() => {
    const total = Math.round(seconds.value);
    if (total < VOICE_MIN_TOTAL_SECONDS) return `${total} of at least ${VOICE_MIN_TOTAL_SECONDS} seconds recorded`;
    return `${total} seconds recorded. 30 to 60 seconds recommended.`;
  });
  const canCreate = computed(() => enough.value && name.value.trim().length > 0 && consent.value && !uploading.value);
  const liveBars = computed(() => {
    const recent = livePeaks.value.slice(-WAVEFORM_BARS);
    return { peaks: [...recent, ...new Array<number>(WAVEFORM_BARS - recent.length).fill(0)], filled: recent.length };
  });

  const paint = () => new Promise<void>((resolve) => setTimeout(resolve, 30));

  function toClip(samples: Float32Array, stats: VoiceClipStats, peaks: number[], kept: [number, number], unreduced: boolean): Clip {
    const wav = new Blob([encodeWav(samples) as BlobPart], { type: 'audio/wav' });
    const warnings: VoiceWarning[] = [...voiceClipWarnings(stats), ...(unreduced ? (['unreduced'] as const) : [])];
    return { wav, seconds: stats.seconds, warnings, url: URL.createObjectURL(wav), peaks, kept };
  }

  async function clean(take: Float32Array, level: Denoise): Promise<Float32Array> {
    if (level === 'strong') return (await loadVoiceDenoiser())(take);
    return level === 'light' ? reduceNoise(take) : take;
  }

  async function clipFromTake(take: Float32Array, level: Denoise): Promise<Clip | null> {
    const cleaned = await clean(take, level);
    const [start, end] = speechBounds(cleaned);
    const samples = cleaned.slice(start, end);
    if (samples.length < VOICE_SAMPLE_RATE) return null;
    const stats = analyseVoiceClip(samples, analyseVoiceRecording(cleaned, take));
    const kept: [number, number] = [start / cleaned.length, end / cleaned.length];
    return toClip(samples, stats, waveformPeaks(cleaned, WAVEFORM_BARS), kept, level === 'light' && cleaned === take);
  }

  async function clipsFromFile(file: Float32Array, level: Denoise): Promise<Clip[]> {
    const take = uploadWindow(file);
    const cleaned = await clean(take, level);
    const [start, end] = speechBounds(cleaned);
    const recording = analyseVoiceRecording(cleaned, take);
    const unreduced = level === 'light' && cleaned === take;
    return splitIntoClips(cleaned.slice(start, end)).map((samples) =>
      toClip(samples, analyseVoiceClip(samples, recording), waveformPeaks(samples, WAVEFORM_BARS), [0, 1], unreduced)
    );
  }

  /** Strong needs a download; when that fails the dialog drops to Light, and the watcher on the level reprocesses every take. */
  async function atChosenLevel<T>(build: (level: Denoise) => Promise<T>): Promise<T> {
    const level = denoise.value;
    try {
      return await build(level);
    } catch (caught) {
      if (level !== 'strong') throw caught;
      error.value = 'Strong noise reduction could not be loaded. Light is used instead.';
      denoise.value = 'light';
      return build('light');
    }
  }

  function release(clip: Clip | null) {
    if (!clip) return;
    if (playingUrl.value === clip.url) stopPlayback();
    URL.revokeObjectURL(clip.url);
  }

  function stopPlayback() {
    player?.pause();
    player = null;
    playingUrl.value = null;
  }

  function togglePlayback(clip: Clip) {
    if (playingUrl.value === clip.url) return stopPlayback();
    stopPlayback();
    stopPreview();
    player = new Audio(clip.url);
    player.onended = stopPlayback;
    playingUrl.value = clip.url;
    player.play().catch(stopPlayback);
  }

  function startMeter(source: MediaStream) {
    meter = new AudioContext();
    const analyser = meter.createAnalyser();
    analyser.fftSize = 2048;
    meter.createMediaStreamSource(source).connect(analyser);
    const buffer = new Float32Array(analyser.fftSize);
    const startedAt = performance.now();
    let barPeak = 0;
    livePeaks.value = [];
    recordingSeconds.value = 0;

    const tick = () => {
      analyser.getFloatTimeDomainData(buffer);
      for (let i = 0; i < buffer.length; i++) barPeak = Math.max(barPeak, Math.abs(buffer[i]!));
      const elapsed = performance.now() - startedAt;
      if (elapsed / LIVE_BAR_MS > livePeaks.value.length) {
        livePeaks.value.push(Math.min(1, barPeak));
        barPeak = 0;
      }
      recordingSeconds.value = Math.floor(elapsed / 1000);
      meterFrame = requestAnimationFrame(tick);
    };
    meterFrame = requestAnimationFrame(tick);
  }

  function releaseStream() {
    if (stopTimer) clearTimeout(stopTimer);
    stopTimer = null;
    cancelAnimationFrame(meterFrame);
    meter?.close().catch(() => {});
    meter = null;
    stream?.getTracks().forEach((track) => track.stop());
    stream = null;
    recorder = null;
  }

  /** A second click while the browser asks for the microphone would open a second stream that nothing ever stops. */
  async function startRecording(index: number) {
    if (requestingMic.value || recordingIndex.value !== null) return;
    error.value = '';
    stopPlayback();
    requestingMic.value = true;
    let opened: MediaStream;
    try {
      opened = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: false } });
    } catch {
      error.value = 'Microphone access was blocked. Allow it in the browser, or upload files instead.';
      return;
    } finally {
      requestingMic.value = false;
    }
    if (!visible.value) {
      opened.getTracks().forEach((track) => track.stop());
      return;
    }
    stream = opened;

    const chunks: Blob[] = [];
    const active = new MediaRecorder(stream);
    recorder = active;
    active.ondataavailable = (event) => chunks.push(event.data);
    active.onstop = async () => {
      const type = active.mimeType;
      releaseStream();
      recordingIndex.value = null;
      busyIndex.value = index;
      try {
        const take = await decodeToMono(await new Blob(chunks, { type }).arrayBuffer());
        const clip = await atChosenLevel((level) => clipFromTake(take, level));
        if (!clip) {
          error.value = 'That recording was too short. Record the sentence again.';
          return;
        }
        release(promptClips.value[index] ?? null);
        promptTakes[index] = take;
        promptClips.value[index] = clip;
      } catch {
        error.value = 'The recording could not be read. Record it again.';
      } finally {
        busyIndex.value = null;
      }
    };
    active.start();
    startMeter(stream);
    recordingIndex.value = index;
    stopTimer = setTimeout(stopRecording, VOICE_MAX_CLIP_SECONDS * 1000);
  }

  function stopRecording() {
    if (recorder && recorder.state !== 'inactive') recorder.stop();
  }

  function removePromptClip(index: number) {
    release(promptClips.value[index] ?? null);
    promptTakes[index] = null;
    promptClips.value[index] = null;
  }

  async function decodeFiles(files: File[]): Promise<Float32Array | null> {
    const takes: Float32Array[] = [];
    let samples = 0;
    for (const file of files) {
      if (samples >= VOICE_UPLOAD_WINDOW_SECONDS * VOICE_SAMPLE_RATE) break;
      try {
        takes.push(await decodeToMono(await file.arrayBuffer()));
      } catch {
        error.value = `${file.name} could not be read as audio. Try an MP3, M4A, or WAV file.`;
        return null;
      }
      samples += takes.at(-1)!.length;
    }
    return joinTakes(takes);
  }

  async function loadFiles(files: File[]) {
    if (files.length === 0 || decodingFile.value) return;
    error.value = '';
    decodingFile.value = true;
    const ordered = [...files].sort((a, b) => a.name.localeCompare(b.name, undefined, { numeric: true }));
    try {
      const take = await decodeFiles(ordered);
      if (!take) return;
      await paint();
      const pieces = await atChosenLevel((level) => clipsFromFile(take, level));
      if (pieces.length === 0) {
        error.value = 'Too little speech. At least 10 seconds are needed.';
        return;
      }
      fileClips.value.forEach(release);
      fileTake = take;
      fileClips.value = pieces;
      fileName.value = ordered.length === 1 ? ordered[0]!.name : `${ordered.length} files`;
    } catch {
      error.value = 'The audio could not be processed. Try other files.';
    } finally {
      decodingFile.value = false;
    }
  }

  function onFilePicked(event: Event) {
    const input = event.target as HTMLInputElement;
    const files = [...(input.files ?? [])];
    input.value = '';
    loadFiles(files);
  }

  function onDrop(event: DragEvent) {
    dragging.value = false;
    loadFiles([...(event.dataTransfer?.files ?? [])]);
  }

  async function createDraft() {
    if (!canCreate.value) return;
    error.value = '';
    uploading.value = true;
    try {
      const form = new FormData();
      form.append('name', name.value.trim());
      form.append('consent', 'true');
      clips.value.forEach((clip, index) => form.append('clips', clip.wav, `${index}.wav`));
      const created = await $api<{ id: string }>('user/voices', { method: 'POST', body: form });
      draftId.value = created.id;
      step.value = 'listen';
      emit('changed');
    } catch (caught) {
      error.value = apiErrorMessage(caught, 'The voice could not be created. Try again.');
    } finally {
      uploading.value = false;
    }
  }

  function toggleSample(kind: TtsKind) {
    if (!draftId.value) return;
    stopPlayback();
    togglePreview(draftId.value, kind);
  }

  function sampleIcon(kind: TtsKind) {
    return draftId.value ? previewIcon(draftId.value, kind) : 'pi pi-volume-up';
  }

  async function keep() {
    if (!draftId.value) return;
    deciding.value = true;
    error.value = '';
    try {
      await $api(`user/voices/${draftId.value}/activate`, { method: 'POST' });
      draftId.value = null;
      emit('changed');
      visible.value = false;
    } catch (caught) {
      error.value = apiErrorMessage(caught, 'The voice could not be saved. Try again.');
    } finally {
      deciding.value = false;
    }
  }

  async function discard() {
    if (!draftId.value) return;
    deciding.value = true;
    error.value = '';
    stopPreview();
    try {
      await $api(`user/voices/${draftId.value}`, { method: 'DELETE' });
      draftId.value = null;
      step.value = 'record';
      emit('changed');
    } catch (caught) {
      error.value = apiErrorMessage(caught, 'The voice could not be discarded. Try again.');
    } finally {
      deciding.value = false;
    }
  }

  function reset() {
    stopRecording();
    releaseStream();
    stopPlayback();
    promptClips.value.forEach(release);
    fileClips.value.forEach(release);
    promptClips.value = VOICE_PROMPTS.map(() => null);
    promptTakes.fill(null);
    fileClips.value = [];
    fileTake = null;
    fileName.value = '';
    step.value = 'record';
    mode.value = 'microphone';
    denoise.value = 'strong';
    name.value = '';
    consent.value = false;
    error.value = '';
    draftId.value = null;
    recordingIndex.value = null;
    livePeaks.value = [];
  }

  watch(visible, (open) => {
    if (!open) reset();
  });
  watch(mode, () => {
    stopRecording();
    stopPlayback();
    error.value = '';
  });
  let reprocessing = 0;
  watch(denoise, async () => {
    if (!visible.value) return;
    const pass = ++reprocessing;
    stopPlayback();
    decodingFile.value = true;
    await paint();
    try {
      for (const [index, take] of promptTakes.entries()) {
        if (!take) continue;
        const clip = await atChosenLevel((level) => clipFromTake(take, level));
        if (pass !== reprocessing || promptTakes[index] !== take) return release(clip);
        release(promptClips.value[index] ?? null);
        promptClips.value[index] = clip;
      }
      const file = fileTake;
      if (file) {
        const pieces = await atChosenLevel((level) => clipsFromFile(file, level));
        if (pass !== reprocessing || fileTake !== file) return pieces.forEach(release);
        fileClips.value.forEach(release);
        fileClips.value = pieces;
      }
    } catch {
      error.value = 'The recordings could not be processed. Record them again.';
    } finally {
      if (pass === reprocessing) decodingFile.value = false;
    }
  });
  onBeforeUnmount(reset);
</script>

<template>
  <Dialog v-model:visible="visible" modal header="Add Voice" :style="{ width: '40rem' }" :breakpoints="{ '720px': '94vw' }" :draggable="false">
    <div class="flex flex-col gap-4">
      <template v-if="step === 'record'">
        <SelectButton
          v-model="mode"
          :options="[
            { label: 'Record', value: 'microphone' },
            { label: 'Upload Files', value: 'file' },
          ]"
          option-label="label"
          option-value="value"
          :allow-empty="false"
          aria-label="Where the voice comes from"
        />

        <template v-if="mode === 'microphone'">
          <p class="text-sm text-surface-600 dark:text-surface-400">
            Read each sentence aloud in a quiet room at a normal pace. The prompt is only here to guide you, you can say something different. 30 to 60 seconds is enough, you don't have to do all of them.
          </p>
          <ol class="flex flex-col divide-y divide-surface-200 dark:divide-surface-700">
            <li v-for="(prompt, index) in VOICE_PROMPTS" :key="prompt.text" class="flex flex-col gap-1.5 py-2">
              <div class="flex items-center gap-3">
                <div class="min-w-0 flex-1">
                  <p class="text-sm text-surface-900 dark:text-surface-0" lang="ja">{{ prompt.text }}</p>
                  <p class="text-xs text-surface-600 dark:text-surface-400" lang="ja">{{ prompt.reading }}</p>
                </div>
                <div class="flex shrink-0 items-center">
                  <template v-if="promptClips[index] && recordingIndex !== index">
                    <Button
                      :icon="playingUrl === promptClips[index]!.url ? 'pi pi-stop-circle' : 'pi pi-play'"
                      text
                      rounded
                      severity="secondary"
                      class="!size-11"
                      :aria-label="playingUrl === promptClips[index]!.url ? `Stop sentence ${index + 1}` : `Play sentence ${index + 1}`"
                      @click="togglePlayback(promptClips[index]!)"
                    />
                    <Button
                      icon="pi pi-trash"
                      text
                      rounded
                      severity="secondary"
                      class="!size-11"
                      :aria-label="`Remove the recording of sentence ${index + 1}`"
                      @click="removePromptClip(index)"
                    />
                  </template>
                  <Button
                    v-if="recordingIndex === index"
                    label="Stop"
                    icon="pi pi-stop"
                    severity="danger"
                    size="small"
                    :aria-label="`Stop recording sentence ${index + 1}`"
                    @click="stopRecording"
                  />
                  <Button
                    v-else
                    :label="promptClips[index] ? 'Redo' : 'Record'"
                    icon="pi pi-microphone"
                    severity="secondary"
                    outlined
                    size="small"
                    :loading="busyIndex === index"
                    :disabled="recordingIndex !== null || busyIndex !== null || requestingMic"
                    :aria-label="`${promptClips[index] ? 'Record again' : 'Record'} sentence ${index + 1}`"
                    @click="startRecording(index)"
                  />
                </div>
              </div>

              <div v-if="recordingIndex === index" class="flex items-center gap-3">
                <VoiceWaveform :peaks="liveBars.peaks" :filled="liveBars.filled" :label="`Live level of sentence ${index + 1}`" />
                <span role="status" class="w-24 shrink-0 text-right text-xs tabular-nums text-red-700 dark:text-red-300"
                  >Recording, {{ recordingSeconds }} s</span
                >
              </div>
              <div v-else-if="promptClips[index]" class="flex items-center gap-3">
                <VoiceWaveform :peaks="promptClips[index]!.peaks" :kept="promptClips[index]!.kept" :label="`Waveform of sentence ${index + 1}`" />
                <span class="w-24 shrink-0 text-right text-xs tabular-nums text-surface-600 dark:text-surface-400">
                  {{ promptClips[index]!.seconds.toFixed(1) }} s of speech
                  <i
                    v-if="promptClips[index]!.warnings.length > 0"
                    class="pi pi-exclamation-triangle text-amber-700 dark:text-amber-400"
                    aria-label="See the notes below"
                  />
                </span>
              </div>
            </li>
          </ol>
        </template>

        <template v-else>
          <p class="text-sm text-surface-600 dark:text-surface-400">
            Choose one to multiple recordings of the same person speaking, up to 60 seconds. Try to have clean audio with no background noise or music for the best quality.
          </p>
          <div
            class="flex flex-col items-center gap-2 rounded-lg border border-dashed p-5 text-center transition-colors"
            :class="dragging ? 'border-primary-500 bg-primary-50 dark:bg-primary-950' : 'border-surface-300 dark:border-surface-600'"
            @dragenter.prevent="dragging = true"
            @dragover.prevent="dragging = true"
            @dragleave.prevent="dragging = false"
            @drop.prevent="onDrop"
          >
            <input ref="fileInput" type="file" accept="audio/*" multiple class="hidden" tabindex="-1" aria-hidden="true" @change="onFilePicked" />
            <Button
              :label="fileName ? 'Choose Other Files…' : 'Choose Files…'"
              icon="pi pi-upload"
              severity="secondary"
              outlined
              :loading="decodingFile"
              @click="fileInput?.click()"
            />
            <span class="text-sm text-surface-600 dark:text-surface-400">{{ fileName ? fileName : 'or drop audio files here' }}</span>
          </div>
          <ol v-if="fileClips.length > 0" class="flex flex-col divide-y divide-surface-200 dark:divide-surface-700">
            <li v-for="(clip, index) in fileClips" :key="clip.url" class="flex items-center gap-3 py-1">
              <span class="w-12 shrink-0 text-xs text-surface-600 dark:text-surface-400">Part {{ index + 1 }}</span>
              <VoiceWaveform :peaks="clip.peaks" :label="`Waveform of part ${index + 1}`" />
              <span class="w-12 shrink-0 text-right text-xs tabular-nums text-surface-600 dark:text-surface-400">{{ clip.seconds.toFixed(1) }} s</span>
              <Button
                :icon="playingUrl === clip.url ? 'pi pi-stop-circle' : 'pi pi-play'"
                text
                rounded
                severity="secondary"
                class="!size-11 shrink-0"
                :aria-label="playingUrl === clip.url ? `Stop part ${index + 1}` : `Play part ${index + 1}`"
                @click="togglePlayback(clip)"
              />
            </li>
          </ol>
        </template>

        <div class="flex flex-wrap items-center justify-between gap-x-4 gap-y-2">
          <div class="min-w-0 basis-64 grow">
            <p id="own-voice-denoise" class="text-sm font-medium text-surface-900 dark:text-surface-0">Reduce background noise</p>
            <p class="mt-0.5 text-xs text-surface-600 dark:text-surface-400">
              You can play your recording back to compare the different noise reduction settings.
            </p>
          </div>
          <SelectButton
            v-model="denoise"
            :options="[
              { label: 'Off', value: 'off' },
              { label: 'Light', value: 'light' },
              { label: 'Strong', value: 'strong' },
            ]"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            :disabled="recordingIndex !== null || decodingFile"
            aria-labelledby="own-voice-denoise"
            class="shrink-0"
          />
        </div>

        <p role="status" class="text-sm text-surface-900 dark:text-surface-0">{{ progress }}</p>
        <ul v-if="warnings.length > 0" class="flex flex-col gap-1 text-sm text-amber-700 dark:text-amber-400">
          <li v-for="warning in warnings" :key="warning" class="flex items-start gap-2">
            <i class="pi pi-exclamation-triangle mt-0.5" aria-hidden="true" />
            <span>{{ VOICE_WARNING_TEXT[warning] }}</span>
          </li>
        </ul>
      </template>

      <template v-else-if="step === 'details'">
        <div class="flex flex-col gap-1">
          <label for="own-voice-name" class="text-sm font-medium text-surface-900 dark:text-surface-0">Voice name</label>
          <InputText id="own-voice-name" v-model="name" maxlength="40" placeholder="Evening voice" fluid />
        </div>
        <div class="flex items-start gap-2">
          <Checkbox v-model="consent" input-id="own-voice-consent" binary class="mt-0.5" />
          <label for="own-voice-consent" class="text-sm text-surface-900 dark:text-surface-0">
            This is my own voice, or I have the speaker's permission to use it.
          </label>
        </div>
        <p class="text-xs text-surface-600 dark:text-surface-400">
          The recordings are stored privately and used only to generate speech for this account. When the voice is deleted, its recordings and clips are
          deleted with it. See the
          <NuxtLink to="/privacy" target="_blank" class="text-primary-600 underline dark:text-primary-400">Privacy Policy</NuxtLink>.
        </p>
      </template>

      <template v-else>
        <p class="text-sm text-surface-600 dark:text-surface-400">Please listen and choose to keep or re-record your voice.</p>
        <div class="flex flex-wrap gap-2">
          <Button label="Play Word Sample" :icon="sampleIcon('word')" severity="secondary" outlined @click="toggleSample('word')" />
          <Button label="Play Sentence Sample" :icon="sampleIcon('sentence')" severity="secondary" outlined @click="toggleSample('sentence')" />
        </div>
      </template>

      <p v-if="error" role="alert" class="flex items-start gap-2 text-sm text-red-700 dark:text-red-300">
        <i class="pi pi-times-circle mt-0.5" aria-hidden="true" />
        <span>{{ error }}</span>
      </p>
    </div>

    <template #footer>
      <template v-if="step === 'record'">
        <Button label="Cancel" severity="secondary" text @click="visible = false" />
        <Button label="Continue" :disabled="!enough || recordingIndex !== null" @click="step = 'details'" />
      </template>
      <template v-else-if="step === 'details'">
        <Button label="Back" severity="secondary" text :disabled="uploading" @click="step = 'record'" />
        <Button label="Create Voice" :disabled="!canCreate" :loading="uploading" @click="createDraft" />
      </template>
      <template v-else>
        <Button label="Discard" severity="secondary" text :disabled="deciding" @click="discard" />
        <Button label="Keep Voice" :loading="deciding" @click="keep" />
      </template>
    </template>
  </Dialog>
</template>
