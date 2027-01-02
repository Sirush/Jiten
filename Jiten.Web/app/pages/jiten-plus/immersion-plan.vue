<script setup lang="ts">
  import { formatNumber } from '~/utils/formatNumber';
  import { ref, computed, watch, onBeforeUnmount } from 'vue';
  import { debounce } from 'perfect-debounce';
  import Card from 'primevue/card';
  import Button from 'primevue/button';
  import InputText from 'primevue/inputtext';
  import InputNumber from 'primevue/inputnumber';
  import Slider from 'primevue/slider';
  import MultiSelect from 'primevue/multiselect';
  import AutoComplete from 'primevue/autocomplete';
  import type { AutoCompleteCompleteEvent } from 'primevue/autocomplete';
  import SelectButton from 'primevue/selectbutton';
  import Checkbox from 'primevue/checkbox';
  import Dialog from 'primevue/dialog';
  import Menu from 'primevue/menu';
  import Message from 'primevue/message';
  import Skeleton from 'primevue/skeleton';
  import { useToast } from 'primevue/usetoast';
  import { useConfirm } from 'primevue/useconfirm';
  import { useAuthStore } from '~/stores/authStore';
  import { useSrsStore } from '~/stores/srsStore';
  import { buildPlanStudyBatch, isDeckStudied, planStepsToAdd } from '~/utils/planStudyBatch';
  import { useJitenStore } from '~/stores/jitenStore';
  import { useLocaliseTitle } from '~/composables/useLocaliseTitle';
  import { MediaType, type MediaSuggestion } from '~/types';
  import { getMediaTypeText } from '~/utils/mediaTypeMapper';
  import { extractApiError } from '~/utils/toast';
  import { createBitmapLoader, drawCoverImage, fitCanvasText, saveCanvasPng } from '~/utils/imageExport';
  import { coverUrl } from '~/utils/coverImage';
  import DifficultyDisplay from '~/components/DifficultyDisplay.vue';
  import { difficultyNames } from '~/utils/difficultyColours';

  const wordRankLabel = useWordRankLabel();

  definePageMeta({ middleware: ['auth'] });
  useHead({ title: 'Immersion Plans' });

  const { $api } = useNuxtApp();
  const toast = useToast();
  const confirm = useConfirm();
  const { isPlus, limits } = useJitenPlus();
  const auth = useAuthStore();
  const store = useJitenStore();
  const srsStore = useSrsStore();

  // ---- Types --------------------------------------------------------------

  interface RoadmapWord {
    wordId: number;
    readingIndex: number;
    text: string;
    reading: string;
    occurrences: number;
    frequencyRank: number;
  }

  interface FrequencyBands {
    band0To3k: number;
    band3kTo10k: number;
    band10kTo25k: number;
    band25kTo50k: number;
    band50kTo80k: number;
    band80kPlus: number;
    unranked: number;
  }

  interface RoadmapStep {
    index: number;
    deckId: number;
    title: string;
    romajiTitle: string | null;
    englishTitle: string | null;
    coverName: string | null;
    mediaType: number;
    genres: number[];
    difficulty: number;
    adjustedDifficulty?: number | null;
    coverage: number;
    newWords: number;
    goalNewWords: number | null;
    wordCount: number;
    characterCount: number;
    speechDuration: number;
    frequencyBands: FrequencyBands;
    // Packed (wordId, readingIndex) keys; text/reading/rank fetched on demand when the step is expanded.
    words: number[];
    goalCoverageAfter: number | null;
  }

  interface RoadmapDrill {
    deckId: number;
    title: string;
    romajiTitle?: string | null;
    englishTitle?: string | null;
    coverage: number;
    wordsNeeded: number;
    words: RoadmapWord[];
  }

  interface RoadmapGoal {
    deckId: number;
    title: string;
    romajiTitle: string | null;
    englishTitle: string | null;
    coverName: string | null;
    mediaType: number;
    difficulty: number;
    adjustedDifficulty?: number | null;
    wordCount: number;
    coverage: number;
    reached: boolean;
    wordsRemaining: number;
  }

  interface RoadmapPayload {
    steps: RoadmapStep[];
    drill: RoadmapDrill | null;
    goalReached: boolean;
    goalCeilingReached: boolean;
    goalCoverageFinal: number | null;
    goalWordsRemaining: number | null;
    goalWordsAtStart: number | null;
    totalNewWords: number;
    totalGoalNewWords: number | null;
    goal: RoadmapGoal | null;
  }

  interface RoadmapDefinition {
    mediaTypes: number[];
    genresInclude: number[];
    genresExclude: number[];
    tagsInclude: number[];
    tagsExclude: number[];
    yearFrom: number | null;
    yearTo: number | null;
    maxHoursPerTitle: number | null;
    readingSpeeds: number[] | null;
    showsDifficultyMin: number | null;
    showsDifficultyMax: number | null;
    novelsDifficultyMin: number | null;
    novelsDifficultyMax: number | null;
    comprehensionFloor: number;
    comfortTarget: number;
    goalComprehensionTarget: number;
    includeLearningWords: boolean;
    acquisitionThreshold: number;
    steps: number;
    goalSteps: number;
    preference: 'efficiency' | 'volume';
    candidateMode: CandidateMode;
    contentSimilarity: number;
    includeAdultOnly: boolean;
    adultOnlyExclusive: boolean;
  }

  interface Roadmap {
    id: number;
    name: string;
    mode: 'discovery' | 'goal';
    goalDeckId: number | null;
    status: 'pending' | 'generating' | 'ready' | 'failed';
    failureReason: string | null;
    stepCount: number;
    candidateCount: number;
    createdAt: string;
    generatedAt: string | null;
    swappedCount: number;
    payload: RoadmapPayload | null;
    definition: RoadmapDefinition;
  }

  // ---- Builder state ------------------------------------------------------

  type Mode = 'discovery' | 'goal';
  type CandidateMode = 'listonly' | 'seeded' | 'catalogwide';
  const modeOptions = [
    { label: 'Next picks', value: 'discovery' as Mode },
    { label: 'Reach a title', value: 'goal' as Mode },
  ];
  const mode = ref<Mode>('discovery');
  const name = ref('');

  const mediaTypes = ref<number[]>([]);
  const showsDifficulty = ref<[number, number]>([0, 5]);
  const novelsDifficulty = ref<[number, number]>([0, 5]);
  // [hard floor, comfort target] — never suggest below the first, prefer at or above the second.
  const comprehension = ref<[number, number]>([80, 90]);
  const countLearningWords = ref(true);
  const acquisitionThreshold = ref(12);
  const steps = ref(5);
  const MAX_GOAL_STEPS = 30;
  const goalSteps = ref(MAX_GOAL_STEPS);
  const preference = ref<'efficiency' | 'volume'>('efficiency');
  const candidateMode = ref<CandidateMode>('seeded');
  const DEFAULT_SIMILARITY = 1.5;
  const contentSimilarity = ref(DEFAULT_SIMILARITY);
  const includeAdultOnly = ref(false);
  const adultOnlyExclusive = ref(false);

  const genresInclude = ref<number[]>([]);
  const genresExclude = ref<number[]>([]);
  const tagsInclude = ref<number[]>([]);
  const tagsExclude = ref<number[]>([]);
  const currentYear = new Date().getFullYear();
  const yearFrom = ref<number | null>(null);
  const yearTo = ref<number | null>(null);
  const maxHours = ref<number | null>(null);

  const goalDeck = ref<MediaSuggestion | string | null>(null);
  const deckSuggestions = ref<MediaSuggestion[]>([]);
  // Goal mode only: how much of the goal title counts as "understanding it". Distinct from the comprehension
  // range below, which in goal mode only decides which stepping-stone titles are readable enough to suggest.
  const goalTarget = ref(95);

  const preferenceOptions = [
    { label: 'Words per hour', value: 'efficiency' },
    { label: 'Words per title', value: 'volume' },
  ];
  const candidateModeOptions = [
    { label: 'My list', value: 'listonly' },
    { label: 'List & similar', value: 'seeded' },
    { label: 'Everything', value: 'catalogwide' },
  ];

  const mediaTypeOptions = getListedMediaTypes()
    .map((v) => ({ name: getMediaTypeText(v), id: v }))
    .sort((a, b) => a.name.localeCompare(b.name));

  const AUDIO_VISUAL_TYPES = [MediaType.Anime, MediaType.Movie, MediaType.Drama, MediaType.Audio, MediaType.YouTube];

  // The two difficulty models are adapted to different training data, so a band is only meaningful
  // within its own family. Each slider is shown only when its family is actually in scope.
  const showsInScope = computed(() => mediaTypes.value.length === 0 || mediaTypes.value.some((t) => AUDIO_VISUAL_TYPES.includes(t)));
  const novelsInScope = computed(() => mediaTypes.value.length === 0 || mediaTypes.value.some((t) => !AUDIO_VISUAL_TYPES.includes(t)));

  const similarityLabel = computed(() => {
    const v = contentSimilarity.value;
    if (v <= -2) return 'Very different titles';
    if (v < -0.25) return 'Somewhat different titles';
    if (v <= 0.25) return 'No preference';
    if (v < 2) return 'Somewhat similar titles';
    return 'Very similar titles';
  });

  const coverageBasisOptions = [
    { label: 'Mature & young', value: true },
    { label: 'Mature only', value: false },
  ];

  // What each collapsed group is set to, so nothing that shapes the plan is out of sight.
  const filtersSummary = computed(() => {
    const parts: string[] = [];
    const [showsMin, showsMax] = showsDifficulty.value;
    const [novelsMin, novelsMax] = novelsDifficulty.value;
    if (showsInScope.value && (showsMin > 0 || showsMax < 5)) parts.push(`watching ${showsMin}-${showsMax}`);
    if (novelsInScope.value && (novelsMin > 0 || novelsMax < 5)) parts.push(`reading ${novelsMin}-${novelsMax}`);
    const difficulty = parts.length > 0 ? [`Difficulty: ${parts.join(', ')}`] : [];

    const others: string[] = [];
    if (yearFrom.value != null && yearTo.value != null) others.push(`${yearFrom.value}-${yearTo.value}`);
    else if (yearFrom.value != null) others.push(`From ${yearFrom.value}`);
    else if (yearTo.value != null) others.push(`Up to ${yearTo.value}`);

    const picked = genresInclude.value.length + genresExclude.value.length + tagsInclude.value.length + tagsExclude.value.length;
    if (picked > 0) others.push(`${picked} ${picked === 1 ? 'genre or tag' : 'genres & tags'}`);
    if (includeAdultOnly.value) others.push(adultOnlyExclusive.value ? 'Adult-only titles' : 'Adult-only titles included');

    return [...difficulty, ...others].join('; ') || 'None';
  });

  const wordsSummary = computed(
    () =>
      `${countLearningWords.value ? 'Mature & young words known' : 'Mature words known'}; new ones after ${acquisitionThreshold.value} occurrences; most per ${preference.value === 'efficiency' ? 'hour' : 'title'}`
  );

  // ---- Defaults -----------------------------------------------------------

  const suggestedShows = ref<[number, number]>([0, 5]);
  const suggestedNovels = ref<[number, number]>([0, 5]);
  const maxRoadmaps = ref(50);

  async function loadDefaults() {
    if (!isPlus.value) return;
    try {
      const res = await $api<{
        showsDifficultyMin: number | null;
        showsDifficultyMax: number | null;
        novelsDifficultyMin: number | null;
        novelsDifficultyMax: number | null;
        hasBands: boolean;
        maxRoadmaps: number;
      }>('roadmaps/defaults');

      if (res.showsDifficultyMin != null && res.showsDifficultyMax != null) suggestedShows.value = [res.showsDifficultyMin, res.showsDifficultyMax];
      if (res.novelsDifficultyMin != null && res.novelsDifficultyMax != null) suggestedNovels.value = [res.novelsDifficultyMin, res.novelsDifficultyMax];

      // A plan opened while this was loading has its own range.
      if (editingId.value === null) {
        showsDifficulty.value = [...suggestedShows.value];
        novelsDifficulty.value = [...suggestedNovels.value];
      }
      if (res.maxRoadmaps) maxRoadmaps.value = res.maxRoadmaps;
    } catch {
      // The full range stays in place, which only widens the search.
    }
  }

  const atCap = computed(() => roadmaps.value.length >= maxRoadmaps.value);

  // ---- Deck search (goal mode) -------------------------------------------

  async function searchDecks(event: AutoCompleteCompleteEvent) {
    if (!event.query || event.query.length < 2) {
      deckSuggestions.value = [];
      return;
    }
    try {
      const res = await $api<{ suggestions: MediaSuggestion[] }>('media-deck/search-suggestions', {
        query: { query: event.query, limit: 8 },
      });
      deckSuggestions.value = res.suggestions ?? [];
    } catch {
      deckSuggestions.value = [];
    }
  }

  const goalDeckId = computed(() => (goalDeck.value && typeof goalDeck.value !== 'string' ? goalDeck.value.deckId : null));

  // ---- Build & submit -----------------------------------------------------

  function buildDefinition() {
    const [showsMin, showsMax] = showsDifficulty.value;
    const [novelsMin, novelsMax] = novelsDifficulty.value;

    return {
      mediaTypes: mediaTypes.value,
      genresInclude: genresInclude.value,
      genresExclude: genresExclude.value,
      tagsInclude: tagsInclude.value,
      tagsExclude: tagsExclude.value,
      yearFrom: yearFrom.value,
      yearTo: yearTo.value,
      maxHoursPerTitle: maxHours.value,
      readingSpeeds: maxHours.value == null ? null : difficultyNames.map((_, band) => store.readingSpeedFor(band)),
      showsDifficultyMin: showsMin > 0 ? showsMin : null,
      showsDifficultyMax: showsMax < 5 ? showsMax : null,
      novelsDifficultyMin: novelsMin > 0 ? novelsMin : null,
      novelsDifficultyMax: novelsMax < 5 ? novelsMax : null,
      comprehensionFloor: comprehension.value[0] / 100,
      comfortTarget: comprehension.value[1] / 100,
      goalComprehensionTarget: goalTarget.value / 100,
      includeLearningWords: countLearningWords.value,
      acquisitionThreshold: acquisitionThreshold.value,
      steps: steps.value,
      goalSteps: goalSteps.value,
      preference: preference.value,
      candidateMode: candidateMode.value,
      contentSimilarity: contentSimilarity.value,
      includeAdultOnly: includeAdultOnly.value,
      adultOnlyExclusive: includeAdultOnly.value && adultOnlyExclusive.value,
    };
  }

  // ---- Live preview -------------------------------------------------------

  interface PlanPreview {
    matchingFilters: number;
    candidates: number;
    aboveFloor: number;
    aboveComfort: number;
    hasCoverageData: boolean;
    goalCoverage: number | null;
  }

  const preview = ref<PlanPreview | null>(null);
  const previewLoading = ref(false);

  const runPreview = debounce(async () => {
    previewLoading.value = true;
    try {
      preview.value = await $api<PlanPreview>('roadmaps/preview', {
        method: 'POST',
        body: buildDefinition(),
        query: mode.value === 'goal' && goalDeckId.value != null ? { goalDeckId: goalDeckId.value } : undefined,
      });
    } catch {
      preview.value = null;
    } finally {
      previewLoading.value = false;
    }
  }, 400);

  watch(
    [
      mediaTypes,
      showsDifficulty,
      novelsDifficulty,
      comprehension,
      countLearningWords,
      candidateMode,
      includeAdultOnly,
      adultOnlyExclusive,
      contentSimilarity,
      genresInclude,
      genresExclude,
      tagsInclude,
      tagsExclude,
      yearFrom,
      yearTo,
      maxHours,
      mode,
      goalDeckId,
    ],
    () => {
      if (isPlus.value) runPreview();
    },
    { deep: true }
  );

  // Below this the search is picking whatever fits rather than the best of several, and swapping a step
  // (which bars that title for good) starts running out of replacements.
  const HEALTHY_POOL = 50;

  // Counts come from precomputed coverage, which is all zeroes until a user's first computation run — that
  // would read as "nothing is readable" when the truth is simply not known yet.
  const previewWarning = computed(() => {
    const p = preview.value;
    if (!p) return null;
    if (mode.value === 'goal' && p.goalCoverage != null && p.goalCoverage * 100 >= goalTarget.value) return null;

    const wantedTitles = mode.value === 'goal' ? goalSteps.value : steps.value;

    const listOnly = candidateMode.value === 'listonly';
    if (p.candidates === 0) return listOnly ? 'No title marked Planning matches these filters.' : 'No title matches these filters.';

    if (!p.hasCoverageData || p.aboveFloor >= (listOnly ? wantedTitles : HEALTHY_POOL)) return null;

    const floor = comprehension.value[0];
    return listOnly
      ? `${p.aboveFloor === 0 ? 'None' : `Only ${formatNumber(p.aboveFloor)}`} of the ${formatNumber(p.candidates)} matching titles on your list ${p.aboveFloor === 1 ? 'is' : 'are'} at ${floor}% or above. Lower the minimum or include similar titles for a fuller plan.`
      : `Only ${formatNumber(p.aboveFloor)} ${p.aboveFloor === 1 ? 'title is' : 'titles are'} at ${floor}% or above. Lower the minimum or widen the filters for a better plan.`;
  });

  const previewSummary = computed(() => {
    const p = preview.value;
    if (!p || !p.hasCoverageData || previewWarning.value) return null;
    return `${formatNumber(p.aboveFloor)} of ${formatNumber(p.candidates)} matching titles are at ${comprehension.value[0]}% or above, ${formatNumber(p.aboveComfort)} at ${comprehension.value[1]}% or above.`;
  });

  const creating = ref(false);

  // Null while composing a new plan; set to a plan's id when its settings are loaded in for editing.
  const editingId = ref<number | null>(null);

  const canSubmit = computed(() => mode.value !== 'goal' || goalDeckId.value != null);

  const MAX_NAME_LENGTH = 100;

  const defaultName = computed(() => {
    if (mode.value === 'goal') return goalDeckId.value != null ? `Path to ${goalTitleText.value}`.slice(0, MAX_NAME_LENGTH) : 'Path to a title';
    const types = mediaTypes.value.map((t) => getMediaTypeText(t)).join(', ');
    return (types ? `Next picks: ${types}` : 'Next picks').slice(0, MAX_NAME_LENGTH);
  });
  const planName = computed(() => name.value.trim() || defaultName.value);

  async function create() {
    if (!canSubmit.value) return;
    creating.value = true;
    try {
      const created = await $api<Roadmap>('roadmaps', {
        method: 'POST',
        body: {
          name: planName.value,
          mode: mode.value,
          goalDeckId: goalDeckId.value,
          definition: buildDefinition(),
        },
      });
      name.value = created.name;
      builderOpen.value = false;
      roadmaps.value = [created, ...roadmaps.value];
      activeId.value = created.id;

      // Stay on the plan that was just made, with the settings it was made from: the next thing a user does
      // is tweak and rebuild. The builder state is kept as typed rather than reloaded from the created DTO,
      // so the goal title stays resolved while the plan is still generating and has no payload to read it from.
      editingId.value = created.id;

      ensurePolling();
    } catch (e) {
      toast.add({ severity: 'error', summary: "Couldn't make the plan", detail: extractApiError(e, 'Something went wrong.'), life: 6000 });
    } finally {
      creating.value = false;
    }
  }

  // ---- Edit an existing plan ---------------------------------------------

  // Below the two-column breakpoint the form would push the plan itself off the screen, so it opens on demand.
  const builderOpen = ref(false);
  const builderEl = ref<HTMLElement | null>(null);

  async function showBuilder() {
    builderOpen.value = true;
    await nextTick();
    builderEl.value?.scrollIntoView({ block: 'start' });
  }

  function startNewPlan() {
    resetBuilder();
    showBuilder();
  }

  function editPlan(roadmap: Roadmap) {
    loadDefinitionIntoBuilder(roadmap);
    showBuilder();
  }

  function resetBuilder() {
    editingId.value = null;
    mode.value = 'discovery';
    name.value = '';
    mediaTypes.value = [];
    showsDifficulty.value = [...suggestedShows.value];
    novelsDifficulty.value = [...suggestedNovels.value];
    comprehension.value = [80, 90];
    goalTarget.value = 95;
    countLearningWords.value = true;
    acquisitionThreshold.value = 12;
    steps.value = 5;
    goalSteps.value = 30;
    preference.value = 'efficiency';
    candidateMode.value = 'seeded';
    contentSimilarity.value = DEFAULT_SIMILARITY;
    includeAdultOnly.value = false;
    adultOnlyExclusive.value = false;
    goalDeck.value = null;
    genresInclude.value = [];
    genresExclude.value = [];
    tagsInclude.value = [];
    tagsExclude.value = [];
    yearFrom.value = null;
    yearTo.value = null;
    maxHours.value = null;
  }

  // The goal title isn't in the definition; it's resolved from the loaded plan's payload.
  function goalSuggestionFromPayload(): MediaSuggestion | null {
    const g = activeDetail.value?.payload?.goal;
    if (!g) return null;
    return {
      deckId: g.deckId,
      originalTitle: g.title,
      romajiTitle: g.romajiTitle ?? undefined,
      englishTitle: g.englishTitle ?? undefined,
      mediaType: g.mediaType,
      coverName: g.coverName ?? '',
    };
  }

  function loadDefinitionIntoBuilder(roadmap: Roadmap) {
    editingId.value = roadmap.id;
    const d = roadmap.definition;
    mode.value = roadmap.mode;
    name.value = roadmap.name;
    mediaTypes.value = [...d.mediaTypes];
    genresInclude.value = [...d.genresInclude];
    genresExclude.value = [...d.genresExclude];
    tagsInclude.value = [...d.tagsInclude];
    tagsExclude.value = [...d.tagsExclude];
    yearFrom.value = d.yearFrom;
    yearTo.value = d.yearTo;
    maxHours.value = d.maxHoursPerTitle;
    showsDifficulty.value = [d.showsDifficultyMin ?? 0, d.showsDifficultyMax ?? 5];
    novelsDifficulty.value = [d.novelsDifficultyMin ?? 0, d.novelsDifficultyMax ?? 5];
    comprehension.value = [Math.round(d.comprehensionFloor * 100), Math.round(d.comfortTarget * 100)];
    goalTarget.value = Math.round(d.goalComprehensionTarget * 100);
    countLearningWords.value = d.includeLearningWords;
    acquisitionThreshold.value = d.acquisitionThreshold;
    steps.value = d.steps;
    goalSteps.value = d.goalSteps ?? 30;
    preference.value = d.preference;
    candidateMode.value = d.candidateMode;
    contentSimilarity.value = d.contentSimilarity;
    includeAdultOnly.value = d.includeAdultOnly;
    adultOnlyExclusive.value = d.adultOnlyExclusive;
    goalDeck.value =
      roadmap.mode === 'goal'
        ? (goalSuggestionFromPayload() ?? (roadmap.goalDeckId != null ? { deckId: roadmap.goalDeckId, originalTitle: '', mediaType: 0 as MediaType, coverName: '' } : null))
        : null;
  }

  function selectPlan(roadmap: Roadmap) {
    activeId.value = roadmap.id;
    loadDefinitionIntoBuilder(roadmap);
  }

  async function saveAndRegenerate() {
    if (editingId.value == null || !canSubmit.value) return;
    creating.value = true;
    try {
      const updated = await $api<Roadmap>(`roadmaps/${editingId.value}`, {
        method: 'PUT',
        body: {
          name: planName.value,
          mode: mode.value,
          goalDeckId: goalDeckId.value,
          definition: buildDefinition(),
        },
      });
      name.value = updated.name;
      builderOpen.value = false;
      roadmaps.value = roadmaps.value.map((r) => (r.id === updated.id ? updated : r));
      const shown = activeDetail.value;
      const sameRoute = shown?.id === updated.id && shown.mode === updated.mode && shown.goalDeckId === updated.goalDeckId;
      activeDetail.value = { ...updated, payload: sameRoute ? shown.payload : null };
      ensurePolling();
      toast.add({ severity: 'success', summary: 'Plan updated', detail: 'It is being rebuilt with the new settings.', life: 4000 });
    } catch (e) {
      toast.add({ severity: 'error', summary: "Couldn't update the plan", detail: extractApiError(e, 'Something went wrong.'), life: 6000 });
    } finally {
      creating.value = false;
    }
  }

  // ---- Roadmap list -------------------------------------------------------

  const roadmaps = ref<Roadmap[]>([]);
  const activeId = ref<number | null>(null);
  const activeDetail = ref<Roadmap | null>(null);
  const listLoaded = ref(false);
  const loadingDetail = ref(false);

  async function loadList() {
    if (!auth.isAuthenticated) return;
    try {
      roadmaps.value = await $api<Roadmap[]>('roadmaps');
      if (activeId.value == null && roadmaps.value.length > 0) activeId.value = roadmaps.value[0]!.id;
      ensurePolling();
    } finally {
      listLoaded.value = true;
    }
  }

  async function loadDetail(id: number) {
    loadingDetail.value = true;
    expandedStep.value = null;
    stepWordsCache.value = {};
    try {
      activeDetail.value = await $api<Roadmap>(`roadmaps/${id}`);
    } catch {
      activeDetail.value = null;
    } finally {
      loadingDetail.value = false;
    }
  }

  watch(activeId, (id) => {
    activeDetail.value = null;
    if (id != null) loadDetail(id);
  });

  // When editing a goal plan, the goal title isn't in the definition — fill it from the payload once it loads,
  // unless the user has already picked a different title in the builder.
  watch(activeDetail, (detail) => {
    if (editingId.value == null || detail?.id !== editingId.value || detail.mode !== 'goal') return;
    const suggestion = goalSuggestionFromPayload();
    if (suggestion && (goalDeck.value == null || typeof goalDeck.value === 'string' || goalDeck.value.deckId === suggestion.deckId)) {
      goalDeck.value = suggestion;
    }
  });

  let pollTimer: ReturnType<typeof setInterval> | null = null;

  function ensurePolling() {
    const anyPending = roadmaps.value.some((r) => r.status === 'pending' || r.status === 'generating');
    if (anyPending && !pollTimer) {
      pollTimer = setInterval(refreshPending, 3000);
    } else if (!anyPending && pollTimer) {
      clearInterval(pollTimer);
      pollTimer = null;
    }
  }

  async function refreshPending() {
    const previous = new Map(roadmaps.value.map((r) => [r.id, r.status]));
    try {
      roadmaps.value = await $api<Roadmap[]>('roadmaps');
    } catch {
      return;
    }

    // Reload the open roadmap only when it actually finished, so polling never fights the detail view.
    const active = roadmaps.value.find((r) => r.id === activeId.value);
    if (active && previous.get(active.id) !== active.status && active.status === 'ready') {
      await loadDetail(active.id);
    }

    ensurePolling();
  }

  // ---- Step actions -------------------------------------------------------

  const swapping = ref<number | null>(null);

  async function swapStep(step: RoadmapStep) {
    if (activeId.value == null) return;
    swapping.value = step.index;
    try {
      await $api(`roadmaps/${activeId.value}/steps/${step.index}/swap`, { method: 'POST' });
      toast.add({
        severity: 'info',
        summary: 'Finding another title',
        detail: `${stepTitle(step)} will not come up again in this plan.`,
        life: 4000,
      });
      await refreshPending();
      ensurePolling();
    } catch (e) {
      toast.add({ severity: 'error', summary: "Couldn't replace the title", detail: extractApiError(e, 'Something went wrong.'), life: 6000 });
    } finally {
      swapping.value = null;
    }
  }

  async function resetSwaps() {
    if (activeId.value == null) return;
    try {
      await $api(`roadmaps/${activeId.value}/reset-swaps`, { method: 'POST' });
      await refreshPending();
      ensurePolling();
    } catch (e) {
      toast.add({ severity: 'error', summary: "Couldn't bring back the skipped titles", detail: extractApiError(e, 'Something went wrong.'), life: 6000 });
    }
  }

  async function regenerate(id: number) {
    try {
      await $api(`roadmaps/${id}/regenerate`, { method: 'POST' });
      await refreshPending();
      ensurePolling();
    } catch (e) {
      toast.add({ severity: 'error', summary: "Couldn't rebuild the plan", detail: extractApiError(e, 'Something went wrong.'), life: 6000 });
    }
  }

  // Array order is not meaningful in a definition (a multi-select emits selection order), so a comparison
  // that respects it would report edits the user never made.
  function comparableDefinition(definition: Record<string, unknown>): string {
    const normalised: Record<string, unknown> = {};
    for (const key of Object.keys(definition).sort()) {
      const value = definition[key];
      normalised[key] = Array.isArray(value) ? [...value].sort() : (value ?? null);
    }
    return JSON.stringify(normalised);
  }

  // Selecting a plan loads its settings into the builder, so the builder can hold edits the plan has not been
  // saved with. Regenerating from the stored definition would silently drop them.
  const builderDirty = computed(() => {
    const roadmap = roadmaps.value.find((r) => r.id === editingId.value);
    if (!roadmap) return false;

    if (planName.value !== roadmap.name) return true;
    if (mode.value !== roadmap.mode) return true;
    if ((goalDeckId.value ?? null) !== (roadmap.goalDeckId ?? null)) return true;

    // Reading speeds come from the display settings, so a difference there is not an edit made in this form.
    const { readingSpeeds: _, ...current } = buildDefinition() as Record<string, unknown>;
    const saved = Object.fromEntries(Object.keys(current).map((key) => [key, (roadmap.definition as unknown as Record<string, unknown>)[key] ?? null]));

    return comparableDefinition(current) !== comparableDefinition(saved);
  });

  function discardBuilderChanges() {
    const roadmap = roadmaps.value.find((r) => r.id === editingId.value);
    if (roadmap) loadDefinitionIntoBuilder(roadmap);
  }

  async function startOver(id: number) {
    if (editingId.value === id && builderDirty.value) {
      if (!canSubmit.value) {
        toast.add({
          severity: 'warn',
          summary: 'Finish your changes first',
          detail: 'Pick a target title.',
          life: 5000,
        });
        return;
      }
      await saveAndRegenerate();
      return;
    }
    await regenerate(id);
  }

  function confirmDelete(roadmap: Roadmap) {
    confirm.require({
      message: `Delete "${roadmap.name}"? This can't be undone.`,
      header: 'Delete plan',
      icon: 'pi pi-exclamation-triangle',
      acceptClass: 'p-button-danger',
      acceptLabel: 'Delete',
      rejectLabel: 'Cancel',
      rejectClass: 'p-button-secondary p-button-text',
      accept: async () => {
        try {
          await $api(`roadmaps/${roadmap.id}`, { method: 'DELETE' });
          roadmaps.value = roadmaps.value.filter((r) => r.id !== roadmap.id);
          if (editingId.value === roadmap.id) resetBuilder();
          if (activeId.value === roadmap.id) {
            activeId.value = roadmaps.value[0]?.id ?? null;
          }
        } catch (e) {
          toast.add({ severity: 'error', summary: "Couldn't delete", detail: extractApiError(e, 'Something went wrong.'), life: 6000 });
        }
      },
    });
  }

  // ---- Display helpers ----------------------------------------------------

  const localiseTitle = useLocaliseTitle();

  function deckOptionLabel(option: MediaSuggestion): string {
    return localiseTitle(option);
  }

  const goalTitleText = computed(() => (goalDeck.value && typeof goalDeck.value !== 'string' ? localiseTitle(goalDeck.value) : 'the title'));

  // Comes from the precomputed coverage chunks the preview reads, so it can differ by a fraction of a percent
  // from the figure the generated plan reports off the live known-word walk.
  const goalCurrentCoverage = computed(() => (mode.value === 'goal' && goalDeckId.value != null ? (preview.value?.goalCoverage ?? null) : null));

  function stepTitle(step: RoadmapStep): string {
    return localiseTitle({
      originalTitle: step.title,
      romajiTitle: step.romajiTitle,
      englishTitle: step.englishTitle,
    });
  }

  function drillTitle(drill: RoadmapDrill): string {
    return localiseTitle({ originalTitle: drill.title, romajiTitle: drill.romajiTitle, englishTitle: drill.englishTitle });
  }

  function goalCardTitle(goal: RoadmapGoal): string {
    return localiseTitle({
      originalTitle: goal.title,
      romajiTitle: goal.romajiTitle,
      englishTitle: goal.englishTitle,
    });
  }

  function pct(value: number): string {
    return `${(value * 100).toFixed(1)}%`;
  }

  const bandDefs: { key: keyof FrequencyBands; label: string; cls: string }[] = [
    { key: 'band0To3k', label: 'Top 3k', cls: 'bg-green-500' },
    { key: 'band3kTo10k', label: '3k-10k', cls: 'bg-emerald-400' },
    { key: 'band10kTo25k', label: '10k-25k', cls: 'bg-cyan-400' },
    { key: 'band25kTo50k', label: '25k-50k', cls: 'bg-amber-400' },
    { key: 'band50kTo80k', label: '50k-80k', cls: 'bg-orange-400' },
    { key: 'band80kPlus', label: '80k+', cls: 'bg-red-400' },
    { key: 'unranked', label: 'No data', cls: 'bg-surface-400' },
  ];

  // "Common, everyday" runs to roughly the top 10k ranks in this corpus.
  function usefulShare(bands: FrequencyBands): number {
    const total = bandTotal(bands);
    if (total === 0) return 0;
    return (bands.band0To3k + bands.band3kTo10k) / total;
  }

  function bandTotal(bands: FrequencyBands): number {
    return bandDefs.reduce((sum, b) => sum + bands[b.key], 0);
  }

  // Which step's word list is expanded. Only one open at a time keeps the page from becoming a wall of words.
  const expandedStep = ref<number | null>(null);

  // Step word lists are stored as bare keys; their text/reading/rank load on demand the first time a step is
  // expanded, cached by step index. Cleared in loadDetail whenever the payload is (re)loaded.
  type StepWordsState = { status: 'loading' | 'error' } | { status: 'ready'; words: RoadmapWord[] };
  const stepWordsCache = ref<Record<number, StepWordsState>>({});

  async function loadStepWords(index: number) {
    if (activeId.value == null) return;
    const existing = stepWordsCache.value[index]?.status;
    if (existing === 'loading' || existing === 'ready') return;
    stepWordsCache.value = { ...stepWordsCache.value, [index]: { status: 'loading' } };
    try {
      const res = await $api<{ words: RoadmapWord[] }>(`roadmaps/${activeId.value}/steps/${index}/words`);
      stepWordsCache.value = { ...stepWordsCache.value, [index]: { status: 'ready', words: res.words ?? [] } };
    } catch {
      stepWordsCache.value = { ...stepWordsCache.value, [index]: { status: 'error' } };
    }
  }

  function toggleWords(index: number) {
    if (expandedStep.value === index) {
      expandedStep.value = null;
      return;
    }
    expandedStep.value = index;
    loadStepWords(index);
  }

  function stepWordsStatus(index: number): 'loading' | 'error' | 'ready' | null {
    return stepWordsCache.value[index]?.status ?? null;
  }

  function stepWords(index: number): RoadmapWord[] {
    const state = stepWordsCache.value[index];
    return state?.status === 'ready' ? state.words : [];
  }

  const activeRoadmap = computed(() => roadmaps.value.find((r) => r.id === activeId.value) ?? null);
  const activePayload = computed(() => {
    const payload = activeDetail.value?.payload ?? null;
    // A plan on its first run is served with an empty payload, which would read as a finished plan that found nothing.
    if ((activeBusy.value || loadingDetail.value) && payload && payload.steps.length === 0 && !payload.drill) return null;
    return payload;
  });
  const activeGoalTitle = computed(() => (activePayload.value?.goal ? goalCardTitle(activePayload.value.goal) : 'the target'));

  // The step budget is only the culprit when the plan used all of it.
  const shortfallAdvice = computed(() => {
    const definition = activeRoadmap.value?.definition;
    if (!definition || planSteps.value.length < definition.goalSteps) return 'Lower the minimum coverage of each title or widen the filters to find more titles.';
    return definition.goalSteps < MAX_GOAL_STEPS
      ? 'Raise the maximum number of titles, or lower the target coverage.'
      : 'Lower the target coverage, or allow longer titles, which teach more words each.';
  });

  // How much media the plan actually is. Audio-visual steps are timed by their speech duration and everything
  // else by the user's reading speed, matching how a deck card states its own duration.
  const planTotals = computed(() => {
    let characters = 0;
    let hours = 0;
    for (const step of activePayload.value?.steps ?? []) {
      characters += step.characterCount ?? 0;
      if (step.speechDuration > 0) hours += step.speechDuration / 3_600_000;
      else if (step.characterCount > 0) hours += step.characterCount / store.readingSpeedFor(step.adjustedDifficulty ?? step.difficulty);
    }
    return { characters, hours };
  });

  const readingSpeedPhrase = computed(() =>
    store.readingSpeedByDifficulty
      ? 'your reading speed for each title\'s difficulty'
      : `${formatNumber(store.readingSpeed)} characters per hour`
  );

  const candidateModeTip = computed(() =>
    [
      '**My list:** titles marked Planning',
      `**List & similar:** also titles like the ones already started${mode.value === 'goal' ? ' or the target' : ''}`,
      '**Everything:** any title on Jiten',
      '',
      'Titles already started, finished, dropped, or ignored are never suggested.',
    ].join('\n')
  );
  const comprehensionTip = [
    'Words already known when starting a title.',
    '',
    '**Left handle:** the minimum',
    '**Right handle:** the preferred level. Titles below it must teach a lot more to be picked.',
  ].join('\n');
  const coverageBasisTip = ['**Mature & young:** every learned word', '**Mature only:** well-known words only'].join('\n');
  const tasteTip = [
    'Compares words, genres, tags, and media type with the titles already started or finished.',
    '**Different:** also picks titles that List & similar leaves out',
  ].join('\n');
  const preferenceTip = ['**Words per hour:** favours shorter titles', '**Words per title:** favours longer titles'].join('\n');
  const timingTip = computed(() => [`**Reading:** ${readingSpeedPhrase.value}`, '**Anime, movies, drama, and audio:** speech time only'].join('\n'));
  const maxLengthTip = computed(() => `Skips longer titles${mode.value === 'goal' ? ', except the target' : ''}.\n\n${timingTip.value}`);
  const timeTip = computed(() => `${timingTip.value}\n\nReading speed can be changed in the display settings.`);

  function stepHours(step: RoadmapStep): number {
    if (step.speechDuration > 0) return step.speechDuration / 3_600_000;
    return step.characterCount > 0 ? step.characterCount / store.readingSpeedFor(step.adjustedDifficulty ?? step.difficulty) : 0;
  }

  function formatHours(hours: number): string {
    if (hours <= 0) return '0 min';
    if (hours < 1) return `${Math.round(hours * 60)} min`;
    if (hours < 10) {
      const whole = Math.floor(hours);
      const minutes = Math.round((hours - whole) * 60);
      return minutes === 0 ? `${whole} h` : `${whole} h ${minutes} min`;
    }
    return `${formatNumber(Math.round(hours))} h`;
  }

  // ---- Export as image ----------------------------------------------------

  const isExporting = ref(false);
  const loadExportBitmap = createBitmapLoader();

  const EXPORT_LIGHT = {
    bg: '#ffffff',
    card: '#f4f5f7',
    text: '#1f2937',
    sub: '#6b7280',
    foot: '#9ca3af',
    brand: '#9333ea',
    words: '#16a34a',
    goal: '#d97706',
    goalBg: '#fffbeb',
    onAccent: '#ffffff',
  };
  const EXPORT_DARK = {
    bg: '#18181b',
    card: '#27272a',
    text: '#e5e7eb',
    sub: '#a1a1aa',
    foot: '#71717a',
    brand: '#c084fc',
    words: '#4ade80',
    goal: '#fbbf24',
    goalBg: '#2c2410',
    onAccent: '#18181b',
  };

  // Layout constants (CSS px; the canvas is scaled by EXPORT_SCALE for crispness).
  const EXPORT_SCALE = 2;
  const EXPORT_W = 640;
  const EXPORT_PAD = 28;
  const EXPORT_INNER = EXPORT_W - EXPORT_PAD * 2;
  const EXPORT_ROW_H = 58;
  const EXPORT_ROW_GAP = 10;
  const EXPORT_COVER_W = 34;
  const EXPORT_COVER_H = 46;

  function drawExportFlag(ctx: CanvasRenderingContext2D, cx: number, cy: number, size: number) {
    ctx.fillRect(cx - 1, cy - size, 2, size * 2);
    ctx.beginPath();
    ctx.moveTo(cx + 1, cy - size);
    ctx.lineTo(cx + 1 + size * 1.3, cy - size * 0.45);
    ctx.lineTo(cx + 1, cy + size * 0.1);
    ctx.closePath();
    ctx.fill();
  }

  async function exportPng() {
    const roadmap = activeRoadmap.value;
    const payload = activePayload.value;
    if (!roadmap || !payload || payload.steps.length === 0) return;

    const pal = document.documentElement.classList.contains('dark-mode') ? EXPORT_DARK : EXPORT_LIGHT;
    isExporting.value = true;
    try {
      const exportSteps = payload.steps;
      const goal = payload.goal;

      const [stepBitmaps, goalBitmap, logoBitmap] = await Promise.all([
        Promise.all(exportSteps.map((s) => loadExportBitmap(coverUrl(s.coverName, 'lg')))),
        goal ? loadExportBitmap(coverUrl(goal.coverName, 'lg')) : Promise.resolve<ImageBitmap | null>(null),
        loadExportBitmap('/favicon-96x96.png'),
        document.fonts.ready,
      ]);

      const headerH = 88;
      const footH = 30;
      const rowsH = exportSteps.length * EXPORT_ROW_H + (exportSteps.length - 1) * EXPORT_ROW_GAP;
      const goalH = goal ? EXPORT_ROW_GAP + EXPORT_ROW_H : 0;
      const H = EXPORT_PAD + headerH + rowsH + goalH + footH + EXPORT_PAD;

      const canvas = document.createElement('canvas');
      canvas.width = EXPORT_W * EXPORT_SCALE;
      canvas.height = Math.ceil(H) * EXPORT_SCALE;
      const ctx = canvas.getContext('2d')!;
      ctx.scale(EXPORT_SCALE, EXPORT_SCALE);
      ctx.textBaseline = 'alphabetic';
      ctx.imageSmoothingQuality = 'high';
      const FONT = '"Noto Sans JP", sans-serif';
      const ls = (v: number) => {
        (ctx as CanvasRenderingContext2D & { letterSpacing: string }).letterSpacing = `${v}px`;
      };

      ctx.fillStyle = pal.bg;
      ctx.fillRect(0, 0, EXPORT_W, H);

      let y = EXPORT_PAD;

      // Header: kicker + plan name + totals (left), logo + brand (right)
      ctx.font = `800 16px ${FONT}`;
      const brand = 'jiten.moe';
      const brandW = ctx.measureText(brand).width;
      const logoSize = 22;
      if (logoBitmap) {
        drawCoverImage(ctx, logoBitmap, EXPORT_W - EXPORT_PAD - brandW - 8 - logoSize, y - 4, logoSize, logoSize, pal.brand);
      }
      ctx.fillStyle = pal.brand;
      ctx.textAlign = 'right';
      ctx.fillText(brand, EXPORT_W - EXPORT_PAD, y + 12);
      ctx.textAlign = 'left';

      ctx.font = `700 12px ${FONT}`;
      ctx.fillStyle = pal.brand;
      ls(1.5);
      ctx.fillText('IMMERSION PLAN', EXPORT_PAD, y + 12);
      ls(0);

      ctx.font = `800 26px ${FONT}`;
      ctx.fillStyle = pal.text;
      ctx.fillText(fitCanvasText(ctx, roadmap.name, EXPORT_INNER), EXPORT_PAD, y + 44);

      const totals = [`${exportSteps.length} ${exportSteps.length === 1 ? 'title' : 'titles'}`, `${formatNumber(payload.totalNewWords)} new words`];
      if (payload.totalGoalNewWords != null) {
        totals.push(`${formatNumber(payload.totalGoalNewWords)} your goal uses`);
      }
      if (planTotals.value.hours > 0) totals.push(formatHours(planTotals.value.hours));
      ctx.font = `500 14px ${FONT}`;
      ctx.fillStyle = pal.sub;
      ctx.fillText(totals.join('  ·  '), EXPORT_PAD, y + 68);
      y += headerH;

      // Step cards
      exportSteps.forEach((step, i) => {
        ctx.beginPath();
        ctx.roundRect(EXPORT_PAD, y, EXPORT_INNER, EXPORT_ROW_H, 10);
        ctx.fillStyle = pal.card;
        ctx.fill();

        const cx = EXPORT_PAD + 27;
        const cy = y + EXPORT_ROW_H / 2;
        ctx.beginPath();
        ctx.arc(cx, cy, 13, 0, Math.PI * 2);
        ctx.fillStyle = pal.brand;
        ctx.fill();
        ctx.fillStyle = pal.onAccent;
        ctx.font = `800 13px ${FONT}`;
        ctx.textAlign = 'center';
        ctx.fillText(String(step.index), cx, cy + 4.5);
        ctx.textAlign = 'left';

        drawCoverImage(ctx, stepBitmaps[i] ?? null, EXPORT_PAD + 50, y + (EXPORT_ROW_H - EXPORT_COVER_H) / 2, EXPORT_COVER_W, EXPORT_COVER_H, pal.sub);

        const wordsLabel = `+${formatNumber(step.newWords)} words`;
        // Named explicitly: a bare "% known" reads as a running total of the user's own knowledge, which it
        // isn't — it is comprehension of this one title, and so moves around as the titles change.
        const knownLabel = `${(step.coverage * 100).toFixed(1)}% of this title`;
        // The one figure that does accumulate. Without it the column above looks like progress going backwards.
        const goalLabel = step.goalCoverageAfter != null ? `→ ${(step.goalCoverageAfter * 100).toFixed(1)}% of goal` : null;

        ctx.font = `700 15px ${FONT}`;
        let rightW = ctx.measureText(wordsLabel).width;
        ctx.font = `400 11px ${FONT}`;
        rightW = Math.max(rightW, ctx.measureText(knownLabel).width);
        if (goalLabel) {
          ctx.font = `700 11px ${FONT}`;
          rightW = Math.max(rightW, ctx.measureText(goalLabel).width);
        }

        const rightX = EXPORT_W - EXPORT_PAD - 14;
        ctx.textAlign = 'right';
        ctx.font = `700 15px ${FONT}`;
        ctx.fillStyle = pal.words;
        ctx.fillText(wordsLabel, rightX, goalLabel ? y + 21 : y + 26);
        ctx.font = `400 11px ${FONT}`;
        ctx.fillStyle = pal.sub;
        ctx.fillText(knownLabel, rightX, goalLabel ? y + 36 : y + 42);
        if (goalLabel) {
          ctx.font = `700 11px ${FONT}`;
          ctx.fillStyle = pal.goal;
          ctx.fillText(goalLabel, rightX, y + 50);
        }
        ctx.textAlign = 'left';

        const textX = EXPORT_PAD + 96;
        const maxTextW = rightX - rightW - 12 - textX;
        ctx.font = `600 15px ${FONT}`;
        ctx.fillStyle = pal.text;
        ctx.fillText(fitCanvasText(ctx, stepTitle(step), maxTextW), textX, y + 25);

        const subParts = [getMediaTypeText(step.mediaType), `Difficulty ${(step.adjustedDifficulty ?? step.difficulty).toFixed(1)}`];
        const hours = stepHours(step);
        if (hours > 0) subParts.push(formatHours(hours));
        ctx.font = `400 12px ${FONT}`;
        ctx.fillStyle = pal.sub;
        ctx.fillText(fitCanvasText(ctx, subParts.join(' · '), maxTextW), textX, y + 43);

        y += EXPORT_ROW_H + EXPORT_ROW_GAP;
      });

      // Goal card closes the sequence with the amber treatment the page uses.
      if (goal) {
        ctx.beginPath();
        ctx.roundRect(EXPORT_PAD, y, EXPORT_INNER, EXPORT_ROW_H, 10);
        ctx.fillStyle = pal.goalBg;
        ctx.fill();
        ctx.lineWidth = 1.5;
        ctx.strokeStyle = pal.goal;
        ctx.stroke();

        const cx = EXPORT_PAD + 27;
        const cy = y + EXPORT_ROW_H / 2;
        ctx.beginPath();
        ctx.arc(cx, cy, 13, 0, Math.PI * 2);
        ctx.fillStyle = pal.goal;
        ctx.fill();
        ctx.fillStyle = pal.onAccent;
        drawExportFlag(ctx, cx - 3, cy, 7);

        drawCoverImage(ctx, goalBitmap, EXPORT_PAD + 50, y + (EXPORT_ROW_H - EXPORT_COVER_H) / 2, EXPORT_COVER_W, EXPORT_COVER_H, pal.sub);

        const pctLabel = `${(goal.coverage * 100).toFixed(1)}%`;
        const endLabel = 'by the end';
        ctx.font = `800 17px ${FONT}`;
        let rightW = ctx.measureText(pctLabel).width;
        ctx.font = `400 11px ${FONT}`;
        rightW = Math.max(rightW, ctx.measureText(endLabel).width);

        const rightX = EXPORT_W - EXPORT_PAD - 14;
        ctx.textAlign = 'right';
        ctx.font = `800 17px ${FONT}`;
        ctx.fillStyle = pal.goal;
        ctx.fillText(pctLabel, rightX, y + 27);
        ctx.font = `400 11px ${FONT}`;
        ctx.fillStyle = pal.sub;
        ctx.fillText(endLabel, rightX, y + 42);
        ctx.textAlign = 'left';

        const textX = EXPORT_PAD + 96;
        const maxTextW = rightX - rightW - 12 - textX;
        ctx.font = `600 15px ${FONT}`;
        ctx.fillStyle = pal.text;
        ctx.fillText(fitCanvasText(ctx, goalCardTitle(goal), maxTextW), textX, y + 25);

        ctx.font = `700 11px ${FONT}`;
        ctx.fillStyle = pal.goal;
        ls(1);
        const goalKicker = 'YOUR GOAL';
        ctx.fillText(goalKicker, textX, y + 43);
        const kickerW = ctx.measureText(goalKicker).width;
        ls(0);
        ctx.font = `400 12px ${FONT}`;
        ctx.fillStyle = pal.sub;
        ctx.fillText(fitCanvasText(ctx, ` · Difficulty ${(goal.adjustedDifficulty ?? goal.difficulty).toFixed(1)}`, maxTextW - kickerW), textX + kickerW, y + 43);

        y += EXPORT_ROW_H;
      } else {
        y -= EXPORT_ROW_GAP;
      }

      ctx.fillStyle = pal.foot;
      ctx.font = `400 12px ${FONT}`;
      ctx.textAlign = 'center';
      ctx.fillText('Generated on jiten.moe', EXPORT_W / 2, y + 22);
      ctx.textAlign = 'left';

      const slug = roadmap.name.trim().toLowerCase().replace(/\s+/g, '-') || 'plan';
      await saveCanvasPng(canvas, `jiten-plan-${slug}.png`, 'Immersion Plan');
    } catch (e) {
      console.error('Failed to export plan image', e);
      toast.add({ severity: 'error', summary: "Couldn't export the image", detail: 'Something went wrong.', life: 5000 });
    } finally {
      isExporting.value = false;
    }
  }

  // ---- Study decks --------------------------------------------------------

  const planThreshold = computed(() => activeRoadmap.value?.definition.acquisitionThreshold ?? 12);
  const planSteps = computed(() => activePayload.value?.steps ?? []);

  const studyStep = ref<RoadmapStep | null>(null);

  function stepIsStudied(step: RoadmapStep): boolean {
    return isDeckStudied(step.deckId, srsStore.studyDecks);
  }

  function closeStepStudy(open: boolean) {
    if (!open) studyStep.value = null;
  }

  const bulkOpen = ref(false);
  const bulkThreshold = ref(10);
  const bulkDeactivateOthers = ref(false);
  const bulkAddToTop = ref(false);
  const bulkSubmitting = ref(false);
  const bulkSettingsLoading = ref(false);
  const switchingGathering = ref(false);

  const bulkStepsToAdd = computed(() => {
    const ids = new Set(planStepsToAdd(planSteps.value, srsStore.studyDecks));
    return planSteps.value.filter((step) => ids.has(step.deckId));
  });
  const bulkAlreadyCount = computed(() => planSteps.value.length - bulkStepsToAdd.value.length);
  const studyDeckCap = computed(() => limits.value.studyDecks);
  const bulkFitCount = computed(() => Math.max(0, Math.min(bulkStepsToAdd.value.length, studyDeckCap.value - srsStore.studyDeckUsage)));
  const bulkOverCap = computed(() => bulkFitCount.value < bulkStepsToAdd.value.length);
  // Anything but TopDeck draws new cards across every deck at once, which throws away the plan's ordering.
  const bulkGatheringWarning = computed(() => srsStore.studySettings.newCardGathering !== 'TopDeck');

  async function openBulkStudy() {
    bulkThreshold.value = planThreshold.value;
    bulkDeactivateOthers.value = false;
    bulkAddToTop.value = false;
    bulkOpen.value = true;
    // Study settings are only read by this dialog, so they load on first open rather than on every page view.
    // fetchSettings is a no-op once loaded, so reopening costs nothing.
    bulkSettingsLoading.value = true;
    try {
      await srsStore.fetchSettings();
    } finally {
      bulkSettingsLoading.value = false;
    }
  }

  async function addAllToStudy() {
    if (bulkStepsToAdd.value.length === 0) return;
    bulkSubmitting.value = true;
    try {
      const result = await srsStore.addStudyDecksBatch(
        buildPlanStudyBatch(planSteps.value, bulkThreshold.value, bulkDeactivateOthers.value, bulkAddToTop.value)
      );
      bulkOpen.value = false;
      toast.add({
        severity: 'success',
        summary: `Added ${result.added.length} ${result.added.length === 1 ? 'deck' : 'decks'}`,
        detail: result.stoppedAtCap
          ? `You're at your limit of ${result.limit} study decks, so the rest were left out.`
          : bulkAddToTop.value
            ? 'They are at the top of your study list, in plan order.'
            : 'They are at the bottom of your study list, in plan order.',
        life: 6000,
      });
    } catch (e) {
      toast.add({ severity: 'error', summary: "Couldn't add them", detail: extractApiError(e, 'Something went wrong.'), life: 6000 });
    } finally {
      bulkSubmitting.value = false;
    }
  }

  async function useTopDeckGathering() {
    switchingGathering.value = true;
    try {
      await srsStore.updateSettings({ ...srsStore.studySettings, newCardGathering: 'TopDeck' });
      toast.add({ severity: 'success', summary: 'New cards now come from the top deck first', life: 4000 });
    } catch (e) {
      toast.add({ severity: 'error', summary: "Couldn't change the setting", detail: extractApiError(e, 'Something went wrong.'), life: 6000 });
    } finally {
      switchingGathering.value = false;
    }
  }

  const isBelowMd = useIsBelowMd();
  const rebuildLabel = computed(() => (editingId.value === activeId.value && builderDirty.value ? 'Save & rebuild' : 'Rebuild'));

  const moreMenu = ref<InstanceType<typeof Menu> | null>(null);
  const moreItems = computed(() => {
    const roadmap = activeRoadmap.value;
    if (!roadmap) return [];
    const items = [];
    if (isPlus.value && isBelowMd.value)
      items.push({ label: rebuildLabel.value, icon: 'pi pi-refresh', disabled: activeBusy.value || creating.value, command: () => startOver(roadmap.id) });
    if (roadmap.status === 'ready' && planSteps.value.length > 0) items.push({ label: 'Export as image', icon: 'pi pi-download', command: () => exportPng() });
    if (isPlus.value && roadmap.swappedCount > 0)
      items.push({
        label: `Bring back ${roadmap.swappedCount} skipped ${roadmap.swappedCount === 1 ? 'title' : 'titles'}`,
        icon: 'pi pi-undo',
        disabled: activeBusy.value,
        command: () => resetSwaps(),
      });
    items.push({ label: 'Delete plan…', icon: 'pi pi-trash', command: () => confirmDelete(roadmap) });
    return items;
  });

  // The API rejects regenerate/reset-swaps while a run is in flight; disabling matches that.
  const activeBusy = computed(() => activeRoadmap.value?.status === 'pending' || activeRoadmap.value?.status === 'generating');

  watch(activeId, () => {
    expandedStep.value = null;
  });

  // Existing lists stay readable after Jiten+ lapses, so the list loads for any authenticated viewer,
  // keyed off auth rather than tier. On a cold hard refresh isAuthenticated is still false at mount, so
  // the watch (immediate) reloads once the store hydrates.
  let loadedList = false;
  watch(
    () => auth.isAuthenticated,
    async (authed) => {
      if (!authed || loadedList) return;
      loadedList = true;
      // The plan list marks steps already in the study list, so study decks are needed to render, unlike
      // the study settings. The client prefetch plugin usually has them already.
      const loads: Promise<unknown>[] = [loadList()];
      if (srsStore.studyDecks.length === 0) loads.push(srsStore.fetchStudyDecks());
      await Promise.all(loads);
    },
    { immediate: true }
  );

  // The builder (difficulty bands) is Plus-only; fetch its defaults once the tier resolves.
  let loadedDefaults = false;
  watch(
    isPlus,
    async (plus) => {
      if (!plus || loadedDefaults) return;
      loadedDefaults = true;
      await loadDefaults();
      runPreview();
    },
    { immediate: true }
  );

  onBeforeUnmount(() => {
    if (pollTimer) clearInterval(pollTimer);
  });
