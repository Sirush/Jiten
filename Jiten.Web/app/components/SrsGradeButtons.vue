<script setup lang="ts">
  import type { IntervalPreviewDto, StudyKeybinds } from '~/types';
  import { FsrsRating } from '~/types';
  import { displayKeyName } from '~/composables/useStudyKeyboard';
  import type { StudyCardMenuItem } from '~/utils/studyCard';

  const props = defineProps<{
    gradingButtons: number;
    isFlipped: boolean;
    canUndo: boolean;
    keybinds: StudyKeybinds;
    monochrome?: boolean;
    intervalPreview?: IntervalPreviewDto;
    showKeybinds?: boolean;
    showSwipeHints?: boolean;
    disabled?: boolean;
    isNewCard?: boolean;
    pressedKey?: string | null;
    /** One row of slim buttons on wide screens; grades with the actions under them on phones. */
    compact?: boolean;
    editItems?: StudyCardMenuItem[];
    linkItems?: StudyCardMenuItem[];
    // Timed review: the "Again" grade is armed (about to auto-fire); seconds left on the grace countdown.
    armedAgain?: boolean;
    armedSeconds?: number;
    // Write-in review: the grade the typed answer suggests (glow ring), and the optional auto-advance
    // grade with its 0–1 fill progress.
    suggestedRating?: FsrsRating;
    autoAdvanceRating?: FsrsRating;
    autoAdvanceFraction?: number;
    // Study card theme picker (surfaced in the mobile "More" menu).
    themes?: ReadonlyArray<{ id: string; icon: string }>;
    activeTheme?: string;
  }>();

  const emit = defineEmits<{
    grade: [rating: FsrsRating];
    flip: [];
    blacklist: [];
    master: [];
    suspend: [];
    bury: [];
    forget: [];
    undo: [];
    settings: [];
    setTheme: [id: string];
  }>();

  const morePopover = ref();
  function toggleMore(event: Event) {
    morePopover.value?.toggle(event);
  }

  const actionClass =
    'inline-flex min-h-11 cursor-pointer items-center justify-center gap-1.5 rounded-md px-2 text-sm text-surface-600 transition-colors hover:bg-surface-100 hover:text-surface-900 focus-visible:outline-2 focus-visible:-outline-offset-2 focus-visible:outline-primary-500 disabled:cursor-default disabled:opacity-60 dark:text-surface-300 dark:hover:bg-surface-800 dark:hover:text-surface-0';

  const settingsItems: StudyCardMenuItem[] = [{ key: 'settings', label: 'Settings…', icon: 'material-symbols:settings-outline', run: () => emit('settings') }];

  const reviewItems = computed<StudyCardMenuItem[]>(() => {
    const disabled = props.disabled;
    const items: StudyCardMenuItem[] = [];
    if (props.canUndo) items.push({ key: 'undo', label: 'Undo last grade', icon: 'material-symbols:undo', run: () => emit('undo'), disabled });
    if (!props.isFlipped) return items;
    if (!props.isNewCard)
      items.push({ key: 'bury', label: 'Bury for a day', icon: 'material-symbols:visibility-off-outline', run: () => emit('bury'), disabled });
    items.push(
      { key: 'suspend', label: 'Suspend', icon: 'material-symbols:pause-circle-outline', run: () => emit('suspend'), disabled },
      { key: 'forget', label: 'Forget', icon: 'material-symbols:refresh', run: () => emit('forget'), disabled }
    );
    return items;
  });

  const buttons4 = computed(() => [
    { rating: FsrsRating.Again, label: 'Again', key: props.keybinds.grade1, severity: 'danger' as const, swipe: '← swipe', mono: 'mono-1' },
    { rating: FsrsRating.Hard, label: 'Hard', key: props.keybinds.grade2, severity: 'warn' as const, swipe: null, mono: 'mono-2' },
    { rating: FsrsRating.Good, label: 'Good', key: props.keybinds.grade3, severity: 'success' as const, swipe: 'swipe →', mono: 'mono-3' },
    { rating: FsrsRating.Easy, label: 'Easy', key: props.keybinds.grade4, severity: 'info' as const, swipe: null, mono: 'mono-4' },
  ]);

  const buttons2 = computed(() => [
    { rating: FsrsRating.Again, label: 'Again', key: props.keybinds.grade1, severity: 'danger' as const, swipe: '← swipe', mono: 'mono-1' },
    { rating: FsrsRating.Good, label: 'Good', key: props.keybinds.grade2, severity: 'success' as const, swipe: 'swipe →', mono: 'mono-3' },
  ]);

  function formatInterval(seconds: number): string {
    if (seconds < 60) return `${seconds}s`;
    if (seconds < 3600) return `${Math.round(seconds / 60)}m`;
    if (seconds < 86400) return `${Math.round(seconds / 3600)}h`;
    const days = Math.round(seconds / 86400);
    if (days < 30) return `${days}d`;
    if (days < 365) return `${Math.round(days / 30)}mo`;
    return `${(days / 365).toFixed(1)}y`;
  }

  function getIntervalForRating(rating: FsrsRating): string | null {
    if (!props.intervalPreview) return null;
    switch (rating) {
      case FsrsRating.Again:
        return formatInterval(props.intervalPreview.againSeconds);
      case FsrsRating.Hard:
        return formatInterval(props.intervalPreview.hardSeconds);
      case FsrsRating.Good:
        return formatInterval(props.intervalPreview.goodSeconds);
      case FsrsRating.Easy:
        return formatInterval(props.intervalPreview.easySeconds);
      default:
        return null;
    }
  }
