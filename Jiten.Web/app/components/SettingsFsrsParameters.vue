<script setup lang="ts">
  import { formatNumber } from '~/utils/formatNumber';
  import { useToast } from 'primevue/usetoast';
  import { useConfirm } from 'primevue/useconfirm';
  import { Line } from 'vue-chartjs';
  import { Chart as ChartJS, CategoryScale, LinearScale, PointElement, LineElement, Tooltip as ChartTooltip, type ChartOptions, type ChartData } from 'chart.js';
  import { extractApiError } from '~/utils/toast';
  import { formatDateLong, formatDateOmitCurrentYear } from '~/utils/dateFormat';
  import { fsrsHistoryDetails, fsrsProvenanceLine, fsrsSourceLabel } from '~/utils/fsrsProvenance';
  import type {
    FsrsParameterHistoryEntry,
    FsrsParametersResponse,
    FsrsWorkloadCurveResponse,
    WorkloadCurvePoint,
    FsrsHealthResponse,
    OptimizePreviewResponse,
    ReschedulePreviewResponse,
  } from '~/types';

  ChartJS.register(CategoryScale, LinearScale, PointElement, LineElement, ChartTooltip);

  const { $api } = useNuxtApp();
  const toast = useToast();
  const confirm = useConfirm();
  const { cardType, isKanji, cardTypeQuery, showSwitch } = useSrsCardType();

  const visible = useSettingsSearchGroup(
    () => ['FSRS'],
    () => null
  );

  const typeSwitching = ref(false);
  const requestOptions = () => ({ query: { ...cardTypeQuery.value } });

  // FSRS-6 and FSRS-7 parameter counts; the server decides which versions it accepts.
  const acceptedCounts = [21, 34];
  const defaultDesiredRetention = 0.9;
  const parametersCsv = ref('');
  const desiredRetention = ref(defaultDesiredRetention);
  const isDefault = ref(false);
  const isLoading = ref(true);
  const isSaving = ref(false);
  const isRecomputing = ref(false);
  const isResetting = ref(false);
  const isOptimising = ref(false);
  const hasUserEdited = ref(false);
  const optimiseError = ref<string | null>(null);
  const showBreakdown = ref(false);
  const reviewCount = ref(0);
  const minimumReviews = ref(50);
  const version = ref(6);
  const isSwitchingModel = ref(false);
  const provenance = ref<Pick<FsrsParametersResponse, 'source' | 'fittedAtUtc' | 'fittedReviewCount' | 'autoOptimise' | 'undoHistoryId'>>({
    source: 'default',
    fittedAtUtc: null,
    fittedReviewCount: 0,
    autoOptimise: true,
    undoHistoryId: null,
  });
  const isTogglingAuto = ref(false);
  const isRestoring = ref(false);
  const showHistory = ref(false);
  const history = ref<FsrsParameterHistoryEntry[] | null>(null);
  const historyFailed = ref(false);

  const provenanceLine = computed(() => fsrsProvenanceLine(provenance.value.source, provenance.value.fittedAtUtc, provenance.value.fittedReviewCount));
  const usesEditedParameters = computed(() => provenance.value.source === 'edited');
  const historyRows = computed(() => (history.value ?? []).map((entry) => ({ entry, details: fsrsHistoryDetails(entry) })));

  const applyProvenance = ({ source, fittedAtUtc, fittedReviewCount, autoOptimise, undoHistoryId }: FsrsParametersResponse) => {
    provenance.value = { source, fittedAtUtc, fittedReviewCount, autoOptimise, undoHistoryId };
  };

  const applySettingsResponse = (result: FsrsParametersResponse) => {
    parametersCsv.value = result.parameters;
    isDefault.value = result.isDefault;
    version.value = result.version;
    defaultParameters.value = result.defaultParameters;
    desiredRetention.value = result.desiredRetention;
    hasUserEdited.value = false;
    applyProvenance(result);
    if (showHistory.value) void loadHistory();
    if (workloadCurve.value) void loadWorkloadCurve();
  };
  const modelOptions = [
    { label: 'FSRS-7', value: 7 },
    { label: 'FSRS-6', value: 6 },
  ];

  const canOptimise = computed(() => reviewCount.value >= minimumReviews.value);

  const parsedState = computed(() => {
    const raw = parametersCsv.value.trim();
    if (!raw) {
      return { count: 0, error: 'Parameters are required.' };
    }

    const parts = raw
      .split(',')
      .map((part) => part.trim())
      .filter((part) => part.length > 0);
    const count = parts.length;
    if (!acceptedCounts.includes(count)) {
      return { count, error: `Expected ${expectedCount.value} values, got ${count}.` };
    }

    const numbers = parts.map((part) => Number(part));
    if (numbers.some((value) => Number.isNaN(value) || !Number.isFinite(value))) {
      return { count, error: 'All values must be valid numbers.' };
    }

    return { count, error: null };
  });

  const valueCount = computed(() => parsedState.value.count);
  const parsedValues = computed(() => {
    const raw = parametersCsv.value.trim();
    if (!raw) return null;
    const parts = raw
      .split(',')
      .map((p) => p.trim())
      .filter((p) => p.length > 0);
    if (parts.length !== parameterDescriptions.value.length) return null;
    const nums = parts.map(Number);
    if (nums.some((n) => Number.isNaN(n) || !Number.isFinite(n))) return null;
    return nums;
  });

  const defaultParameters = ref<number[]>([]);
  const expectedCount = computed(() => defaultParameters.value.length || acceptedCounts[0]!);

  type ParameterDescription = { label: string; description: string; unit?: string; decimals?: number };

  const parameterDescriptionsV6: ParameterDescription[] = [
    { label: 'Initial stability (Again)', description: 'Days of memory stability when you press Again on a new card', unit: 'd', decimals: 2 },
    { label: 'Initial stability (Hard)', description: 'Days of memory stability when you press Hard on a new card', unit: 'd', decimals: 2 },
    { label: 'Initial stability (Good)', description: 'Days of memory stability when you press Good on a new card', unit: 'd', decimals: 2 },
    { label: 'Initial stability (Easy)', description: 'Days of memory stability when you press Easy on a new card', unit: 'd', decimals: 2 },
    { label: 'Initial difficulty', description: 'Baseline difficulty for new cards (1–10 scale)', decimals: 2 },
    { label: 'Difficulty sensitivity', description: 'How much the first rating affects initial difficulty' },
    { label: 'Difficulty update rate', description: 'How quickly difficulty changes with each review' },
    { label: 'Mean reversion', description: 'How strongly difficulty pulls back toward the baseline (0 = none, 1 = full)' },
    { label: 'Recall stability gain', description: 'Controls how much stability increases on successful recall' },
    { label: 'Stability saturation', description: 'Higher stability becomes harder to increase further' },
    { label: 'Retrievability effect', description: 'Bonus for reviewing when you have almost forgotten' },
    { label: 'Forget stability scale', description: 'Base factor for new stability after forgetting' },
    { label: 'Forget difficulty effect', description: 'How much difficulty reduces post-lapse stability' },
    { label: 'Forget stability power', description: 'How previous stability affects post-lapse stability' },
    { label: 'Forget retrievability effect', description: 'How retrievability at time of lapse affects new stability' },
    { label: 'Hard penalty', description: 'Multiplier applied to stability growth for Hard ratings (0–1)' },
    { label: 'Easy bonus', description: 'Multiplier applied to stability growth for Easy ratings (1–6)' },
    { label: 'Short-term stability', description: 'Controls stability changes for same-day reviews' },
    { label: 'Short-term offset', description: 'Rating offset for short-term stability calculation' },
    { label: 'Short-term power', description: 'Decay exponent for short-term stability' },
    { label: 'Forgetting curve decay', description: 'Shape of the forgetting curve (lower = slower memory decay)' },
  ];

  // FSRS-7 tracks two memories per card: a long-term one and a short-term one that covers same-day reviews.
  const traceBlock = (term: 'long-term' | 'short-term'): ParameterDescription[] => [
    { label: `Recall gain (${term})`, description: `How much ${term} memory grows after a successful review` },
    { label: `Saturation (${term})`, description: `How much harder a strong ${term} memory is to grow further` },
    { label: `Retrievability effect (${term})`, description: 'Extra growth when you recall a card you were close to forgetting' },
    { label: `Forget scale (${term})`, description: `Base factor for ${term} memory after you forget a card` },
    { label: `Forget power (${term})`, description: 'How much of the previous memory survives a lapse' },
    { label: `Forget retrievability effect (${term})`, description: 'How your recall odds at the lapse affect what survives' },
    { label: `Hard penalty (${term})`, description: 'Growth multiplier for Hard ratings' },
    { label: `Easy bonus (${term})`, description: 'Growth multiplier for Easy ratings' },
  ];

  const parameterDescriptionsV7: ParameterDescription[] = [
    { label: 'Initial stability (Again)', description: 'Starting memory strength when the first rating is Again', decimals: 2 },
    { label: 'Initial stability (Hard)', description: 'Starting memory strength when the first rating is Hard', decimals: 2 },
    { label: 'Initial stability (Good)', description: 'Starting memory strength when the first rating is Good', decimals: 2 },
    { label: 'Initial stability (Easy)', description: 'Starting memory strength when the first rating is Easy', decimals: 2 },
    { label: 'Initial difficulty', description: 'Baseline difficulty for new cards (1 to 10 scale)', decimals: 2 },
    { label: 'Difficulty sensitivity', description: 'How much the first rating affects initial difficulty' },
    { label: 'Difficulty update rate', description: 'How quickly difficulty changes with each review' },
    ...traceBlock('long-term'),
    ...traceBlock('short-term'),
    { label: 'Short-term decay', description: 'How fast short-term memory fades' },
    { label: 'Long-term decay', description: 'How fast long-term memory fades' },
    { label: 'Short-term curve shape', description: 'Shape of the short-term forgetting curve' },
    { label: 'Long-term curve shape', description: 'Shape of the long-term forgetting curve' },
    { label: 'Short-term weight', description: 'How much short-term memory counts toward recall' },
    { label: 'Long-term weight', description: 'How much long-term memory counts toward recall' },
    { label: 'Short-term weight falloff', description: 'How quickly short-term memory counts less as it strengthens' },
    { label: 'Long-term weight growth', description: 'How quickly long-term memory counts more as it strengthens' },
    { label: 'Difficulty effect on weight', description: 'How difficulty shifts recall between short-term and long-term memory' },
    { label: 'Difficulty effect on forgetting', description: 'How difficulty changes how fast long-term memory fades' },
    { label: 'Short-term decay change', description: 'How the short-term fading speed changes as that memory strengthens' },
  ];

  const parameterDescriptions = computed(() => (version.value === 7 ? parameterDescriptionsV7 : parameterDescriptionsV6));

  const validationError = computed(() => parsedState.value.error);
  const retentionError = computed(() => {
    const value = desiredRetention.value;
    if (value === null || Number.isNaN(value) || !Number.isFinite(value)) {
      return 'Desired retention must be a valid number.';
    }

    if (value <= 0 || value >= 1) {
      return 'Desired retention must be between 0 and 1.';
    }

    return null;
  });

  const loadParameters = async (force = false) => {
    const requested = cardType.value;
    try {
      isLoading.value = true;
      const result = await $api<FsrsParametersResponse>('srs/settings', requestOptions());
      if (requested !== cardType.value) return;
      if (force || !hasUserEdited.value || !parametersCsv.value.trim()) {
        parametersCsv.value = result.parameters;
        hasUserEdited.value = false;
      }
      isDefault.value = result.isDefault;
      version.value = result.version ?? 6;
      defaultParameters.value = result.defaultParameters ?? [];
      desiredRetention.value = result.desiredRetention ?? defaultDesiredRetention;
      reviewCount.value = result.reviewCount ?? 0;
      minimumReviews.value = result.minimumReviewsForOptimize ?? 50;
      applyProvenance(result);
    } catch {
      if (requested !== cardType.value) return;
      toast.add({
        severity: 'error',
        summary: 'Error',
        detail: 'Failed to load FSRS parameters.',
        life: 5000,
      });
    } finally {
      if (requested === cardType.value) isLoading.value = false;
    }
  };

  onMounted(() => {
    void loadParameters();
    void loadHealth();
  });

  watch(cardType, async () => {
    void flushRetention();
    typeSwitching.value = true;
    isLoading.value = true;
    parametersCsv.value = '';
    desiredRetention.value = defaultDesiredRetention;
    isDefault.value = false;
    hasUserEdited.value = false;
    optimiseError.value = null;
    showBreakdown.value = false;
    reviewCount.value = 0;
    minimumReviews.value = 50;
    defaultParameters.value = [];
    provenance.value = { source: 'default', fittedAtUtc: null, fittedReviewCount: 0, autoOptimise: true, undoHistoryId: null };
    history.value = null;
    historyFailed.value = false;
    health.value = null;
    workloadCurve.value = null;
    includeNewCards.value = false;
    chartMetric.value = 'reviews';
    previewVisible.value = false;
    reschedulePreview.value = null;
    optimisePreview.value = null;
    const requested = cardType.value;
    await Promise.all([loadParameters(true), loadHealth(), showHistory.value ? loadHistory() : Promise.resolve()]);
    if (requested === cardType.value) typeSwitching.value = false;
  });

  const retentionSaveState = ref<'idle' | 'saving' | 'saved' | 'error'>('idle');
  let pendingRetention: { value: number; options: ReturnType<typeof requestOptions>; type: typeof cardType.value } | null = null;
  let retentionTimer: ReturnType<typeof setTimeout> | undefined;
  let retentionSavedTimer: ReturnType<typeof setTimeout> | undefined;

  const setRetention = (value: number | number[] | null) => {
    if (typeof value !== 'number') return;
    desiredRetention.value = value;
    clearTimeout(retentionTimer);
    pendingRetention = null;
    if (retentionError.value || isLoading.value) return;
    pendingRetention = { value, options: requestOptions(), type: cardType.value };
    retentionTimer = setTimeout(() => void flushRetention(), 700);
  };

  /** Sends retention alone: a stale parameter list would replace parameters the nightly refit has saved since. */
  const saveRetention = async ({ value, options, type }: NonNullable<typeof pendingRetention>) => {
    retentionSaveState.value = 'saving';
    try {
      const result = await $api<FsrsParametersResponse>('srs/settings', { method: 'PUT', body: { desiredRetention: value }, ...options });
      if (type !== cardType.value) return;
      isDefault.value = result.isDefault;
      applyProvenance(result);
      retentionSaveState.value = 'saved';
      clearTimeout(retentionSavedTimer);
      retentionSavedTimer = setTimeout(() => {
        if (retentionSaveState.value === 'saved') retentionSaveState.value = 'idle';
      }, 2500);
    } catch (error: unknown) {
      if (type === cardType.value) retentionSaveState.value = 'error';
      toast.add({
        severity: 'error',
        summary: 'Error',
        detail: extractApiError(error, 'Could not save the desired retention. Please try again.'),
        life: 5000,
      });
    }
  };

  let retentionQueue: Promise<void> = Promise.resolve();

  /** Saves run one after another, so an older value can never land last. */
  function flushRetention() {
    clearTimeout(retentionTimer);
    const pending = pendingRetention;
    pendingRetention = null;
    if (pending) retentionQueue = retentionQueue.then(() => saveRetention(pending));
    return retentionQueue;
  }

  const retryRetention = () => setRetention(desiredRetention.value);

  onBeforeUnmount(() => {
    void flushRetention();
    clearTimeout(retentionSavedTimer);
  });

  const saveParameters = async () => {
    if (validationError.value) {
      toast.add({
        severity: 'error',
        summary: 'Invalid settings',
        detail: validationError.value,
        life: 5000,
      });
      return;
    }

    try {
      isSaving.value = true;
      await flushRetention();
      const requested = cardType.value;
      const result = await $api<FsrsParametersResponse>('srs/settings', {
        method: 'PUT',
        body: { parameters: parametersCsv.value },
        ...requestOptions(),
      });
      if (requested !== cardType.value) return;
      applySettingsResponse(result);
      toast.add({
        severity: 'success',
        summary: 'Saved',
        detail: 'FSRS parameters updated.',
        life: 4000,
      });
    } catch (error: unknown) {
      toast.add({
        severity: 'error',
        summary: 'Error',
        detail: extractApiError(error, 'Failed to update FSRS parameters.'),
        life: 5000,
      });
    } finally {
      isSaving.value = false;
    }
  };

  const confirmResetParameters = () => {
    confirm.require({
      message:
        'This will reset your FSRS parameters and desired retention to the defaults. You will need to reschedule your cards for the changes to take effect.',
      header: 'Reset to default',
      icon: 'pi pi-exclamation-triangle',
      rejectProps: {
        label: 'Cancel',
        severity: 'secondary',
        outlined: true,
      },
      acceptProps: {
        label: 'Reset',
      },
      accept: async () => {
        await resetParameters();
      },
    });
  };

  const resetParameters = async () => {
    try {
      isResetting.value = true;
      clearTimeout(retentionTimer);
      pendingRetention = null;
      const requested = cardType.value;
      const result = await $api<FsrsParametersResponse>('srs/settings', {
        method: 'PUT',
        body: { parameters: '', desiredRetention: defaultDesiredRetention },
        ...requestOptions(),
      });
      if (requested !== cardType.value) return;
      applySettingsResponse(result);
      toast.add({
        severity: 'success',
        summary: 'Reset to default',
        detail: 'FSRS parameters reset to defaults.',
        life: 4000,
      });
    } catch (error: unknown) {
      const message = error instanceof Error ? error.message : 'Failed to reset parameters.';
      toast.add({
        severity: 'error',
        summary: 'Error',
        detail: message,
        life: 5000,
      });
    } finally {
      isResetting.value = false;
    }
  };

  // --- Reschedule preview: projected due counts before anything is saved ----
  const previewVisible = ref(false);
  const previewMode = ref<'optimise' | 'reschedule'>('reschedule');
  const reschedulePreview = ref<ReschedulePreviewResponse | null>(null);
  const optimisePreview = ref<OptimizePreviewResponse | null>(null);
  const isApplying = ref(false);

  // The server always adds the saved retention first; these are the lower targets offered next to it.
  const previewRetentions = () => {
    const base = Number(desiredRetention.value) || defaultDesiredRetention;
    const candidates = [base, base - 0.05, base - 0.1, base - 0.15].map((r) => Math.round(r * 100) / 100);
    return [...new Set(candidates)].filter((r, i) => i === 0 || r >= 0.7);
  };

  const openReschedulePreview = async () => {
    try {
      isRecomputing.value = true;
      await flushRetention();
      const requested = cardType.value;
      const preview = await $api<ReschedulePreviewResponse>('srs/settings/reschedule-preview', {
        method: 'POST',
        body: { desiredRetentions: previewRetentions() },
        ...requestOptions(),
      });
      if (requested !== cardType.value) return;
      reschedulePreview.value = preview;
      optimisePreview.value = null;
      previewMode.value = 'reschedule';
      previewVisible.value = true;
    } catch (error: unknown) {
      toast.add({
        severity: 'error',
        summary: 'Error',
        detail: extractApiError(error, 'Could not calculate the new schedule.'),
        life: 5000,
      });
    } finally {
      isRecomputing.value = false;
    }
  };

  const applyPreview = async (choice: { desiredRetention: number; reschedule: boolean }) => {
    const optimised = previewMode.value === 'optimise' ? optimisePreview.value : null;
    try {
      isApplying.value = true;
      const requested = cardType.value;
      const result = await $api<FsrsParametersResponse & { rescheduled: boolean }>('srs/settings/apply', {
        method: 'POST',
        body: {
          parameters: optimised?.parameterValues ?? null,
          desiredRetention: choice.desiredRetention,
          reschedule: choice.reschedule,
        },
        ...requestOptions(),
      });
      if (requested !== cardType.value) return;
      applySettingsResponse(result);
      previewVisible.value = false;

      const retentionText = `Desired retention set to ${Math.round(result.desiredRetention * 1000) / 10}%.`;
      const detail = optimised
        ? `FSRS-${version.value} parameters saved. ${result.rescheduled ? 'Cards have been rescheduled. ' : ''}${retentionText}`
        : `Your cards have been rescheduled. ${retentionText}`;
      toast.add({
        severity: 'success',
        summary: optimised ? 'Optimisation saved' : 'Reschedule complete',
        detail,
        life: 6000,
      });
    } catch (error: unknown) {
      toast.add({
        severity: 'error',
        summary: 'Error',
        detail: extractApiError(error, 'Could not save your settings. Please try again.'),
        life: 5000,
      });
    } finally {
      isApplying.value = false;
    }
  };

  const confirmSwitchModel = (target: number) => {
    if (target === version.value || isSwitchingModel.value) return;
    const optimiseAfter = canOptimise.value;
    confirm.require({
      message: optimiseAfter
        ? "Switching memory model only changes future reviews until you optimise or reschedule. After switching, Jiten optimises your parameters and shows how many cards would become due before anything is rescheduled."
        : 'Switching memory model only changes future reviews until you reschedule your cards.',
      header: `Switch to FSRS-${target}`,
      rejectProps: {
        label: 'Cancel',
        severity: 'secondary',
        outlined: true,
      },
      acceptProps: {
        label: optimiseAfter ? 'Switch and optimise' : 'Switch',
      },
      accept: async () => {
        if ((await switchModel(target)) && optimiseAfter) await optimiseParameters();
      },
    });
  };

  const switchModel = async (target: number) => {
    try {
      isSwitchingModel.value = true;
      await flushRetention();
      const requested = cardType.value;
      const result = await $api<FsrsParametersResponse>('srs/settings/model', {
        method: 'POST',
        body: { version: target },
        ...requestOptions(),
      });
      if (requested !== cardType.value) return false;
      applySettingsResponse(result);
      showBreakdown.value = false;
      toast.add({
        severity: 'success',
        summary: `Switched to FSRS-${result.version}`,
        detail: 'Memory model updated.',
        life: 5000,
      });
      return true;
    } catch (error: unknown) {
      toast.add({
        severity: 'error',
        summary: 'Switch failed',
        detail: extractApiError(error, 'The model could not be switched. Please try again.'),
        life: 5000,
      });
      return false;
    } finally {
      isSwitchingModel.value = false;
    }
  };

  const optimiseParameters = async () => {
    try {
      isOptimising.value = true;
      await flushRetention();
      optimiseError.value = null;
      const requested = cardType.value;
      const result = await $api<OptimizePreviewResponse>('srs/settings/optimize/preview', {
        method: 'POST',
        body: { desiredRetentions: previewRetentions() },
        ...requestOptions(),
      });
      if (requested !== cardType.value) return;
      optimisePreview.value = result;
      reschedulePreview.value = result.preview;
      previewMode.value = 'optimise';
      previewVisible.value = true;
    } catch (error: unknown) {
      const message = extractApiError(error, 'Failed to optimise parameters.');
      optimiseError.value = message;
      toast.add({
        severity: 'error',
        summary: 'Optimisation failed',
        detail: message,
        life: 5000,
      });
    } finally {
      isOptimising.value = false;
    }
  };

  const setAutoOptimise = async (value: boolean) => {
    const previous = provenance.value.autoOptimise;
    provenance.value.autoOptimise = value;
    try {
      isTogglingAuto.value = true;
      const requested = cardType.value;
      const result = await $api<FsrsParametersResponse>('srs/settings', { method: 'PUT', body: { autoOptimise: value }, ...requestOptions() });
      if (requested === cardType.value) applyProvenance(result);
    } catch (error: unknown) {
      provenance.value.autoOptimise = previous;
      toast.add({
        severity: 'error',
        summary: 'Error',
        detail: extractApiError(error, 'Could not save this setting. Please try again.'),
        life: 5000,
      });
    } finally {
      isTogglingAuto.value = false;
    }
  };

  const loadHistory = async () => {
    const requested = cardType.value;
    try {
      const entries = await $api<FsrsParameterHistoryEntry[]>('srs/settings/history', requestOptions());
      if (requested !== cardType.value) return;
      history.value = entries;
      historyFailed.value = false;
    } catch {
      if (requested === cardType.value) historyFailed.value = history.value == null;
    }
  };

  const toggleHistory = () => {
    showHistory.value = !showHistory.value;
    if (showHistory.value) void loadHistory();
  };

  const restoreHistory = async (id: number) => {
    try {
      isRestoring.value = true;
      await flushRetention();
      const result = await $api<FsrsParametersResponse>(`srs/settings/history/${id}/restore`, { method: 'POST' });
      applySettingsResponse(result);
      showBreakdown.value = false;
      toast.add({
        severity: 'success',
        summary: 'Parameters restored',
        detail: 'Your earlier parameters are back in use. Due dates have not moved.',
        life: 5000,
      });
    } catch (error: unknown) {
      toast.add({
        severity: 'error',
        summary: 'Restore failed',
        detail: extractApiError(error, 'These parameters could not be restored. Please try again.'),
        life: 5000,
      });
    } finally {
      isRestoring.value = false;
    }
  };

  // --- Review-history health check ------------------------------------------
  const health = ref<FsrsHealthResponse | null>(null);
  const healthLoading = ref(false);
  const isRemapping = ref(false);

  const loadHealth = async () => {
    const requested = cardType.value;
    try {
      healthLoading.value = true;
      const result = await $api<FsrsHealthResponse>('srs/settings/health', requestOptions());
      if (requested === cardType.value) health.value = result;
    } catch {
      if (requested === cardType.value) health.value = null;
    } finally {
      if (requested === cardType.value) healthLoading.value = false;
    }
  };

  const ratingLabels = ['Again', 'Hard', 'Good', 'Easy'];
  const ratingColors = ['#ef4444', '#f59e0b', '#22c55e', '#3b82f6'];

  const ratingBreakdown = computed(() => {
    const h = health.value;
    if (!h || h.totalReviews === 0) return [];
    return h.ratingCounts.map((count, i) => ({
      label: ratingLabels[i]!,
      color: ratingColors[i]!,
      count,
      pct: (count / h.totalReviews) * 100,
    }));
  });

  const sameDayPct = computed(() => {
    const h = health.value;
    if (!h || h.totalReviews === 0) return 0;
    return (h.sameDayReviews / h.totalReviews) * 100;
  });

  // Whether there is anything noteworthy to surface; when clean we keep the panel quiet.
  const hasHealthInsight = computed(() => {
    const h = health.value;
    if (!h) return false;
    return h.likelyHardAsFail || h.neverUsesHard || h.neverUsesEasy || sameDayPct.value >= 40;
  });

  const confirmRemapHard = () => {
    confirm.require({
      message: isKanji.value
        ? 'This rewrites every historical Hard rating, for words and kanji, to Again and reschedules your cards. Use this only if you have been pressing Hard for cards you actually failed. This cannot be undone.'
        : 'This rewrites every historical Hard rating to Again and reschedules your cards. Use this only if you have been pressing Hard for cards you actually failed. This cannot be undone.',
      header: 'Remap Hard → Again',
      icon: 'pi pi-exclamation-triangle',
      rejectProps: { label: 'Cancel', severity: 'secondary', outlined: true },
      acceptProps: { label: 'Remap', severity: 'warn' },
      accept: async () => {
        await remapHard();
      },
    });
  };

  const remapHard = async () => {
    try {
      isRemapping.value = true;
      const result = await $api<{ remapped: number; rescheduled: boolean }>('srs/settings/remap-hard', {
        method: 'POST',
        body: { reschedule: true },
      });
      await Promise.all([loadHealth(), loadParameters(true)]);
      const detail =
        result.remapped === 0
          ? 'No Hard reviews found to remap.'
          : result.rescheduled
            ? `${result.remapped} Hard reviews remapped to Again and cards rescheduled.`
            : `${result.remapped} Hard reviews remapped to Again.`;
      toast.add({
        severity: result.remapped === 0 ? 'info' : 'success',
        summary: result.remapped === 0 ? 'Nothing to remap' : 'Remap complete',
        detail,
        life: 6000,
      });
    } catch (error: unknown) {
      const message = error instanceof Error ? error.message : 'Failed to remap reviews.';
      toast.add({ severity: 'error', summary: 'Remap failed', detail: message, life: 5000 });
    } finally {
      isRemapping.value = false;
    }
  };

  // --- Workload-vs-retention feedback ---------------------------------------
  const workloadCurve = ref<FsrsWorkloadCurveResponse | null>(null);
  const workloadLoading = ref(false);
  const includeNewCards = ref(false);
  let workloadDebounce: ReturnType<typeof setTimeout> | null = null;

  const loadWorkloadCurve = async () => {
    const requested = cardType.value;
    try {
      workloadLoading.value = true;
      const result = await $api<FsrsWorkloadCurveResponse>('srs/workload-curve', {
        query: { includeNewCards: includeNewCards.value, ...cardTypeQuery.value },
      });
      if (requested === cardType.value) workloadCurve.value = result;
    } catch {
      if (requested === cardType.value) workloadCurve.value = null;
    } finally {
      if (requested === cardType.value) workloadLoading.value = false;
    }
  };

  // The simulation is CPU-heavy (multi-second for large collections), so it is NOT run on page load — the
  // user triggers it with the Simulate button. Once a curve exists, changing the new-cards toggle (or
  // saving/optimising) re-runs it; otherwise nothing fires.
  watch(includeNewCards, () => {
    if (!workloadCurve.value) return;
    if (workloadDebounce) clearTimeout(workloadDebounce);
    workloadDebounce = setTimeout(() => void loadWorkloadCurve(), 200);
  });

  // Slider bounds are intentionally generous and never clamp the user's own value: some learners run
  // much lower retention on purpose, so if the saved value sits below the floor we extend the floor.
  const sliderMin = computed(() => Math.min(0.7, Number(desiredRetention.value) || 0.9));
  const sliderMax = computed(() => Math.max(0.98, Number(desiredRetention.value) || 0.9));

  interface WorkloadAt {
    multiplier: number;
    reviewsPerDay: number;
    minutesPerDay: number;
    recallPct: number;
  }

  // Linear interpolation of the simulated curve at an arbitrary retention, so the live readout updates
  // smoothly as the slider drags without a request per tick.
  function interpolateCurve(r: number): WorkloadAt | null {
    const pts = workloadCurve.value?.points;
    if (!pts || pts.length === 0) return null;
    const at = (p: WorkloadCurvePoint): WorkloadAt => ({
      multiplier: p.multiplier,
      reviewsPerDay: p.reviewsPerDay,
      minutesPerDay: p.minutesPerDay,
      recallPct: p.recallPct,
    });
    if (r <= pts[0]!.retention) return at(pts[0]!);
    const last = pts[pts.length - 1]!;
    if (r >= last.retention) return at(last);
    for (let i = 0; i < pts.length - 1; i++) {
      const a = pts[i]!;
      const b = pts[i + 1]!;
      if (r >= a.retention && r <= b.retention) {
        const t = (r - a.retention) / (b.retention - a.retention);
        const mix = (x: number, y: number) => x + t * (y - x);
        return {
          multiplier: mix(a.multiplier, b.multiplier),
          reviewsPerDay: mix(a.reviewsPerDay, b.reviewsPerDay),
          minutesPerDay: mix(a.minutesPerDay, b.minutesPerDay),
          recallPct: mix(a.recallPct, b.recallPct),
        };
      }
    }
    return null;
  }

  const liveWorkload = computed(() => interpolateCurve(Number(desiredRetention.value)));
  const baseRetention = computed(() => workloadCurve.value?.baseRetention ?? defaultDesiredRetention);

  const multiplierLabel = computed(() => {
    const m = liveWorkload.value?.multiplier;
    if (m == null) return null;
    return m >= 9.95 ? Math.round(m).toString() : m.toFixed(1);
  });

  const multiplierColor = computed(() => {
    const m = liveWorkload.value?.multiplier ?? 1;
    if (m <= 1.05) return 'text-green-600 dark:text-green-400';
    if (m <= 1.5) return 'text-amber-600 dark:text-amber-400';
    return 'text-red-600 dark:text-red-400';
  });

  const reviewsPerDayLabel = computed(() => {
    const n = liveWorkload.value?.reviewsPerDay;
    if (n == null) return null;
    return n >= 10 ? Math.round(n).toString() : n.toFixed(1);
  });

  const minutesPerDayLabel = computed(() => {
    const n = liveWorkload.value?.minutesPerDay;
    if (n == null) return null;
    return n >= 10 ? Math.round(n).toString() : n.toFixed(1);
  });

  const recallPctLabel = computed(() => {
    const n = liveWorkload.value?.recallPct;
    return n == null ? null : Math.round(n).toString();
  });

  // Per-maturity review speed (seconds/card) measured from the user's own history — shown so the time
  // estimate is transparent about where it comes from.
  const speedBreakdown = computed(() => {
    const c = workloadCurve.value;
    if (!c) return null;
    const fmt = (s: number) => `${Math.round(s * 10) / 10}s`;
    return `mature ${fmt(c.matureSeconds)} · young ${fmt(c.youngSeconds)} · learning ${fmt(c.learningSeconds)}`;
  });

  const hasWorkloadData = computed(() => (workloadCurve.value?.points.length ?? 0) >= 2 && (workloadCurve.value?.total ?? 0) > 0);

  // Which curve the chart plots. The headline readout always shows reviews + time + recall together; the
  // chart shows one axis at a time so the scales stay readable.
  type WorkloadMetric = 'reviews' | 'time' | 'recall';
  const chartMetric = ref<WorkloadMetric>('reviews');
  const metricOptions: { key: WorkloadMetric; label: string }[] = [
    { key: 'reviews', label: 'Reviews' },
    { key: 'time', label: 'Time' },
    { key: 'recall', label: 'Recall' },
  ];
  interface MetricCfg {
    axis: string;
    color: string;
    bg: string;
    pick: (p: WorkloadCurvePoint) => number;
    fmt: (v: number) => string;
    caption: string;
    yMin?: number;
    yMax?: number;
  }
  const metricConfig: Record<WorkloadMetric, MetricCfg> = {
    reviews: {
      axis: 'Reviews / day',
      color: 'rgb(37, 99, 235)',
      bg: 'rgba(37, 99, 235, 0.12)',
      pick: (p) => p.reviewsPerDay,
      fmt: (v) => `≈ ${Math.round(v)} reviews/day`,
      caption: 'Cards you’d review per day on average — the raw workload.',
      yMin: 0,
    },
    time: {
      axis: 'Minutes / day',
      color: 'rgb(217, 119, 6)',
      bg: 'rgba(217, 119, 6, 0.12)',
      pick: (p) => p.minutesPerDay,
      fmt: (v) => `≈ ${Math.round(v * 10) / 10} min/day`,
      caption: 'Estimated minutes per day, costed from your own per-maturity review speed.',
      yMin: 0,
    },
    recall: {
      axis: 'Recall (%)',
      color: 'rgb(16, 185, 129)',
      bg: 'rgba(16, 185, 129, 0.12)',
      pick: (p) => p.recallPct,
      fmt: (v) => `≈ ${Math.round(v)}% recalled`,
      caption: 'Share of your whole collection you’d recall on an average day — the payoff for the workload.',
      yMax: 100,
    },
  };

  const workloadChartData = computed<ChartData<'line'>>(() => {
    const pts = workloadCurve.value?.points ?? [];
    const cfg = metricConfig[chartMetric.value];
    // Highlight the grid point closest to the current slider value.
    const current = Number(desiredRetention.value);
    let nearest = 0;
    let bestDist = Infinity;
    pts.forEach((p, i) => {
      const d = Math.abs(p.retention - current);
      if (d < bestDist) {
        bestDist = d;
        nearest = i;
      }
    });
    return {
      labels: pts.map((p) => `${Math.round(p.retention * 100)}%`),
      datasets: [
        {
          label: cfg.axis,
          data: pts.map((p) => cfg.pick(p)),
          borderColor: cfg.color,
          backgroundColor: cfg.bg,
          borderWidth: 2,
          cubicInterpolationMode: 'monotone' as const,
          fill: true,
          pointRadius: pts.map((_, i) => (i === nearest ? 6 : 3)),
          pointBackgroundColor: pts.map((_, i) => (i === nearest ? 'rgb(239, 68, 68)' : cfg.color)),
        },
      ],
    };
  });

  const workloadChartOptions = computed<ChartOptions<'line'>>(() => {
    const cfg = metricConfig[chartMetric.value];
    return {
      responsive: true,
      maintainAspectRatio: false,
      layout: { padding: { top: 8, bottom: 4 } },
      plugins: {
        datalabels: { display: false },
        legend: { display: false },
        tooltip: {
          callbacks: {
            title: (items) => `${items[0]?.label} retention`,
            label: (ctx) => cfg.fmt(ctx.raw as number),
          },
        },
      },
      scales: {
        y: {
          // Recall lives near the top of the scale, so auto-range it (forcing 0 flattens the curve);
          // absolute counts/minutes anchor at 0.
          min: cfg.yMin,
          max: cfg.yMax,
          title: { display: true, text: cfg.axis },
          grid: { color: 'rgba(107, 114, 128, 0.15)' },
        },
        x: { title: { display: true, text: 'Desired retention' }, grid: { display: false } },
      },
    };
  });
