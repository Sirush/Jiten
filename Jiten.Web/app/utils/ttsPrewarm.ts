import type { StudyExampleSentenceDto, StudySettingsDto } from '~/types';
import { buildCardAudioPlan, resolveSentenceAudioSource, type CardAudioSlot } from '~/utils/cardAudioPlan';
import { SYSTEM_TTS_VOICE, isStandardTtsVoice, type TtsKind } from '~/utils/ttsVoices';

export type TtsClip =
  { kind: 'word'; wordId: number; readingIndex: number } | { kind: 'sentence'; sentenceId: number } | { kind: 'customSentence'; id: number };

export type TtsPrewarmItem = TtsClip & { voice: string };

export const TTS_PREWARM_AHEAD = 3;
/** Cards close enough that a manual replay is likely, so clips that only play on a click are warmed too. */
export const TTS_PREWARM_MANUAL_AHEAD = 2;
export const TTS_PREWARM_MAX_ITEMS = 12;

export function ttsClipKey(clip: TtsClip): string {
  if (clip.kind === 'word') return `word:${clip.wordId}:${clip.readingIndex}`;
  if (clip.kind === 'sentence') return `sentence:${clip.sentenceId}`;
  return `customSentence:${clip.id}`;
}

export function ttsClipKind(clip: TtsClip): TtsKind {
  return clip.kind === 'word' ? 'word' : 'sentence';
}

export interface StudyCardClipInput {
  settings: StudySettingsDto;
  wordId: number;
  readingIndex: number;
  isNewCard: boolean;
  /** Undefined while the card's example has not loaded; its sentence clip is then left for a later step. */
  example: StudyExampleSentenceDto | null | undefined;
  hasClip: boolean;
  frontHasSentence: boolean;
  ttsMuted: boolean;
  includeManual: boolean;
}

/** The text-to-speech clips a study card would play, by the same rules SrsStudyCard plays them. */
export function studyCardTtsClips(input: StudyCardClipInput): TtsClip[] {
  if (input.ttsMuted) return [];
  const hasSentence = !!input.example?.sentenceId;
  const slots = new Set<CardAudioSlot>();
  const forcedModes = input.includeManual ? [false, true] : [false];

  for (const forced of forcedModes) {
    for (const onFront of [true, false]) {
      const plan = buildCardAudioPlan(input.settings, {
        onFront,
        forced,
        hasClip: input.hasClip,
        hasSentence,
        isNewCard: input.isNewCard,
        frontHasSentence: input.frontHasSentence,
        sentenceBlurred: false,
        ttsMuted: false,
      });
      plan.slots.forEach((slot) => slots.add(slot));
    }
  }
  for (const onFront of [true, false]) {
    if (resolveSentenceAudioSource(input.settings, { onFront, hasClip: input.hasClip, hasSentence, ttsMuted: false }) === 'tts') slots.add('sentence');
  }

  const clips: TtsClip[] = [];
  if (slots.has('headword')) clips.push({ kind: 'word', wordId: input.wordId, readingIndex: input.readingIndex });
  if (slots.has('sentence') && input.example?.sentenceId) {
    clips.push(input.example.isCustom ? { kind: 'customSentence', id: -input.example.sentenceId } : { kind: 'sentence', sentenceId: input.example.sentenceId });
  }
  return clips;
}

/** Keeps the random voice pick of each clip, so a prewarmed clip is the one that plays; oldest picks go first past the limit. */
export function createTtsVoicePins(limit = 500) {
  const picks = new Map<string, string>();

  function pick(key: string, choose: () => string, isValid: (voice: string) => boolean): string {
    const existing = picks.get(key);
    if (existing !== undefined && isValid(existing)) return existing;
    const voice = choose();
    picks.delete(key);
    picks.set(key, voice);
    if (picks.size > limit) picks.delete(picks.keys().next().value!);
    return voice;
  }

  return {
    pick,
    forget: (key: string) => picks.delete(key),
    clear: () => picks.clear(),
    get size() {
      return picks.size;
    },
  };
}

/** Legacy voices are already fast and the server skips them, so they are never sent. */
export function isPrewarmableVoice(voice: string | null): voice is string {
  return !!voice && voice !== SYSTEM_TTS_VOICE && !isStandardTtsVoice(voice);
}

/** Every clip is marked considered whatever its outcome, so nothing is ever sent twice; a null voice means the browser voice. */
export async function collectPrewarmItems(
  clips: TtsClip[],
  considered: Set<string>,
  voiceFor: (clip: TtsClip) => Promise<string | null>
): Promise<TtsPrewarmItem[]> {
  const items: TtsPrewarmItem[] = [];
  for (const clip of clips) {
    const key = ttsClipKey(clip);
    if (considered.has(key)) continue;
    considered.add(key);
    const voice = await voiceFor(clip);
    if (isPrewarmableVoice(voice)) items.push({ ...clip, voice });
  }
  return items;
}

export function chunkPrewarmItems(items: TtsPrewarmItem[], size = TTS_PREWARM_MAX_ITEMS): TtsPrewarmItem[][] {
  const chunks: TtsPrewarmItem[][] = [];
  for (let i = 0; i < items.length; i += size) chunks.push(items.slice(i, i + size));
  return chunks;
}
