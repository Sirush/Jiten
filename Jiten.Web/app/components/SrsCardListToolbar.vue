<script setup lang="ts" generic="S extends string">
  defineProps<{
    sortOptions: { label: string; value: S }[];
    placeholder: string;
    searchLabel?: string;
    maxlength?: number;
  }>();

  const search = defineModel<string>('search', { required: true });
  const sortBy = defineModel<S>('sortBy', { required: true });
  const sortAsc = defineModel<boolean>('sortAsc', { required: true });

  const emit = defineEmits<{ input: []; submit: []; clear: []; sortChange: [] }>();

  function clear() {
    search.value = '';
    emit('clear');
  }

  function toggleSortDir() {
    sortAsc.value = !sortAsc.value;
    emit('sortChange');
  }
</script>

<template>
  <div class="flex gap-2 mb-3">
    <IconField class="flex-1">
      <InputIcon class="pi pi-search" />
      <InputText
        v-model="search"
        :placeholder="placeholder"
        :aria-label="searchLabel"
        class="w-full"
        :maxlength="maxlength"
        @input="emit('input')"
        @keydown.enter="emit('submit')"
      />
      <InputIcon v-if="search" class="pi pi-times cursor-pointer" @click="clear" />
    </IconField>
    <Select
      v-model="sortBy"
      :options="sortOptions"
      option-label="label"
      option-value="value"
      aria-label="Sort by"
      class="shrink-0 w-36"
      @change="emit('sortChange')"
    />
    <Button
      :icon="sortAsc ? 'pi pi-sort-amount-up' : 'pi pi-sort-amount-down'"
      :aria-label="sortAsc ? 'Sort ascending' : 'Sort descending'"
      severity="secondary"
      text
      size="small"
      class="shrink-0"
      @click="toggleSortDir"
    />
  </div>
</template>
