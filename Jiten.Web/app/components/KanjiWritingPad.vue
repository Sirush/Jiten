<script setup lang="ts">
  import type { WritingAttempt } from '~/composables/useWritingAttempt';
  import type { Stroke } from '~/utils/kanjiWriting/geometry';
  import type { BoxResult } from '~/utils/kanjiWriting/session';
  import { isTypingTarget } from '~/utils/keyboard';

  const props = defineProps<{
    writing: WritingAttempt;
    permissive: boolean;
    /** The drawing is shown beside the model instead of being checked. */
    selfGraded?: boolean;
    /** Another kanji of the word is still to be drawn before the answer shows. */
    moreToDraw?: boolean;
    disabled: boolean;
    showOwnInk?: boolean;
    /** Small centred controls under a status line that is always shown, for a study card. */
    cardLayout?: boolean;
    /** Shown in red in place of the stroke feedback. */
    message?: string | null;
    /** Said while there is no stroke feedback. */
    note?: string | null;
    shake?: boolean;
  }>();

  const emit = defineEmits<{
    finish: [result: BoxResult];
    change: [];
  }>();

  const view = computed(() => props.writing.view.value);
  const feedback = computed(() => props.writing.feedback.value);
  const rejected = computed(() => props.writing.rejected.value);
  const canHint = computed(() => !props.permissive && !props.selfGraded && view.value.guidePaths.length === 0);
  const canShowAnswer = computed(() => !!props.selfGraded && !view.value.guideGlyph);
  const status = computed(() => feedback.value || (props.note ?? ''));
  const hasStrokes = computed(() => view.value.strokeCount > 0);

  function onStroke(stroke: Stroke) {
    if (props.disabled) return;
    const result = props.writing.submit(stroke);
    emit('change');
    if (result) emit('finish', result);
  }

  function undo() {
    if (props.disabled) return;
    props.writing.undo();
    emit('change');
  }

  function clear() {
    if (props.disabled) return;
    props.writing.clear();
    emit('change');
  }

  function hint() {
    if (props.disabled) return;
    props.writing.hint();
    emit('change');
  }

  function check() {
    const result = props.disabled ? null : props.writing.check();
    if (result) emit('finish', result);
  }

  function showAnswer() {
    const result = props.disabled ? null : props.writing.reveal();
    if (result) emit('finish', result);
  }

  function onKeydown(e: KeyboardEvent) {
    if (!(e.ctrlKey || e.metaKey) || e.altKey || e.key.toLowerCase() !== 'z' || props.disabled || isTypingTarget(e.target)) return;
    e.preventDefault();
    undo();
  }
  onMounted(() => window.addEventListener('keydown', onKeydown));
  onBeforeUnmount(() => window.removeEventListener('keydown', onKeydown));
</script>

<template>
  <div class="flex flex-col" :class="cardLayout ? 'gap-2' : 'gap-3'">
    <div :class="{ 'answer-shake': shake }">
      <KanjiPracticeCanvas
        :accepted-paths="view.acceptedPaths"
        :hint="view.hint"
        :guide-paths="view.guidePaths"
        :guide-glyph="view.guideGlyph"
        :own-ink="showOwnInk ? view.ownInk : []"
        :free-strokes="view.freeStrokes"
        :disabled="disabled"
        :rejected="rejected"
        @stroke="onStroke"
      />
    </div>

    <template v-if="cardLayout">
      <p
        v-if="!selfGraded || message || status"
        class="m-0 min-h-5 text-center text-sm"
        :class="message ? 'text-red-700 dark:text-red-400' : 'text-surface-700 dark:text-surface-200'"
        role="status"
      >
        {{ message ?? status }}
      </p>
      <div class="flex flex-wrap justify-center gap-2 max-sm:[&_.p-button]:min-h-11">
        <Button label="Undo Stroke" icon="pi pi-undo" size="small" severity="secondary" outlined :disabled="!hasStrokes || disabled" @click="undo" />
        <Button label="Clear" icon="pi pi-eraser" size="small" severity="secondary" outlined :disabled="!hasStrokes || disabled" @click="clear" />
        <Button v-if="permissive" label="Check" icon="pi pi-check" size="small" :disabled="!hasStrokes || disabled" @click="check" />
        <Button v-else-if="canHint" label="Show Hint" icon="pi pi-lightbulb" size="small" severity="secondary" outlined :disabled="!!view.hint || disabled" @click="hint" />
      </div>
    </template>

    <template v-else>
      <Button v-if="permissive" label="Check" icon="pi pi-check" class="w-full" :disabled="!hasStrokes || disabled" @click="check" />
      <template v-else>
        <p v-if="!selfGraded || status" class="m-0 min-h-5 text-sm text-surface-700 dark:text-surface-200" role="status">{{ status }}</p>
        <Button
          v-if="selfGraded && moreToDraw"
          label="Next Kanji"
          icon="pi pi-arrow-right"
          icon-pos="right"
          class="w-full"
          :disabled="!hasStrokes || disabled"
          @click="check"
        />
        <Button v-else-if="canShowAnswer" label="Show Answer" icon="pi pi-eye" class="w-full" :disabled="disabled" @click="showAnswer" />
      </template>
      <div class="controls flex flex-wrap gap-2">
        <Button label="Undo" icon="pi pi-undo" severity="secondary" outlined class="compact" :disabled="!hasStrokes || disabled" @click="undo" />
        <Button label="Clear" icon="pi pi-eraser" severity="secondary" outlined class="compact" :disabled="!hasStrokes || disabled" @click="clear" />
        <Button
          v-if="canHint"
          label="Show Hint"
          icon="pi pi-lightbulb"
          severity="secondary"
          outlined
          class="compact"
          :disabled="!!view.hint || disabled"
          @click="hint"
        />
        <slot name="controls" />
      </div>
    </template>
  </div>
</template>

<style scoped>
  .controls :deep(.p-button) {
    flex: 1 1 auto;
  }

  @media (max-width: 420px) {
    .controls :deep(.compact) {
      flex: none;
      min-width: 2.75rem;
    }

    .controls :deep(.compact .p-button-label) {
      display: none;
    }
  }
</style>
