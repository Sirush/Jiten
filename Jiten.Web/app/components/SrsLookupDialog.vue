<script setup lang="ts">
  import type { Kanji, KnownState, Word, WordFrequencyRanks } from '~/types';
  import { useKanjiNoteStore } from '~/stores/kanjiNoteStore';
  import { stripRubyMarkup } from '~/utils/stripRubyMarkup';
  import { studyLookupFromClick, studyLookupKey, studyLookupPath, type StudyLookupTarget } from '~/utils/studyLookup';

  type Loaded =
    { kind: 'kanji'; label: string; kanji: Kanji } | { kind: 'word'; label: string; word: Word; knownStates: KnownState[] | null; frequencyRank: number };

  const props = defineProps<{
    target: StudyLookupTarget | null;
    previous: StudyLookupTarget | null;
    /** Fills the bottom of the screen instead of floating in the middle. */
    sheet: boolean;
  }>();
  const emit = defineEmits<{ open: [target: StudyLookupTarget]; back: []; close: [] }>();

  const DRAG_CLOSE_PX = 110;
  const SNAP_MS = 200;

  const { $api } = useNuxtApp();
  const kanjiNotes = useKanjiNoteStore();
  const titleId = useId();

  /** Kept while the dialog closes, so its content does not change under the fade. */
  const shown = shallowRef(props.target);
  const shownPrevious = shallowRef(props.previous);
  const loaded = shallowRef<Record<string, Loaded>>({});
  const failed = ref(false);
  const bodyRef = ref<HTMLElement | null>(null);
  const scrollTops = new Map<string, number>();

  const shownKey = computed(() => (shown.value ? studyLookupKey(shown.value) : ''));
  const content = computed(() => loaded.value[shownKey.value] ?? null);
  const title = computed(() => (shown.value?.kind === 'kanji' ? 'Kanji' : 'Word'));
  const previousLabel = computed(() => (shownPrevious.value ? (loaded.value[studyLookupKey(shownPrevious.value)]?.label ?? null) : null));

  async function fetchTarget(target: StudyLookupTarget): Promise<Loaded> {
    if (target.kind === 'kanji') {
      const [kanji] = await Promise.all([$api<Kanji>(`kanji/${encodeURIComponent(target.character)}`), kanjiNotes.loadNote(target.character)]);
      return { kind: 'kanji', label: target.character, kanji };
    }
    const path = `vocabulary/${target.wordId}/${target.readingIndex}`;
    const [word, knownStates, ranks] = await Promise.all([
      $api<Word>(`${path}/info`),
      $api<KnownState[]>(`${path}/known-state`).catch(() => null),
      $api<WordFrequencyRanks>(`${path}/frequency-ranks`).catch(() => null),
    ]);
    return {
      kind: 'word',
      label: stripRubyMarkup(word.mainReading.text),
      word,
      knownStates,
      frequencyRank: ranks?.resolved.rank ?? word.mainReading.frequencyRank,
    };
  }

  async function load(target: StudyLookupTarget) {
    const key = studyLookupKey(target);
    failed.value = false;
    if (loaded.value[key]) return;
    try {
      const result = await fetchTarget(target);
      loaded.value = { ...loaded.value, [key]: result };
    } catch {
      if (shownKey.value === key) failed.value = true;
    }
  }

  watch(
    () => props.target,
    async (target) => {
      if (!target) return;
      if (shownKey.value && bodyRef.value) scrollTops.set(shownKey.value, bodyRef.value.scrollTop);
      const goesBack = !!shownPrevious.value && studyLookupKey(shownPrevious.value) === studyLookupKey(target);
      shown.value = target;
      shownPrevious.value = props.previous;
      void load(target);
      await nextTick();
      if (!bodyRef.value) return;
      bodyRef.value.scrollTop = goesBack ? (scrollTops.get(shownKey.value) ?? 0) : 0;
      bodyRef.value.focus({ preventScroll: true });
    },
    { immediate: true }
  );

  /** Known states change with every grade, so nothing is kept for the next opening. */
  function forget() {
    loaded.value = {};
    scrollTops.clear();
  }

  function onLinkClick(event: MouseEvent) {
    const target = studyLookupFromClick(event);
    if (!target) return;
    event.preventDefault();
    event.stopPropagation();
    emit('open', target);
  }

  const dragStart = ref<number | null>(null);
  const dragOffset = ref(0);
  const snapping = ref(false);
  const dragStyle = computed(() => {
    if (dragStart.value !== null) return { transform: `translateY(${dragOffset.value}px)`, transition: 'none' };
    return snapping.value ? { transform: 'translateY(0)', transition: `transform ${SNAP_MS}ms ease-out` } : undefined;
  });

  function onDragStart(event: PointerEvent) {
    if (!props.sheet || (event.target as Element).closest('a, button')) return;
    (event.currentTarget as Element).setPointerCapture(event.pointerId);
    dragOffset.value = 0;
    dragStart.value = event.clientY;
  }

  function onDragMove(event: PointerEvent) {
    if (dragStart.value !== null) dragOffset.value = Math.max(0, event.clientY - dragStart.value);
  }

  function onDragEnd(event: PointerEvent) {
    if (dragStart.value === null) return;
    dragStart.value = null;
    if (event.type === 'pointerup' && dragOffset.value > DRAG_CLOSE_PX) {
      emit('close');
      return;
    }
    snapping.value = true;
    setTimeout(() => (snapping.value = false), SNAP_MS);
  }

  const headerButtonClass =
    'inline-flex h-11 min-w-11 cursor-pointer items-center justify-center gap-1.5 rounded-md text-surface-700 transition-colors hover:bg-surface-100 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary-500 dark:text-surface-200 dark:hover:bg-surface-800';
