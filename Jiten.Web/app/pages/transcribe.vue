<script setup lang="ts">
  import { useToast } from 'primevue/usetoast';
  import { useAuthStore } from '~/stores/authStore';

  const title = 'Transcribe Japanese Audio to Subtitles';
  const description =
    'Get Japanese subtitles for an audio or video file. The audio is extracted in the browser, transcribed remotely, and returned as SRT, VTT, or plain text.';

  useSeoMeta({
    title,
    description,
    ogTitle: title,
    ogDescription: description,
    twitterTitle: title,
    twitterDescription: description,
  });

  const auth = useAuthStore();
  const toast = useToast();
  const { isPlus } = useJitenPlus();
  const {
    items,
    hasMore,
    limits,
    loadFailed,
    loadingMore,
    load,
    loadMore,
    remove,
    download,
    downloadingKey,
    stage,
    progress,
    refusal,
    upload,
    cancelUpload,
    clearRefusal,
  } = useTranscriptions();

  const uploader = useTemplateRef('uploader');

  async function onUpload(file: File, fileTitle: string) {
    if (!(await upload(file, fileTitle))) return;
    uploader.value?.clear();
    toast.add({ severity: 'success', summary: 'File queued', detail: 'The subtitles will be listed below when they are ready.', life: 5000 });
  }

  watch(
    () => auth.isAuthenticated,
    (signedIn) => {
      if (signedIn && import.meta.client) void load();
    }
  );

  onMounted(() => {
    if (auth.isAuthenticated) void load();
  });
</script>

<template>
  <div class="py-2">
    <header class="mb-6">
      <h1 class="mb-2 text-3xl font-bold">Transcribe Japanese audio</h1>
      <p class="text-sm text-surface-600 dark:text-surface-300">
        Upload a video or audio file of an anime, podcast, movie or something else and get subtitles in minutes.
      </p>
    </header>

    <section class="mb-6" aria-labelledby="transcribe-upload">
      <Card>
        <template #content>
          <div class="mb-4 flex flex-wrap items-center gap-2">
            <h2 id="transcribe-upload" class="m-0 text-xl font-semibold">New transcription</h2>
            <JitenPlusBadge v-if="!isPlus" />
          </div>

          <div
            v-if="!auth.isAuthenticated"
            class="flex flex-col items-center gap-3 rounded-lg border border-dashed border-surface-300 px-6 py-10 text-center dark:border-surface-600"
          >
            <p class="m-0 text-sm">Sign in with a Jiten+ account to transcribe audio.</p>
            <Button as="router-link" :to="{ path: '/login', query: { redirect: '/transcribe' } }" label="Sign In" />
          </div>
          <JitenPlusGate v-else feature="transcription" feature-label="Transcription">
            <TranscriptionUploader
              ref="uploader"
              :stage="stage"
              :progress="progress"
              :refusal="refusal"
              :title-max-length="limits?.titleMaxLength"
              @upload="onUpload"
              @cancel="cancelUpload"
              @clear-refusal="clearRefusal"
            />
          </JitenPlusGate>

          <ul
            class="m-0 mt-4 grid list-none gap-x-8 gap-y-2 border-t border-surface-200 p-0 pt-4 text-sm text-surface-600 sm:grid-cols-2 dark:border-surface-700 dark:text-surface-400"
          >
            <li class="flex gap-2">
              <i class="pi pi-microchip mt-0.5 shrink-0 text-xs" aria-hidden="true" />
              <span>AI transcriptions can contain mistakes, especially in names and rarer words.</span>
            </li>
            <li class="flex gap-2">
              <i class="pi pi-lock mt-0.5 shrink-0 text-xs" aria-hidden="true" />
              <span>Only the audio is uploaded, and it is deleted right after the transcription.</span>
            </li>
          </ul>
        </template>
      </Card>
    </section>

    <section v-if="auth.isAuthenticated" aria-labelledby="transcribe-list">
      <Card>
        <template #content>
          <h2 id="transcribe-list" class="m-0 mb-1 text-xl font-semibold">Your transcriptions</h2>

          <ul
            v-if="items === null && !loadFailed"
            class="m-0 list-none divide-y divide-surface-200 p-0 dark:divide-surface-700"
            aria-busy="true"
            aria-label="Loading transcriptions"
          >
            <li v-for="n in 3" :key="n" class="flex flex-col gap-2 py-3 sm:flex-row sm:items-center sm:gap-4">
              <div class="flex flex-1 flex-col gap-2">
                <Skeleton width="min(18rem, 70%)" height="1.25rem" />
                <Skeleton width="min(14rem, 55%)" height="1rem" />
              </div>
              <Skeleton width="11rem" height="2rem" />
            </li>
          </ul>

          <div v-else-if="loadFailed" class="flex flex-wrap items-center gap-3 py-4 text-sm" role="alert">
            <span>The transcriptions could not be loaded.</span>
            <Button label="Try Again" size="small" severity="secondary" outlined @click="load()" />
          </div>

          <p v-else-if="items && items.length === 0" class="py-4 text-sm text-surface-600 dark:text-surface-400">
            No transcriptions yet. Choose a file above to get its subtitles.
          </p>

          <ul v-else class="m-0 list-none divide-y divide-surface-200 p-0 dark:divide-surface-700">
            <TranscriptionRow
              v-for="item in items ?? []"
              :key="item.id"
              :item="item"
              :downloading-key="downloadingKey"
              @download="(format) => download(item, format)"
              @remove="remove(item)"
            />
          </ul>

          <div v-if="hasMore" class="mt-3 flex justify-center">
            <Button label="Show More" severity="secondary" outlined size="small" :loading="loadingMore" @click="loadMore" />
          </div>
        </template>
      </Card>
    </section>
  </div>
</template>
