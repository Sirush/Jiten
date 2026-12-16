<script setup lang="ts">
  import { Scatter } from 'vue-chartjs';
  import { Chart as ChartJS, LinearScale, LineElement, PointElement, Tooltip as ChartTooltip, type ChartData, type ChartOptions } from 'chart.js';
  import '~/utils/chartFont';
  import type { ProfileLadderPoint } from '~/types';
  import { formatDateShort, formatMonthShort } from '~/utils/dateFormat';
  import { difficultyNames, EXPERT_BAND, shelfDifficultyBand } from '~/utils/difficultyColours';
  import { rollingMedian } from '~/utils/rollingMedian';

  ChartJS.register(LinearScale, LineElement, PointElement, ChartTooltip);

  const props = withDefaults(defineProps<{ points: ProfileLadderPoint[]; trend?: boolean }>(), { trend: false });

  const AXIS = '#6b7280';
  const TREND = 'rgba(107, 114, 128, 0.85)';
  const DOTS = 0;
  const GRID = 'rgba(107, 114, 128, 0.15)';

  const { chartColour } = useDifficultyColours();
  const localiseTitle = useLocaliseTitle();

  const DAY = 86_400_000;
  const TOP = EXPERT_BAND + 1;
  const bandName = (difficulty: number) => difficultyNames[shelfDifficultyBand(difficulty)]!;
  const plotted = (difficulty: number) => Math.min(difficulty, TOP);
  /** Steps the date axis may use, in months; the smallest whose labels fit the chart's width wins. */
  const TICK_STEPS = [1, 2, 3, 6, 12, 24, 60];
  const MAX_TICKS = 6;
  /** Pixels the widest date label needs, and the room the difficulty names take beside the plot. */
  const TICK_WIDTH = 34;
  const Y_AXIS_WIDTH = 64;
  /** Dots closer than this share of the time span, at about the same difficulty, are nudged sideways so each stays hoverable. */
  const DODGE_SHARE = 0.015;
  const DODGE_DIFFICULTY = 0.2;

  /** Finish dates are bare days, so they are placed and labelled in UTC to keep a dot and its label on the same day everywhere. */
  const time = (p: ProfileLadderPoint) => new Date(`${p.finishedOn}T00:00:00Z`).getTime();

  const pointColour = (p: ProfileLadderPoint) => chartColour(Math.min(p.difficulty, TOP - 0.01));
  const seriesName = (p: ProfileLadderPoint) =>
    p.title ? localiseTitle({ originalTitle: p.title, romajiTitle: p.romajiTitle, englishTitle: p.englishTitle }) : '';
  const finishedLabel = (p: ProfileLadderPoint) => formatDateShort(time(p), { utc: true });

  /** Set by the title callback, which Chart.js runs before the labels of the same tooltip. */
  let hovered: ProfileLadderPoint[] = [];

  /** The value every hovered dot has in common, so the tooltip states it once in its title; null when they differ. */
  function shared(points: ProfileLadderPoint[], value: (p: ProfileLadderPoint) => string): string | null {
    const first = points[0] ? value(points[0]) : '';
    return points.every((p) => value(p) === first) ? first : null;
  }

  const range = computed(() => {
    const times = props.points.map(time);
    if (!times.length) return { min: 0, max: DAY };
    const first = Math.min(...times);
    const last = Math.max(...times);
    const pad = Math.max(30 * DAY, (last - first) * 0.04);
    return { min: first - pad, max: last + pad };
  });

  const positions = computed(() => {
    const threshold = (range.value.max - range.value.min) * DODGE_SHARE;
    const placed: { x: number; y: number }[] = [];
    for (const p of props.points) {
      const t = time(p);
      let x = t;
      for (let k = 1; placed.some((q) => Math.abs(q.x - x) < threshold && Math.abs(q.y - plotted(p.difficulty)) < DODGE_DIFFICULTY); k++)
        x = t + (k % 2 ? 1 : -1) * Math.ceil(k / 2) * threshold;
      placed.push({ x, y: plotted(p.difficulty) });
    }
    return placed;
  });

  function tickStep(chartWidth: number) {
    const months = (range.value.max - range.value.min) / (30.44 * DAY);
    const fitting = Math.min(MAX_TICKS, Math.max(2, Math.floor((chartWidth - Y_AXIS_WIDTH) / TICK_WIDTH)));
    return TICK_STEPS.find((step) => months / step <= fitting) ?? TICK_STEPS[TICK_STEPS.length - 1]!;
  }

  /** Month starts whose month count is a multiple of the step, so labels fall on January, July and so on rather than wherever the data begins. */
  function buildTicks(min: number, max: number, step: number) {
    const start = new Date(min);
    const ticks: { value: number }[] = [];
    for (let index = Math.ceil((start.getUTCFullYear() * 12 + start.getUTCMonth()) / step) * step; ; index += step) {
      const value = Date.UTC(Math.floor(index / 12), index % 12, 1);
      if (value > max) break;
      if (value >= min) ticks.push({ value });
    }
    return ticks;
  }

  /** The year goes on a second line, under the first label and each January, so month labels stay narrow. */
  function tickLabel(value: number, index: number, step: number): string | string[] {
    const date = new Date(value);
    const year = String(date.getUTCFullYear());
    if (step >= 12) return year;
    const month = formatMonthShort(value, { utc: true });
    return index === 0 || date.getUTCMonth() === 0 ? [month, year] : month;
  }

  const trendLine = computed(() => {
    if (!props.trend) return [];
    const medians = rollingMedian(props.points.map((p) => plotted(p.difficulty)));
    return props.points.map((p, i) => ({ x: time(p), y: medians[i]! }));
  });

  const chartData = computed<ChartData<'scatter'>>(() => ({
    datasets: [
      {
        data: positions.value,
        pointBackgroundColor: props.points.map(pointColour),
        pointBorderColor: 'rgba(255,255,255,0.9)',
        pointBorderWidth: 1.5,
        pointRadius: 5,
        pointHoverRadius: 7,
        pointHitRadius: 10,
        order: 0,
      },
      {
        data: trendLine.value,
        showLine: true,
        borderColor: TREND,
        borderWidth: 2,
        cubicInterpolationMode: 'monotone',
        pointRadius: 0,
        pointHoverRadius: 0,
        pointHitRadius: 0,
        order: 1,
      },
    ],
  }));

  const dotUnder = (elements: { datasetIndex: number; index: number }[]) => elements.find((e) => e.datasetIndex === DOTS);

  const options = computed<ChartOptions<'scatter'>>(() => ({
    responsive: true,
    maintainAspectRatio: false,
    animation: false,
    layout: { padding: { top: 8 } },
    plugins: {
      legend: { display: false },
      tooltip: {
        padding: 10,
        bodySpacing: 4,
        titleMarginBottom: 6,
        boxPadding: 4,
        usePointStyle: true,
        filter: (item) => item.datasetIndex === DOTS,
        itemSort: (a, b) => (props.points[a.dataIndex]!.volumeTitle ?? '').localeCompare(props.points[b.dataIndex]!.volumeTitle ?? '', undefined, { numeric: true }),
        callbacks: {
          title: (items) => {
            hovered = items.map((item) => props.points[item.dataIndex]!);
            const series = shared(hovered, seriesName);
            const finished = shared(hovered, finishedLabel);
            return [series, finished && `Finished ${finished}`].filter((line): line is string => !!line);
          },
          label: (item) => {
            const p = props.points[item.dataIndex]!;
            const name = [shared(hovered, seriesName) ? null : seriesName(p), p.volumeTitle].filter(Boolean).join(', ');
            const difficulty = `${bandName(p.difficulty)} (${p.difficulty.toFixed(1)})`;
            const detail = shared(hovered, finishedLabel) ? difficulty : `${difficulty}, finished ${finishedLabel(p)}`;
            return name ? `${name}: ${detail}` : detail;
          },
          labelPointStyle: () => ({ pointStyle: 'circle', rotation: 0 }),
          labelColor: (item) => {
            const colour = pointColour(props.points[item.dataIndex]!);
            return { backgroundColor: colour, borderColor: colour };
          },
        },
      },
    },
    scales: {
      x: {
        type: 'linear',
        min: range.value.min,
        max: range.value.max,
        afterBuildTicks: (axis) => {
          axis.ticks = buildTicks(axis.min, axis.max, tickStep(axis.chart.width));
        },
        ticks: {
          color: AXIS,
          autoSkip: false,
          maxRotation: 0,
          callback(v, index) {
            return tickLabel(Number(v), index, tickStep(this.chart.width));
          },
        },
        grid: { color: GRID },
      },
      y: {
        min: 0,
        max: TOP,
        afterBuildTicks: (axis) => {
          axis.ticks = Array.from({ length: TOP * 2 + 1 }, (_, i) => ({ value: i / 2 }));
        },
        ticks: {
          color: AXIS,
          autoSkip: false,
          callback: (v) => (Number.isInteger(Number(v)) ? '' : bandName(Number(v))),
        },
        grid: {
          color: (ctx) => (Number.isInteger(ctx.tick.value) ? GRID : 'transparent'),
          drawTicks: false,
        },
      },
    },
    onClick: (_event, elements) => {
      const dot = dotUnder(elements);
      const deckId = dot ? props.points[dot.index]!.deckId : null;
      if (deckId) navigateTo(`/decks/media/${deckId}/detail`);
    },
    onHover: (event, elements) => {
      const target = event.native?.target as HTMLElement | undefined;
      const dot = dotUnder(elements);
      if (target) target.style.cursor = dot && props.points[dot.index]!.deckId ? 'pointer' : 'default';
    },
  }));
</script>

<template>
  <div
    class="h-64"
    role="img"
    :aria-label="`Difficulty of ${points.length} finished ${points.some((p) => p.isVolume) ? 'titles and volumes' : 'titles'} over time${trend ? ', with a trend line' : ''}`"
  >
    <Scatter :data="chartData" :options="options" />
  </div>
</template>
