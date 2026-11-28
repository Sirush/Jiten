<script setup lang="ts">
  import type { WritingKanji } from '~/utils/kanjiWriting/reference';
  import { FULL_LEARN_STEPS, PRACTICE_STEPS, type LearnStep } from '~/utils/kanjiWriting/session';

  const props = defineProps<{
    /** Null closes the dialog. */
    kanji: WritingKanji | null;
    withWriting: boolean;
    /** Drills a kanji the learner already met: tracing and writing only. */
    practice?: boolean;
  }>();

  const emit = defineEmits<{ done: [] }>();

  const KanjiPracticeLearn = defineAsyncComponent(() => import('~/components/kanjiPractice/KanjiPracticeLearn.vue'));

  const READING_STEPS: LearnStep[] = ['meet', 'watch'];

  const lessonOf = (kanji: WritingKanji) => ({
    kanji,
    practice: !!props.practice,
    steps: props.practice ? PRACTICE_STEPS : props.withWriting ? FULL_LEARN_STEPS : READING_STEPS,
  });

  /** Kept while the dialog closes, so its content does not change under the fade. */
  const shown = shallowRef(props.kanji ? lessonOf(props.kanji) : null);
  watch(
    () => [props.kanji, props.practice, props.withWriting] as const,
    ([kanji]) => {
      if (kanji) shown.value = lessonOf(kanji);
    }
  );
</script>

<template>
  <Dialog
    :visible="kanji !== null"
    modal
    :header="shown?.practice ? 'Practice This Kanji' : 'Learn New Kanji'"
    :draggable="false"
    class="w-[30rem] max-w-[calc(100vw-2rem)]"
    @update:visible="!$event && emit('done')"
  >
    <KanjiPracticeLearn
      v-if="shown"
      :key="`${shown.kanji.prompt.character}:${shown.steps.length}`"
      :kanji="shown.kanji"
      :steps="shown.steps"
      :position="null"
      @done="emit('done')"
    />
  </Dialog>
</template>