</script>

<template>
  <section v-show="visible" aria-labelledby="fsrs-settings-title">
    <div class="flex flex-wrap items-center justify-between gap-2">
      <h3 id="fsrs-settings-title" class="text-lg font-semibold">{{ isKanji ? 'FSRS for Kanji' : showSwitch ? 'FSRS for Words' : 'FSRS' }}</h3>
      <SrsCardTypeSwitch />
    </div>
    <p v-if="isKanji" class="mt-1 text-sm text-muted-color">These settings only apply to kanji cards. Your word cards keep their own parameters.</p>
    <div class="relative mt-3">
      <div v-if="typeSwitching" class="absolute inset-x-0 top-24 flex justify-center">
        <ProgressSpinner style="width: 2rem; height: 2rem" stroke-width="6" aria-label="Loading settings" />
      </div>
      <div class="flex flex-col gap-4" :class="{ invisible: typeSwitching }">
        <SettingsSrsSection
          title="Desired Retention"
          description="Target recall rate. Higher means you remember more, but review more often. A change applies to each card the next time you grade it, or to all of them once you reschedule."
          keywords="fsrs workload simulation simulate recall target"
        >
          <div class="flex flex-wrap items-center gap-x-4 gap-y-3">
            <Slider
              :model-value="desiredRetention"
              :min="sliderMin"
              :max="sliderMax"
              :step="0.01"
              :disabled="isLoading"
              aria-label="Desired retention"
              class="w-full sm:w-64"
              @update:model-value="setRetention"
            />
            <InputNumber
              :model-value="desiredRetention"
              class="w-28"
              input-class="w-28"
              :min="0.01"
              :max="0.99"
              :step="0.01"
              :min-fraction-digits="2"
              :max-fraction-digits="4"
              :disabled="isLoading"
              aria-label="Desired retention"
              @update:model-value="setRetention"
            />
            <span class="flex min-h-6 items-center"><SrsSaveStatus :state="retentionSaveState" @retry="retryRetention" /></span>
          </div>
          <Message v-if="retentionError" key="retention-error" severity="error" :closable="false">
            {{ retentionError }}
          </Message>

          <SettingsSubsection title="Workload Simulation" keywords="simulate reviews time recall chart">
            <p class="text-sm text-surface-600 dark:text-surface-400">See how reviews, time and recall change with your desired retention.</p>

            <div class="flex items-center gap-2 mt-3">
              <ToggleSwitch v-model="includeNewCards" inputId="includeNewCards" :disabled="workloadLoading" />
              <label for="includeNewCards" class="text-sm cursor-pointer text-gray-600 dark:text-gray-300">Include future new cards in the estimate</label>
              <span v-if="workloadLoading" class="flex items-center gap-1 text-xs text-gray-400"> <i class="pi pi-spin pi-spinner text-xs" /> Updating… </span>
            </div>

            <Button label="Simulate" icon="pi pi-chart-line" :loading="workloadLoading" class="mt-3" @click="loadWorkloadCurve" />

            <template v-if="hasWorkloadData && liveWorkload">
              <div class="flex flex-wrap items-baseline gap-x-4 gap-y-1 mt-3">
                <div class="text-sm">
                  <span class="font-semibold text-lg tabular-nums" :class="multiplierColor">{{ multiplierLabel }}×</span>
                  <span class="text-gray-500 dark:text-gray-400"> the reviews of {{ Math.round(baseRetention * 100) }}% retention</span>
                </div>
                <div class="text-sm text-gray-600 dark:text-gray-300">
                  ≈ <span class="font-semibold tabular-nums">{{ reviewsPerDayLabel }}</span> reviews/day,
                  <span class="font-semibold tabular-nums">{{ minutesPerDayLabel }}</span> min/day,
                  <span class="font-semibold tabular-nums">{{ recallPctLabel }}%</span> recall
                </div>
              </div>
              <p class="text-xs text-surface-600 dark:text-surface-400 mt-1">
                Projected from your current cards{{ includeNewCards ? ' plus future new cards' : '' }}, not capped by your daily limit.
              </p>
              <p v-if="speedBreakdown" class="text-xs text-surface-600 dark:text-surface-400 mt-0.5">Time uses your measured review speed: {{ speedBreakdown }}.</p>

              <div class="flex rounded-lg bg-surface-100 dark:bg-surface-800 p-0.5 text-xs mt-3 w-fit">
                <button
                  v-for="opt in metricOptions"
                  :key="opt.key"
                  class="px-2.5 py-1 rounded-md transition-colors"
                  :class="
                    chartMetric === opt.key
                      ? 'bg-surface-0 dark:bg-surface-700 shadow-sm font-medium text-gray-800 dark:text-gray-100'
                      : 'text-gray-500 dark:text-gray-400 hover:text-gray-700 dark:hover:text-gray-300'
                  "
                  @click="chartMetric = opt.key"
                >
                  {{ opt.label }}
                </button>
              </div>
              <div class="mt-2 transition-opacity" :class="{ 'opacity-40': workloadLoading }" style="height: 180px">
                <Line :data="workloadChartData" :options="workloadChartOptions" />
              </div>
              <p class="text-xs text-surface-600 dark:text-surface-400 mt-1">{{ metricConfig[chartMetric].caption }}</p>
            </template>

            <p v-else-if="workloadCurve" class="text-sm text-gray-500 dark:text-gray-400 mt-3">Start reviewing to see a workload estimate here.</p>
          </SettingsSubsection>
        </SettingsSrsSection>

        <SettingsSrsSection
          title="Optimise Parameters"
          keywords="fsrs optimiser optimize automatic update history undo review health hard again good easy same-day button usage remap"
        >
          <p class="-mt-4 text-sm leading-relaxed text-muted-color">
            Analyse your review history to find the optimal FSRS-{{ version }} parameters for your memory patterns. <br />
            The more reviews you have, the more accurate the optimisation will be.<template v-if="!provenance.autoOptimise">
              It is recommended to optimise every time your number of reviews doubles.</template>
            <br />You currently have {{ formatNumber(reviewCount) }} {{ isKanji ? 'kanji ' : '' }}reviews.
          </p>

          <div class="rounded-lg border border-surface-200 bg-surface-50 p-3 dark:border-surface-700 dark:bg-surface-800/40">
            <h4 class="mb-3 text-sm font-medium text-gray-700 dark:text-gray-200">Review History Health</h4>
            <template v-if="health && health.totalReviews > 0">
              <div>
                <div class="flex items-center justify-between text-xs text-gray-500 dark:text-gray-400 mb-1">
                  <span>Button usage</span>
                  <span class="tabular-nums">{{ formatNumber(health.totalReviews) }} reviews · {{ Math.round(sameDayPct) }}% same-day</span>
                </div>
                <div class="flex h-3 w-full overflow-hidden rounded-full bg-surface-200 dark:bg-surface-700">
                  <div
                    v-for="seg in ratingBreakdown"
                    :key="seg.label"
                    class="h-full"
                    :style="{ width: seg.pct + '%', backgroundColor: seg.color }"
                    :title="`${seg.label}: ${seg.count} (${Math.round(seg.pct)}%)`"
                  />
                </div>
                <div class="flex flex-wrap gap-x-4 gap-y-1 mt-2">
                  <div v-for="seg in ratingBreakdown" :key="seg.label" class="flex items-center gap-1.5 text-xs text-gray-600 dark:text-gray-300">
                    <span class="inline-block h-2.5 w-2.5 rounded-sm" :style="{ backgroundColor: seg.color }" />
                    <span>{{ seg.label }}</span>
                    <span class="tabular-nums text-gray-400">{{ Math.round(seg.pct) }}%</span>
                  </div>
                </div>
              </div>

              <div v-if="hasHealthInsight" class="mt-3 flex flex-col gap-2">
                <div
                  v-if="health.likelyHardAsFail"
                  class="flex flex-wrap items-center gap-2 rounded-md bg-amber-50 dark:bg-amber-900/20 border border-amber-200 dark:border-amber-800/50 px-3 py-2"
                >
                  <i class="pi pi-exclamation-triangle text-amber-600 dark:text-amber-400 text-sm" />
                  <span class="text-sm text-amber-800 dark:text-amber-200">
                    You press <b>Hard</b> often but almost never <b>Again</b>. If Hard is your "I failed" button, it skews optimisation. Hard should mean "recalled,
                    but with difficulty".
                  </span>
                  <Button label="Remap Hard → Again" size="small" severity="warn" outlined class="ml-auto" :loading="isRemapping" @click="confirmRemapHard" />
                </div>
                <div v-if="health.neverUsesHard" class="flex items-center gap-2 text-sm text-gray-600 dark:text-gray-300">
                  <i class="pi pi-info-circle text-sky-500 text-sm" />
                  You have never pressed <b>Hard</b>. Using it for cards you barely recalled gives the optimiser more to work with.
                </div>
                <div v-if="health.neverUsesEasy" class="flex items-center gap-2 text-sm text-gray-600 dark:text-gray-300">
                  <i class="pi pi-info-circle text-sky-500 text-sm" />
                  You have never pressed <b>Easy</b>. Reserve it for cards that felt effortless.
                </div>
                <div v-if="sameDayPct >= 40 && !health.likelyHardAsFail" class="flex items-center gap-2 text-sm text-gray-600 dark:text-gray-300">
                  <i class="pi pi-info-circle text-sky-500 text-sm" />
                  {{ Math.round(sameDayPct) }}% of your reviews repeat a card the same day. Heavy same-day cramming can make optimisation less representative of
                  long-term memory.
                </div>
              </div>
            </template>
            <p v-else class="min-h-14 text-sm text-surface-600 dark:text-surface-400">{{ healthLoading ? 'Loading review history' : 'No reviews yet. Study some cards to see this.' }}</p>
          </div>

          <Button
            class="self-start"
            :label="canOptimise ? 'Optimise' : `Available after ${minimumReviews} ${isKanji ? 'kanji ' : ''}reviews`"
            icon="pi pi-sparkles"
            :loading="isOptimising"
            :disabled="!canOptimise || isLoading || isSaving || isRecomputing || isResetting || isSwitchingModel"
            @click="optimiseParameters"
          />
          <p v-if="!canOptimise && !isLoading" class="text-sm text-surface-500 dark:text-surface-400">
            You have {{ formatNumber(reviewCount) }} of {{ minimumReviews }} {{ isKanji ? 'kanji ' : '' }}reviews needed. Keep studying to unlock optimisation.
          </p>
          <Message v-if="optimiseError" key="optimise-error" severity="error" :closable="false">
            {{ optimiseError }}
          </Message>

          <div
            class="rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-50 dark:bg-surface-800/40 p-3"
            :class="{ invisible: isLoading }"
          >
            <div class="flex items-center gap-2">
              <ToggleSwitch
                :model-value="provenance.autoOptimise && !usesEditedParameters"
                input-id="autoOptimise"
                :disabled="isLoading || isTogglingAuto || usesEditedParameters"
                @update:model-value="setAutoOptimise"
              />
              <label for="autoOptimise" class="text-sm font-medium text-gray-700 dark:text-gray-200" :class="usesEditedParameters ? 'cursor-default' : 'cursor-pointer'">
                Update parameters automatically
              </label>
            </div>
            <p class="text-xs text-gray-500 dark:text-gray-400 mt-1.5">
              <template v-if="usesEditedParameters">Off while you use parameters you edited. Optimise or reset them to turn it back on.</template>
              <template v-else>
                Jiten automatically optimises your parameters as your review history grows for the best learning experience. Cards are not rescheduled, due dates stay where they are. Recommended to leave on unless you want to change parameters manually.
              </template>
            </p>
            <div class="flex flex-wrap items-center gap-x-3 gap-y-1 mt-3 text-sm text-gray-600 dark:text-gray-300">
              <span class="flex items-center gap-1.5">
                <i class="pi pi-history text-xs text-gray-400" aria-hidden="true" />
                {{ provenanceLine }}
              </span>
              <button
                v-if="provenance.undoHistoryId != null"
                type="button"
                class="text-primary underline cursor-pointer disabled:opacity-60 disabled:cursor-wait"
                :disabled="isRestoring"
                @click="restoreHistory(provenance.undoHistoryId)"
              >
                Undo
              </button>
              <button type="button" class="text-primary underline cursor-pointer" :aria-expanded="showHistory" @click="toggleHistory">
                {{ showHistory ? 'Hide history' : 'History' }}
              </button>
            </div>

            <div v-if="showHistory" class="mt-3">
              <p v-if="historyFailed" class="text-sm text-gray-500 dark:text-gray-400">History could not be loaded. Close and reopen it to try again.</p>
              <ul v-else-if="history == null" class="flex flex-col gap-2" aria-busy="true">
                <li v-for="n in 3" :key="n" class="h-10 rounded bg-surface-100 dark:bg-surface-800 animate-pulse" />
              </ul>
              <p v-else-if="history.length === 0" class="text-sm text-gray-500 dark:text-gray-400">
                No changes yet. Optimising, editing or an automatic update will add an entry here.
              </p>
              <ul v-else class="divide-y divide-surface-200 dark:divide-surface-700 rounded border border-surface-200 dark:border-surface-700">
                <li v-for="{ entry, details } in historyRows" :key="entry.id" class="flex flex-wrap items-center justify-between gap-x-3 gap-y-1 px-3 py-2 first:rounded-t last:rounded-b row-hover">
                  <div class="min-w-0">
                    <div
                      class="flex flex-wrap items-baseline gap-x-2 text-sm"
                      :class="entry.revertedAtUtc ? 'text-gray-400 dark:text-gray-500' : 'text-gray-700 dark:text-gray-200'"
                    >
                      <Tooltip :content="formatDateLong(entry.createdAtUtc)">
                        <span class="tabular-nums font-medium">{{ formatDateOmitCurrentYear(entry.createdAtUtc) }}</span>
                      </Tooltip>
                      <span>{{ fsrsSourceLabel(entry.source) }}</span>
                      <span class="text-xs text-gray-400">FSRS-{{ entry.version }}</span>
                    </div>
                    <div v-if="details.length" class="flex flex-wrap gap-x-3 text-xs text-gray-500 dark:text-gray-400">
                      <span v-for="detail in details" :key="detail">{{ detail }}</span>
                    </div>
                  </div>
                  <span v-if="entry.isCurrent" class="text-xs font-medium text-green-700 dark:text-green-400">In use</span>
                  <div v-else class="flex items-center gap-2">
                    <span v-if="entry.revertedAtUtc" class="text-xs text-gray-400 dark:text-gray-500">Undone</span>
                    <Button label="Restore" size="small" severity="secondary" outlined :disabled="isRestoring" @click="restoreHistory(entry.id)" />
                  </div>
                </li>
              </ul>
            </div>
          </div>
        </SettingsSrsSection>

        <SettingsSrsSection title="Reschedule" keywords="fsrs recalculate due dates">
          <p class="-mt-4 text-sm leading-relaxed text-muted-color">
            Recalculates every due date from your review history. You will see how many {{ isKanji ? 'kanji cards' : 'cards' }} would become due before anything changes.
          </p>
          <Button class="self-start" :label="isKanji ? 'Reschedule all kanji cards' : 'Reschedule all cards'" :loading="isRecomputing" :disabled="isLoading || isSaving || isOptimising" @click="openReschedulePreview" />
        </SettingsSrsSection>

        <SettingsSrsSection
          title="Memory Model"
          description="The new FSRS-7 learns from reviews done on the same day, like your learning steps and relearning after Again, making it better at predicting short gaps than FSRS-6. Switching will only affect your future reviews until you reschedule or optimise."
          keywords="fsrs-7 fsrs-6 version switch"
        >
          <div class="flex flex-wrap items-center gap-3">
            <SelectButton
              :model-value="version"
              :options="modelOptions"
              option-label="label"
              option-value="value"
              :allow-empty="false"
              :disabled="isLoading || isSwitchingModel || isOptimising"
              aria-label="Memory model"
              @update:model-value="confirmSwitchModel"
            />
            <ProgressSpinner v-if="isSwitchingModel" style="width: 1.5rem; height: 1.5rem" stroke-width="6" aria-label="Switching model" />
          </div>

          <SettingsMore label="Raw Parameters" keywords="edit advanced weights reset breakdown">
            <p class="text-sm text-gray-600 dark:text-gray-300 mb-3">
              {{ expectedCount }} comma-separated numbers that control FSRS scheduling. These are set automatically when you optimise, but you can also edit them
              manually.
            </p>
            <Textarea v-model="parametersCsv" class="w-full" rows="3" placeholder="0.2172, 1.1771, 3.2602, ..." @update:modelValue="hasUserEdited = true" />
            <div class="mt-2 text-sm text-surface-600 dark:text-surface-400">
              Values: <b>{{ valueCount }}</b> / {{ expectedCount }}
            </div>
            <Message v-if="validationError" key="fsrs-params-error" severity="error" :closable="false" class="mt-2">
              {{ validationError }}
            </Message>
            <Message v-else-if="isDefault" key="fsrs-params-default" severity="info" :closable="false" class="mt-2"> Using default FSRS settings. </Message>

            <div v-if="parsedValues && defaultParameters.length === parameterDescriptions.length" class="mt-3">
              <button class="text-sm text-primary cursor-pointer underline" @click="showBreakdown = !showBreakdown">
                {{ showBreakdown ? 'Hide' : 'Show' }} parameter breakdown
              </button>
              <div v-if="showBreakdown" class="mt-2 rounded border border-surface-200 dark:border-surface-700 overflow-hidden">
                <table class="w-full text-sm">
                  <thead>
                    <tr class="bg-surface-50 dark:bg-surface-800">
                      <th class="text-left px-3 py-2 font-medium">#</th>
                      <th class="text-left px-3 py-2 font-medium">Parameter</th>
                      <th class="text-right px-3 py-2 font-medium">Value</th>
                      <th class="text-right px-3 py-2 font-medium">Default</th>
                      <th class="text-left px-3 py-2 font-medium hidden md:table-cell">Description</th>
                    </tr>
                  </thead>
                  <tbody>
                    <tr v-for="(desc, i) in parameterDescriptions" :key="i" class="border-t border-surface-100 dark:border-surface-700 row-hover">
                      <td class="px-3 py-1.5 text-surface-500 dark:text-surface-400 tabular-nums">{{ i }}</td>
                      <td class="px-3 py-1.5 font-medium">
                        <span class="md:hidden">
                          <Tooltip :content="desc.description">
                            <span class="cursor-help">{{ desc.label }}</span>
                          </Tooltip>
                        </span>
                        <span class="hidden md:inline">{{ desc.label }}</span>
                      </td>
                      <td class="px-3 py-1.5 text-right tabular-nums">
                        {{ desc.decimals != null ? parsedValues![i].toFixed(desc.decimals) : parsedValues![i].toPrecision(4) }}
                        <span v-if="desc.unit" class="text-surface-400 ml-0.5">{{ desc.unit }}</span>
                      </td>
                      <td class="px-3 py-1.5 text-right tabular-nums text-surface-400">
                        {{ desc.decimals != null ? defaultParameters[i]!.toFixed(desc.decimals) : defaultParameters[i]!.toPrecision(4) }}
                        <span v-if="desc.unit" class="ml-0.5">{{ desc.unit }}</span>
                      </td>
                      <td class="px-3 py-1.5 text-surface-500 dark:text-surface-400 hidden md:table-cell">{{ desc.description }}</td>
                    </tr>
                  </tbody>
                </table>
              </div>
            </div>

            <div class="mt-4 flex flex-wrap gap-2">
              <Button label="Save" :loading="isSaving" :disabled="!!validationError || isLoading || isRecomputing || isResetting" @click="saveParameters" />
              <Button label="Reload" severity="secondary" outlined :disabled="isLoading || isRecomputing || isResetting" @click="loadParameters(true)" />
              <Button
                label="Reset to default"
                severity="secondary"
                outlined
                :loading="isResetting"
                :disabled="isLoading || isRecomputing || isSaving"
                @click="confirmResetParameters"
              />
            </div>
          </SettingsMore>
        </SettingsSrsSection>
      </div>
    </div>

    <SettingsFsrsReschedulePreview
      v-if="reschedulePreview"
      v-model:visible="previewVisible"
      :mode="previewMode"
      :preview="reschedulePreview"
      :version="optimisePreview?.version ?? version"
      :review-count="optimisePreview?.reviewCount"
      :applying="isApplying"
      :kanji="isKanji"
      @apply="applyPreview"
    />
  </section>
</template>