</script>

<template>
  <Dialog
    :visible="target !== null"
    modal
    dismissable-mask
    :draggable="false"
    :position="sheet ? 'bottom' : 'center'"
    :style="dragStyle"
    :pt="{ root: { 'aria-labelledby': titleId } }"
    class="overflow-hidden"
    :class="
      sheet
        ? '!m-0 min-h-[85dvh] !max-h-[calc(100dvh-2rem)] w-full !max-w-none !rounded-b-none !rounded-t-xl !border-x-0 !border-b-0'
        : 'min-h-[min(40rem,calc(100dvh-4rem))] !max-h-[calc(100dvh-4rem)] w-[36rem]'
    "
    @update:visible="!$event && emit('close')"
    @show="nextTick(() => bodyRef?.focus({ preventScroll: true }))"
    @after-hide="forget"
  >
    <template #container>
      <div class="flex min-h-0 flex-1 flex-col" @click.capture="onLinkClick">
        <div
          class="shrink-0 border-b border-surface-200 dark:border-surface-700"
          :class="{ 'touch-none select-none': sheet }"
          @pointerdown="onDragStart"
          @pointermove="onDragMove"
          @pointerup="onDragEnd"
          @pointercancel="onDragEnd"
        >
          <div v-if="sheet" class="mx-auto mt-2 h-1 w-9 rounded-full bg-surface-400 dark:bg-surface-500" />
          <div class="flex min-h-13 items-center gap-1 px-2">
            <button
              v-if="shownPrevious"
              type="button"
              :class="headerButtonClass"
              class="max-w-44 px-2"
              :aria-label="previousLabel ? `Back to ${previousLabel}` : 'Back'"
              :title="previousLabel ? `Back to ${previousLabel}` : 'Back'"
              @click="emit('back')"
            >
              <i class="pi pi-chevron-left shrink-0 !text-sm" aria-hidden="true" />
              <span v-if="previousLabel" class="truncate" lang="ja">{{ previousLabel }}</span>
              <span v-else>Back</span>
            </button>
            <h2 :id="titleId" class="m-0 px-2 text-base font-semibold" :class="{ 'sr-only': shownPrevious }">{{ title }}</h2>
            <NuxtLink
              v-if="shown"
              :to="studyLookupPath(shown)"
              target="_blank"
              data-full-page
              class="ml-auto inline-flex h-11 items-center gap-1.5 rounded-md px-2 text-sm text-primary-700 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary-500 dark:text-primary-300"
            >
              Open full page
              <Icon name="material-symbols:open-in-new" size="16" />
            </NuxtLink>
            <button type="button" :class="headerButtonClass" aria-label="Close" title="Close" @click="emit('close')">
              <i class="pi pi-times" aria-hidden="true" />
            </button>
          </div>
        </div>

        <div
          ref="bodyRef"
          tabindex="-1"
          class="min-h-0 flex-1 overflow-y-auto overscroll-contain px-4 pt-4 pb-[max(1.5rem,env(safe-area-inset-bottom))] focus:outline-none md:px-6 md:pt-5"
        >
          <SrsLookupKanji v-if="content?.kind === 'kanji'" :key="shownKey" :kanji="content.kanji" />
          <SrsLookupWord v-else-if="content" :key="shownKey" :word="content.word" :known-states="content.knownStates" :frequency-rank="content.frequencyRank" />
          <div v-else-if="failed" class="flex flex-col items-center gap-3 py-12 text-center" role="alert">
            <p class="m-0">{{ shown?.kind === 'kanji' ? 'Could not load this kanji.' : 'Could not load this word.' }}</p>
            <Button label="Retry" icon="pi pi-refresh" severity="secondary" class="min-h-11" @click="shown && load(shown)" />
          </div>
          <div v-else class="flex animate-pulse flex-col gap-5" role="status" :aria-label="shown?.kind === 'kanji' ? 'Loading kanji' : 'Loading word'">
            <div v-if="shown?.kind === 'kanji'" class="grid grid-cols-[7rem_minmax(0,1fr)] gap-4">
              <div class="h-28 rounded-lg bg-surface-200 dark:bg-surface-700" />
              <div>
                <div class="h-6 w-3/5 rounded bg-surface-200 dark:bg-surface-700" />
                <div class="mt-3 h-4 w-4/5 rounded bg-surface-200 dark:bg-surface-700" />
              </div>
            </div>
            <div v-else>
              <div class="h-12 w-2/5 rounded bg-surface-200 dark:bg-surface-700" />
              <div class="mt-3 h-4 w-1/3 rounded bg-surface-200 dark:bg-surface-700" />
            </div>
            <div class="h-14 rounded bg-surface-200 dark:bg-surface-700" />
            <div class="h-40 rounded bg-surface-200 dark:bg-surface-700" />
          </div>
        </div>
      </div>
    </template>
  </Dialog>
</template>
