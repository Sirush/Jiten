<script setup lang="ts">
  import Breadcrumb from 'primevue/breadcrumb';

  const props = defineProps<{ deckName: string; deckLink?: string | null; section: string }>();

  const home = { icon: 'pi pi-home', route: '/' };
  const items = computed(() => [
    { label: 'Decks', route: '/srs/decks' },
    { label: props.deckName, route: props.deckLink ?? undefined },
    { label: props.section },
  ]);
</script>

<template>
  <Breadcrumb :home="home" :model="items" class="!bg-transparent !p-0 !text-xs !gap-1 overflow-x-auto">
    <template #item="{ item }">
      <NuxtLink v-if="item.route" :to="item.route" class="flex items-center gap-1 text-primary hover:underline">
        <span v-if="item.icon" :class="item.icon" />
        <span v-if="item.label" class="truncate max-w-[45vw] md:max-w-xs">{{ item.label }}</span>
      </NuxtLink>
      <span v-else class="flex items-center gap-1 text-muted-color">
        <span v-if="item.label" class="truncate max-w-[45vw] md:max-w-xs">{{ item.label }}</span>
      </span>
    </template>
  </Breadcrumb>
</template>
