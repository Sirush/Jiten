export type TtsKind = 'word' | 'sentence';
export type TtsVoiceGender = 'female' | 'male';
export type TtsVoiceGroup = 'free' | 'plus' | 'standard';

export interface TtsVoice {
  id: string;
  label: string;
  /** Null for an account's own voice, which is listed apart from the gendered columns. */
  gender: TtsVoiceGender | null;
  supportsWords: boolean;
  supportsSentences: boolean;
  requiresPlus: boolean;
  own?: boolean;
}

export const SYSTEM_TTS_VOICE = 'system';
export const MAX_TTS_VOICES = 30;
export const DEFAULT_LEGACY_TTS_VOICE = 'female';
export const DEFAULT_TTS_VOICES: readonly string[] = [DEFAULT_LEGACY_TTS_VOICE];

/** Voices the API has always served; they stay pickable when the catalogue cannot load. */
export const STANDARD_TTS_VOICES: readonly TtsVoice[] = [
  { id: 'female', label: 'Female 1', gender: 'female', supportsWords: true, supportsSentences: true, requiresPlus: false },
  { id: 'female2', label: 'Female 2', gender: 'female', supportsWords: true, supportsSentences: true, requiresPlus: false },
  { id: 'asmr', label: 'ASMR', gender: 'female', supportsWords: true, supportsSentences: true, requiresPlus: false },
  { id: 'male', label: 'Male 1', gender: 'male', supportsWords: true, supportsSentences: true, requiresPlus: false },
  { id: 'male2', label: 'Male 2', gender: 'male', supportsWords: true, supportsSentences: true, requiresPlus: false },
];

const STANDARD_IDS = new Set(STANDARD_TTS_VOICES.map((v) => v.id));
const LEGACY_MALE_IDS = new Set(STANDARD_TTS_VOICES.filter((v) => v.gender === 'male').map((v) => v.id));
const LEGACY_TTS_VALUES = [...STANDARD_IDS, SYSTEM_TTS_VOICE, 'random'] as const;
const VOICE_ID = /^[a-z0-9_-]{1,32}$/;

/** Mirrors AudioSettingsSanitizer.IsVoiceSet on the API. */
export function isTtsVoiceList(value: unknown): value is string[] {
  if (!Array.isArray(value) || value.length === 0 || value.length > MAX_TTS_VOICES) return false;
  if (!value.every((id) => typeof id === 'string' && VOICE_ID.test(id))) return false;
  if (new Set(value).size !== value.length) return false;
  return !value.includes(SYSTEM_TTS_VOICE) || value.length === 1;
}

export function isLegacyTtsVoice(value: unknown): value is string {
  return typeof value === 'string' && (LEGACY_TTS_VALUES as readonly string[]).includes(value);
}

export function ttsVoicesFromLegacy(value: unknown): string[] | null {
  if (value === 'random') return STANDARD_TTS_VOICES.map((v) => v.id);
  if (value === SYSTEM_TTS_VOICE) return [SYSTEM_TTS_VOICE];
  if (typeof value === 'string' && STANDARD_IDS.has(value)) return [value];
  return null;
}

export function ttsVoiceSupports(voice: TtsVoice, kind: TtsKind): boolean {
  return kind === 'word' ? voice.supportsWords : voice.supportsSentences;
}

export function convertLegacyTtsVoice(legacy: unknown, catalogue: readonly TtsVoice[] | null, kind: TtsKind): string[] | null {
  const value = isLegacyTtsVoice(legacy) ? legacy : DEFAULT_LEGACY_TTS_VOICE;
  if (value === SYSTEM_TTS_VOICE) return [SYSTEM_TTS_VOICE];
  if (!catalogue) return null;
  const free = catalogue.filter((v) => !v.requiresPlus && ttsVoiceSupports(v, kind));
  const gender: TtsVoiceGender = LEGACY_MALE_IDS.has(value) ? 'male' : 'female';
  const matches = value === 'random' ? free : free.filter((v) => v.gender === gender);
  return matches.length > 0 ? matches.slice(0, MAX_TTS_VOICES).map((v) => v.id) : null;
}

