<script setup lang="ts">
  definePageMeta({ middleware: ['auth'] });
  useHead({ title: 'Card media - Settings' });

  const { isPlus, fetched: planFetched } = useJitenPlus();
</script>

<template>
  <div class="container mx-auto p-2 md:p-4 flex flex-col gap-4">
    <div class="flex items-center gap-2">
      <NuxtLink to="/settings/subscription">
        <Button icon="pi pi-arrow-left" severity="secondary" text rounded />
      </NuxtLink>
      <h1 class="text-2xl font-bold">Card media</h1>
    </div>

    <Card>
      <template #content>
        <p v-if="planFetched && !isPlus" class="mb-4 flex items-start gap-2 text-sm text-amber-700 dark:text-amber-400">
          <i class="pi pi-exclamation-triangle mt-0.5 shrink-0" />
          <span>
            Existing card media can still be viewed, downloaded, and deleted. Adding new media needs an active Jiten+.
          </span>
        </p>
        <CardMediaManager />
      </template>
    </Card>
  </div>
</template>
