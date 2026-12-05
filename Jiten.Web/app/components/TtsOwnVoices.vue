<script setup lang="ts">
  import { useConfirm } from 'primevue/useconfirm';
  import { useToast } from 'primevue/usetoast';
  import type { OwnVoice } from '~/composables/useTtsVoices';
  import { apiErrorMessage } from '~/utils/apiErrorMessage';

  defineProps<{ headingId: string; title: string }>();

  const { $api } = useNuxtApp();
  const { ownVoices, maxOwnVoices, load, reloadOwn } = useTtsVoices();
  const { isPlus } = useJitenPlus();
  const confirm = useConfirm();
  const toast = useToast();

  const kinds = useTtsVoiceChoices();
  const { previewState, stop } = useTts(undefined, 'word');

  const voices = computed(() => ownVoices.value ?? []);
  const keptCount = computed(() => voices.value.filter((voice) => voice.status === 'active').length);
  const atLimit = computed(() => keptCount.value >= maxOwnVoices.value);
  const dialogVisible = ref(false);
  const renamingId = ref<string | null>(null);
  const renameText = ref('');
  const busyId = ref<string | null>(null);

  function failed(summary: string, caught?: unknown) {
    toast.add({ severity: 'error', summary, detail: apiErrorMessage(caught, 'Try again in a moment.'), life: 7000 });
  }

  async function keep(voice: OwnVoice) {
    busyId.value = voice.id;
    try {
      await $api(`user/voices/${voice.id}/activate`, { method: 'POST' });
      await reloadOwn();
    } catch (caught) {
      failed('Voice not saved', caught);
    } finally {
      busyId.value = null;
    }
  }

  async function download(voice: OwnVoice) {
    try {
      const recording = await $api<Blob>(`user/voices/${voice.id}/recording`, { responseType: 'blob' });
      const url = URL.createObjectURL(recording);
      const link = document.createElement('a');
      link.href = url;
      link.download = `${voice.name}.wav`;
      link.click();
      URL.revokeObjectURL(url);
    } catch {
      failed('Recordings not downloaded');
    }
  }

  function startRename(voice: OwnVoice) {
    renamingId.value = voice.id;
    renameText.value = voice.name;
  }

  async function saveRename(voice: OwnVoice) {
    const name = renameText.value.trim();
    renamingId.value = null;
    if (!name || name === voice.name) return;
    try {
      await $api(`user/voices/${voice.id}`, { method: 'PUT', body: { name } });
      await reloadOwn();
    } catch {
      failed('Voice not renamed');
    }
  }

  function confirmDelete(voice: OwnVoice) {
    confirm.require({
      header: `Delete "${voice.name}"?`,
      message: 'The recordings and every clip made with this voice will be deleted permanently.',
      icon: 'pi pi-trash',
      rejectProps: { label: 'Cancel', severity: 'secondary', outlined: true },
      acceptProps: { label: 'Delete', severity: 'danger' },
      accept: async () => {
        busyId.value = voice.id;
        if (previewState(voice.id, 'word') || previewState(voice.id, 'sentence')) stop();
        try {
          await $api(`user/voices/${voice.id}`, { method: 'DELETE' });
          await reloadOwn();
        } catch {
          failed('Voice not deleted');
        } finally {
          busyId.value = null;
        }
      },
    });
  }

  onMounted(() => load({ own: true }));
</script>

<template>
  <div class="flex flex-col gap-2">
    <div>
      <h3 :id="headingId" class="text-sm font-semibold text-surface-900 dark:text-surface-0">{{ title }}</h3>
      <p class="mt-0.5 text-xs text-surface-600 dark:text-surface-400">
        Clone your voice from your microphone or pre-recorded audio. Only needs 30 to 60 seconds of clean audio.
      </p>
    </div>
    <JitenPlusGate feature="own-voice" feature-label="Your own voice">
      <div class="flex flex-wrap items-center gap-3">
        <span class="text-xs text-surface-600 dark:text-surface-400">
          {{ atLimit ? `All ${maxOwnVoices} voices are in use. Delete one to add another.` : `${keptCount} of ${maxOwnVoices} voices` }}
        </span>
        <Button label="Add Voice…" icon="pi pi-microphone" size="small" severity="secondary" outlined :disabled="atLimit" @click="dialogVisible = true" />
      </div>
    </JitenPlusGate>

    <div
      v-if="voices.length > 0"
      class="-mx-2 grid max-w-[46rem] min-w-0 grid-cols-[minmax(0,1fr)_5rem_5rem] gap-y-0.5 sm:grid-cols-[minmax(0,12rem)_5rem_4.5rem_minmax(0,1fr)]"
    >
      <TtsVoiceRow
        v-for="voice in voices"
        :key="voice.id"
        :voice-id="voice.id"
        :voice-label="voice.name"
        :kinds="kinds"
        :controls="isPlus"
        :selectable="voice.status === 'active'"
      >
        <span
          class="flex min-w-0 items-center gap-2 text-sm"
          :class="isPlus ? 'text-surface-900 dark:text-surface-0' : 'text-surface-600 dark:text-surface-400'"
        >
          <i v-if="!isPlus" class="pi pi-lock text-xs" aria-hidden="true" />
          <InputText
            v-if="renamingId === voice.id"
            v-model="renameText"
            maxlength="40"
            size="small"
            class="min-w-0 flex-1"
            :aria-label="`New name for ${voice.name}`"
            autofocus
            @keydown.enter.prevent="saveRename(voice)"
            @keydown.escape.prevent="renamingId = null"
            @blur="saveRename(voice)"
          />
          <span v-else class="min-w-0 truncate" :title="voice.name">{{ voice.name }}</span>
        </span>
        <template #after>
          <span class="col-span-full -mt-1 flex items-center sm:col-span-1 sm:mt-0 sm:justify-end" :class="{ invisible: renamingId === voice.id }">
            <Tooltip v-if="isPlus && voice.status === 'active'" content="Rename">
              <Button
                icon="pi pi-pencil"
                text
                rounded
                severity="secondary"
                class="!size-11 shrink-0 sm:pointer-fine:!size-9"
                :aria-label="`Rename ${voice.name}`"
                @click="startRename(voice)"
              />
            </Tooltip>
            <Tooltip content="Download recordings">
              <Button
                icon="pi pi-download"
                text
                rounded
                severity="secondary"
                class="!size-11 shrink-0 sm:pointer-fine:!size-9"
                :aria-label="`Download the recordings of ${voice.name}`"
                @click="download(voice)"
              />
            </Tooltip>
            <Tooltip content="Delete">
              <Button
                icon="pi pi-trash"
                text
                rounded
                severity="secondary"
                class="!size-11 shrink-0 sm:pointer-fine:!size-9"
                :loading="busyId === voice.id"
                :aria-label="`Delete ${voice.name}`"
                @click="confirmDelete(voice)"
              />
            </Tooltip>
          </span>
          <span v-if="voice.status === 'draft'" class="col-span-full -mt-1 flex items-center gap-2 pb-2">
            <Tag value="Not saved" severity="warn" />
            <Button v-if="isPlus" label="Keep Voice" size="small" severity="secondary" outlined :loading="busyId === voice.id" @click="keep(voice)" />
          </span>
        </template>
      </TtsVoiceRow>
    </div>

    <p v-if="voices.length > 0 && !isPlus" class="text-xs text-surface-600 dark:text-surface-400">
      Jiten+ is needed to use these voices. Until then the recordings can be downloaded or deleted.
    </p>

    <TtsOwnVoiceDialog v-model:visible="dialogVisible" @changed="reloadOwn()" />
  </div>
</template>
