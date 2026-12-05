<script setup lang="ts">
  import SelectButton from 'primevue/selectbutton';
  import { useToast } from 'primevue/usetoast';
  import { formatDateShort, formatDateTime } from '~/utils/dateFormat';
  import { formatNumber } from '~/utils/formatNumber';
  import { formatPercentageApprox } from '~/utils/formatPercentageApprox';
  import { formatRuntime } from '~/utils/formatRuntime';
  import { japaneseTextAttrs } from '~/utils/japaneseTextAttrs';
  import { formatAudioHours, formatWaitSeconds, transcriptionSourceLabel, transcriptionStatusDisplay } from '~/utils/transcription';

  useHead({ title: 'Transcriptions' });
  definePageMeta({ middleware: ['auth-admin'] });

  interface Totals {
    audioSeconds: number;
    transcriptions: number;
    failures: number;
    refusals: number;
  }

  type SecondsByChannel = Partial<Record<'web' | 'mpv' | 'youtubeWhole' | 'youtubePassive', number>>;

  interface DayRow {
    day: string;
    totals: Totals;
    users: number;
    secondsByChannel: SecondsByChannel;
  }

  interface TopUser {
    userId: string;
    userName: string;
    totals: Totals;
    share: number;
  }

  interface UserDayRow {
    day: string;
    userId: string;
    userName: string;
    totals: Totals;
    secondsByChannel: SecondsByChannel;
  }

  interface Usage {
    days: DayRow[];
    top24Hours: TopUser[];
    top7Days: TopUser[];
    top30Days: TopUser[];
    userDays: UserDayRow[];
    queue: { waitingSegments: number; waitingFiles: number; workerLive: boolean; medianWaitSeconds: number | null; fairUseHoursPerDay: number };
  }

  interface UserItem {
    id: string;
    title: string;
    source: string;
    method: string;
    status: string;
    audioSeconds: number;
    lineCount: number;
    createdAt: string;
    completedAt: string | null;
  }

  const CHANNELS: { key: keyof SecondsByChannel; label: string }[] = [
    { key: 'web', label: 'Upload' },
    { key: 'mpv', label: 'mpv' },
    { key: 'youtubeWhole', label: 'YouTube, whole' },
    { key: 'youtubePassive', label: 'YouTube, passive' },
  ];

  const WINDOWS = [
    { label: '24 hours', value: 'top24Hours' },
    { label: '7 days', value: 'top7Days' },
    { label: '30 days', value: 'top30Days' },
  ] as const;

  const { $api } = useNuxtApp();
  const toast = useToast();

  const usage = ref<Usage | null>(null);
  const loadFailed = ref(false);
  const topWindow = ref<(typeof WINDOWS)[number]['value']>('top24Hours');
  const topUsers = computed(() => usage.value?.[topWindow.value] ?? []);

  async function load() {
    try {
      usage.value = await $api<Usage>('admin/transcriptions/usage', { query: { days: 31 } });
      loadFailed.value = false;
    } catch {
      loadFailed.value = usage.value === null;
    }
  }

  const drillUser = ref<{ userId: string; userName: string } | null>(null);
  const drillVisible = ref(false);
  const drillItems = ref<UserItem[] | null>(null);
  const drillHasMore = ref(false);

  async function loadUser(append = false) {
    if (!drillUser.value) return;
    try {
      const page = await $api<{ userName: string; items: UserItem[]; hasMore: boolean }>(`admin/transcriptions/users/${drillUser.value.userId}`, {
        query: { offset: append ? (drillItems.value?.length ?? 0) : 0 },
      });
      drillItems.value = append ? [...(drillItems.value ?? []), ...page.items] : page.items;
      drillHasMore.value = page.hasMore;
    } catch {
      toast.add({ severity: 'error', summary: 'Transcriptions not loaded', detail: 'Try again in a moment.', life: 5000 });
      drillItems.value ??= [];
    }
  }

  function openUser(user: { userId: string; userName: string }) {
    drillUser.value = { userId: user.userId, userName: user.userName };
    drillItems.value = null;
    drillHasMore.value = false;
    drillVisible.value = true;
    void loadUser();
  }

  const overLimit = (seconds: number) => !!usage.value && seconds >= usage.value.queue.fairUseHoursPerDay * 3600;

  /** The API sends a bare date for a UTC day; without the suffix the browser would read it as local midnight. */
  const utcDay = (day: string) => (/Z|[+-]\d\d:\d\d$/.test(day) ? day : `${day}Z`);

  onMounted(load);
</script>