</script>

<template>
  <div
    class="w-full mx-auto"
    :class="compact ? 'grid gap-0.5 lg:grid-cols-[1fr_minmax(0,36rem)_1fr] lg:items-center lg:gap-4' : 'flex flex-col gap-2 sm:gap-3'"
  >
    <!-- Flip button when not flipped -->
    <div v-if="!isFlipped" class="flex gap-2 justify-center" :class="{ 'lg:col-start-2 lg:row-start-1': compact }">
      <Button
        label="Show Answer"
        severity="secondary"
        class="flex-1"
        :class="[{ 'kb-pressed': props.pressedKey === props.keybinds.flipCard }, compact ? 'h-13 text-base' : 'min-h-[44px] md:min-h-[72px] text-lg']"
        @click="emit('flip')"
      >
        <template #default>
          <span>Show Answer</span>
          <span v-if="showKeybinds" class="keybind ml-2 text-xs opacity-80">{{ displayKeyName(props.keybinds.flipCard) }}</span>
        </template>
      </Button>
    </div>

    <div v-if="!isFlipped && !compact" class="flex min-h-[36px] justify-center">
      <Button
        v-if="canUndo"
        severity="secondary"
        size="small"
        text
        :disabled="props.disabled"
        class="min-h-[36px] !px-2 sm:!px-3"
        :class="{ 'kb-pressed': props.pressedKey === props.keybinds.undo }"
        aria-label="Undo"
        @click="emit('undo')"
      >
        <template #default>
          <div class="flex flex-col items-center sm:flex-row sm:gap-0">
            <Icon name="material-symbols:undo" size="16" class="sm:hidden" />
            <span class="text-[10px] sm:text-sm sm:leading-normal">Undo</span>
            <span v-if="showKeybinds" class="keybind ml-1 text-xs opacity-80 hidden sm:inline">{{ displayKeyName(props.keybinds.undo) }}</span>
          </div>
        </template>
      </Button>
    </div>

    <!-- Grade buttons when flipped -->
    <div v-if="isFlipped" class="flex gap-2 justify-center" :class="{ 'lg:col-start-2 lg:row-start-1': compact }">
      <Button
        v-for="btn in gradingButtons === 4 ? buttons4 : buttons2"
        :key="`${btn.rating}-${props.monochrome}`"
        :severity="props.monochrome ? 'secondary' : btn.severity"
        outlined
        :disabled="props.disabled"
        :aria-label="`Grade: ${btn.label}`"
        class="grade-btn flex-1"
        :class="[
          {
            'kb-pressed': props.pressedKey === btn.key,
            'armed-again': props.armedAgain && btn.rating === FsrsRating.Again,
            suggested: props.suggestedRating === btn.rating && !(props.armedAgain && btn.rating === FsrsRating.Again),
          },
          props.monochrome ? btn.mono : '',
          compact ? 'slim h-13 !px-1' : 'min-h-[44px] md:min-h-[72px]',
        ]"
        @click="emit('grade', btn.rating)"
      >
        <template #default>
          <span
            v-if="props.autoAdvanceRating === btn.rating"
            class="auto-fill"
            :style="{ width: `${Math.min(100, Math.max(0, (props.autoAdvanceFraction ?? 0) * 100))}%` }"
          />
          <div class="flex flex-col items-center relative z-10">
            <template v-if="props.armedAgain && btn.rating === FsrsRating.Again">
              <span class="font-black">{{ btn.label }}</span>
              <span class="text-[11px] tabular-nums opacity-90">auto in {{ Math.max(0, props.armedSeconds ?? 0) }}s</span>
            </template>
            <template v-else-if="compact">
              <span class="leading-tight">
                {{ btn.label }}<span v-if="showKeybinds" class="keybind ml-1.5 text-xs font-normal opacity-80">{{ displayKeyName(btn.key) }}</span>
              </span>
              <span v-if="getIntervalForRating(btn.rating)" class="text-xs font-normal leading-tight">{{ getIntervalForRating(btn.rating) }}</span>
            </template>
            <template v-else>
              <span v-if="getIntervalForRating(btn.rating)" class="interval-hint text-[11px] opacity-80">
                {{ getIntervalForRating(btn.rating) }}
              </span>
              <span>{{ btn.label }}</span>
              <span v-if="showKeybinds" class="keybind text-xs opacity-80">{{ displayKeyName(btn.key) }}</span>
              <span v-if="btn.swipe && props.showSwipeHints" class="swipe-hint text-[10px] opacity-80">{{ btn.swipe }}</span>
            </template>
          </div>
        </template>
      </Button>
    </div>

    <template v-if="compact">
      <div class="grid grid-cols-3 gap-1 lg:col-start-1 lg:row-start-1 lg:flex lg:justify-end">
        <template v-if="isFlipped">
          <button
            type="button"
            :disabled="props.disabled"
            :class="[actionClass, { 'kb-pressed': props.pressedKey === props.keybinds.blacklist }]"
            @click="emit('blacklist')"
          >
            <Icon name="material-symbols:block" size="18" />
            Blacklist
            <span v-if="showKeybinds" class="keybind text-xs opacity-80">{{ displayKeyName(props.keybinds.blacklist) }}</span>
          </button>
          <button
            type="button"
            :disabled="props.disabled"
            :class="[actionClass, { 'kb-pressed': props.pressedKey === props.keybinds.master }]"
            @click="emit('master')"
          >
            <Icon name="material-symbols:star-outline" size="18" />
            Master
            <span v-if="showKeybinds" class="keybind text-xs opacity-80">{{ displayKeyName(props.keybinds.master) }}</span>
          </button>
        </template>
        <button
          v-else-if="canUndo"
          type="button"
          :disabled="props.disabled"
          :class="[actionClass, { 'kb-pressed': props.pressedKey === props.keybinds.undo }]"
          @click="emit('undo')"
        >
          <Icon name="material-symbols:undo" size="18" />
          Undo
          <span v-if="showKeybinds" class="keybind text-xs opacity-80">{{ displayKeyName(props.keybinds.undo) }}</span>
        </button>
        <button type="button" class="col-start-3" :class="actionClass" aria-haspopup="dialog" @click="toggleMore">
          <Icon name="material-symbols:more-horiz" size="18" />
          More
        </button>
      </div>
      <div class="hidden lg:col-start-3 lg:row-start-1 lg:flex">
        <button type="button" :class="actionClass" @click="emit('settings')">
          <Icon name="material-symbols:settings-outline" size="18" />
          Settings
        </button>
      </div>
      <Popover ref="morePopover" aria-label="More actions" :pt="{ content: { class: 'p-1' } }">
        <div class="grid w-[min(26rem,calc(100vw-2rem))] items-start gap-x-1" :class="{ 'grid-cols-2': editItems?.length }">
          <div v-if="editItems?.length" role="group" aria-label="Edit card">
            <p class="m-0 px-3 pb-0.5 pt-1.5 text-xs text-surface-600 dark:text-surface-400">Edit card</p>
            <SrsCardMenuItems :items="editItems" @select="morePopover?.hide()" />
          </div>
          <div role="group" aria-label="Review">
            <p class="m-0 px-3 pb-0.5 pt-1.5 text-xs text-surface-600 dark:text-surface-400">Review</p>
            <SrsCardMenuItems :items="[...reviewItems, ...(linkItems ?? [])]" @select="morePopover?.hide()" />
            <div class="lg:hidden">
              <SrsCardMenuItems :items="settingsItems" @select="morePopover?.hide()" />
            </div>
          </div>
        </div>
      </Popover>
    </template>

    <!-- Quick actions -->
    <div v-if="isFlipped && !compact" class="flex gap-1.5 sm:gap-2 justify-center">
      <Button
        severity="secondary"
        size="small"
        outlined
        :disabled="props.disabled"
        class="min-h-[36px] !px-2 sm:!px-3"
        :class="{ 'kb-pressed': props.pressedKey === props.keybinds.blacklist }"
        aria-label="Blacklist"
        @click="emit('blacklist')"
      >
        <template #default>
          <div class="flex flex-col items-center sm:flex-row sm:gap-1.5">
            <Icon name="material-symbols:block" size="16" />
            <span class="text-[10px] sm:text-sm sm:leading-normal">Blacklist</span>
            <span v-if="showKeybinds" class="keybind ml-1 text-xs opacity-80 hidden sm:inline">{{ displayKeyName(props.keybinds.blacklist) }}</span>
          </div>
        </template>
      </Button>
      <!-- Master -->
      <Button
        severity="secondary"
        size="small"
        outlined
        :disabled="props.disabled"
        class="min-h-[36px] !px-2 sm:!px-3"
        :class="{ 'kb-pressed': props.pressedKey === props.keybinds.master }"
        aria-label="Master"
        @click="emit('master')"
      >
        <template #default>
          <div class="flex flex-col items-center sm:flex-row sm:gap-1.5">
            <Icon name="material-symbols:star" size="16" />
            <span class="text-[10px] sm:text-sm sm:leading-normal">Master</span>
            <span v-if="showKeybinds" class="keybind ml-1 text-xs opacity-80 hidden sm:inline">{{ displayKeyName(props.keybinds.master) }}</span>
          </div>
        </template>
      </Button>
      <!-- Undo -->
      <Button
        v-if="canUndo"
        severity="secondary"
        size="small"
        outlined
        :disabled="props.disabled"
        class="min-h-[36px] !px-2 sm:!px-3"
        :class="{ 'kb-pressed': props.pressedKey === props.keybinds.undo }"
        aria-label="Undo"
        @click="emit('undo')"
      >
        <template #default>
          <div class="flex flex-col items-center sm:flex-row sm:gap-1.5">
            <Icon name="material-symbols:undo" size="16" />
            <span class="text-[10px] sm:text-sm sm:leading-normal">Undo</span>
            <span v-if="showKeybinds" class="keybind ml-1 text-xs opacity-80 hidden sm:inline">{{ displayKeyName(props.keybinds.undo) }}</span>
          </div>
        </template>
      </Button>
      <!-- More button -->
      <Button severity="secondary" size="small" outlined class="min-h-[36px] !px-2 sm:!px-3" aria-label="More actions" @click="toggleMore">
        <template #default>
          <div class="flex flex-col items-center sm:flex-row sm:gap-0">
            <Icon name="material-symbols:more-horiz" size="16" class="sm:hidden" />
            <span class="text-[10px] sm:text-sm sm:leading-normal">More</span>
          </div>
        </template>
      </Button>
      <Popover ref="morePopover" :pt="{ content: { class: 'p-1' } }">
        <div class="flex flex-col gap-1 min-w-[140px]">
          <button
            v-if="!isNewCard"
            :disabled="props.disabled"
            class="flex items-center gap-2 px-3 py-2 rounded hover:bg-surface-100 dark:hover:bg-surface-800 text-sm w-full text-left disabled:opacity-80"
            @click="
              emit('bury');
              morePopover?.hide();
            "
          >
            <Icon name="material-symbols:visibility-off-outline" size="16" />
            Bury for a day
          </button>
          <button
            :disabled="props.disabled"
            class="flex items-center gap-2 px-3 py-2 rounded hover:bg-surface-100 dark:hover:bg-surface-800 text-sm w-full text-left disabled:opacity-80"
            @click="
              emit('suspend');
              morePopover?.hide();
            "
          >
            <Icon name="material-symbols:pause-circle-outline" size="16" />
            Suspend
          </button>
          <button
            :disabled="props.disabled"
            class="flex items-center gap-2 px-3 py-2 rounded hover:bg-surface-100 dark:hover:bg-surface-800 text-sm w-full text-left disabled:opacity-80"
            @click="
              emit('forget');
              morePopover?.hide();
            "
          >
            <Icon name="material-symbols:refresh" size="16" />
            Forget
          </button>
          <div v-if="themes && themes.length" class="md:hidden flex items-center gap-2 px-3 py-2 text-sm">
            <Icon name="material-symbols:palette-outline" size="16" />
            <span>Theme</span>
            <div class="ml-auto flex gap-1">
              <button
                v-for="t in themes"
                :key="t.id"
                class="p-1 rounded transition-colors cursor-pointer"
                :class="
                  activeTheme === t.id
                    ? 'bg-indigo-500 text-white'
                    : 'bg-surface-200 dark:bg-surface-700 text-surface-500 dark:text-surface-400 hover:bg-surface-300 dark:hover:bg-surface-600'
                "
                :aria-label="t.id + ' theme'"
                @click="emit('setTheme', t.id)"
              >
                <Icon :name="t.icon" size="16" />
              </button>
            </div>
          </div>
          <button
            class="flex items-center gap-2 px-3 py-2 rounded hover:bg-surface-100 dark:hover:bg-surface-800 text-sm w-full text-left md:hidden"
            @click="
              emit('settings');
              morePopover?.hide();
            "
          >
            <Icon name="material-symbols:settings-outline" size="16" />
            Settings
          </button>
        </div>
      </Popover>
    </div>
  </div>
