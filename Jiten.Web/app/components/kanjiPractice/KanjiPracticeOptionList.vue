<script setup lang="ts" generic="T extends string | number">
  defineProps<{
    name: string;
    labelledby: string;
    options: { label: string; value: T; note: string }[];
  }>();
  const selected = defineModel<T>({ required: true });
</script>

<template>
  <div role="radiogroup" :aria-labelledby="labelledby" class="flex flex-col gap-2">
    <label
      v-for="option in options"
      :key="option.value"
      class="flex min-h-11 cursor-pointer items-center gap-3 rounded-lg border px-3 py-2 transition-colors has-focus-visible:outline-2 has-focus-visible:outline-offset-2 has-focus-visible:outline-primary-500"
      :class="
        selected === option.value
          ? 'border-primary-500 bg-primary-50 dark:border-primary-400 dark:bg-primary-950/40'
          : 'border-surface-300 hover:border-surface-400 dark:border-surface-600 dark:hover:border-surface-500'
      "
    >
      <input v-model="selected" type="radio" :name="name" :value="option.value" class="sr-only" />
      <span class="flex min-w-0 flex-1 flex-col">
        <span class="text-sm font-semibold text-surface-900 dark:text-surface-0">{{ option.label }}</span>
        <span class="text-sm text-surface-600 dark:text-surface-300">{{ option.note }}</span>
      </span>
      <i
        class="pi pi-check text-primary-600 dark:text-primary-300"
        :class="{ invisible: selected !== option.value }"
        aria-hidden="true"
      />
    </label>
  </div>
</template>