</script>

<template>
  <div class="mx-auto max-w-7xl px-3 py-6 sm:px-4">
    <header class="mb-6">
      <h1 class="flex items-center gap-2 text-2xl font-bold sm:text-3xl">
        <Icon name="material-symbols:explore-rounded" class="shrink-0 text-primary-500" />
        Immersion plans
      </h1>
      <p class="mt-1 max-w-[68ch] text-sm opacity-80">What to read or watch next, in order, or a route to a title that is still too hard.</p>
    </header>

    <div class="grid grid-cols-1 gap-6 lg:grid-cols-[380px_minmax(0,1fr)]">
      <!-- Builder — Jiten+ only. Lapsed viewers see it locked, but keep read/delete on their lists. -->
      <div ref="builderEl" class="scroll-mt-4 self-start" :class="{ 'hidden lg:block': !builderOpen && (!listLoaded || roadmaps.length > 0) }">
        <JitenPlusGate feature="immersion-plan-generate" feature-label="Immersion plans">
          <Card>
            <template #title>
              <div class="flex min-h-9 items-center justify-between gap-2">
                <span class="text-lg">{{ editingId !== null ? 'Edit plan' : 'New plan' }}</span>
                <div class="flex items-center gap-1">
                  <Button
                    v-if="editingId !== null && builderDirty"
                    label="Discard changes"
                    size="small"
                    severity="secondary"
                    text
                    :disabled="creating"
                    @click="discardBuilderChanges"
                  />
                  <Button
                    v-if="roadmaps.length > 0"
                    icon="pi pi-times"
                    aria-label="Close"
                    severity="secondary"
                    text
                    class="min-h-11 min-w-11 lg:hidden!"
                    @click="builderOpen = false"
                  />
                </div>
              </div>
            </template>
            <template #content>
              <div class="flex flex-col gap-5">
                <SelectButton
                  v-model="mode"
                  :options="modeOptions"
                  option-label="label"
                  option-value="value"
                  :allow-empty="false"
                  class="w-full"
                  aria-label="Kind of plan"
                />

                <div v-if="mode === 'goal'" class="flex flex-col gap-4">
                  <div>
                    <label class="mb-1 block text-sm font-medium" for="goal-deck">Target title</label>
                    <AutoComplete
                      v-model="goalDeck"
                      input-id="goal-deck"
                      :suggestions="deckSuggestions"
                      :option-label="deckOptionLabel"
                      class="w-full"
                      input-class="w-full"
                      placeholder="Search titles"
                      @complete="searchDecks"
                    >
                      <template #option="{ option }">
                        <div class="flex items-center gap-3">
                          <img :src="coverUrl(option.coverName, 'xs')" :alt="localiseTitle(option)" class="h-14 w-10 shrink-0 rounded object-cover" />
                          <div class="min-w-0">
                            <div class="truncate text-sm font-medium" v-bind="japaneseTextAttrs(localiseTitle(option))">{{ localiseTitle(option) }}</div>
                            <div class="text-xs opacity-70">{{ getMediaTypeText(option.mediaType) }}</div>
                          </div>
                        </div>
                      </template>
                    </AutoComplete>
                  </div>

                  <div>
                    <div class="flex items-baseline justify-between gap-2">
                      <span class="text-sm font-medium">
                        Target coverage
                        <Tooltip content="The share of the target's words to know by the end of the plan." placement="top">
                          <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                        </Tooltip>
                      </span>
                      <span class="shrink-0 text-sm font-semibold tabular-nums">
                        <span v-if="goalCurrentCoverage != null" class="font-normal opacity-70">now {{ pct(goalCurrentCoverage) }}, </span>{{ goalTarget }}%
                      </span>
                    </div>
                    <div class="px-2 py-3">
                      <Slider v-model="goalTarget" :min="60" :max="99" :step="1" class="w-full" aria-label="Target coverage" />
                    </div>
                  </div>
                </div>

                <div>
                  <label class="mb-1 block text-sm font-medium" for="plan-media-types">Media types</label>
                  <MultiSelect
                    v-model="mediaTypes"
                    input-id="plan-media-types"
                    :options="mediaTypeOptions"
                    option-label="name"
                    option-value="id"
                    placeholder="All types"
                    display="chip"
                    class="w-full"
                    filter
                  />
                </div>

                <div>
                  <span class="mb-1 block text-sm font-medium">
                    Pick titles from
                    <Tooltip
                      :content="candidateModeTip"
                      placement="top"
                    >
                      <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                    </Tooltip>
                  </span>
                  <SelectButton
                    v-model="candidateMode"
                    :options="candidateModeOptions"
                    option-label="label"
                    option-value="value"
                    :allow-empty="false"
                    class="compact-options w-full"
                    aria-label="Pick titles from"
                  />
                </div>

                <div>
                  <div class="flex items-baseline justify-between gap-2">
                    <span class="text-sm font-medium">
                      Match to my taste
                      <Tooltip
                        :content="tasteTip"
                        placement="top"
                      >
                        <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                      </Tooltip>
                    </span>
                    <span class="shrink-0 text-sm">{{ similarityLabel }}</span>
                  </div>
                  <div class="px-2 py-3">
                    <Slider v-model="contentSimilarity" :min="-3" :max="3" :step="0.5" class="w-full" aria-label="Match to my taste" />
                  </div>
                  <div class="flex justify-between text-xs text-gray-600 dark:text-gray-300"><span>Different</span><span>Similar</span></div>
                </div>

                <div class="grid grid-cols-2 items-end gap-3">
                  <div v-if="mode === 'goal'" class="min-w-0">
                    <label class="mb-1 block text-sm font-medium" for="goalSteps">
                      Max titles
                      <Tooltip content="The plan can be shorter if it reaches the target coverage first." placement="top">
                        <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                      </Tooltip>
                    </label>
                    <InputNumber v-model="goalSteps" input-id="goalSteps" :min="1" :max="30" :allow-empty="false" show-buttons fluid class="w-full" />
                  </div>
                  <div v-else class="min-w-0">
                    <label class="mb-1 block text-sm font-medium" for="steps">Titles</label>
                    <InputNumber v-model="steps" input-id="steps" :min="1" :max="15" :allow-empty="false" show-buttons fluid class="w-full" />
                  </div>
                  <div class="min-w-0">
                    <label class="mb-1 block text-sm font-medium" for="maxHours">
                      Max length each
                      <Tooltip
                        :content="maxLengthTip"
                        placement="top"
                      >
                        <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                      </Tooltip>
                    </label>
                    <InputNumber v-model="maxHours" input-id="maxHours" :min="1" :max="9999" suffix=" h" placeholder="No limit" fluid class="w-full" />
                  </div>
                </div>

                <!-- px-2: the slider thumb is centred on the track ends, so a value at either extreme would
                   otherwise be clipped by the card edge. -->
                <div>
                  <div class="flex items-baseline justify-between gap-2">
                    <span class="text-sm font-medium">
                      Coverage of each title
                      <Tooltip
                        :content="comprehensionTip"
                        placement="top"
                      >
                        <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                      </Tooltip>
                    </span>
                    <span class="shrink-0 text-sm font-semibold tabular-nums">{{ comprehension[0] }}-{{ comprehension[1] }}%</span>
                  </div>
                  <div class="px-2 py-3">
                    <Slider v-model="comprehension" range :min="60" :max="98" :step="1" class="w-full" aria-label="Coverage of each title" />
                  </div>

                  <!-- Counts come from stored coverage, not the live known-word set generation walks, so they
                     can lag by a recompute. -->
                  <div class="min-h-12 transition-opacity duration-200" :class="{ 'opacity-60 delay-200': previewLoading }" aria-live="polite">
                    <Message v-if="previewWarning" severity="warn" size="small" :closable="false">
                      <span class="text-xs">{{ previewWarning }}</span>
                    </Message>
                    <p v-else-if="previewSummary" class="text-xs text-gray-600 dark:text-gray-300">{{ previewSummary }}</p>
                  </div>
                </div>

                <div class="divide-y divide-surface-200 border-y border-surface-200 dark:divide-surface-700 dark:border-surface-700">
                  <PlanOptionGroup title="Filters" :summary="filtersSummary">
                    <div>
                      <span class="mb-1 block text-sm font-medium">Genres & tags</span>
                      <RequestGenreTagFilter
                        v-model:include-genres="genresInclude"
                        v-model:exclude-genres="genresExclude"
                        v-model:include-tags="tagsInclude"
                        v-model:exclude-tags="tagsExclude"
                        offer-all
                        noun="title"
                        noun-plural="titles"
                      />
                    </div>

                    <div v-if="showsInScope">
                      <div class="flex items-baseline justify-between gap-2">
                        <span class="text-sm font-medium">
                          Watching difficulty
                          <Tooltip
                            content="For anime, movies, drama, audio, and YouTube. Starts from the range of the titles marked Completed."
                            placement="top"
                          >
                            <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                          </Tooltip>
                        </span>
                        <span class="shrink-0 text-sm tabular-nums">{{ showsDifficulty[0] }}-{{ showsDifficulty[1] }}</span>
                      </div>
                      <div class="px-2 py-3">
                        <Slider v-model="showsDifficulty" range :min="0" :max="5" :step="0.1" class="w-full" aria-label="Watching difficulty" />
                      </div>
                    </div>

                    <div v-if="novelsInScope">
                      <div class="flex items-baseline justify-between gap-2">
                        <span class="text-sm font-medium">
                          Reading difficulty
                          <Tooltip
                            content="For novels, visual novels, manga, games, and other text. Starts from the range of the titles marked Completed."
                            placement="top"
                          >
                            <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                          </Tooltip>
                        </span>
                        <span class="shrink-0 text-sm tabular-nums">{{ novelsDifficulty[0] }}-{{ novelsDifficulty[1] }}</span>
                      </div>
                      <div class="px-2 py-3">
                        <Slider v-model="novelsDifficulty" range :min="0" :max="5" :step="0.1" class="w-full" aria-label="Reading difficulty" />
                      </div>
                    </div>

                    <div>
                      <span class="mb-1 block text-sm font-medium">Release year</span>
                      <div class="grid grid-cols-2 gap-3">
                        <InputNumber v-model="yearFrom" :use-grouping="false" :min="1900" :max="currentYear" placeholder="From" aria-label="Earliest release year" fluid />
                        <InputNumber v-model="yearTo" :use-grouping="false" :min="1900" :max="currentYear" placeholder="To" aria-label="Latest release year" fluid />
                      </div>
                    </div>

                    <div class="flex flex-col gap-2">
                      <div class="flex min-h-6 items-center gap-2">
                        <Checkbox v-model="includeAdultOnly" input-id="adult" binary />
                        <label class="cursor-pointer text-sm" for="adult">Include adult-only titles</label>
                      </div>
                      <div v-if="includeAdultOnly" class="ml-6 flex min-h-6 items-center gap-2">
                        <Checkbox v-model="adultOnlyExclusive" input-id="adult-only" binary />
                        <label class="cursor-pointer text-sm" for="adult-only">Leave out everything else</label>
                      </div>
                    </div>
                  </PlanOptionGroup>

                  <PlanOptionGroup title="Words" :summary="wordsSummary">
                    <div>
                      <span class="mb-1 block text-sm font-medium">
                        Count as known
                        <Tooltip
                          :content="coverageBasisTip"
                          placement="top"
                        >
                          <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                        </Tooltip>
                      </span>
                      <SelectButton
                        v-model="countLearningWords"
                        :options="coverageBasisOptions"
                        option-label="label"
                        option-value="value"
                        :allow-empty="false"
                        class="w-full"
                        aria-label="Count as known"
                      />
                    </div>
                    <div>
                      <label class="mb-1 block text-sm font-medium" for="threshold">
                        Occurrences to learn a word
                        <Tooltip
                          content="How often a word must appear in a title to count as learned. Higher is more cautious."
                          placement="top"
                        >
                          <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                        </Tooltip>
                      </label>
                      <InputNumber v-model="acquisitionThreshold" input-id="threshold" :min="1" :max="50" :allow-empty="false" show-buttons fluid class="w-full" />
                    </div>
                    <div>
                      <span class="mb-1 block text-sm font-medium">
                        Prefer the most
                        <Tooltip :content="preferenceTip" placement="top">
                          <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                        </Tooltip>
                      </span>
                      <SelectButton
                        v-model="preference"
                        :options="preferenceOptions"
                        option-label="label"
                        option-value="value"
                        :allow-empty="false"
                        class="w-full"
                        aria-label="Prefer the most"
                      />
                    </div>
                  </PlanOptionGroup>
                </div>

                <div>
                  <label class="mb-1 block text-sm font-medium" for="roadmap-name">Plan name</label>
                  <InputText id="roadmap-name" v-model="name" class="w-full" :placeholder="defaultName" :maxlength="MAX_NAME_LENGTH" />
                </div>

                <Message v-if="atCap && editingId === null" severity="warn" size="small" :closable="false">
                  <span class="text-xs">All {{ maxRoadmaps }} plans are used. Delete one to make room.</span>
                </Message>

                <Button
                  v-if="editingId !== null"
                  label="Save & rebuild"
                  icon="pi pi-save"
                  :loading="creating"
                  :disabled="!canSubmit || creating || activeBusy"
                  class="w-full"
                  @click="saveAndRegenerate"
                />
                <Button
                  v-else
                  label="Create plan"
                  icon="pi pi-compass"
                  :loading="creating"
                  :disabled="!canSubmit || creating || atCap"
                  class="w-full"
                  @click="create"
                />
              </div>
            </template>
          </Card>
        </JitenPlusGate>
      </div>

      <!-- Results — always visible to the owner, even after Jiten+ lapses -->
      <div class="flex min-w-0 flex-col gap-4">
        <Card v-if="roadmaps.length > 0">
          <template #content>
            <div class="mb-3 flex items-center justify-between gap-2">
              <h2 class="text-sm font-medium">
                Your plans <span class="ml-1 font-normal tabular-nums opacity-70">{{ roadmaps.length }}/{{ maxRoadmaps }}</span>
              </h2>
              <Button v-if="isPlus" label="New plan" icon="pi pi-plus" size="small" severity="secondary" outlined :disabled="creating" @click="startNewPlan" />
            </div>
            <div class="flex max-h-44 flex-wrap items-center gap-2 overflow-y-auto">
              <Button
                v-for="r in roadmaps"
                :key="r.id"
                :severity="r.id === activeId ? 'primary' : 'secondary'"
                :outlined="r.id !== activeId"
                :aria-pressed="r.id === activeId"
                size="small"
                class="max-w-full"
                @click="selectPlan(r)"
              >
                <i v-if="r.status === 'generating' || r.status === 'pending'" class="pi pi-spin pi-spinner" aria-label="Being built" />
                <i v-else-if="r.status === 'failed'" class="pi pi-exclamation-circle" aria-label="Failed" />
                <i v-else :class="r.mode === 'goal' ? 'pi pi-flag' : 'pi pi-compass'" aria-hidden="true" />
                <span class="truncate" v-bind="japaneseTextAttrs(r.name)">{{ r.name }}</span>
              </Button>
            </div>
          </template>
        </Card>

        <Card v-if="activeRoadmap">
          <template #content>
            <div class="mb-4 flex flex-wrap items-start justify-between gap-3">
              <div class="min-w-0">
                <h2 class="text-xl font-semibold break-words" v-bind="japaneseTextAttrs(activeRoadmap.name)">{{ activeRoadmap.name }}</h2>
                <p class="text-sm text-gray-600 dark:text-gray-300">
                  <template v-if="activeRoadmap.generatedAt">Built {{ formatDateLong(activeRoadmap.generatedAt) }}</template>
                  <template v-if="activeRoadmap.candidateCount > 0"> from {{ formatNumber(activeRoadmap.candidateCount) }} titles</template>
                </p>
              </div>
              <div class="flex flex-wrap items-center gap-2">
                <Button
                  v-if="activeRoadmap.status === 'ready' && planSteps.length > 0"
                  label="Study all…"
                  icon="pi pi-plus"
                  size="small"
                  @click="openBulkStudy"
                />
                <Button
                  v-if="isPlus"
                  label="Edit"
                  icon="pi pi-sliders-h"
                  size="small"
                  severity="secondary"
                  outlined
                  class="lg:hidden!"
                  @click="editPlan(activeRoadmap)"
                />
                <Tooltip v-if="isPlus && !isBelowMd" content="Picks every title again using today's known words. Skipped titles stay out." placement="top">
                  <Button
                    :label="rebuildLabel"
                    icon="pi pi-refresh"
                    size="small"
                    severity="secondary"
                    outlined
                    :disabled="activeBusy || creating"
                    @click="startOver(activeRoadmap.id)"
                  />
                </Tooltip>
                <Button
                  icon="pi pi-ellipsis-v"
                  size="small"
                  severity="secondary"
                  text
                  :loading="isExporting"
                  aria-label="More actions"
                  aria-haspopup="menu"
                  @click="moreMenu?.toggle($event)"
                />
                <Menu ref="moreMenu" :model="moreItems" popup />
              </div>
            </div>

            <Message v-if="!isPlus" severity="secondary" size="small" :closable="false" class="mb-4">
              <span class="text-xs">Jiten+ has lapsed. Existing plans stay readable; creating or changing one needs an active Jiten+.</span>
            </Message>

            <Message v-if="activeRoadmap.status === 'failed'" severity="error" :closable="false">
              {{ activeRoadmap.failureReason ?? "This plan couldn't be built." }}
            </Message>

            <div v-else-if="!activePayload && !activeBusy && !loadingDetail" class="flex flex-col items-start gap-2 text-sm">
              <p>The plan couldn't be loaded.</p>
              <Button label="Try again" size="small" severity="secondary" outlined @click="loadDetail(activeRoadmap.id)" />
            </div>

            <template v-else>
              <p v-if="activeBusy" class="mb-3 flex items-center gap-2 text-sm" role="status">
                <i class="pi pi-spin pi-spinner text-primary-500" />
                Picking titles. This can take a minute.
              </p>

              <div v-if="!activePayload" class="flex flex-col gap-4" aria-hidden="true">
                <Skeleton height="5.5rem" />
                <Skeleton v-for="i in 4" :key="i" height="10.5rem" />
              </div>

              <div v-else class="flex flex-col gap-4 transition-opacity duration-200" :class="{ 'opacity-60': activeBusy }" :inert="activeBusy">
                <!-- Goal outcome -->
                <template v-if="activeRoadmap.mode === 'goal'">
                  <Message v-if="activePayload.goalReached" severity="success" :closable="false">
                    <template v-if="activePayload.steps.length === 0">
                      {{ activeGoalTitle }} is ready to start: {{ pct(activePayload.goalCoverageFinal ?? 0) }} of its words are already known.
                    </template>
                    <template v-else>
                      These {{ activePayload.steps.length }} titles lead to {{ pct(activePayload.goalCoverageFinal ?? 0) }} coverage of {{ activeGoalTitle }}.
                    </template>
                  </Message>
                  <Message v-else-if="activePayload.goalCeilingReached" severity="info" :closable="false">
                    This plan tops out at {{ pct(activePayload.goalCoverageFinal ?? 0) }} of {{ activeGoalTitle }}. None of the titles it could pick from repeats the
                    {{ formatNumber(activePayload.goalWordsRemaining ?? 0) }} {{ activePayload.goalWordsRemaining === 1 ? 'word' : 'words' }} still needed often enough.
                  </Message>
                  <Message v-else severity="warn" :closable="false">
                    This plan reaches {{ pct(activePayload.goalCoverageFinal ?? 0) }} of {{ activeGoalTitle }}, about
                    {{ formatNumber(activePayload.goalWordsRemaining ?? 0) }} words short of the target. {{ shortfallAdvice }}
                  </Message>
                </template>

                <!-- Plan summary -->
                <div v-if="activePayload.steps.length > 0" class="rounded-lg bg-surface-50 px-4 py-3 dark:bg-surface-800/50">
                  <dl class="grid grid-cols-2 gap-x-4 gap-y-3 sm:grid-cols-4">
                    <div>
                      <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">Titles</dt>
                      <dd class="text-lg font-semibold tabular-nums">{{ activePayload.steps.length }}</dd>
                    </div>
                    <div v-if="planTotals.hours > 0">
                      <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">
                        Time
                        <Tooltip
                          :content="timeTip"
                          placement="top"
                        >
                          <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                        </Tooltip>
                      </dt>
                      <dd class="text-lg font-semibold tabular-nums">{{ formatHours(planTotals.hours) }}</dd>
                    </div>
                    <div>
                      <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">New words</dt>
                      <dd class="text-lg font-semibold tabular-nums">{{ formatNumber(activePayload.totalNewWords) }}</dd>
                    </div>
                    <div v-if="activePayload.totalGoalNewWords != null">
                      <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">Used by the target</dt>
                      <dd class="text-lg font-semibold tabular-nums text-amber-700 dark:text-amber-400">{{ formatNumber(activePayload.totalGoalNewWords) }}</dd>
                    </div>
                    <div v-else-if="planTotals.characters > 0">
                      <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">Characters</dt>
                      <dd class="text-lg font-semibold tabular-nums">{{ formatNumber(planTotals.characters) }}</dd>
                    </div>
                  </dl>
                  <p v-if="activePayload.goalWordsAtStart" class="mt-2 max-w-[68ch] text-sm text-gray-600 dark:text-gray-300">
                    Studying only the {{ formatNumber(activePayload.goalWordsAtStart) }} most used missing words of the target would reach the same coverage. Titles
                    always teach other words along the way.
                  </p>
                </div>

                <!-- Steps -->
                <ol class="flex flex-col gap-3">
                  <li v-for="step in activePayload.steps" :key="step.index" class="flex gap-3 rounded-lg border border-surface-200 p-3 dark:border-surface-700">
                    <a :href="`/decks/media/${step.deckId}/detail`" target="_blank" rel="noopener" class="shrink-0 self-start" tabindex="-1" aria-hidden="true">
                      <img
                        :src="coverUrl(step.coverName, 'sm')"
                        alt=""
                        class="h-24 w-[4.25rem] rounded bg-surface-100 object-cover sm:h-32 sm:w-[5.625rem] dark:bg-surface-800"
                        loading="lazy"
                      />
                    </a>

                    <div class="min-w-0 flex-1">
                      <div class="flex flex-col justify-between gap-2 sm:flex-row sm:items-start">
                        <div class="min-w-0">
                          <p class="text-xs text-gray-600 dark:text-gray-300">
                            <span class="font-semibold tabular-nums text-surface-900 dark:text-surface-0">{{ step.index }}.</span>
                            {{ getMediaTypeText(step.mediaType) }}
                          </p>
                          <a
                            :href="`/decks/media/${step.deckId}/detail`"
                            target="_blank"
                            rel="noopener"
                            :title="stepTitle(step)"
                            class="line-clamp-2 font-semibold break-words hover:underline"
                            v-bind="japaneseTextAttrs(stepTitle(step))"
                          >
                            {{ stepTitle(step) }}
                          </a>
                        </div>
                        <div class="step-actions flex shrink-0 items-center gap-1">
                          <Tooltip v-if="stepIsStudied(step)" content="In your study list" placement="left">
                            <span class="inline-flex items-center gap-1 px-1 text-xs font-medium text-green-700 dark:text-green-400">
                              <i class="pi pi-check-circle text-xs" />
                              Studying
                            </span>
                          </Tooltip>
                          <Button v-else label="Study…" icon="pi pi-plus" size="small" severity="secondary" outlined @click="studyStep = step" />
                          <Tooltip v-if="isPlus" content="Skip this title and pick the next ones again" placement="left">
                            <Button
                              icon="pi pi-times"
                              size="small"
                              severity="secondary"
                              text
                              aria-label="Skip this title"
                              :loading="swapping === step.index"
                              :disabled="swapping !== null"
                              @click="swapStep(step)"
                            />
                          </Tooltip>
                        </div>
                      </div>

                      <GenreTagDisplay v-if="step.genres.length > 0" :genres="step.genres" label="Genres" class="mt-1.5" />

                      <dl class="mt-2 flex flex-wrap gap-x-4 gap-y-2 text-sm whitespace-nowrap sm:grid sm:grid-cols-4">
                        <div>
                          <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">Difficulty</dt>
                          <dd><DifficultyDisplay :difficulty="step.adjustedDifficulty ?? step.difficulty" /></dd>
                        </div>
                        <div v-if="stepHours(step) > 0">
                          <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">Length</dt>
                          <dd class="font-semibold tabular-nums">
                            <Tooltip v-if="step.characterCount > 0" :content="`${formatNumber(step.characterCount)} characters`" placement="top">
                              <span>{{ formatHours(stepHours(step)) }}</span>
                            </Tooltip>
                            <template v-else>{{ formatHours(stepHours(step)) }}</template>
                          </dd>
                        </div>
                        <div>
                          <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">
                            Coverage
                            <Tooltip content="Words known when starting this title, after finishing the ones before it." placement="top">
                              <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                            </Tooltip>
                          </dt>
                          <dd class="font-semibold tabular-nums">{{ pct(step.coverage) }}</dd>
                        </div>
                        <div v-if="step.goalCoverageAfter != null">
                          <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">
                            Target after
                            <Tooltip content="Target words known after this title." placement="top">
                              <i class="pi pi-info-circle ml-1 cursor-help text-xs text-surface-400" />
                            </Tooltip>
                          </dt>
                          <dd class="font-semibold tabular-nums text-amber-700 dark:text-amber-400">{{ pct(step.goalCoverageAfter) }}</dd>
                        </div>
                      </dl>

                      <!-- Frequency mix: how useful the new words are -->
                      <div v-if="bandTotal(step.frequencyBands) > 0" class="mt-2">
                        <div class="mb-1 flex flex-wrap items-center justify-between gap-x-3 text-xs">
                          <span class="text-gray-600 dark:text-gray-300">
                            <span class="font-semibold text-surface-900 dark:text-surface-0"
                              >{{ formatNumber(step.newWords) }} new {{ step.newWords === 1 ? 'word' : 'words' }}</span
                            ><template v-if="step.goalNewWords != null">, {{ formatNumber(step.goalNewWords) }} used by the target</template>,
                            {{ Math.round(usefulShare(step.frequencyBands) * 100) }}% common
                          </span>
                          <button
                            type="button"
                            class="-my-1 cursor-pointer py-1 font-semibold text-primary-600 hover:underline dark:text-primary-400"
                            :aria-expanded="expandedStep === step.index"
                            @click="toggleWords(step.index)"
                          >
                            {{ expandedStep === step.index ? 'Hide words' : 'Show words' }}
                          </button>
                        </div>
                        <div class="flex h-1.5 overflow-hidden rounded-full">
                          <Tooltip v-for="b in bandDefs" :key="b.key" :content="`${b.label}: ${formatNumber(step.frequencyBands[b.key])} words`" placement="top">
                            <div
                              v-if="step.frequencyBands[b.key] > 0"
                              :class="b.cls"
                              :style="{ width: `${(step.frequencyBands[b.key] / bandTotal(step.frequencyBands)) * 100}%` }"
                              class="h-full"
                            />
                          </Tooltip>
                        </div>
                      </div>

                      <!-- Expandable word list, resolved lazily on first expand -->
                      <div v-if="expandedStep === step.index" class="mt-3">
                        <div v-if="stepWordsStatus(step.index) === 'loading'" class="flex items-center gap-2 py-3 text-sm opacity-70">
                          <i class="pi pi-spin pi-spinner" /> Loading words
                        </div>
                        <div v-else-if="stepWordsStatus(step.index) === 'error'" class="py-3 text-sm text-red-600 dark:text-red-400">
                          Couldn't load the words.
                          <button type="button" class="cursor-pointer font-semibold underline" @click="loadStepWords(step.index)">Try again</button>
                        </div>
                        <template v-else-if="stepWordsStatus(step.index) === 'ready'">
                          <div class="max-h-64 overflow-y-auto rounded border border-surface-200 dark:border-surface-700">
                            <a
                              v-for="w in stepWords(step.index)"
                              :key="`${w.wordId}-${w.readingIndex}`"
                              :href="`/vocabulary/${w.wordId}/${w.readingIndex}`"
                              target="_blank"
                              rel="noopener"
                              class="flex items-baseline justify-between gap-3 border-b border-surface-100 px-3 py-1.5 text-sm last:border-0 row-hover dark:border-surface-800"
                            >
                              <span lang="ja">
                                {{ w.text }}
                                <span v-if="w.reading && w.reading !== w.text" class="ml-1 text-xs opacity-70">
                                  {{ w.reading }}
                                </span>
                              </span>
                              <span class="shrink-0 text-xs opacity-70">
                                {{ wordRankLabel(w.frequencyRank) ?? 'rare' }}
                              </span>
                            </a>
                          </div>
                          <p v-if="step.newWords > stepWords(step.index).length" class="mt-1 text-xs opacity-70">
                            The {{ formatNumber(stepWords(step.index).length) }} most common of {{ formatNumber(step.newWords) }}.
                            <a
                              :href="`/decks/media/${step.deckId}/vocabulary?display=unknown&sortBy=deckFreq`"
                              target="_blank"
                              rel="noopener"
                              class="font-medium underline"
                              >Show all unknown words</a
                            >
                          </p>
                        </template>
                      </div>
                    </div>
                  </li>
                </ol>

                <!-- Drill step -->
                <div v-if="activePayload.drill" class="rounded-lg border border-dashed border-surface-300 p-4 dark:border-surface-600">
                  <h3 class="font-semibold">{{ activePayload.steps.length === 0 ? 'Words to learn first' : 'Words to learn next' }}</h3>
                  <p class="mt-1 max-w-[68ch] text-sm">
                    {{ activePayload.steps.length === 0 ? 'No title' : 'No other title' }}{{ activePayload.goal ? ' that helps with the goal' : '' }} reaches the minimum
                    coverage yet. The closest is
                    <a :href="`/decks/media/${activePayload.drill.deckId}/detail`" target="_blank" rel="noopener" class="font-medium underline">{{
                      drillTitle(activePayload.drill)
                    }}</a>
                    at {{ pct(activePayload.drill.coverage) }}: {{ formatNumber(activePayload.drill.wordsNeeded) }} more
                    {{ activePayload.drill.wordsNeeded === 1 ? 'word unlocks' : 'words unlock' }} it.
                  </p>
                  <div class="mt-2 flex flex-wrap gap-1" lang="ja">
                    <a
                      v-for="w in activePayload.drill.words"
                      :key="`${w.wordId}-${w.readingIndex}`"
                      :href="`/vocabulary/${w.wordId}/${w.readingIndex}`"
                      target="_blank"
                      rel="noopener"
                      class="rounded bg-surface-100 px-2 py-0.5 text-sm hover:underline dark:bg-surface-800"
                    >
                      {{ w.text }}
                    </a>
                  </div>
                </div>

                <!-- Goal destination: the target title itself, closing the sequence -->
                <div
                  v-if="activePayload.goal"
                  class="flex gap-3 rounded-lg border-2 border-amber-400 bg-amber-50 p-3 dark:border-amber-500/60 dark:bg-amber-500/10"
                >
                  <img
                    :src="coverUrl(activePayload.goal.coverName, 'sm')"
                    alt=""
                    class="h-24 w-[4.25rem] shrink-0 rounded bg-surface-100 object-cover sm:h-32 sm:w-[5.625rem] dark:bg-surface-800"
                    loading="lazy"
                  />
                  <div class="min-w-0 flex-1">
                    <p class="flex items-center gap-1.5 text-xs font-semibold text-amber-800 dark:text-amber-400"><i class="pi pi-flag-fill text-xs" />Target</p>
                    <a
                      :href="`/decks/media/${activePayload.goal.deckId}/detail`"
                      target="_blank"
                      rel="noopener"
                      :title="activeGoalTitle"
                      class="line-clamp-2 font-semibold break-words hover:underline"
                      v-bind="japaneseTextAttrs(activeGoalTitle)"
                    >
                      {{ activeGoalTitle }}
                    </a>
                    <dl class="mt-2 flex flex-wrap gap-x-4 gap-y-2 text-sm whitespace-nowrap sm:grid sm:grid-cols-4">
                      <div>
                        <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">Difficulty</dt>
                        <dd><DifficultyDisplay :difficulty="activePayload.goal.adjustedDifficulty ?? activePayload.goal.difficulty" /></dd>
                      </div>
                      <div>
                        <dt class="flex h-4 items-center text-xs text-gray-600 dark:text-gray-300">Coverage by then</dt>
                        <dd class="font-semibold tabular-nums">{{ pct(activePayload.goal.coverage) }}</dd>
                      </div>
                    </dl>
                  </div>
                </div>

                <Message v-if="activeRoadmap.mode !== 'goal' && activePayload.steps.length === 0 && !activePayload.drill" severity="info" :closable="false">
                  No title fits. Add media types, widen the difficulty range or lower the minimum coverage.
                </Message>
              </div>
            </template>
          </template>
        </Card>

        <div v-else-if="!listLoaded" class="flex flex-col gap-4" aria-hidden="true">
          <Skeleton height="7rem" />
          <Skeleton height="26rem" />
        </div>

        <Card v-else>
          <template #content>
            <div class="py-10 text-center">
              <i class="pi pi-compass mb-3 text-4xl opacity-40" />
              <p>No plans yet. Create one to see what to read or watch next.</p>
            </div>
          </template>
        </Card>
      </div>
    </div>

    <SrsAddDeckDialog
      v-if="studyStep"
      :key="studyStep.deckId"
      :visible="true"
      :preselected-deck="{ deckId: studyStep.deckId, originalTitle: stepTitle(studyStep), coverName: studyStep.coverName }"
      initial-filter-mode="occurrence"
      :initial-min-occurrences="planThreshold"
      @update:visible="closeStepStudy"
    />

    <Dialog
      v-model:visible="bulkOpen"
      modal
      header="Add this plan to your study list"
      :style="{ width: '520px', maxWidth: '95vw' }"
      :pt="{ content: { class: 'p-4' } }"
    >
      <div class="flex flex-col gap-4">
        <p class="text-sm">
          <span v-if="bulkStepsToAdd.length > 0">
            {{ bulkStepsToAdd.length }} {{ bulkStepsToAdd.length === 1 ? 'title' : 'titles' }} will be added to the {{ bulkAddToTop ? 'top' : 'bottom' }} of your
            study list, in plan order.
          </span>
          <span v-else>Every title in this plan is already in your study list.</span>
          <span v-if="bulkAlreadyCount > 0" class="opacity-80">
            {{ bulkAlreadyCount }} of {{ planSteps.length }} {{ bulkAlreadyCount === 1 ? 'is' : 'are' }} already present and will be left alone.
          </span>
        </p>

        <ul v-if="bulkStepsToAdd.length > 0" class="max-h-44 overflow-y-auto rounded-lg border border-surface-200 dark:border-surface-700">
          <li
            v-for="(planStep, i) in bulkStepsToAdd"
            :key="planStep.deckId"
            class="flex items-center gap-2 border-b border-surface-200 px-3 py-1.5 text-sm last:border-b-0 dark:border-surface-700"
          >
            <span class="w-6 shrink-0 text-right tabular-nums opacity-60">{{ i + 1 }}</span>
            <span class="min-w-0 truncate">{{ stepTitle(planStep) }}</span>
          </li>
        </ul>

        <div>
          <label for="bulk-threshold" class="mb-1 block text-sm font-medium"> Only include words used at least this many times </label>
          <InputNumber v-model="bulkThreshold" input-id="bulk-threshold" :min="1" :use-grouping="false" class="w-full" />
        </div>

        <Message v-if="bulkOverCap" severity="warn" size="small" :closable="false">
          <span class="text-xs"> You can only have {{ studyDeckCap }} study decks. Only the first {{ bulkFitCount }} of these will be added. </span>
        </Message>

        <div class="flex items-center gap-2">
          <Checkbox v-model="bulkAddToTop" input-id="bulk-add-top" binary />
          <label class="cursor-pointer text-sm" for="bulk-add-top">Put them at the top of my study list</label>
        </div>

        <div class="flex items-center gap-2">
          <Checkbox v-model="bulkDeactivateOthers" input-id="bulk-deactivate" binary />
          <label class="cursor-pointer text-sm" for="bulk-deactivate">Turn off my other study decks</label>
        </div>

        <Message v-if="bulkGatheringWarning" severity="warn" :closable="false">
          <div class="flex flex-col items-start gap-2">
            <span class="text-xs"> New cards are currently drawn from all your decks at once, so the plan's order won't decide what you see first. </span>
            <Button
              label="Take new cards from the top deck"
              size="small"
              severity="secondary"
              outlined
              :loading="switchingGathering"
              @click="useTopDeckGathering"
            />
          </div>
        </Message>
      </div>

      <template #footer>
        <Button label="Cancel" severity="secondary" text :disabled="bulkSubmitting" @click="bulkOpen = false" />
        <Button
          :label="`Add ${bulkFitCount} ${bulkFitCount === 1 ? 'deck' : 'decks'}`"
          :loading="bulkSubmitting || bulkSettingsLoading"
          :disabled="bulkFitCount === 0 || bulkSettingsLoading"
          @click="addAllToStudy"
        />
      </template>
    </Dialog>
  </div>
