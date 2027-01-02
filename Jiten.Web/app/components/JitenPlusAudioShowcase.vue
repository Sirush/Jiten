<script setup lang="ts">
  import { TRANSCRIPTION_FORMATS } from '~/utils/transcription';
  import type { TtsVoice } from '~/utils/ttsVoices';

  const PREVIEW_VOICE_IDS = ['f03', 'f07', 'm03', 'm09'];
  const MAX_OWN_VOICES = 10;

  const { voiceById, load } = useTtsVoices();
  const settled = ref(false);

  const voices = computed<TtsVoice[]>(() => PREVIEW_VOICE_IDS.map((id) => voiceById.value.get(id)).filter((voice) => voice !== undefined));

  const transcript = [
    { time: '00:01:12', text: '約束は守るよ。' },
    { time: '00:01:15', text: '明日また会うって約束したよね。' },
    { time: '00:01:19', text: 'じゃあ、約束だよ。' },
    { time: '00:01:23', text: '約束があるから、先に帰るね。' },
  ];

  onMounted(async () => {
    await load();
    settled.value = true;
  });
</script>

<template>
  <section class="band bg-primary-50 dark:bg-primary-950/30 border-y border-primary-100 dark:border-primary-900/60">
    <div class="max-w-5xl mx-auto px-4 py-10 md:py-12">
      <div class="text-center max-w-3xl mx-auto">
        <h2 class="text-2xl md:text-3xl font-bold text-gray-900 dark:text-white">Natural voices and transcriptions</h2>
        <p class="mt-3 text-gray-700 dark:text-gray-300 leading-relaxed">
          Get access to 14 new premium natural voices to accompany you in your reviews, including in your own custom example sentences, clone your own voice,
          and get subtitles for your videos in minutes.
        </p>
      </div>

      <div class="mt-10 grid grid-cols-1 gap-8 md:gap-6 md:grid-cols-2">
        <div class="demo flex flex-col ring-2 ring-primary/40 bg-white dark:bg-gray-900">
          <span class="demo__tab bg-primary text-primary-contrast">Try it</span>
          <h3 class="demo__title text-gray-900 dark:text-white">High quality voices for your words and sentences</h3>
          <p class="demo__lede text-gray-600 dark:text-gray-300">Listen to four of the Jiten+ voices.</p>

          <ul class="voice-list mt-4 divide-y divide-surface-200 dark:divide-surface-700">
            <template v-if="voices.length > 0">
              <li v-for="voice in voices" :key="voice.id" class="voice-row">
                <TtsSampleButton :voice-id="voice.id" :voice-label="voice.label" kind="sentence" />
                <span class="min-w-0 flex-1 truncate text-sm text-gray-900 dark:text-gray-100">{{ voice.label }}</span>
                <JitenPlusBadge :link="false" />
              </li>
            </template>
            <li v-else-if="settled" class="voice-row text-sm text-gray-600 dark:text-gray-300">The voice samples are unavailable for the moment.</li>
            <template v-else>
              <li v-for="n in PREVIEW_VOICE_IDS.length" :key="n" class="voice-row" aria-hidden="true">
                <Skeleton shape="circle" size="2.25rem" />
                <Skeleton width="8rem" height="1rem" />
              </li>
            </template>
          </ul>

          <div class="mt-4 flex items-start gap-3 rounded-lg border border-dashed border-primary-200 dark:border-primary-800 p-3">
            <Icon name="material-symbols:mic-outline-rounded" class="mt-0.5 shrink-0 text-xl text-primary-500" aria-hidden="true" />
            <p class="text-sm text-gray-600 dark:text-gray-300">
              <span class="font-semibold text-gray-900 dark:text-white">Or use your own voice.</span>
              Record yourself or upload a recording to clone that voice and use it in your words and sentences. Up to {{ MAX_OWN_VOICES }} custom voices per account.
            </p>
          </div>
        </div>

        <div class="demo flex flex-col ring-2 ring-primary/40 bg-white dark:bg-gray-900">
          <span class="demo__tab bg-primary text-primary-contrast">Example</span>
          <h3 class="demo__title text-gray-900 dark:text-white">Subtitles from any audio</h3>
          <p class="demo__lede text-gray-600 dark:text-gray-300">Upload an episode, a podcast or a movie and get subtitles in minutes.</p>

          <div class="mt-4 flex items-center gap-2.5 rounded-lg border border-surface-200 dark:border-surface-700 px-3 py-2.5 text-sm">
            <Icon name="material-symbols:movie-outline-rounded" class="shrink-0 text-lg text-primary-500" aria-hidden="true" />
            <span class="min-w-0 flex-1 truncate text-gray-900 dark:text-gray-100">episode-03.mkv</span>
            <span class="inline-flex shrink-0 items-center gap-1.5 text-xs text-gray-600 dark:text-gray-400">
              <i class="pi pi-clock text-[0.7rem]" aria-hidden="true" />24 minutes
            </span>
          </div>

          <ul class="mt-3 flex flex-col gap-1.5">
            <li v-for="line in transcript" :key="line.time" class="flex items-baseline gap-3">
              <span class="shrink-0 text-xs tabular-nums text-gray-500 dark:text-gray-400">{{ line.time }}</span>
              <span lang="ja" class="min-w-0 text-gray-900 dark:text-gray-100">{{ line.text }}</span>
            </li>
          </ul>

          <div class="mt-4 flex flex-wrap items-center gap-2 text-sm text-gray-600 dark:text-gray-300">
            <span>Download as</span>
            <span
              v-for="entry in TRANSCRIPTION_FORMATS"
              :key="entry.format"
              class="rounded-md border border-surface-300 dark:border-surface-600 px-2 py-0.5 text-xs font-semibold text-gray-800 dark:text-gray-100"
            >
              {{ entry.label }}
            </span>
          </div>
        </div>
      </div>
    </div>
  </section>
</template>

<style scoped>
  .band {
    width: 100vw;
    margin-left: calc(50% - 50vw);
  }

  .demo {
    position: relative;
    border-radius: var(--radius-xl);
    padding: 1.25rem;
  }

  .demo__tab {
    position: absolute;
    top: -0.65rem;
    right: 1rem;
    border-radius: 9999px;
    padding: 0.1rem 0.6rem;
    font-size: 0.75rem;
    font-weight: 600;
  }

  .demo__title {
    font-size: 1.1rem;
    font-weight: 700;
    line-height: 1.35;
  }

  .demo__lede {
    margin-top: 0.3rem;
    font-size: 0.875rem;
    line-height: 1.5;
  }

  .demo__foot {
    margin-top: auto;
    padding-top: 1rem;
    font-size: 0.8rem;
    line-height: 1.5;
  }

  .voice-row {
    display: flex;
    align-items: center;
    gap: 0.6rem;
    min-height: 2.75rem;
  }
</style>
