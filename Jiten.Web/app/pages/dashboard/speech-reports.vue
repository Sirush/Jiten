<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';
  import { formatDateLong } from '~/utils/dateFormat';
  import { japaneseTextAttrs } from '~/utils/japaneseTextAttrs';
  import { formatRelativeTime } from '~/utils/relativeTime';

  useHead({ title: 'Audio Reports' });
  definePageMeta({ middleware: ['auth-admin'] });

  interface SpeechReport {
    id: number;
    voice: string;
    kind: 'word' | 'sentence';
    text: string;
    take: number;
    reporter: string;
    createdAt: string;
    reviewedAt: string | null;
    beforeUrl: string;
    currentUrl: string;
  }

  const { $api } = useNuxtApp();
  const toast = useToast();
  const { voiceById, load: loadVoices } = useTtsVoices();

  const showReviewed = ref(false);
  const reports = ref<SpeechReport[] | null>(null);
  const hasMore = ref(false);
  const busyId = ref<number | null>(null);
  const playing = ref<string | null>(null);
  /** Bumped when a clip is replaced, so the player asks for the file again instead of reusing the browser's copy. */
  const versions = reactive(new Map<number, number>());
  let audio: HTMLAudioElement | null = null;
  let blobUrl: string | null = null;

  async function load(append = false) {
    const page = await $api<{ items: SpeechReport[]; hasMore: boolean }>('admin/speech-reports', {
      query: { reviewed: showReviewed.value, offset: append ? (reports.value?.length ?? 0) : 0 },
    });
    reports.value = append ? [...(reports.value ?? []), ...page.items] : page.items;
    hasMore.value = page.hasMore;
  }

  function stop() {
    audio?.pause();
    if (blobUrl) URL.revokeObjectURL(blobUrl);
    blobUrl = null;
    playing.value = null;
  }

  function play(key: string, source: string | Blob) {
    const same = playing.value === key;
    stop();
    if (same) return;

    audio ??= new Audio();
    if (typeof source !== 'string') blobUrl = URL.createObjectURL(source);
    audio.src = blobUrl ?? source.toString();
    audio.onended = stop;
    audio.onerror = () => {
      stop();
      toast.add({ severity: 'error', summary: 'Audio not played', detail: 'The file could not be loaded.', life: 5000 });
    };
    playing.value = key;
    void audio.play().catch(stop);
  }

  const currentSource = (report: SpeechReport) => `${report.currentUrl}?v=${versions.get(report.id) ?? 0}`;
  const playIcon = (key: string) => (playing.value === key ? 'pi pi-stop-circle' : 'pi pi-play');
  const voiceLabel = (id: string) => voiceById.value.get(id)?.label ?? id;

  async function act(report: SpeechReport, action: () => Promise<void>, failure: string) {
    busyId.value = report.id;
    stop();
    try {
      await action();
    } catch (error) {
      toast.add({ severity: 'error', summary: failure, detail: apiErrorMessage(error, 'Try again in a moment.'), life: 6000 });
    } finally {
      busyId.value = null;
    }
  }

  const regenerate = (report: SpeechReport) =>
    act(
      report,
      async () => {
        let status = 0;
        const blob = await $api<Blob>(`admin/speech-reports/${report.id}/regenerate`, {
          method: 'POST',
          responseType: 'blob',
          onResponse({ response }) {
            status = response.status;
          },
        });
        report.take += 1;
        versions.set(report.id, (versions.get(report.id) ?? 0) + 1);
        if (status === 200) play(`current:${report.id}`, blob);
        else
          toast.add({ severity: 'info', summary: 'Regeneration queued', detail: 'No worker is online. The audio will be replaced when one is.', life: 6000 });
      },
      'Audio not regenerated'
    );

  const restore = (report: SpeechReport) =>
    act(
      report,
      async () => {
        await $api(`admin/speech-reports/${report.id}/restore`, { method: 'POST' });
        versions.set(report.id, (versions.get(report.id) ?? 0) + 1);
        toast.add({ severity: 'success', summary: 'Reported audio restored', life: 4000 });
      },
      'Audio not restored'
    );

  const review = (report: SpeechReport) =>
    act(
      report,
      async () => {
        await $api(`admin/speech-reports/${report.id}/review`, { method: 'POST' });
        reports.value = (reports.value ?? []).filter((r) => r.id !== report.id);
      },
      'Report not marked as reviewed'
    );

  watch(showReviewed, () => {
    stop();
    reports.value = null;
    void load();
  });

  onMounted(() => Promise.all([load(), loadVoices()]));
  onBeforeUnmount(stop);
</script>

<template>
  <div class="container mx-auto flex flex-col gap-4 p-2 md:p-4">
    <div>
      <h1 class="m-0 text-2xl font-bold">Audio Reports</h1>
      <p class="text-sm text-surface-600 dark:text-surface-400">
        Each report already replaced the audio for everyone. Compare the reported audio with the current one, then regenerate again or put the reported one
        back.
      </p>
    </div>

    <div class="flex items-center gap-2">
      <Checkbox v-model="showReviewed" input-id="showReviewed" binary />
      <label for="showReviewed" class="cursor-pointer text-sm">Show reviewed reports</label>
    </div>

    <DataTable :value="reports ?? []" :loading="!reports" data-key="id" size="small" striped-rows scrollable>
      <template #empty>{{ showReviewed ? 'No reviewed reports.' : 'No open reports.' }}</template>
      <Column header="Text">
        <template #body="{ data }">
          <span v-bind="japaneseTextAttrs(data.text)" class="text-base">{{ data.text }}</span>
          <div class="text-xs text-muted-color">{{ data.kind === 'word' ? 'Word' : 'Sentence' }}, {{ voiceLabel(data.voice) }}, take {{ data.take }}</div>
        </template>
      </Column>
      <Column header="Reporter" field="reporter" />
      <Column header="Reported">
        <template #body="{ data }">
          <Tooltip :content="formatDateLong(data.createdAt)">
            <span>{{ formatRelativeTime(data.createdAt) }}</span>
          </Tooltip>
        </template>
      </Column>
      <Column header="Listen">
        <template #body="{ data }">
          <div class="flex gap-1 whitespace-nowrap">
            <Button
              label="Reported"
              :icon="playIcon(`before:${data.id}`)"
              size="small"
              severity="secondary"
              outlined
              :aria-label="`Play the reported audio of ${data.text}`"
              @click="play(`before:${data.id}`, data.beforeUrl)"
            />
            <Button
              label="Current"
              :icon="playIcon(`current:${data.id}`)"
              size="small"
              severity="secondary"
              outlined
              :aria-label="`Play the current audio of ${data.text}`"
              @click="play(`current:${data.id}`, currentSource(data))"
            />
          </div>
        </template>
      </Column>
      <Column header="">
        <template #body="{ data }">
          <div class="flex justify-end gap-1 whitespace-nowrap">
            <Button
              label="Regenerate"
              size="small"
              severity="secondary"
              text
              :loading="busyId === data.id"
              :disabled="busyId !== null"
              @click="regenerate(data)"
            />
            <Button label="Restore Reported" size="small" severity="secondary" text :disabled="busyId !== null" @click="restore(data)" />
            <Button v-if="!data.reviewedAt" label="Mark Reviewed" size="small" text :disabled="busyId !== null" @click="review(data)" />
          </div>
        </template>
      </Column>
    </DataTable>

    <div v-if="hasMore" class="flex justify-center">
      <Button label="Show More" severity="secondary" outlined size="small" @click="load(true)" />
    </div>
  </div>
</template>
