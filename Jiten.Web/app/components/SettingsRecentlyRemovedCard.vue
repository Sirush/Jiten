<script setup lang="ts">
  withDefaults(defineProps<{ archivedCount?: number; countLoading?: boolean }>(), {
    archivedCount: 0,
    countLoading: false,
  });

  const emit = defineEmits<{ changed: [] }>();

  const { isKanji } = useSrsCardType();
</script>

<template>
  <SettingsKanjiRecentlyRemoved v-if="isKanji" />
  <SettingsWordRecentlyRemoved v-else :archived-count="archivedCount" :count-loading="countLoading" @changed="emit('changed')" />
</template>