/** A stored set is authoritative; without one the old setting applies, converted once the catalogue allows it. */
export function resolveTtsVoices(stored: unknown, legacy: unknown, catalogue: readonly TtsVoice[] | null, kind: TtsKind): string[] {
  if (isTtsVoiceList(stored)) return [...stored];
  return convertLegacyTtsVoice(legacy, catalogue, kind) ?? ttsVoicesFromLegacy(legacy) ?? [...DEFAULT_TTS_VOICES];
}

export function tickedTtsVoices(stored: unknown, legacy: unknown, catalogue: readonly TtsVoice[] | null, kind: TtsKind): string[] {
  return effectiveTtsVoices(resolveTtsVoices(stored, legacy, catalogue, kind), catalogue);
}

export function parseTtsCatalogue(raw: unknown): TtsVoice[] {
  if (!Array.isArray(raw)) return [];
  const seen = new Set<string>();
  const voices: TtsVoice[] = [];
  for (const item of raw) {
    if (typeof item !== 'object' || item === null) continue;
    const v = item as Record<string, unknown>;
    if (typeof v.id !== 'string' || !VOICE_ID.test(v.id) || v.id === SYSTEM_TTS_VOICE || STANDARD_IDS.has(v.id) || seen.has(v.id)) continue;
    if (v.gender !== 'female' && v.gender !== 'male') continue;
    seen.add(v.id);
    voices.push({
      id: v.id,
      label: typeof v.label === 'string' && v.label.trim() ? v.label.trim() : v.id,
      gender: v.gender,
      supportsWords: v.supportsWords !== false,
      supportsSentences: v.supportsSentences !== false,
      requiresPlus: v.requiresPlus === true,
    });
  }
  return voices;
}

/** Mirrors UserVoiceIds on the API. */
export function isOwnTtsVoiceId(id: string): boolean {
  return /^u[1-9][0-9]{0,8}$/.test(id);
}

export function ownTtsVoice(id: string, name: string): TtsVoice {
  return { id, label: name, gender: null, supportsWords: true, supportsSentences: true, requiresPlus: true, own: true };
}

export function ownTtsVoices(catalogue: readonly TtsVoice[] | null): TtsVoice[] {
  return (catalogue ?? []).filter((v) => v.own);
}

export function isStandardTtsVoice(id: string): boolean {
  return STANDARD_IDS.has(id);
}

export function isSystemTts(ticked: readonly string[]): boolean {
  return ticked.length === 1 && ticked[0] === SYSTEM_TTS_VOICE;
}

export function ttsVoiceGroup(voice: TtsVoice): TtsVoiceGroup {
  if (STANDARD_IDS.has(voice.id)) return 'standard';
  return voice.requiresPlus ? 'plus' : 'free';
}

export function ttsVoiceById(catalogue: readonly TtsVoice[] | null): Map<string, TtsVoice> {
  return new Map([...STANDARD_TTS_VOICES, ...(catalogue ?? [])].map((v) => [v.id, v]));
}

export function ttsVoicesByGender(catalogue: readonly TtsVoice[] | null, gender: TtsVoiceGender): TtsVoice[] {
  const own = (catalogue ?? []).filter((v) => v.gender === gender);
  return [...own.filter((v) => !v.requiresPlus), ...own.filter((v) => v.requiresPlus), ...STANDARD_TTS_VOICES.filter((v) => v.gender === gender)];
}

/** Ids missing from a loaded catalogue are dropped; a null catalogue (loading or failed) keeps them all. */
export function effectiveTtsVoices(ticked: unknown, catalogue: readonly TtsVoice[] | null): string[] {
  if (!isTtsVoiceList(ticked)) return [...DEFAULT_TTS_VOICES];
  if (isSystemTts(ticked) || catalogue === null) return [...ticked];
  const known = new Set([...STANDARD_IDS, ...catalogue.map((v) => v.id)]);
  const kept = ticked.filter((id) => known.has(id));
  return kept.length > 0 ? kept : [...DEFAULT_TTS_VOICES];
}

/** Browser speech never mixes with other voices, and a change that leaves no playable voice is refused. */
export function toggleTtsVoice(ticked: readonly string[], id: string, locked: ReadonlySet<string> = new Set()): string[] {
  let next: string[];
  if (id === SYSTEM_TTS_VOICE) next = [SYSTEM_TTS_VOICE];
  else if (isSystemTts(ticked)) next = [id];
  else if (!ticked.includes(id)) next = ticked.length >= MAX_TTS_VOICES ? [...ticked] : [...ticked, id];
  else next = ticked.filter((v) => v !== id);
  return next.some((v) => !locked.has(v)) ? next : [...ticked];
}

