import { useAuthStore } from '~/stores/authStore';
import { useJitenStore } from '~/stores/jitenStore';
import { isOwnTtsVoiceId, ownTtsVoice, parseTtsCatalogue, ttsVoiceById, type TtsVoice } from '~/utils/ttsVoices';

const LOAD_TIMEOUT_MS = 4000;
const RETRY_AFTER_FAILURE_MS = 60_000;

export interface OwnVoice {
  id: string;
  name: string;
  status: 'draft' | 'active';
  durationSeconds: number;
}

interface OwnVoiceList {
  voices: OwnVoice[];
  maxVoices: number;
}

let inflight: Promise<void> | null = null;

/** Fetched once per page load and shared; null while loading or after a failure. */
export function useTtsVoices() {
  const shared = useState<TtsVoice[] | null>('tts-voice-catalogue', () => null);
  const failedAt = useState<number | null>('tts-voice-catalogue-failed-at', () => null);
  const ownVoices = useState<OwnVoice[] | null>('tts-own-voices', () => null);
  const ownAsked = useState<boolean>('tts-own-voices-asked', () => false);
  const maxOwnVoices = useState<number>('tts-own-voices-max', () => 10);
  const auth = useAuthStore();
  const jiten = useJitenStore();
  const { $api } = useNuxtApp();

  const ownTicked = computed(() => [jiten.ttsWordVoices, jiten.ttsSentenceVoices].some((set) => !!set?.some(isOwnTtsVoiceId)));
  const ownWanted = () => auth.isAuthenticated && (ownTicked.value || ownAsked.value);

  /** Null while a ticked own voice is still loading: a set holding one must not look like it holds an unknown id. */
  const catalogue = computed<TtsVoice[] | null>(() => {
    if (shared.value === null) return null;
    if (!auth.isAuthenticated) return shared.value;
    if (ownVoices.value === null) return ownTicked.value ? null : shared.value;
    return [...shared.value, ...ownVoices.value.filter((v) => v.status === 'active').map((v) => ownTtsVoice(v.id, v.name))];
  });

  const voiceById = computed(() => ttsVoiceById(catalogue.value));

  async function fetchOwn() {
    if (!auth.isAuthenticated) return;
    const list = await $api<OwnVoiceList>('user/voices', { retry: 0, timeout: LOAD_TIMEOUT_MS });
    ownVoices.value = list.voices;
    maxOwnVoices.value = list.maxVoices;
  }

  /** Own voices are fetched only when a set ticks one or `own` asks for them, as the voice settings do. */
  function load(options: { own?: boolean } = {}): Promise<void> {
    if (options.own) ownAsked.value = true;
    const needsOwn = ownWanted() && ownVoices.value === null;
    if (shared.value !== null && !needsOwn) return Promise.resolve();
    if (failedAt.value !== null && Date.now() - failedAt.value < RETRY_AFTER_FAILURE_MS) return Promise.resolve();
    if (import.meta.client && inflight) return inflight.then(() => load(options));

    const fetchShared =
      shared.value !== null
        ? Promise.resolve()
        : $api<unknown>('tts/voices', { retry: 0, timeout: LOAD_TIMEOUT_MS }).then((raw) => {
            shared.value = parseTtsCatalogue(raw);
          });
    const request = Promise.all([fetchShared, needsOwn ? fetchOwn() : Promise.resolve()])
      .then(() => {
        failedAt.value = null;
      })
      .catch(() => {
        failedAt.value = Date.now();
      })
      .finally(() => {
        if (inflight === request) inflight = null;
      });
    if (import.meta.client) inflight = request;
    return request;
  }

  async function reloadOwn() {
    if (!ownWanted()) {
      ownVoices.value = null;
      return;
    }
    try {
      await fetchOwn();
    } catch {
      failedAt.value = Date.now();
    }
  }

  return { catalogue, voiceById, ownVoices, maxOwnVoices, load, reloadOwn };
}
