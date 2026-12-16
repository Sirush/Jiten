<script setup lang="ts">
  import { formatNumber } from '~/utils/formatNumber';
  import { useSrsStore } from '~/stores/srsStore';
  import { useToast } from 'primevue/usetoast';
  import { useConfirm } from 'primevue/useconfirm';
  import { StudyDeckType, type StudyDeckDto } from '~/types';
  import { studyDeckPresentation } from '~/utils/studyDeckPresentation';
  import { Bar } from 'vue-chartjs';
  import { Chart as ChartJS, CategoryScale, LinearScale, BarElement, Tooltip as ChartTooltip } from 'chart.js';
  import '~/utils/chartFont';
  import ChartDataLabels from 'chartjs-plugin-datalabels';
  import { formatDayMonth, formatWeekdayDayMonth } from '~/utils/dateFormat';
  import { deckFeedsMode } from '~/utils/kanjiDeck';
  import { singleTypeModes, summaryForMode } from '~/utils/srsSessionMode';
  import { newCardsPausedText } from '~/utils/srsStudyEmpty';

  ChartJS.register(CategoryScale, LinearScale, BarElement, ChartTooltip);

  definePageMeta({ middleware: ['auth'] });
  useHead({ title: 'Study Decks' });

  const srsStore = useSrsStore();
  const toast = useToast();
  const confirm = useConfirm();
  const localiseTitle = useLocaliseTitle();
  const presentation = (deck: StudyDeckDto) => studyDeckPresentation(deck, localiseTitle);
  const deckTitle = (deck: StudyDeckDto) => presentation(deck).title;
  const router = useRouter();
  const route = useRoute();
  const { hasKanji } = useSrsCardType();

  const showAddDialog = ref(false);
  const addStart = ref<'kanji' | 'kanji-list' | null>(null);
  const showSmartDialog = ref(false);
  const smartDeck = computed(() => srsStore.studyDecks.find((d) => d.deckType === StudyDeckType.Smart));
  const { promoDismissed, fetchPromo, dismissPromo } = useSmartDeck();
  const showSmartPromo = computed(() => !smartDeck.value && promoDismissed.value === false);
  const editingDeck = ref<StudyDeckDto | undefined>(undefined);
  const showEditDialog = ref(false);
  const downloadDeck = ref<StudyDeckDto | undefined>(undefined);
  const showDownloadDialog = ref(false);
  const decksLoading = ref(!srsStore.studyDecks.length);
  const hydrating = ref(useNuxtApp().isHydrating);
  const overviewSettled = ref(false);
  const forecastSettled = ref(false);
  /** The store can already hold data when the client hydrates; placeholders must still match the server HTML until mount, or their classes never update. */
  const isMounted = ref(false);
  const streakPending = computed(() => !isMounted.value || (!overviewSettled.value && !srsStore.deckStreak));
  const forecastPending = computed(() => !isMounted.value || (!forecastSettled.value && !srsStore.reviewForecast30d));
  const activeDeckListRef = ref<HTMLElement | null>(null);
  const inactiveDeckListRef = ref<HTMLElement | null>(null);

  const refreshing = ref(false);

  function openAddFromQuery() {
    const add = route.query.add;
    if (add !== 'kanji' && add !== 'kanji-list') return;
    addStart.value = add;
    showAddDialog.value = true;
    router.replace({ query: { ...route.query, add: undefined } });
  }

  watch(() => route.query.add, openAddFromQuery);
  watch(showAddDialog, (open) => {
    if (!open) addStart.value = null;
  });

  onMounted(async () => {
    openAddFromQuery();
    const isCold = !srsStore.studyDecks.length;
    isMounted.value = true;
    hydrating.value = false;
    if (isCold) {
      decksLoading.value = true;
      await srsStore.refreshOverview(true);
      decksLoading.value = false;
      overviewSettled.value = true;
    } else {
      srsStore.refreshOverview().finally(() => (overviewSettled.value = true));
    }
    srsStore.fetchSettings();
    if (!smartDeck.value) fetchPromo();
  });

  /** Waits for the due summary, since the remembered answer can be stale; the remembered one stands in only if the summary never comes. */
  const forecastWithKanji = computed(() => {
    if (!isMounted.value) return null;
    if (srsStore.dueSummary) return !!srsStore.dueSummary.hasKanji;
    return overviewSettled.value ? hasKanji.value : null;
  });
  watch(forecastWithKanji, (withKanji) => {
    if (withKanji !== null) srsStore.fetchReviewForecast30d(withKanji).finally(() => (forecastSettled.value = true));
  });

  async function refresh() {
    refreshing.value = true;
    await srsStore.refreshOverview(true);
    await srsStore.fetchReviewForecast30d(forecastWithKanji.value ?? hasKanji.value);
    refreshing.value = false;
  }

  function openEdit(deck: StudyDeckDto) {
    if (deck.deckType === StudyDeckType.Smart) {
      showSmartDialog.value = true;
      return;
    }
    editingDeck.value = deck;
    showEditDialog.value = true;
  }

  function openDownload(deck: StudyDeckDto) {
    downloadDeck.value = deck;
    showDownloadDialog.value = true;
  }

  function confirmRemove(id: number, title: string) {
    confirm.require({
      message: `Remove "${title}" from your study list? Your existing cards and progress will be kept.`,
      header: 'Remove Study Deck',
      acceptLabel: 'Remove',
      rejectLabel: 'Cancel',
      accept: async () => {
        try {
          await srsStore.removeStudyDeck(id);
          toast.add({ severity: 'info', summary: 'Deck removed', life: 2000 });
        } catch {
          toast.add({ severity: 'error', summary: 'Failed to remove deck', life: 3000 });
        }
      },
    });
  }

  const pausedText = computed(() => newCardsPausedText(srsStore.dueSummary));

  const newCardDeckIds = computed(() => {
    const ids = new Set<number>();
    const ds = srsStore.dueSummary;
    if (!ds) return ids;

    for (const mode of singleTypeModes(srsStore.sessionMode)) {
      const summary = summaryForMode(ds, mode);
      if ((summary?.newCardsAvailable ?? 0) <= 0) continue;
      if (summary?.newCardDeckIds) {
        for (const id of summary.newCardDeckIds) ids.add(id);
        continue;
      }
      const feeding = srsStore.activeDecks.filter((d) => deckFeedsMode(d, mode) && d.unseenCount > 0);
      const gathered = srsStore.studySettings.newCardGathering === 'TopDeck' ? feeding.slice(0, 1) : feeding;
      for (const d of gathered) ids.add(d.userStudyDeckId);
    }
    return ids;
  });

  const { limits: planLimits, isPlus, fetched: planFetched } = useJitenPlus();

  const deckUsage = computed(() => srsStore.studyDeckUsage);
  const staticWordUsage = computed(() =>
    srsStore.studyDecks.filter((d) => d.deckType === StudyDeckType.StaticWordList).reduce((sum, d) => sum + d.totalWords, 0)
  );
  const hasStaticDecks = computed(() => srsStore.studyDecks.some((d) => d.deckType === StudyDeckType.StaticWordList));

  function compactWords(count: number) {
    return count >= 1000 ? `${Math.round(count / 1000)}K` : `${count}`;
  }

  const usageTooltip = computed(() => {
    const base = 'Current usage of your study deck limits.<br>Word counts are from word list decks only.<br>These limits are subject to change.';
    if (isPlus.value) return base;
    return `${base}<br>Jiten+ raises these to ${planLimits.value.plus.studyDecks} decks and ${compactWords(planLimits.value.plus.studyDeckWords)} words.`;
  });

  function usageColor(current: number, max: number) {
    const ratio = current / max;
    if (ratio >= 0.95) return 'text-red-500 dark:text-red-400';
    if (ratio >= 0.8) return 'text-yellow-500 dark:text-yellow-400';
    return 'text-gray-500 dark:text-gray-400';
  }

  const {
    dragIndex: activeDragIndex,
    dropIndex: activeDropIndex,
    handlePointerDown: activePointerDown,
  } = useTouchReorder({
    containerRef: activeDeckListRef,
    onReorder(from, to) {
      const decks = [...srsStore.activeDecks];
      const [moved] = decks.splice(from, 1);
      decks.splice(to, 0, moved);
      srsStore.reorderStudyDecks([...decks, ...srsStore.inactiveDecks]);
    },
  });

  const {
    dragIndex: inactiveDragIndex,
    dropIndex: inactiveDropIndex,
    handlePointerDown: inactivePointerDown,
  } = useTouchReorder({
    containerRef: inactiveDeckListRef,
    onReorder(from, to) {
      const decks = [...srsStore.inactiveDecks];
      const [moved] = decks.splice(from, 1);
      decks.splice(to, 0, moved);
      srsStore.reorderStudyDecks([...srsStore.activeDecks, ...decks]);
    },
  });

  function moveWithin(list: StudyDeckDto[], from: number, to: number) {
    const decks = [...list];
    const [moved] = decks.splice(from, 1);
    if (!moved) return decks;
    decks.splice(Math.min(Math.max(to, 0), decks.length), 0, moved);
    return decks;
  }

  async function moveActiveDeckTo(from: number, to: number) {
    const decks = moveWithin(srsStore.activeDecks, from, to);
    await srsStore.reorderStudyDecks([...decks, ...srsStore.inactiveDecks], { debounce: true });
  }

  async function moveInactiveDeckTo(from: number, to: number) {
    const decks = moveWithin(srsStore.inactiveDecks, from, to);
    await srsStore.reorderStudyDecks([...srsStore.activeDecks, ...decks], { debounce: true });
  }

  onBeforeUnmount(() => srsStore.flushStudyDeckReorder());

  const { totalDue, goalReviewsDone, goalReviewsTarget, goalNewDone, goalNewTarget, nextReviewText, startStudy } = useStudySummary();

  function startIfDue(count: number) {
    if (count > 0) startStudy();
  }

  const KANJI_BAR_COLOUR = 'rgb(20, 184, 166)';
  const CELL = 10;
  const GAP = 2;
  const WEEKS = 12;
  const HEATMAP_GRID_HEIGHT = 7 * (CELL + GAP) - GAP;
  const FORECAST_CHART_HEIGHT = HEATMAP_GRID_HEIGHT + 24;
  /** Caption, grid and legend of the mini heatmap, so its placeholder holds the same space. */
  const HEATMAP_BLOCK_HEIGHT = HEATMAP_GRID_HEIGHT + 45;
  /** Totals row, caption and chart of the forecast column. */
  const FORECAST_COLUMN_HEIGHT = FORECAST_CHART_HEIGHT + 64;

  interface MiniDay {
    date: string;
    count: number;
    dow: number;
    weekIdx: number;
  }

  const miniHeatmap = computed<MiniDay[]>(() => {
    const ds = srsStore.deckStreak;
    if (!ds || ds.recentDays.length === 0) return [];

    const countMap = new Map<string, number>();
    for (const d of ds.recentDays) countMap.set(d.date, d.count);

    const today = new Date();
    today.setHours(0, 0, 0, 0);
    const todayDow = (today.getDay() + 6) % 7; // Mon=0
    const startOffset = (WEEKS - 1) * 7 + todayDow;

    const days: MiniDay[] = [];
    for (let i = startOffset; i >= 0; i--) {
      const d = new Date(today);
      d.setDate(d.getDate() - i);
      const dateStr = `${d.getFullYear()}-${String(d.getMonth() + 1).padStart(2, '0')}-${String(d.getDate()).padStart(2, '0')}`;
      const dow = (d.getDay() + 6) % 7;
      const weekIdx = Math.floor((startOffset - i) / 7);
      days.push({ date: dateStr, count: countMap.get(dateStr) ?? 0, dow, weekIdx });
    }
    return days;
  });

  const miniThresholds = computed<[number, number, number]>(() => {
    const counts = miniHeatmap.value
      .map((d) => d.count)
      .filter((c) => c > 0)
      .sort((a, b) => a - b);
    if (counts.length === 0) return [1, 2, 3];

    const quantile = (q: number) => {
      const pos = (counts.length - 1) * q;
      const base = Math.floor(pos);
      const rest = pos - base;
      const lo = counts[base];
      const hi = counts[base + 1] ?? lo;
      return lo + (hi - lo) * rest;
    };

    return [quantile(0.25), quantile(0.5), quantile(0.75)];
  });

  const miniTooltip = ref({ visible: false, text: '', x: 0, y: 0 });

  function showMiniTooltip(event: MouseEvent, day: MiniDay) {
    const d = new Date(day.date + 'T00:00:00');
    const dateStr = formatWeekdayDayMonth(d);
    miniTooltip.value = {
      visible: true,
      text: day.count === 0 ? `${dateStr}: No reviews` : `${dateStr}: ${day.count} reviews`,
      x: event.clientX,
      y: event.clientY,
    };
  }

  function hideMiniTooltip() {
    miniTooltip.value.visible = false;
  }

  function miniIntensity(count: number): string {
    if (count <= 0) return 'bg-surface-200 dark:bg-surface-700';
    const [t1, t2, t3] = miniThresholds.value;
    if (count < t1) return 'bg-purple-200 dark:bg-purple-800';
    if (count < t2) return 'bg-purple-400 dark:bg-purple-600';
    if (count < t3) return 'bg-purple-500 dark:bg-purple-500';
    return 'bg-purple-700 dark:bg-purple-400';
  }

  const forecastNext7d = computed(() => srsStore.reviewForecast30d?.days.slice(0, 7).reduce((s, d) => s + d.count, 0) ?? 0);
  const forecastNext30d = computed(() => srsStore.reviewForecast30d?.days.reduce((s, d) => s + d.count, 0) ?? 0);

  const forecastHasKanji = computed(() => srsStore.reviewForecast30d?.days.some((d) => d.kanjiCount > 0) ?? false);

  const forecastChartData = computed(() => {
    const forecast = srsStore.reviewForecast30d;
    if (!forecast || forecast.days.length === 0) return null;
    return {
      labels: forecast.days.map((d) => {
        const date = new Date(d.date + 'T00:00:00');
        return formatDayMonth(date);
      }),
      datasets: [
        {
          // Zero days → null so chart.js draws no bar (minBarLength would otherwise stub them);
          // non-zero days keep the minBarLength floor so a 1-review day stays visible next to a 180 spike.
          data: forecast.days.map((d) => d.count - d.kanjiCount || null),
          backgroundColor: forecast.days.map((_, i) => (i === 0 ? 'rgba(59, 130, 246, 0.8)' : 'rgba(168, 85, 247, 0.6)')),
          borderRadius: 2,
          minBarLength: 4,
        },
        ...(forecastHasKanji.value
          ? [{ data: forecast.days.map((d) => d.kanjiCount || null), backgroundColor: KANJI_BAR_COLOUR, borderRadius: 2, minBarLength: 4 }]
          : []),
      ],
    };
  });

  /** Today's label sits on the topmost bar of the stack. */
  function isForecastLabelBar(ctx: { dataIndex: number; datasetIndex: number }) {
    if (ctx.dataIndex !== 0) return false;
    const kanjiToday = srsStore.reviewForecast30d?.days[0]?.kanjiCount ?? 0;
    return ctx.datasetIndex === (kanjiToday > 0 ? 1 : 0);
  }

  const forecastChartOptions = {
    responsive: true,
    maintainAspectRatio: false,
    // Headroom inside the canvas so the always-on label above the first bar isn't clipped.
    layout: { padding: { top: 14 } },
    // Hover/tap anywhere along a column reveals that day — no need to hit the thin bar.
    interaction: { mode: 'index' as const, intersect: false },
    plugins: {
      legend: { display: false },
      // Always show the first (current) day's count so it's readable without hovering (mobile-friendly).
      datalabels: {
        display: isForecastLabelBar,
        anchor: 'end' as const,
        align: 'end' as const,
        offset: 0,
        clamp: true,
        clip: false,
        color: 'rgb(59, 130, 246)',
        font: { weight: 'bold' as const, size: 11 },
        formatter: () => srsStore.reviewForecast30d?.days[0]?.count ?? 0,
      },
      tooltip: {
        mode: 'index' as const,
        intersect: false,
        backgroundColor: 'rgba(0, 0, 0, 0.8)',
        titleColor: '#fff',
        bodyColor: '#fff',
        borderColor: 'rgba(168, 85, 247, 1)',
        borderWidth: 1,
        padding: 10,
        displayColors: false,
        filter: (_item: unknown, index: number) => index === 0,
        callbacks: {
          title: (context: any) => {
            const idx = context[0].dataIndex;
            const day = srsStore.reviewForecast30d?.days[idx];
            if (!day) return '';
            const date = new Date(day.date + 'T00:00:00');
            return formatWeekdayDayMonth(date);
          },
          label: (context: any) => {
            const day = srsStore.reviewForecast30d?.days[context.dataIndex];
            const count = day?.count ?? 0;
            const total = `${count} review${count !== 1 ? 's' : ''}`;
            if (!day || !forecastHasKanji.value) return total;
            return [total, `Words: ${count - day.kanjiCount}`, `Kanji: ${day.kanjiCount}`];
          },
        },
      },
    },
    scales: {
      x: {
        stacked: true,
        grid: { display: false },
        ticks: { maxRotation: 45, autoSkip: true, maxTicksLimit: 10 },
      },
      y: {
        stacked: true,
        beginAtZero: true,
        grace: '15%',
        grid: { color: 'rgba(0, 0, 0, 0.06)' },
        ticks: { precision: 0 },
      },
    },
  };
