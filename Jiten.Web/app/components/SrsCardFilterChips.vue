<script setup lang="ts" generic="K extends string | number">
  defineProps<{
    chips: { key: K; label: string; color: string; count: string | null }[];
    active: K;
  }>();

  const emit = defineEmits<{ select: [key: K] }>();
</script>

<template>
  <div class="flex gap-2 overflow-x-auto pb-2 mb-3 -mx-2 px-2 no-scrollbar">
    <button
      v-for="chip in chips"
      :key="chip.key"
      class="flex items-center gap-1.5 px-3 py-1.5 rounded-full text-sm font-medium whitespace-nowrap transition-all border shrink-0"
      :class="
        active === chip.key
          ? 'bg-primary-600 dark:bg-primary-500 text-white border-primary-600 dark:border-primary-500'
          : 'bg-surface-0 dark:bg-surface-800 border-surface-200 dark:border-surface-700 hover:border-surface-400 dark:hover:border-surface-500'
      "
      @click="emit('select', chip.key)"
    >
      <span :class="active !== chip.key ? chip.color : ''">{{ chip.label }}</span>
      <span v-if="chip.count" class="text-xs tabular-nums" :class="active === chip.key ? 'opacity-80' : 'opacity-60'">{{ chip.count }}</span>
    </button>
  </div>
</template>
