<script setup lang="ts">
  defineProps<{
    to: string;
  }>();
</script>

<template>
  <NuxtLink
    :to="to"
    :target="to.startsWith('http') ? '_blank' : undefined"
    class="inline-flex items-center gap-2 h-10 pl-3.5 pr-4 rounded-lg text-sm font-semibold !text-white !no-underline bg-primary-600 hover:bg-primary-700 active:bg-primary-800 transition-colors focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-primary-500"
  >
    <Icon name="material-symbols:download-rounded" size="1.35em" />
    Get It Now
  </NuxtLink>
</template>
