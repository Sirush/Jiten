import {
  SYSTEM_TTS_VOICE,
  isSystemTts,
  ownTtsVoices,
  playableTtsVoices,
  tickedTtsVoices,
  toggleTtsVoiceOfKind,
  ttsVoiceSupports,
  ttsVoicesByGender,
  type TtsKind,
  type TtsVoice,
} from '~/utils/ttsVoices';

export function useTtsVoiceChoice(kind: TtsKind) {
  const store = useJitenStore();
  const plus = useJitenPlus();
  const { catalogue, voiceById, load: loadCatalogue } = useTtsVoices();
  const storeKey = kind === 'word' ? 'ttsWordVoices' : 'ttsSentenceVoices';

  const chosen = computed(() => tickedTtsVoices(store[storeKey], store.ttsVoice, catalogue.value, kind));
  const playable = computed(() => playableTtsVoices(chosen.value, kind, { catalogue: catalogue.value, isPlus: plus.isPlus.value }));
  /** Free voices standing in for locked picks show as ticked, and the first change stores them beside those picks. */
  const ticked = computed(() => [...new Set([...chosen.value, ...playable.value])]);
  const systemOn = computed(() => isSystemTts(ticked.value));
  const female = computed(() => ttsVoicesByGender(catalogue.value, 'female'));
  const male = computed(() => ttsVoicesByGender(catalogue.value, 'male'));
  const own = computed(() => ownTtsVoices(catalogue.value));
  const lockedIds = computed(() => new Set((catalogue.value ?? []).filter((v) => v.requiresPlus && !plus.isPlus.value).map((v) => v.id)));

  const isTicked = (id: string) => ticked.value.includes(id);
  const isLocked = (voice: TtsVoice) => lockedIds.value.has(voice.id);
  const canSay = (voice: TtsVoice) => ttsVoiceSupports(voice, kind);
  /** The last voice this user can play cannot be unticked, so its control is shown disabled. */
  const isOnlyVoice = (id: string) => playable.value.length === 1 && playable.value[0] === id;
  const load = () => loadCatalogue({ own: true });

  function toggle(id: string) {
    const target = id === SYSTEM_TTS_VOICE ? SYSTEM_TTS_VOICE : voiceById.value.get(id);
    if (target) store[storeKey] = toggleTtsVoiceOfKind(ticked.value, target, kind, lockedIds.value);
  }

  return { load, ticked, playable, systemOn, female, male, own, voiceById, isTicked, isLocked, canSay, isOnlyVoice, toggle };
}

export function useTtsVoiceChoices() {
  return [
    { id: 'word', label: 'words', choice: reactive(useTtsVoiceChoice('word')) },
    { id: 'sentence', label: 'sentences', choice: reactive(useTtsVoiceChoice('sentence')) },
  ] as const;
}

export type TtsVoiceKindChoices = ReturnType<typeof useTtsVoiceChoices>;