</template>

<style scoped>
  .grade-btn.p-button {
    font-weight: 900 !important;
    border-width: 3px !important;
    position: relative;
    overflow: hidden;
  }

  .grade-btn.slim.p-button {
    font-weight: 700 !important;
    border-width: 2px !important;
  }

  /* Write-in: the suggested grade gets a glow + ring so the eye lands on it, without auto-committing. */
  .grade-btn.suggested.p-button {
    border-width: 3.5px !important;
    box-shadow:
      0 8px 22px -8px currentColor,
      0 0 0 3px color-mix(in srgb, currentColor 16%, transparent);
    transform: translateY(-2px);
  }

  /* Write-in auto-advance: a left-anchored fill that grows over the delay, then commits the grade. */
  .grade-btn .auto-fill {
    position: absolute;
    left: 0;
    top: 0;
    bottom: 0;
    z-index: 0;
    background-color: color-mix(in srgb, currentColor 16%, transparent);
    pointer-events: none;
  }

  /* Monochrome theme: differentiate the grade buttons by fill/border instead of colour. */
  .grade-btn.mono-1.p-button {
    background-color: light-dark(var(--p-surface-300), var(--p-surface-600)) !important;
  }
  .grade-btn.mono-2.p-button {
    background-color: light-dark(var(--p-surface-100), var(--p-surface-800)) !important;
  }
  .grade-btn.mono-3.p-button {
    background-color: transparent !important;
  }
  .grade-btn.mono-4.p-button {
    background-color: transparent !important;
    border-style: dashed !important;
  }

  .kb-pressed {
    transform: scale(0.93);
    filter: brightness(0.85);
    transition:
      transform 0.08s ease-out,
      filter 0.08s ease-out;
  }

  /* Timed review: the "Again" button is armed and about to auto-fire — make it unmistakable. */
  .grade-btn.armed-again.p-button {
    background-color: var(--p-red-500) !important;
    border-color: var(--p-red-500) !important;
    color: #fff !important;
    opacity: 1 !important;
    animation: armed-pulse 0.9s ease-in-out infinite;
  }
  @keyframes armed-pulse {
    0%,
    100% {
      box-shadow: 0 0 0 0 rgba(239, 68, 68, 0.55);
    }
    50% {
      box-shadow: 0 0 0 6px rgba(239, 68, 68, 0);
    }
  }
  @media (prefers-reduced-motion: reduce) {
    .grade-btn.armed-again.p-button {
      animation: none;
    }
  }

  .keybind {
    display: none;
  }

  @media (min-width: 768px) {
    .keybind {
      display: inline;
    }
    .swipe-hint {
      display: none;
    }
  }
</style>
