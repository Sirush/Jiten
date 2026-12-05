<script setup lang="ts">
  import { formatDateLong } from '~/utils/dateFormat';
  import { formatNumber } from '~/utils/formatNumber';
  import { formatRuntime } from '~/utils/formatRuntime';
  import { japaneseTextAttrs } from '~/utils/japaneseTextAttrs';
  import { formatRelativeTime } from '~/utils/relativeTime';
  import {
    TRANSCRIPTION_FORMATS,
    transcriptionFailureMessage,
    transcriptionSourceDisplay,
    transcriptionStatusDisplay,
    type TranscriptionFormat,
    type TranscriptionItem,
  } from '~/utils/transcription';

  const props = defineProps<{ item: TranscriptionItem; downloadingKey: string | null }>();
  const emit = defineEmits<{ download: [format: TranscriptionFormat]; remove: [] }>();

  const status = computed(() => transcriptionStatusDisplay(props.item.status));
  const working = computed(() => props.item.status === 'running' || props.item.status === 'finishing');
  const length = computed(() => formatRuntime(props.item.audioSeconds || props.item.declaredSeconds));
  const source = computed(() => transcriptionSourceDisplay(props.item.source));

  const videoUrl = computed(() =>
    props.item.source === 'youtube' && props.item.externalId ? `https://www.youtube.com/watch?v=${encodeURIComponent(props.item.externalId)}` : null
  );

  const confirmingDelete = ref(false);
  const keepButton = useTemplateRef<{ $el: HTMLElement }>('keepButton');
  const deleteButton = useTemplateRef<{ $el: HTMLElement }>('deleteButton');

  async function askDelete() {
    confirmingDelete.value = true;
    await nextTick();
    keepButton.value?.$el.focus();
  }

  async function keep() {
    confirmingDelete.value = false;
    await nextTick();
    deleteButton.value?.$el.focus();
  }
</script>

<template>
  <li class="flex flex-col gap-2 py-3 sm:flex-row sm:items-center sm:gap-4">
    <div class="flex min-w-0 flex-1 flex-col gap-1">
      <span v-bind="japaneseTextAttrs(item.title)" class="min-w-0 truncate font-medium text-surface-900 dark:text-surface-0" :title="item.title">{{
        item.title
      }}</span>

      <div class="flex flex-wrap items-center gap-x-4 gap-y-1 text-sm text-surface-600 dark:text-surface-400">
        <Tag :severity="status.severity" class="shrink-0 !text-xs">
          <i :class="[status.icon, { 'pi-spin': working }]" class="mr-1 text-[0.7rem]" aria-hidden="true" />{{ status.label }}
        </Tag>
        <a
          v-if="videoUrl"
          :href="videoUrl"
          target="_blank"
          rel="noopener"
          class="inline-flex items-center gap-1.5 !text-primary-600 !no-underline hover:!text-primary-700 dark:!text-primary-400 dark:hover:!text-primary-300"
          :aria-label="`Open ${item.title} on YouTube`"
        >
          <i :class="source.icon" class="text-xs" aria-hidden="true" /><span class="underline underline-offset-2">{{ source.label }}</span>
        </a>
        <span v-else class="inline-flex items-center gap-1.5" :aria-label="`Source: ${source.label}`">
          <i :class="source.icon" class="text-xs" aria-hidden="true" />{{ source.label }}
        </span>
        <span v-if="length" class="inline-flex items-center gap-1.5 tabular-nums" :aria-label="`Audio length: ${length}`">
          <i class="pi pi-clock text-xs" aria-hidden="true" />{{ length }}
        </span>
        <span v-if="item.lineCount > 0" class="inline-flex items-center gap-1.5 tabular-nums" :aria-label="`${formatNumber(item.lineCount)} subtitle lines`">
          <i class="pi pi-align-left text-xs" aria-hidden="true" />{{ formatNumber(item.lineCount) }}
        </span>
        <Tooltip :content="formatDateLong(item.createdAt)">
          <span class="inline-flex items-center gap-1.5" :aria-label="`Added ${formatDateLong(item.createdAt)}`">
            <i class="pi pi-calendar text-xs" aria-hidden="true" />{{ formatRelativeTime(item.createdAt) }}
          </span>
        </Tooltip>
      </div>

      <p v-if="item.status === 'failed'" class="m-0 flex items-center gap-1.5 text-sm text-red-700 dark:text-red-300">
        <i class="pi pi-exclamation-circle text-xs" aria-hidden="true" />{{ transcriptionFailureMessage(item.failureReason) }}
      </p>
    </div>

    <div v-if="confirmingDelete" class="flex shrink-0 items-center gap-2" role="group" aria-label="Confirm deletion" @keydown.esc="keep">
      <span class="mr-1 text-sm text-surface-600 dark:text-surface-400">Delete this transcription?</span>
      <Button
        label="Delete"
        icon="pi pi-trash"
        size="small"
        severity="danger"
        class="!min-h-11 sm:pointer-fine:!min-h-0"
        :aria-label="`Delete ${item.title}`"
        @click="emit('remove')"
      />
      <Button ref="keepButton" label="Keep" size="small" severity="secondary" text class="!min-h-11 sm:pointer-fine:!min-h-0" @click="keep" />
    </div>

    <div v-else class="flex shrink-0 items-center gap-1">
      <template v-if="item.lineCount > 0">
        <span class="mr-1 inline-flex items-center gap-1.5 text-sm text-surface-600 dark:text-surface-400" aria-hidden="true">
          <i class="pi pi-download text-xs" /><span class="hidden lg:inline">Download</span>
        </span>
        <Button
          v-for="entry in TRANSCRIPTION_FORMATS"
          :key="entry.format"
          :label="entry.label"
          size="small"
          severity="secondary"
          outlined
          class="!min-h-11 sm:pointer-fine:!min-h-0"
          :loading="downloadingKey === `${item.id}:${entry.format}`"
          :disabled="downloadingKey !== null"
          :aria-label="`Download ${item.title} as ${entry.label}`"
          @click="emit('download', entry.format)"
        />
      </template>
      <Tooltip content="Delete">
        <Button
          ref="deleteButton"
          icon="pi pi-trash"
          text
          rounded
          severity="secondary"
          class="!size-11 shrink-0 sm:pointer-fine:!size-9"
          :aria-label="`Delete ${item.title}`"
          @click="askDelete"
        />
      </Tooltip>
    </div>
  </li>
</template>
