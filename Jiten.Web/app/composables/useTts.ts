import { useToast } from 'primevue/usetoast';
import { isTtsMuted, resolveTtsVolume } from '~/utils/ttsVolume';
import { createTtsVoicePins, ttsClipKey, ttsClipKind, type TtsClip } from '~/utils/ttsPrewarm';
import { apiErrorMessage, apiStatusCode } from '~/utils/apiErrorMessage';
import {
  SYSTEM_TTS_VOICE,
  TTS_FALLBACK_HEADER,
  TTS_FALLBACK_TOAST,
  TTS_SAMPLE_UNAVAILABLE_TOAST,
  TTS_SYSTEM_SAMPLE_TEXT,
  TTS_SYSTEM_VOICE_MISSING_TOAST,
  createFirstTimeGate,
  isStandardTtsVoice,
  isSystemTts,
  pickTtsVoice,
  playableTtsVoices,
  tickedTtsVoices,
  ttsSampleClips,
  type TtsKind,
} from '~/utils/ttsVoices';

const browserSupported = ref(false);
let japaneseVoice: SpeechSynthesisVoice | null = null;

let sharedAudio: HTMLAudioElement | null = null;
let activeAudio: HTMLAudioElement | null = null;
let activeBlobUrl: string | null = null;
let activeAbort: AbortController | null = null;
/** A cancelled utterance reports its end late; only the current one may clear the playing state. */
let activeUtterance: SpeechSynthesisUtterance | null = null;
let loadingTimer: ReturnType<typeof setTimeout> | null = null;
const activeText = ref<string | null>(null);
const activeState = ref<'loading' | 'playing' | null>(null);

const isFirstFallback = createFirstTimeGate();

/** The generated voice last heard for each clip, since a report has to name the voice that was actually played. */
const playedVoices = reactive(new Map<string, string>());
/** Clip addresses whose browser copy is older than a retake; the next fetch of each skips the cache once. */
const retakenClips = new Set<string>();
const reportingClip = ref<string | null>(null);

function ttsClipPath(clip: TtsClip): string {
  if (clip.kind === 'word') return `tts/word/${clip.wordId}/${clip.readingIndex}`;
  if (clip.kind === 'sentence') return `tts/sentence/${clip.sentenceId}`;
  return `tts/custom-sentence/${clip.id}`;
}

const voicePins = createTtsVoicePins();
let pinVoices = false;

/** While on, each clip keeps its first random voice, so audio prewarmed for a study card is the audio that plays. */
export function setTtsVoicePinning(on: boolean) {
  pinVoices = on;
  voicePins.clear();
}

export function clearTtsVoicePins() {
  voicePins.clear();
}

const SILENT_WAV =
  'data:audio/wav;base64,UklGRnYAAABXQVZFZm10IBAAAAABAAEAQB8AAEAfAAABAAgAZGF0YVIAAACAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICAgICA';
const UNLOCK_EVENTS = ['touchend', 'click', 'keydown'] as const;

function scoreVoice(v: SpeechSynthesisVoice): number {
  const name = v.name.toLowerCase();
  if (name.includes('neural') || name.includes('online')) return 3;
  if (name.includes('natural')) return 2;
  if (v.localService === false) return 1;
  return 0;
}

function findJapaneseVoice() {
  const voices = speechSynthesis.getVoices();
  const jaVoices = voices.filter((v) => v.lang.startsWith('ja'));
  if (jaVoices.length === 0) return;
  jaVoices.sort((a, b) => scoreVoice(b) - scoreVoice(a));
  japaneseVoice = jaVoices[0];
}

if (typeof window !== 'undefined' && 'speechSynthesis' in window) {
  browserSupported.value = true;
  findJapaneseVoice();
  speechSynthesis.addEventListener('voiceschanged', findJapaneseVoice);
}

function audioElement(): HTMLAudioElement {
  sharedAudio ??= new Audio();
  return sharedAudio;
}

function stopUnlocking() {
  for (const type of UNLOCK_EVENTS) window.removeEventListener(type, unlockSharedAudio, true);
}

/** Ambient audio mixes with other apps instead of interrupting them, but the iOS mute switch silences it, so real clips need auto. */
function setAudioSession(type: 'ambient' | 'auto') {
  const session = (navigator as Navigator & { audioSession?: { type: string } }).audioSession;
  if (session) session.type = type;
}

function unlockSharedAudio() {
  const audio = audioElement();
  if (activeAudio === audio) return;
  const restoreSession = () => setAudioSession('auto');
  setAudioSession('ambient');
  audio.onended = restoreSession;
  audio.src = SILENT_WAV;
  audio.play().then(stopUnlocking, restoreSession);
}

/**
 * WebKit only allows a play() after an awaited fetch on an element that already played inside a gesture.
 * Other browsers must not play the silent clip: it takes audio focus and lowers the volume of the user's music.
 */
