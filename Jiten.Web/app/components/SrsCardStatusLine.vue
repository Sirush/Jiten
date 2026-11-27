<script setup lang="ts">
  const props = defineProps<{
    again: boolean;
    learning: boolean;
    isNew: boolean;
    leech: boolean;
    backgroundImage?: boolean;
  }>();

  const label = computed(() => (props.again ? 'Again' : props.learning ? 'Learning' : props.isNew ? 'New' : 'Review'));
</script>

<template>
  <div class="flex items-center gap-2 text-sm uppercase tracking-wider">
    <slot />
    <span :class="again ? 'text-red-400 dark:text-red-400' : backgroundImage ? 'text-surface-600 dark:text-white/90' : 'text-surface-400 dark:text-surface-300'">
      {{ label }}
    </span>
    <span
      v-if="leech"
      class="flex items-center gap-1 text-xs font-medium px-1.5 py-0.5 rounded bg-amber-100 dark:bg-amber-900/40 text-amber-700 dark:text-amber-300"
    >
      <i class="pi pi-exclamation-triangle !text-[10px]" />
      Leech
    </span>
  </div>
</template>