<template>
  <div class="container mx-auto flex flex-col gap-6 p-2 md:p-4">
    <div>
      <h1 class="m-0 text-2xl font-bold">Transcriptions</h1>
      <p class="max-w-[68ch] text-sm text-surface-600 dark:text-surface-400">
        Hours of audio transcribed per account, to see whether anyone takes more than a fair share. Days are in UTC. Transcript text is never shown here.
      </p>
    </div>

    <div v-if="loadFailed" class="flex flex-wrap items-center gap-3 text-sm" role="alert">
      <span>The usage could not be loaded.</span>
      <Button label="Try Again" size="small" severity="secondary" outlined @click="load" />
    </div>

    <template v-else>
      <section aria-labelledby="transcriptions-queue">
        <h2 id="transcriptions-queue" class="m-0 mb-2 text-lg font-semibold">Queue</h2>
        <dl class="m-0 grid grid-cols-2 gap-x-6 gap-y-3 sm:grid-cols-3 lg:grid-cols-5">
          <div>
            <dt class="text-sm text-surface-600 dark:text-surface-400">Worker</dt>
            <dd class="m-0 font-semibold">
              <Skeleton v-if="!usage" width="5rem" height="1.5rem" />
              <span v-else class="inline-flex items-center gap-1.5" :class="usage.queue.workerLive ? '' : 'text-red-700 dark:text-red-300'">
                <i :class="usage.queue.workerLive ? 'pi pi-check-circle' : 'pi pi-times-circle'" class="text-sm" aria-hidden="true" />
                {{ usage.queue.workerLive ? 'Online' : 'Offline' }}
              </span>
            </dd>
          </div>
          <div>
            <dt class="text-sm text-surface-600 dark:text-surface-400">Files waiting</dt>
            <dd class="m-0 font-semibold tabular-nums">
              <Skeleton v-if="!usage" width="3rem" height="1.5rem" /><template v-else>{{ formatNumber(usage.queue.waitingFiles) }}</template>
            </dd>
          </div>
          <div>
            <dt class="text-sm text-surface-600 dark:text-surface-400">Passive segments waiting</dt>
            <dd class="m-0 font-semibold tabular-nums">
              <Skeleton v-if="!usage" width="3rem" height="1.5rem" /><template v-else>{{ formatNumber(usage.queue.waitingSegments) }}</template>
            </dd>
          </div>
          <div>
            <dt class="text-sm text-surface-600 dark:text-surface-400">Median wait for a file, last 24 hours</dt>
            <dd class="m-0 font-semibold tabular-nums">
              <Skeleton v-if="!usage" width="5rem" height="1.5rem" /><template v-else>{{ formatWaitSeconds(usage.queue.medianWaitSeconds) }}</template>
            </dd>
          </div>
          <div>
            <dt class="text-sm text-surface-600 dark:text-surface-400">Fair use limit</dt>
            <dd class="m-0 font-semibold tabular-nums">
              <Skeleton v-if="!usage" width="6rem" height="1.5rem" /><template v-else>{{ formatNumber(usage.queue.fairUseHoursPerDay) }} hours a day</template>
            </dd>
          </div>
        </dl>
      </section>

      <section aria-labelledby="transcriptions-top">
        <div class="mb-2 flex flex-wrap items-center gap-3">
          <h2 id="transcriptions-top" class="m-0 text-lg font-semibold">Top Accounts</h2>
          <SelectButton
            v-model="topWindow"
            :options="[...WINDOWS]"
            option-label="label"
            option-value="value"
            :allow-empty="false"
            size="small"
            aria-label="Period"
          />
        </div>
        <DataTable :value="topUsers" :loading="!usage" data-key="userId" size="small" striped-rows scrollable>
          <template #empty>No audio was transcribed in this period.</template>
          <Column header="Account">
            <template #body="{ data }">
              <Button :label="data.userName" link class="!p-0" :aria-label="`Show the transcriptions of ${data.userName}`" @click="openUser(data)" />
            </template>
          </Column>
          <Column header="Audio">
            <template #body="{ data }">
              <span class="tabular-nums">{{ formatAudioHours(data.totals.audioSeconds) }}</span>
              <Tag v-if="topWindow === 'top24Hours' && overLimit(data.totals.audioSeconds)" severity="danger" value="At the limit" class="ml-2 !text-xs" />
            </template>
          </Column>
          <Column header="Share">
            <template #body="{ data }"
              ><span class="tabular-nums">{{ formatPercentageApprox(data.share * 100) }}</span></template
            >
          </Column>
          <Column header="Transcriptions" field="totals.transcriptions" body-class="tabular-nums" />
          <Column header="Failures" field="totals.failures" body-class="tabular-nums" />
          <Column header="Refusals" field="totals.refusals" body-class="tabular-nums" />
        </DataTable>
      </section>

      <section aria-labelledby="transcriptions-days">
        <h2 id="transcriptions-days" class="m-0 mb-2 text-lg font-semibold">Per Day</h2>
        <DataTable :value="usage?.days ?? []" :loading="!usage" data-key="day" size="small" striped-rows scrollable>
          <template #empty>No audio was transcribed in the last 31 days.</template>
          <Column header="Day">
            <template #body="{ data }"
              ><span class="whitespace-nowrap">{{ formatDateShort(utcDay(data.day), { utc: true }) }}</span></template
            >
          </Column>
          <Column header="Audio">
            <template #body="{ data }"
              ><span class="tabular-nums">{{ formatAudioHours(data.totals.audioSeconds) }}</span></template
            >
          </Column>
          <Column v-for="channel in CHANNELS" :key="channel.key" :header="channel.label">
            <template #body="{ data }"
              ><span class="tabular-nums">{{ formatAudioHours(data.secondsByChannel[channel.key] ?? 0) }}</span></template
            >
          </Column>
          <Column header="Accounts" field="users" body-class="tabular-nums" />
          <Column header="Transcriptions" field="totals.transcriptions" body-class="tabular-nums" />
          <Column header="Failures" field="totals.failures" body-class="tabular-nums" />
          <Column header="Refusals" field="totals.refusals" body-class="tabular-nums" />
        </DataTable>
      </section>

      <section aria-labelledby="transcriptions-user-days">
        <h2 id="transcriptions-user-days" class="m-0 mb-2 text-lg font-semibold">Per Account and Day</h2>
        <DataTable :value="usage?.userDays ?? []" :loading="!usage" size="small" striped-rows scrollable paginator :rows="25" :always-show-paginator="false">
          <template #empty>No audio was transcribed in the last 31 days.</template>
          <Column header="Day">
            <template #body="{ data }"
              ><span class="whitespace-nowrap">{{ formatDateShort(utcDay(data.day), { utc: true }) }}</span></template
            >
          </Column>
          <Column header="Account">
            <template #body="{ data }">
              <Button :label="data.userName" link class="!p-0" :aria-label="`Show the transcriptions of ${data.userName}`" @click="openUser(data)" />
            </template>
          </Column>
          <Column header="Audio">
            <template #body="{ data }">
              <span class="tabular-nums">{{ formatAudioHours(data.totals.audioSeconds) }}</span>
            </template>
          </Column>
          <Column v-for="channel in CHANNELS" :key="channel.key" :header="channel.label">
            <template #body="{ data }"
              ><span class="tabular-nums">{{ formatAudioHours(data.secondsByChannel[channel.key] ?? 0) }}</span></template
            >
          </Column>
          <Column header="Transcriptions" field="totals.transcriptions" body-class="tabular-nums" />
          <Column header="Failures" field="totals.failures" body-class="tabular-nums" />
          <Column header="Refusals" field="totals.refusals" body-class="tabular-nums" />
        </DataTable>
      </section>
    </template>

    <Dialog
      v-model:visible="drillVisible"
      modal
      :header="`Transcriptions of ${drillUser?.userName ?? ''}`"
      :style="{ width: '60rem' }"
      :breakpoints="{ '1024px': '96vw' }"
    >
      <DataTable :value="drillItems ?? []" :loading="!drillItems" data-key="id" size="small" striped-rows scrollable>
        <template #empty>This account has no stored transcriptions.</template>
        <Column header="Title">
          <template #body="{ data }">
            <span v-bind="japaneseTextAttrs(data.title)">{{ data.title }}</span>
          </template>
        </Column>
        <Column header="Source">
          <template #body="{ data }">{{ transcriptionSourceLabel(data.source) }}, {{ data.method }}</template>
        </Column>
        <Column header="Status">
          <template #body="{ data }">
            <Tag :severity="transcriptionStatusDisplay(data.status).severity" :value="transcriptionStatusDisplay(data.status).label" class="!text-xs" />
          </template>
        </Column>
        <Column header="Length">
          <template #body="{ data }"
            ><span class="tabular-nums">{{ formatRuntime(data.audioSeconds) || '-' }}</span></template
          >
        </Column>
        <Column header="Lines">
          <template #body="{ data }"
            ><span class="tabular-nums">{{ formatNumber(data.lineCount) }}</span></template
          >
        </Column>
        <Column header="Added">
          <template #body="{ data }"
            ><span class="whitespace-nowrap">{{ formatDateTime(data.createdAt) }}</span></template
          >
        </Column>
        <Column header="Completed">
          <template #body="{ data }"
            ><span class="whitespace-nowrap">{{ data.completedAt ? formatDateTime(data.completedAt) : '-' }}</span></template
          >
        </Column>
      </DataTable>
      <div v-if="drillHasMore" class="mt-3 flex justify-center">
        <Button label="Show More" severity="secondary" outlined size="small" @click="loadUser(true)" />
      </div>
    </Dialog>
  </div>
</template>