</script>

<template>
  <div class="container mx-auto p-2 md:p-4">
    <SrsSubNav hide-mobile-study />
    <div class="flex items-center justify-between gap-2 mb-4 min-h-[2.5rem]">
      <h1 class="text-xl sm:text-2xl font-bold min-w-0 truncate">Study Decks</h1>
      <div class="flex gap-2 shrink-0">
        <Tooltip content="Refresh decks and due counts" placement="bottom">
          <Button icon="pi pi-refresh" severity="secondary" :loading="refreshing" @click="refresh" />
        </Tooltip>
        <Button icon="pi pi-plus" label="Add Deck" class="!hidden sm:!inline-flex" @click="showAddDialog = true" />
        <Button
          icon="pi pi-play"
          :label="totalDue > 0 ? `Study (${totalDue})` : 'Study'"
          :severity="totalDue > 0 ? 'success' : 'secondary'"
          class="sm:!hidden"
          @click="startStudy()"
        />
      </div>
    </div>

    <OneTimeNotice surface="decks" class="mb-4" />

    <!-- Due Summary Skeleton -->
    <div
      v-if="!srsStore.dueSummary"
      class="mb-6 rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm overflow-hidden"
    >
      <div class="flex flex-col md:flex-row">
        <div class="flex flex-col items-center md:items-start gap-1.5 py-3 px-4 border-b md:border-b-0 md:border-r border-surface-200 dark:border-surface-700">
          <span class="text-[10px] font-semibold uppercase tracking-wide text-surface-400 dark:text-surface-400">Today</span>
          <div class="flex items-center gap-3">
            <Skeleton shape="circle" width="96px" height="96px" />
            <div class="flex flex-col gap-2">
              <Skeleton width="4rem" height="0.75rem" />
              <Skeleton width="3rem" height="0.75rem" />
              <Skeleton width="3rem" height="0.75rem" />
            </div>
          </div>
        </div>
        <SrsDueByType v-if="hasKanji" />
        <div v-else class="flex-1 flex flex-col">
          <span class="text-[10px] font-semibold uppercase tracking-wide text-surface-400 dark:text-surface-400 px-3 pt-3">Due now</span>
          <div class="grid grid-cols-3 divide-x divide-surface-200 dark:divide-surface-700 flex-1">
            <div v-for="i in 3" :key="i" class="flex flex-col items-center justify-center gap-0.5 py-3 px-3">
              <Skeleton width="2.5rem" height="calc(clamp(0.95rem, 5vw, 1.5rem) * 1.5)" />
              <Skeleton width="3rem" height="1rem" />
            </div>
          </div>
        </div>
      </div>
    </div>

    <!-- Due Summary Banner -->
    <div v-else class="mb-6 rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm overflow-hidden">
      <div class="flex flex-col md:flex-row">
        <!-- Today zone: progress ring -->
        <div class="flex flex-col items-center md:items-start gap-1.5 py-3 px-4 border-b md:border-b-0 md:border-r border-surface-200 dark:border-surface-700">
          <span class="text-[10px] font-semibold uppercase tracking-wide text-surface-400 dark:text-surface-400">Today</span>
          <GoalRing
            :reviews-done="goalReviewsDone"
            :reviews-target="goalReviewsTarget"
            :new-done="goalNewDone"
            :new-target="goalNewTarget"
            :total-to-study="totalDue"
          />
        </div>

        <!-- Due now zone: remaining queue -->
        <SrsDueByType v-if="hasKanji" />
        <div v-else class="flex-1 flex flex-col">
          <span class="text-[10px] font-semibold uppercase tracking-wide text-surface-400 dark:text-surface-400 px-3 pt-3">Due now</span>
          <div class="grid grid-cols-3 divide-x divide-surface-200 dark:divide-surface-700 flex-1">
            <button
              class="flex flex-col items-center justify-center gap-0.5 py-3 px-3 transition-colors hover:bg-surface-50 dark:hover:bg-surface-800"
              :class="srsStore.dueSummary.reviewsDue > 0 ? 'cursor-pointer' : 'opacity-50 cursor-default'"
              @click="startIfDue(srsStore.dueSummary!.reviewsDue)"
            >
              <span
                class="text-[clamp(0.95rem,5vw,1.5rem)] font-bold tabular-nums"
                :class="srsStore.dueSummary.reviewsDue > 0 ? 'text-blue-600 dark:text-blue-400' : 'text-gray-400 dark:text-gray-400'"
                >{{ srsStore.dueSummary.reviewsDue }}</span
              >
              <span class="text-xs text-gray-500 dark:text-gray-400">Reviews</span>
            </button>

            <button
              class="flex flex-col items-center justify-center gap-0.5 py-3 px-3 transition-colors hover:bg-surface-50 dark:hover:bg-surface-800"
              :class="srsStore.dueSummary.newCardsAvailable > 0 ? 'cursor-pointer' : 'opacity-50 cursor-default'"
              @click="startIfDue(srsStore.dueSummary!.newCardsAvailable)"
            >
              <span
                class="text-[clamp(0.95rem,5vw,1.5rem)] font-bold tabular-nums"
                :class="srsStore.dueSummary.newCardsAvailable > 0 ? 'text-green-400 dark:text-green-600' : 'text-gray-400 dark:text-gray-400'"
                >{{ srsStore.dueSummary.newCardsAvailable }}</span
              >
              <span class="text-xs text-gray-500 dark:text-gray-400">New</span>
            </button>

            <div class="flex flex-col items-center justify-center gap-0.5 py-3 px-3">
              <span class="text-base font-bold tabular-nums text-gray-600 dark:text-gray-300">{{ nextReviewText ?? '—' }}</span>
              <span class="text-xs text-gray-500 dark:text-gray-400">Next review</span>
            </div>
          </div>
          <SrsNewCardsPausedNote v-if="pausedText" :text="pausedText" />
        </div>
      </div>
    </div>

    <!-- Streak & Mini Heatmap -->
    <div
      v-if="
        (srsStore.studySettings.showReviewActivity && streakPending) ||
        (srsStore.studySettings.showReviewForecast && forecastPending) ||
        (srsStore.deckStreak && srsStore.deckStreak.totalReviewDays > 0) ||
        (srsStore.studySettings.showReviewForecast && forecastChartData && srsStore.reviewForecast30d?.days.some((d) => d.count > 0))
      "
      class="mb-6 rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm p-4"
    >
      <div class="flex flex-col md:flex-row gap-4">
        <!-- Left: streak + heatmap -->
        <div v-if="srsStore.studySettings.showReviewActivity" class="flex-1 flex flex-col gap-3">
          <template v-if="streakPending">
            <Skeleton width="16rem" height="1.75rem" class="max-w-full" />
            <Skeleton :width="`${WEEKS * (CELL + GAP) - GAP}px`" :height="`${HEATMAP_BLOCK_HEIGHT}px`" />
          </template>
          <div v-else-if="srsStore.deckStreak && srsStore.deckStreak.totalReviewDays > 0" class="flex flex-wrap items-center gap-x-5 gap-y-3">
            <!-- Streak -->
            <div class="flex items-center gap-2">
              <Icon name="material-symbols:local-fire-department" size="1.5rem" class="text-orange-500" />
              <span class="text-xl font-bold tabular-nums">{{ srsStore.deckStreak.currentStreak }}</span>
              <span class="text-sm text-gray-500 dark:text-gray-400">day streak</span>
            </div>
            <div v-if="srsStore.deckStreak.isNewRecord && srsStore.deckStreak.currentStreak > 1" class="text-xs font-semibold text-orange-500">New record!</div>
            <div class="text-sm text-gray-500 dark:text-gray-400">
              Longest: <span class="font-semibold text-gray-700 dark:text-gray-300 tabular-nums">{{ srsStore.deckStreak.longestStreak }}</span>
            </div>
            <div class="text-sm text-gray-500 dark:text-gray-400">
              Days studied: <span class="font-semibold text-gray-700 dark:text-gray-300 tabular-nums">{{ srsStore.deckStreak.totalReviewDays }}</span>
            </div>
          </div>
          <!-- Mini Heatmap -->
          <div v-if="!streakPending && miniHeatmap.length > 0" class="overflow-x-auto flex flex-col items-start">
            <div class="text-xs text-gray-500 dark:text-gray-400 mb-1">Review activity</div>
            <div class="relative" :style="{ width: `${WEEKS * (CELL + GAP) - GAP}px`, height: `${7 * (CELL + GAP) - GAP}px` }">
              <div
                v-for="(day, i) in miniHeatmap"
                :key="i"
                class="absolute rounded-sm"
                :class="miniIntensity(day.count)"
                :style="{
                  left: `${day.weekIdx * (CELL + GAP)}px`,
                  top: `${day.dow * (CELL + GAP)}px`,
                  width: `${CELL}px`,
                  height: `${CELL}px`,
                }"
                @mouseenter="showMiniTooltip($event, day)"
                @mouseleave="hideMiniTooltip"
              />
            </div>
            <div class="flex items-center gap-1 mt-2 text-[11px] text-gray-400">
              <span>Less</span>
              <div class="rounded-sm bg-surface-200 dark:bg-surface-700" :style="{ width: `${CELL}px`, height: `${CELL}px` }" />
              <div class="rounded-sm bg-purple-200 dark:bg-purple-800" :style="{ width: `${CELL}px`, height: `${CELL}px` }" />
              <div class="rounded-sm bg-purple-400 dark:bg-purple-600" :style="{ width: `${CELL}px`, height: `${CELL}px` }" />
              <div class="rounded-sm bg-purple-500 dark:bg-purple-500" :style="{ width: `${CELL}px`, height: `${CELL}px` }" />
              <div class="rounded-sm bg-purple-700 dark:bg-purple-400" :style="{ width: `${CELL}px`, height: `${CELL}px` }" />
              <span>More</span>
            </div>
          </div>
        </div>

        <div v-if="srsStore.studySettings.showReviewForecast && forecastPending" class="w-full md:w-1/2 flex-shrink-0 min-w-0">
          <Skeleton width="100%" :height="`${FORECAST_COLUMN_HEIGHT}px`" />
        </div>

        <!-- Right: forecast totals + chart -->
        <div
          v-else-if="srsStore.studySettings.showReviewForecast && forecastChartData && srsStore.reviewForecast30d?.days.some((d) => d.count > 0)"
          class="w-full md:w-1/2 flex-shrink-0 min-w-0 flex flex-col gap-3"
        >
          <div class="flex flex-wrap items-center gap-x-5 gap-y-3">
            <div class="text-sm text-gray-500 dark:text-gray-400">
              Next 7d: <span class="font-semibold text-gray-700 dark:text-gray-300 tabular-nums">{{ forecastNext7d }}</span>
            </div>
            <div class="text-sm text-gray-500 dark:text-gray-400">
              Next 30d: <span class="font-semibold text-gray-700 dark:text-gray-300 tabular-nums">{{ forecastNext30d }}</span>
            </div>
          </div>
          <div class="flex items-center gap-3 text-xs text-gray-500 dark:text-gray-400 mb-1">
            Upcoming reviews
            <template v-if="forecastHasKanji">
              <span class="flex items-center gap-1"><span class="w-2 h-2 rounded-sm bg-purple-500/60" />Words</span>
              <span class="flex items-center gap-1"><span class="w-2 h-2 rounded-sm bg-teal-500" />Kanji</span>
            </template>
          </div>
          <div :style="{ height: `${FORECAST_CHART_HEIGHT}px` }">
            <Bar :data="forecastChartData" :options="forecastChartOptions" :plugins="[ChartDataLabels]" />
          </div>
        </div>
      </div>
    </div>

    <!-- Stats link-tile -->
    <div
      v-if="srsStore.studySettings.showReviewActivity && (streakPending || (srsStore.deckStreak && srsStore.deckStreak.totalReviewDays > 0))"
      class="mb-6"
      :class="{ invisible: streakPending }"
    >
      <NuxtLink
        to="/srs/stats"
        class="flex items-center justify-between gap-3 rounded-xl border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 shadow-sm p-4 transition-colors hover:bg-surface-50 dark:hover:bg-surface-800"
      >
        <div class="flex items-center gap-3 min-w-0">
          <Icon name="material-symbols:bar-chart-4-bars" size="1.5rem" class="text-primary-500 flex-shrink-0" />
          <div class="min-w-0">
            <div class="font-semibold">Stats</div>
            <div class="text-xs text-gray-500 dark:text-gray-400">Retention, difficulty, stability, forecast and more</div>
          </div>
        </div>
        <span class="flex items-center gap-1 text-sm text-primary-600 dark:text-primary-400 flex-shrink-0">
          View <Icon name="material-symbols:arrow-forward-rounded" size="1.1rem" />
        </span>
      </NuxtLink>
    </div>

    <!-- Deck Skeletons -->
    <div v-if="hydrating || (decksLoading && !srsStore.studyDecks.length)" class="flex flex-col gap-3">
      <div
        v-for="i in 3"
        :key="i"
        class="flex items-center gap-4 p-4 bg-surface-0 dark:bg-surface-900 rounded-xl shadow-sm border border-surface-200 dark:border-surface-700"
      >
        <Skeleton width="64px" height="80px" borderRadius="2px" />
        <div class="flex-1">
          <Skeleton width="60%" height="1.2rem" class="mb-2" />
          <Skeleton width="40%" height="0.9rem" class="mb-3" />
          <Skeleton width="100%" height="1.5rem" borderRadius="4px" />
        </div>
      </div>
    </div>

    <!-- Error state -->
    <div v-else-if="!decksLoading && srsStore.fetchError" class="text-center py-16">
      <div class="text-red-400 text-lg mb-4">{{ srsStore.fetchError }}</div>
      <Button icon="pi pi-refresh" label="Retry" @click="srsStore.fetchStudyDecks()" />
    </div>

    <!-- Empty state -->
    <div v-else-if="!decksLoading && srsStore.studyDecks.length === 0" class="text-center py-16">
      <div class="text-gray-400 text-lg mb-4">No study decks yet</div>
      <p class="text-gray-500 dark:text-gray-400 mb-6">Add decks to start learning vocabulary with spaced repetition.</p>
      <div class="flex flex-wrap justify-center gap-2">
        <Button icon="pi pi-plus" label="Add Your First Deck" @click="showAddDialog = true" />
        <Button label="Set up a Smart Deck" severity="secondary" outlined @click="showSmartDialog = true" />
      </div>
    </div>

    <template v-else-if="srsStore.studyDecks.length > 0">
      <!-- Usage -->
      <div class="flex items-center gap-3 mb-3 text-xs">
        <Tooltip :content="usageTooltip" placement="bottom">
          <div class="flex items-center gap-3" :class="{ invisible: !planFetched }">
            <span :class="usageColor(deckUsage, planLimits.studyDecks)">
              <span class="font-semibold tabular-nums">{{ deckUsage }}</span
              ><span class="opacity-60">/{{ planLimits.studyDecks }} decks</span>
            </span>
            <span v-if="hasStaticDecks" :class="usageColor(staticWordUsage, planLimits.studyDeckWords)">
              <span class="font-semibold tabular-nums">{{ formatNumber(staticWordUsage) }}</span
              ><span class="opacity-60">/{{ compactWords(planLimits.studyDeckWords) }} custom words</span>
            </span>
          </div>
        </Tooltip>
        <NuxtLink
          v-if="!isPlus"
          to="/jiten-plus"
          class="text-primary-600 dark:text-primary-400 hover:underline whitespace-nowrap"
          :class="{ invisible: !planFetched }"
        >
          Need more?
        </NuxtLink>
        <Button icon="pi pi-plus" label="Add Deck" size="small" class="sm:!hidden ml-auto flex-shrink-0" @click="showAddDialog = true" />
      </div>

      <div
        v-if="showSmartPromo"
        class="group relative flex items-center gap-4 p-4 mb-3 bg-surface-0 dark:bg-surface-900 rounded-xl shadow-sm border border-surface-200 dark:border-surface-700 hover:border-primary-400 dark:hover:border-primary-500 transition-colors"
      >
        <button type="button" class="absolute inset-0 rounded-xl cursor-pointer" aria-label="Set up a Smart Deck" @click="showSmartDialog = true" />
        <div class="w-12 h-16 sm:w-16 sm:h-20 flex-shrink-0 rounded bg-surface-100 dark:bg-surface-700 flex items-center justify-center text-primary-500">
          <Icon name="material-symbols:track-changes" size="28" />
        </div>
        <div class="flex-1 min-w-0">
          <div class="font-semibold flex items-center gap-2">
            Smart Deck
            <JitenPlusBadge v-if="!isPlus" :link="false" />
          </div>
          <div class="text-sm text-gray-500 dark:text-gray-400">Automatically selects the best words to learn for what you're currently immersing in.</div>
        </div>
        <div class="relative flex items-center gap-1 flex-shrink-0">
          <Button label="Set up" size="small" class="!hidden sm:!inline-flex" @click="showSmartDialog = true" />
          <Tooltip content="Not interested" placement="top">
            <Button icon="pi pi-times" severity="secondary" text size="small" aria-label="Hide Smart Deck suggestion" @click="dismissPromo" />
          </Tooltip>
        </div>
      </div>

      <!-- Active Decks -->
      <div v-if="srsStore.activeDecks.length > 0">
        <h3 v-if="srsStore.inactiveDecks.length > 0" class="text-sm font-semibold text-gray-500 dark:text-gray-400 uppercase tracking-wide mb-2">
          Active Decks
        </h3>
        <div ref="activeDeckListRef" class="flex flex-col gap-3">
          <SrsStudyDeckRow
            v-for="(deck, index) in srsStore.activeDecks"
            :key="deck.userStudyDeckId"
            :deck="deck"
            :index="index"
            :total="srsStore.activeDecks.length"
            :feeds-new-cards="newCardDeckIds.has(deck.userStudyDeckId)"
            :class="{
              'opacity-50': activeDragIndex === index,
              'border-purple-400 dark:border-purple-500': activeDropIndex === index && activeDragIndex !== index,
              'border-l-3 border-l-green-300 dark:border-l-green-700': newCardDeckIds.has(deck.userStudyDeckId),
            }"
            @drag-start="activePointerDown($event, index)"
            @move="moveActiveDeckTo(index, $event)"
            @edit="openEdit(deck)"
            @download="openDownload(deck)"
            @remove="confirmRemove(deck.userStudyDeckId, deckTitle(deck))"
          >
            <template #toggle>
              <Tooltip content="Deactivate" placement="top">
                <Button icon="pi pi-pause" severity="secondary" text size="small" @click="srsStore.toggleDeckActive(deck.userStudyDeckId)" />
              </Tooltip>
            </template>
          </SrsStudyDeckRow>
        </div>
      </div>

      <!-- No active decks warning -->
      <div v-else-if="srsStore.inactiveDecks.length > 0" class="text-center py-8 text-gray-500 dark:text-gray-400">
        <p>No active decks. New cards won't be added during study.</p>
      </div>

      <!-- Inactive Decks -->
      <div v-if="srsStore.inactiveDecks.length > 0" class="mt-6">
        <h3 class="text-sm font-semibold text-gray-500 dark:text-gray-400 uppercase tracking-wide mb-2">Inactive Decks</h3>
        <div ref="inactiveDeckListRef" class="flex flex-col gap-3">
          <SrsStudyDeckRow
            v-for="(deck, index) in srsStore.inactiveDecks"
            :key="deck.userStudyDeckId"
            :deck="deck"
            :index="index"
            :total="srsStore.inactiveDecks.length"
            class="opacity-60"
            :class="{
              '!opacity-30': inactiveDragIndex === index,
              'border-purple-400 dark:border-purple-500': inactiveDropIndex === index && inactiveDragIndex !== index,
            }"
            @drag-start="inactivePointerDown($event, index)"
            @move="moveInactiveDeckTo(index, $event)"
            @edit="openEdit(deck)"
            @download="openDownload(deck)"
            @remove="confirmRemove(deck.userStudyDeckId, deckTitle(deck))"
          >
            <template #toggle>
              <Tooltip v-if="deck.deckType === StudyDeckType.Smart && !isPlus" content="An active Jiten+ subscription is needed" placement="top">
                <Button icon="pi pi-play" severity="success" text size="small" disabled />
              </Tooltip>
              <Tooltip v-else content="Activate" placement="top">
                <Button icon="pi pi-play" severity="success" text size="small" @click="srsStore.toggleDeckActive(deck.userStudyDeckId)" />
              </Tooltip>
            </template>
          </SrsStudyDeckRow>
        </div>
      </div>
    </template>

    <SrsAddDeckDialog v-model:visible="showAddDialog" :start-at="addStart" @smart="showSmartDialog = true" />
    <SrsAddDeckDialog v-model:visible="showEditDialog" :edit-deck="editingDeck" />
    <SrsSmartDeckDialog v-model:visible="showSmartDialog" />
    <MediaDeckDownloadDialog v-if="downloadDeck" v-model:visible="showDownloadDialog" :study-deck="downloadDeck" />

    <Teleport to="body">
      <div
        v-if="miniTooltip.visible"
        class="fixed z-50 px-2.5 py-1.5 rounded-md text-xs font-medium bg-gray-900 text-white dark:bg-gray-100 dark:text-gray-900 shadow-lg pointer-events-none whitespace-nowrap"
        :style="{ left: `${miniTooltip.x + 12}px`, top: `${miniTooltip.y - 32}px` }"
      >
        {{ miniTooltip.text }}
      </div>
    </Teleport>
  </div>
</template>
