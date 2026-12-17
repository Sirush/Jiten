<script setup lang="ts">
  import { useAuthStore } from '~/stores/authStore';

  const auth = useAuthStore();
  const nuxtApp = useNuxtApp();
  const { target, refresh, dismiss } = useBackToReview();
  const updateAvailable = useState('build-update-available', () => false);

  const onVisibilityChange = () => {
    if (document.visibilityState === 'visible') refresh();
  };

  /** Refreshes on page:finish, not on route change: the study page saves its session only when it unmounts. */
  let unhookPageFinish: (() => void) | null = null;

  onMounted(() => {
    refresh();
    unhookPageFinish = nuxtApp.hook('page:finish', refresh);
    document.addEventListener('visibilitychange', onVisibilityChange);
  });
  onUnmounted(() => {
    unhookPageFinish?.();
    document.removeEventListener('visibilitychange', onVisibilityChange);
  });

  watch(() => auth.user?.id, refresh);
</script>

<template>
  <div v-if="target" class="h-16 shrink-0 bg-indigo-900" aria-hidden="true" />
  <div
    v-if="target"
    class="back-to-review fixed left-3 z-30 flex items-center rounded-lg border border-surface-200 dark:border-surface-700 bg-surface-0 dark:bg-surface-900 text-sm shadow-md"
    :class="{ 'back-to-review--above-update-prompt': updateAvailable }"
  >
    <NuxtLink
      :to="target"
      class="flex min-h-11 items-center gap-2 rounded-lg pl-4 pr-2 font-semibold !no-underline !text-primary-600 dark:!text-primary-400 focus-visible:outline-2 focus-visible:outline-primary-500"
    >
      <i class="pi pi-arrow-left text-xs" aria-hidden="true" />
      Back to review
    </NuxtLink>
    <button
      type="button"
      class="flex h-11 w-11 items-center justify-center rounded-lg text-surface-500 hover:text-surface-700 dark:text-surface-400 dark:hover:text-surface-100 cursor-pointer focus-visible:outline-2 focus-visible:outline-primary-500"
      aria-label="Dismiss"
      title="Dismiss"
      @click="dismiss"
    >
      <i class="pi pi-times text-xs" aria-hidden="true" />
    </button>
  </div>
</template>

<style scoped>
  .back-to-review {
    --lift: 0rem;
    bottom: calc(env(safe-area-inset-bottom, 0px) + var(--undo-toast-bottom, 0.75rem) + var(--lift));
  }

  .back-to-review--above-update-prompt {
    --lift: 3.5rem;
  }
</style>
