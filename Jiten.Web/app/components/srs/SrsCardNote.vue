<script setup lang="ts">
  const props = defineProps<{ note: string | null | undefined; editable: boolean }>();
  const emit = defineEmits<{ edit: [] }>();

  const html = computed(() => parseCustomMeaningHtml(props.note ?? ''));
</script>

<template>
  <div v-if="note" class="relative mx-auto mt-3 w-fit max-w-full px-8 text-center text-surface-600 dark:text-surface-300">
    <div class="break-words [&_ul]:mx-auto [&_ul]:w-fit [&_ul]:text-left" v-html="html" />
    <button
      v-if="editable"
      type="button"
      class="absolute right-0 top-0 inline-flex h-6 w-6 items-center justify-center rounded-md text-surface-400 hover:text-primary-500 transition-colors cursor-pointer max-md:-right-3 max-md:-top-2.5 max-md:h-11 max-md:w-11"
      aria-label="Edit card note"
      title="Edit card note"
      @pointerdown.stop
      @click.stop="emit('edit')"
    >
      <i class="pi pi-pencil text-xs" aria-hidden="true" />
    </button>
  </div>
</template>
