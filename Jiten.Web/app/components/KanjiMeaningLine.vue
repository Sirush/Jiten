<script setup lang="ts">
  const props = defineProps<{
    character: string;
    meanings: string[];
    emptyText: string;
  }>();

  const { meaningsOf } = useKanjiKeywords();

  const shown = computed(() => meaningsOf(props.character, props.meanings));
  const others = computed(() => shown.value.slice(1).join(', '));
</script>

<template>
  <span class="truncate">
    <template v-if="shown.length">
      {{ shown[0] }}<span v-if="others" class="font-normal text-surface-500 dark:text-surface-400">, {{ others }}</span>
    </template>
    <template v-else>{{ emptyText }}</template>
  </span>
</template>