export function toggleTtsVoiceOfKind(
  ticked: readonly string[],
  target: TtsVoice | typeof SYSTEM_TTS_VOICE,
  kind: TtsKind,
  locked?: ReadonlySet<string>
): string[] {
  if (target !== SYSTEM_TTS_VOICE && !ttsVoiceSupports(target, kind)) return [...ticked];
  return toggleTtsVoice(ticked, target === SYSTEM_TTS_VOICE ? target : target.id, locked);
}

export interface TtsVoiceAccess {
  catalogue: readonly TtsVoice[] | null;
  isPlus: boolean;
}

export interface PickTtsVoiceOptions extends TtsVoiceAccess {
  random?: () => number;
}

/** When every ticked voice needs Jiten+, free voices of the same genders stand in. */
export function playableTtsVoices(ticked: readonly string[], kind: TtsKind, access: TtsVoiceAccess): string[] {
  const ids = effectiveTtsVoices(ticked, access.catalogue);
  const byId = ttsVoiceById(access.catalogue);
  const allowed = ids.filter((id) => !byId.get(id)?.requiresPlus || access.isPlus);
  if (allowed.length > 0) return allowed;

  const genders = new Set<TtsVoiceGender | null>(ids.map((id) => byId.get(id)?.gender ?? null));
  genders.delete(null);
  if (genders.size === 0) genders.add('female');
  return (access.catalogue ?? []).filter((v) => !v.requiresPlus && ttsVoiceSupports(v, kind) && genders.has(v.gender)).map((v) => v.id);
}

/** When no playable voice can say this kind, the first ticked voice's gender picks a legacy voice. */
export function pickTtsVoice(ticked: readonly string[], kind: TtsKind, options: PickTtsVoiceOptions): string {
  const random = options.random ?? Math.random;
  const byId = ttsVoiceById(options.catalogue);

  const capable = playableTtsVoices(ticked, kind, options).filter((id) => {
    const voice = byId.get(id);
    return voice ? ttsVoiceSupports(voice, kind) : options.catalogue === null;
  });
  if (capable.length > 0) return capable[Math.min(capable.length - 1, Math.floor(random() * capable.length))]!;

  const first = byId.get(effectiveTtsVoices(ticked, options.catalogue)[0]!);
  return first?.gender === 'male' ? 'male' : DEFAULT_LEGACY_TTS_VOICE;
}

/** True on the first call only; a fallback is announced once per page load, not on every clip. */
export function createFirstTimeGate(): () => boolean {
  let passed = false;
  return () => {
    if (passed) return false;
    passed = true;
    return true;
  };
}

/** Mirrors the lengths of TtsSamples.Words and TtsSamples.Sentences on the API. */
const SAMPLE_CLIP_COUNT: Record<TtsKind, number> = { word: 5, sentence: 1 };

export function ttsSampleClips(kind: TtsKind): string[] {
  return Array.from({ length: SAMPLE_CLIP_COUNT[kind] }, (_, index) => `tts/sample/${kind}/${index}`);
}

/** The words and the sentence of TtsSamples on the API, which the system voice speaks in the browser. */
export const TTS_SYSTEM_SAMPLE_TEXT: Record<TtsKind, string> = {
  word: '猫。桜。友達。ありがとう。携帯電話。',
  sentence: '事典へようこそ！今日は新しい言葉を五つ覚えました。やった、全部正解だ！でも、明日には忘れているかもしれない…',
};

export const TTS_SYSTEM_VOICE_MISSING_TOAST = {
  severity: 'warn',
  summary: 'No system voice',
  detail: 'System voice is not available in this browser. Try a different browser or pick another voice.',
  life: 5000,
} as const;

export const TTS_FALLBACK_HEADER = 'X-Tts-Fallback';

export const TTS_FALLBACK_TOAST = {
  severity: 'info',
  summary: 'Voice busy',
  detail: 'This voice is currently busy. Playing a legacy voice instead.',
  life: 5000,
} as const;

export const TTS_SAMPLE_UNAVAILABLE_TOAST = {
  severity: 'warn',
  summary: 'Sample unavailable',
  detail: 'This voice is unavailable for the moment. Please try again later.',
  life: 5000,
} as const;
