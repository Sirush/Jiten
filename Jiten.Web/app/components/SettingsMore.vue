<script setup lang="ts">
  const props = defineProps<{ label: string; keywords?: string }>();

  const searching = useSettingsSearchActive();
  const visible = useSettingsSearchGroup(
    () => [props.label, props.keywords],
    () => null
  );

  const userOpen = ref(false);

  /** Browsers without this event cannot open a closed block when find-in-page matches inside it. */
  onMounted(() => {
    if (!('onbeforematch' in HTMLElement.prototype)) userOpen.value = true;
  });

  function onToggle(event: Event) {
    if (!searching.value) userOpen.value = (event.currentTarget as HTMLDetailsElement).open;
  }
</script>

<template>
  <details v-show="visible" class="group/more" :open="userOpen || searching" @toggle.self="onToggle">
    <summary class="settings-more__summary">
      <i class="pi pi-chevron-right text-xs transition-transform duration-150 group-open/more:rotate-90 motion-reduce:transition-none" aria-hidden="true" />
      <span class="font-medium">{{ label }}</span>
    </summary>
    <div class="pt-3 pb-1">
      <slot />
    </div>
  </details>
</template>

<style scoped>
  .settings-more__summary {
    display: flex;
    align-items: center;
    gap: 0.5rem;
    width: fit-content;
    max-width: 100%;
    min-height: 2.75rem;
    list-style: none;
    font-size: 0.875rem;
    cursor: pointer;
    border-radius: var(--radius-lg);
  }

  .settings-more__summary::-webkit-details-marker {
    display: none;
  }

  .settings-more__summary:hover {
    color: var(--p-primary-color);
  }

  .settings-more__summary:focus-visible {
    outline: 2px solid var(--p-primary-color);
    outline-offset: 2px;
  }
</style>
