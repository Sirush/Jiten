<script setup lang="ts">
  const props = withDefaults(
    defineProps<{
      feature: string;
      featureLabel?: string;
      fullOnly?: boolean;
    }>(),
    {
      featureLabel: undefined,
      fullOnly: false,
    }
  );

  const visible = defineModel<boolean>('visible', { required: true });

  function goToJitenPlus() {
    visible.value = false;
    navigateTo({ path: '/jiten-plus', query: { src: `gate:${props.feature}` } });
  }
</script>

<template>
  <Dialog v-model:visible="visible" modal :style="{ width: '400px' }" :breakpoints="{ '480px': '92vw' }">
    <template #header>
      <div class="flex items-center gap-2">
        <JitenPlusBadge :link="false" :tier="fullOnly ? 'full' : 'any'" />
        <span class="font-semibold">{{ featureLabel ?? 'Jiten+ feature' }}</span>
      </div>
    </template>
    <div class="flex flex-col gap-2 text-sm">
      <p>
        <span class="font-semibold">{{ featureLabel ?? 'This feature' }}</span>
        is part of Jiten+.
      </p>
      <p v-if="fullOnly">
        This feature is not part of the trial.
      </p>
      <p v-else class="text-muted-color">Jiten+ unlocks useful extras while helping support Jiten.</p>
    </div>
    <template #footer>
      <Button label="Maybe later" severity="secondary" text @click="visible = false" />
      <Button label="See Jiten+" icon="pi pi-sparkles" @click="goToJitenPlus" />
    </template>
  </Dialog>
</template>