</template>

<style scoped>
  /* InputNumber's inner <input> carries an intrinsic size that survives `fluid`, which pushes the
     spinner variant past its grid column inside the narrow builder card. */
  :deep(.p-inputnumber) {
    width: 100%;
    min-width: 0;
  }

  :deep(.p-inputnumber-input) {
    width: 100%;
    min-width: 0;
  }

  /* SelectButton sizes each option to its label, so the three toggle rows would otherwise each end at a
     different width and break the column's alignment against the full-width inputs above them. */
  :deep(.p-selectbutton) {
    display: flex;
    width: 100%;
  }

  :deep(.p-selectbutton > .p-togglebutton) {
    flex: 1 1 0;
    justify-content: center;
  }

  @media (pointer: coarse) {
    .step-actions :deep(.p-button) {
      min-width: 2.75rem;
      min-height: 2.75rem;
    }
  }

  :deep(.compact-options.p-selectbutton) {
    flex-wrap: wrap;
    --p-togglebutton-content-padding: 0.25rem 0;
  }

  /* Three labels of unequal length: equal shares would wrap the middle one. */
  :deep(.compact-options.p-selectbutton > .p-togglebutton) {
    flex: 1 1 auto;
    min-width: fit-content;
    padding-inline: 0.25rem;
    white-space: nowrap;
  }
</style>