const needsAudioUnlock = typeof window !== 'undefined' && navigator.vendor.startsWith('Apple');

if (needsAudioUnlock) {
  for (const type of UNLOCK_EVENTS) window.addEventListener(type, unlockSharedAudio, true);
}

function reset() {
  if (loadingTimer) {
    clearTimeout(loadingTimer);
    loadingTimer = null;
  }
  if (activeAbort) {
    activeAbort.abort();
    activeAbort = null;
  }
  if (activeAudio) {
    activeAudio.onended = null;
    activeAudio.onerror = null;
    activeAudio.pause();
    activeAudio = null;
  }
  if (activeBlobUrl) {
    URL.revokeObjectURL(activeBlobUrl);
    activeBlobUrl = null;
  }
  activeUtterance = null;
  if (browserSupported.value) speechSynthesis.cancel();
  activeText.value = null;
  activeState.value = null;
}

export function stopTts() {
  reset();
}

/** Web Speech cannot be re-levelled once speaking, so only a server clip follows the slider live. */
export function applyTtsVolume(volume: number) {
  if (activeAudio) activeAudio.volume = resolveTtsVolume(volume);
}

export type TtsType = TtsKind;

const CLIP_GAP_MS = 250;

export function useTts(text?: Ref<string> | string, type: TtsKind = 'word') {
  const store = useJitenStore();
  const authStore = useAuthStore();
  const toast = useToast();
  const plus = useJitenPlus();
  const { catalogue, voiceById, load: loadCatalogue } = useTtsVoices();
  const { $api } = useNuxtApp();

  const resolvedText = computed(() => (typeof text === 'string' ? text : (text?.value ?? '')));

  const storedSet = (kind: TtsKind) => (kind === 'word' ? store.ttsWordVoices : store.ttsSentenceVoices);
  const voiceSet = (kind: TtsKind) => tickedTtsVoices(storedSet(kind), store.ttsVoice, catalogue.value, kind);
  const requiresPlus = (id: string) => !!voiceById.value.get(id)?.requiresPlus;
  const voiceAccess = () => ({ catalogue: catalogue.value, isPlus: plus.isPlus.value });
  /** A set nobody chose is filled from the catalogue's free voices, so it needs the catalogue as much as a set naming one of them. */
  const needsCatalogue = (kind: TtsKind) => {
    const stored = storedSet(kind);
    if (stored === null) return store.ttsVoice !== SYSTEM_TTS_VOICE;
    return stored.some((id) => !isStandardTtsVoice(id) && id !== SYSTEM_TTS_VOICE);
  };
  const isServerMode = (kind: TtsKind) => !isSystemTts(voiceSet(kind));

  if (import.meta.client && (needsCatalogue('word') || needsCatalogue('sentence'))) void loadCatalogue();

  /** Read per playback so a slider move applies to the very next clip. */
  function currentVolume() {
    return resolveTtsVolume(store.ttsVolume);
  }

  const isSupported = computed(() => isServerMode(type) || browserSupported.value);
  const isActive = computed(() => resolvedText.value !== '' && activeText.value === resolvedText.value);
  const isSpeaking = computed(() => isActive.value && activeState.value === 'playing');
  const isLoading = computed(() => isActive.value && activeState.value === 'loading');
  const isAnyPlaying = computed(() => activeState.value === 'playing' || activeState.value === 'loading');

  /** Resolved per playback, so a set of several voices picks a different one on every click. */
  async function chooseVoice(kind: TtsKind, clipKey?: string): Promise<string> {
    if (needsCatalogue(kind)) {
      await loadCatalogue();
      const needsTier = voiceSet(kind).some(requiresPlus);
      if (needsTier && authStore.isAuthenticated && !plus.fetched.value) await plus.refresh();
    }
    const pickNow = () => pickTtsVoice(voiceSet(kind), kind, voiceAccess());
    if (!pinVoices || !clipKey) return pickNow();
    return voicePins.pick(clipKey, pickNow, (voice) => isPlayable(voice, kind));
  }

  function isPlayable(voice: string, kind: TtsKind) {
    return playableTtsVoices(voiceSet(kind), kind, voiceAccess()).includes(voice);
  }

  async function voiceForClip(clip: TtsClip): Promise<string | null> {
    const kind = ttsClipKind(clip);
    return isServerMode(kind) ? chooseVoice(kind, ttsClipKey(clip)) : null;
  }

  async function fetchClip(path: string, voice: string, signal: AbortSignal) {
    let fallback = false;
    const address = `${path}?voice=${encodeURIComponent(voice)}`;
    const blob = await $api<Blob>(address, {
      responseType: 'blob',
      signal,
      retry: 0,
      cache: retakenClips.has(address) ? 'reload' : undefined,
      onResponse({ response }) {
        fallback = response.headers.get(TTS_FALLBACK_HEADER) === '1';
      },
    });
    retakenClips.delete(address);
    return { blob, fallback, voice };
  }

  const isGeneratedVoice = (voice: string) => voice !== SYSTEM_TTS_VOICE && !isStandardTtsVoice(voice);

  /** The voice a report of this clip would name; undefined until the clip has played in a generated voice. */
  function reportableVoice(clip: TtsClip): string | undefined {
    return authStore.isAuthenticated ? playedVoices.get(ttsClipKey(clip)) : undefined;
  }

  const isReporting = (clip: TtsClip) => reportingClip.value === ttsClipKey(clip);

  /** The server regenerates the clip for everyone and answers with the new audio, or with 202 when no worker can take it yet. */
  async function reportClip(clip: TtsClip) {
    const key = ttsClipKey(clip);
    const voice = playedVoices.get(key);
    if (!voice || reportingClip.value) return;

    reset();
    reportingClip.value = key;
    let status = 0;
    try {
      const blob = await $api<Blob>('tts/report', {
        method: 'POST',
        body: { ...clip, voice },
        responseType: 'blob',
        retry: 0,
        onResponse({ response }) {
          status = response.status;
        },
      });
      retakenClips.add(`${ttsClipPath(clip)}?voice=${encodeURIComponent(voice)}`);
      if (status !== 200) {
        toast.add({ severity: 'info', summary: 'Report sent', detail: 'The audio will be regenerated shortly.', life: 5000 });
        return;
      }

      const playNow = !isTtsMuted(store.ttsVolume) && activeText.value === null;
      toast.add({
        severity: 'success',
        summary: 'Audio regenerated',
        detail: playNow ? 'Playing the new audio.' : 'Play the clip again to hear it.',
        life: 4000,
      });
      if (!playNow) return;
      const abort = new AbortController();
      activeAbort = abort;
      activeText.value = `report:${key}`;
      await playBlob(blob, abort.signal).catch(() => {});
      if (!abort.signal.aborted) reset();
    } catch (error) {
      reset();
      if (apiStatusCode(error) === 429) toast.add({ severity: 'warn', summary: 'Report limit reached', detail: 'Try again later.', life: 6000 });
      else toast.add({ severity: 'error', summary: 'Audio not reported', detail: apiErrorMessage(error, 'Try again in a moment.'), life: 6000 });
    } finally {
      reportingClip.value = null;
    }
  }

  /** A 403 on a Plus voice means the tier lapsed since it was last read; the clip replays once in a voice still allowed. */
  async function fetchForPlayback(path: string, kind: TtsKind, voiceOverride: string | undefined, clipKey: string | undefined, signal: AbortSignal) {
    const voice = voiceOverride ?? (await chooseVoice(kind, clipKey));
    try {
      return await fetchClip(path, voice, signal);
    } catch (error) {
      if (voiceOverride || signal.aborted || apiStatusCode(error) !== 403 || !requiresPlus(voice)) throw error;
      await plus.refresh();
      if (clipKey) voicePins.forget(clipKey);
      const retry = await chooseVoice(kind, clipKey);
      if (retry === voice || signal.aborted) throw error;
      return await fetchClip(path, retry, signal);
    }
  }

  function speakWord(wordId: number, readingIndex: number, fallbackText?: string) {
    const clip: TtsClip = { kind: 'word', wordId, readingIndex };
    if (isServerMode('word')) playServer(fallbackText ?? `${wordId}`, ttsClipPath(clip), 'word', undefined, ttsClipKey(clip));
    else speakBrowser(fallbackText ?? '');
  }

  function speakSentence(sentenceId: number, fallbackText?: string) {
    const clip: TtsClip = { kind: 'sentence', sentenceId };
    if (isServerMode('sentence')) playServer(fallbackText ?? `s${sentenceId}`, ttsClipPath(clip), 'sentence', undefined, ttsClipKey(clip));
    else speakBrowser(fallbackText ?? '');
  }

  function speakCustomSentence(userExampleSentenceId: number, fallbackText?: string) {
    const clip: TtsClip = { kind: 'customSentence', id: userExampleSentenceId };
    if (isServerMode('sentence')) playServer(fallbackText ?? `c${userExampleSentenceId}`, ttsClipPath(clip), 'sentence', undefined, ttsClipKey(clip));
    else speakBrowser(fallbackText ?? '');
  }

  function previewVoice(voiceId: string, kind: TtsKind) {
    const key = previewKey(voiceId, kind);
    if (voiceId !== SYSTEM_TTS_VOICE) playServer(key, ttsSampleClips(kind), kind, voiceId);
    else if (browserSupported.value) speakBrowser(TTS_SYSTEM_SAMPLE_TEXT[kind], key);
    else toast.add({ ...TTS_SYSTEM_VOICE_MISSING_TOAST });
  }

  function previewState(voiceId: string, kind: TtsKind): 'loading' | 'playing' | null {
    return activeText.value === previewKey(voiceId, kind) ? activeState.value : null;
  }

  function togglePreview(voiceId: string, kind: TtsKind) {
    if (previewState(voiceId, kind)) reset();
    else previewVoice(voiceId, kind);
  }

  function previewIcon(voiceId: string, kind: TtsKind) {
    const state = previewState(voiceId, kind);
    if (state === 'loading') return 'pi pi-spin pi-spinner';
    return state === 'playing' ? 'pi pi-stop-circle' : 'pi pi-volume-up';
  }

  function speak(inputText?: string) {
    const t = inputText ?? resolvedText.value;
    if (!t) return;
    speakBrowser(t);
  }

  function speakBrowser(t: string, key = t) {
    if (!browserSupported.value || !t) return;
    if (isTtsMuted(store.ttsVolume)) return;
    reset();
    activeText.value = key;
    activeState.value = 'playing';
    const utterance = new SpeechSynthesisUtterance(t);
    utterance.lang = 'ja-JP';
    utterance.volume = currentVolume();
    if (japaneseVoice) utterance.voice = japaneseVoice;
    const finish = () => {
      if (activeUtterance === utterance) reset();
    };
    utterance.onend = finish;
    utterance.onerror = finish;
    activeUtterance = utterance;
    speechSynthesis.speak(utterance);
  }

  /** Settles through the abort signal when stopped midway, since reset() detaches the element's handlers. */
  function playBlob(blob: Blob, signal: AbortSignal): Promise<void> {
    return new Promise((resolve, reject) => {
      const audio = audioElement();
      if (activeBlobUrl) URL.revokeObjectURL(activeBlobUrl);
      const blobUrl = URL.createObjectURL(blob);
      if (loadingTimer) {
        clearTimeout(loadingTimer);
        loadingTimer = null;
      }
      activeAudio = audio;
      activeBlobUrl = blobUrl;
      signal.addEventListener('abort', () => resolve(), { once: true });
      audio.onended = () => resolve();
      audio.onerror = () => reject(new Error('Clip playback failed'));
      setAudioSession('auto');
      audio.src = blobUrl;
      audio.volume = currentVolume();
      activeState.value = 'playing';
      audio.play().then(stopUnlocking, reject);
    });
  }

  /** Muted playback is skipped on purpose, never sent and silenced. */
  async function playServer(textKey: string, clip: string | string[], kind: TtsKind, voiceOverride?: string, clipKey?: string) {
    if (isTtsMuted(store.ttsVolume)) return;
    reset();
    const abort = new AbortController();
    activeAbort = abort;
    activeText.value = textKey;
    loadingTimer = setTimeout(() => {
      activeState.value = 'loading';
    }, 200);

    const clips = Array.isArray(clip) ? clip : [clip];
    const fetches: ReturnType<typeof fetchForPlayback>[] = [];
    const startFetch = (index: number) => {
      if (index >= clips.length || fetches[index]) return;
      fetches[index] = fetchForPlayback(clips[index]!, kind, voiceOverride, clipKey, abort.signal);
      fetches[index].catch(() => {});
    };

    try {
      for (let index = 0; index < clips.length; index++) {
        startFetch(index);
        startFetch(index + 1);
        const fetched = await fetches[index]!;
        if (abort.signal.aborted) return;
        if (fetched.fallback && isFirstFallback()) toast.add({ ...TTS_FALLBACK_TOAST });
        if (clipKey && !voiceOverride) {
          if (!fetched.fallback && isGeneratedVoice(fetched.voice)) playedVoices.set(clipKey, fetched.voice);
          else playedVoices.delete(clipKey);
        }

        if (index > 0) await new Promise((resolve) => setTimeout(resolve, CLIP_GAP_MS));
        if (abort.signal.aborted) return;
        await playBlob(fetched.blob, abort.signal);
        if (abort.signal.aborted) return;
      }
      reset();
    } catch {
      if (abort.signal.aborted) return;
      reset();
      if (voiceOverride) toast.add({ ...TTS_SAMPLE_UNAVAILABLE_TOAST });
    }
  }

  return {
    speak,
    speakWord,
    speakSentence,
    speakCustomSentence,
    previewState,
    togglePreview,
    previewIcon,
    voiceForClip,
    reportableVoice,
    reportClip,
    isReporting,
    stop: reset,
    isSpeaking,
    isAnyPlaying,
    isSupported,
    isLoading,
  };
}

function previewKey(voiceId: string, kind: TtsKind) {
  return `preview:${kind}:${voiceId}`;
}
