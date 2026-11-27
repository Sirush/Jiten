<script setup lang="ts">
  const props = defineProps<{
    cardKey: string;
    backgroundImage?: boolean;
  }>();

  defineSlots<{ default(props: { close: () => void }): unknown }>();

  const open = ref(false);
  const close = () => {
    open.value = false;
  };

  onMounted(() => document.addEventListener('click', close));
  onUnmounted(() => document.removeEventListener('click', close));
  watch(() => props.cardKey, close);
</script>

<template>
  <button
    type="button"
    class="inline-flex h-9 w-9 items-center justify-center rounded-xl transition-colors cursor-pointer"
    :class="
      backgroundImage
        ? 'text-surface-600 hover:bg-black/5 focus-visible:bg-black/5 dark:text-white dark:hover:bg-white/10 dark:focus-visible:bg-white/10'
        : 'text-surface-400 hover:bg-surface-100 hover:text-surface-600 dark:hover:bg-surface-800 dark:hover:text-surface-300'
    "
    aria-label="Card options"
    title="Card options"
    @pointerdown.stop
    @click.stop="open = !open"
  >
    <i class="pi pi-ellipsis-h text-sm" />
  </button>
  <div
    v-if="open"
    class="absolute right-4 top-10 z-10 bg-surface-0 dark:bg-surface-800 border border-surface-200 dark:border-surface-700 rounded-lg shadow-lg py-1 min-w-[160px]"
    @pointerdown.stop
  >
    <slot :close="close" />
  </div>
</template>
