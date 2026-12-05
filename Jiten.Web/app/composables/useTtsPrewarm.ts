import { useSrsStore } from '~/stores/srsStore';
import { resolveCardLayout } from '~/utils/cardLayout';
import { isWordStudyCard } from '~/utils/studyCard';
import { isTtsMuted } from '~/utils/ttsVolume';
import { clearTtsVoicePins, setTtsVoicePinning } from '~/composables/useTts';
import {
  TTS_PREWARM_AHEAD,
  TTS_PREWARM_MANUAL_AHEAD,
  chunkPrewarmItems,
  collectPrewarmItems,
  studyCardTtsClips,
  ttsClipKey,
  type TtsClip,
} from '~/utils/ttsPrewarm';

export function useTtsPrewarm() {
  if (!import.meta.client) return;

  const srsStore = useSrsStore();
  const jiten = useJitenStore();
  const cardMedia = useCardMedia();
  const plus = useJitenPlus();
  const { catalogue } = useTtsVoices();
  const { voiceForClip } = useTts();
  const { $api } = useNuxtApp();

  const considered = new Set<string>();
  let scheduled = false;
  let running = false;
  let rerun = false;

  const frontHasSentence = computed(() => resolveCardLayout(srsStore.studySettings).front.some((b) => b.type === 'exampleSentence'));

  /** Cards whose media is not known yet wait, since a card's own audio clip may replace its text-to-speech. */
  const windowClips = computed<TtsClip[]>(() => {
    const clips: TtsClip[] = [];
    const muted = isTtsMuted(jiten.ttsVolume);
    for (let offset = 0; offset < TTS_PREWARM_AHEAD; offset++) {
      const card = srsStore.currentBatch[srsStore.currentCardIndex + offset];
      if (!isWordStudyCard(card)) continue;
      const media = cardMedia.get(card.wordId, card.readingIndex);
      if (!media) continue;
      clips.push(
        ...studyCardTtsClips({
          settings: srsStore.studySettings,
          wordId: card.wordId,
          readingIndex: card.readingIndex,
          isNewCard: card.isNewCard,
          example: srsStore.getCardExample(card.wordId, card.readingIndex),
          hasClip: !!media.audio?.url,
          frontHasSentence: frontHasSentence.value,
          ttsMuted: muted,
          includeManual: offset < TTS_PREWARM_MANUAL_AHEAD,
        })
      );
    }
    return clips;
  });

  async function step() {
    if (running) {
      rerun = true;
      return;
    }
    running = true;
    try {
      const items = await collectPrewarmItems(windowClips.value, considered, voiceForClip);
      for (const chunk of chunkPrewarmItems(items)) {
        $api('tts/prewarm', { method: 'POST', body: { items: chunk }, retry: 0 }).catch(() => {});
      }
    } finally {
      running = false;
      if (rerun) {
        rerun = false;
        schedule();
      }
    }
  }

  function schedule() {
    if (scheduled) return;
    scheduled = true;
    const run = () => {
      scheduled = false;
      void step();
    };
    if (typeof window.requestIdleCallback === 'function') window.requestIdleCallback(run, { timeout: 1000 });
    else setTimeout(run, 200);
  }

  setTtsVoicePinning(true);

  watch(() => windowClips.value.map(ttsClipKey).join('|'), schedule, { immediate: true, flush: 'post' });

  watch(
    () => JSON.stringify([jiten.ttsVoice, jiten.ttsWordVoices, jiten.ttsSentenceVoices, catalogue.value?.map((v) => v.id) ?? null, plus.isPlus.value]),
    () => {
      clearTtsVoicePins();
      considered.clear();
      schedule();
    }
  );

  onScopeDispose(() => setTtsVoicePinning(false));
}
