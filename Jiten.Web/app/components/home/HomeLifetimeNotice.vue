<script setup lang="ts">
  import { useApiFetch } from '~/composables/useApiFetch';
  import { ONE_TIME_NOTICE_COPY, type ActiveNotice } from '~/utils/oneTimeNotices';

  const NOTICE_KEY = 'lifetime-offer-2026';

  const FLAKES = [
    { left: 12, size: 12, tilt: 8, fall: 22, offset: -3 },
    { left: 24, size: 15, tilt: 35, fall: 27, offset: -16, wideOnly: true },
    { left: 36, size: 11, tilt: 50, fall: 20, offset: -9 },
    { left: 47, size: 17, tilt: 19, fall: 30, offset: -24, wideOnly: true },
    { left: 57, size: 13, tilt: 44, fall: 23, offset: -13 },
    { left: 67, size: 18, tilt: 5, fall: 28, offset: -6, wideOnly: true },
    { left: 76, size: 12, tilt: 31, fall: 21, offset: -18 },
    { left: 86, size: 16, tilt: 56, fall: 26, offset: -10, wideOnly: true },
    { left: 95, size: 20, tilt: 22, fall: 31, offset: -28 },
  ];

  const { $api } = useNuxtApp();

  const { data: notices } = useApiFetch<ActiveNotice[]>('user/notices', { query: { surface: 'home' }, revalidateOnClient: true });

  const dismissed = ref(false);
  const copy = computed(() => {
    const notice = notices.value?.find((n) => n.key === NOTICE_KEY);
    return notice && !dismissed.value ? ONE_TIME_NOTICE_COPY[NOTICE_KEY]!(notice.values ?? {}) : null;
  });

  let shownTracked = false;
  onMounted(() => {
    watch(
      copy,
      (value) => {
        if (!value || shownTracked) return;
        shownTracked = true;
        trackEvent('lifetime_notice_shown');
      },
      { immediate: true }
    );
  });

  async function dismiss() {
    dismissed.value = true;
    trackEvent('lifetime_notice_dismissed');
    try {
      await $api(`user/notices/${NOTICE_KEY}/dismiss`, { method: 'POST' });
    } catch {}
  }
</script>

<template>
  <div
    v-if="copy?.link"
    class="lifetime-notice relative overflow-hidden flex items-start sm:items-center gap-3.5 rounded-xl border border-primary-300 dark:border-primary-700 hover:border-primary-600 dark:hover:border-primary-300 bg-surface-0 dark:bg-surface-900 py-3.5 pl-3.5 pr-1.5 transition"
  >
    <span class="absolute inset-0 pointer-events-none text-primary-400 dark:text-primary-500 opacity-40" aria-hidden="true">
      <span
        v-for="flake in FLAKES"
        :key="flake.left"
        class="flake absolute inset-y-0"
        :class="{ 'max-sm:hidden': flake.wideOnly }"
        :style="{
          left: `calc(${flake.left}% - ${flake.size / 2}px)`,
          animationDuration: `${flake.fall}s`,
          animationDelay: `${flake.offset}s`,
        }"
      >
        <Icon name="material-symbols:ac-unit-rounded" :size="`${flake.size}px`" class="block" :style="{ rotate: `${flake.tilt}deg` }" />
      </span>
    </span>

    <span
      class="lifetime-notice__badge relative shrink-0 flex items-center justify-center w-9.5 h-9.5 rounded-full bg-primary-100 dark:bg-primary-950 text-primary-700 dark:text-primary-200"
    >
      <Icon name="material-symbols:ac-unit-rounded" size="1.5em" />
    </span>

    <NuxtLink
      :to="copy.link.to"
      class="flex-1 min-w-0 flex flex-col sm:flex-row sm:items-center gap-x-3.5 gap-y-1.5 text-sm !text-inherit !no-underline outline-none"
      @click="trackEvent('lifetime_notice_clicked')"
    >
      <span class="relative flex-1 min-w-0 text-gray-700 dark:text-gray-300">
        <span class="block font-semibold text-gray-900 dark:text-white">{{ copy.title }}</span>
        {{ copy.body }}
      </span>
      <span class="relative shrink-0 font-semibold text-primary-700 dark:text-primary-300">{{ copy.link.label }}</span>
    </NuxtLink>

    <button
      type="button"
      class="relative z-10 shrink-0 -mt-2 sm:mt-0 inline-flex items-center justify-center w-11 h-11 rounded-lg text-gray-500 dark:text-gray-400 hover:bg-surface-100 dark:hover:bg-surface-800 focus-visible:outline-2 focus-visible:outline-primary-500 cursor-pointer"
      aria-label="Dismiss"
      @click="dismiss"
    >
      <Icon name="material-symbols:close" size="1.2em" />
    </button>
  </div>
</template>

<style scoped>
  .lifetime-notice {
    --glow: rgb(168 85 247 / 0.16);
    --glow-strong: rgb(168 85 247 / 0.45);
    box-shadow: 0 0 18px var(--glow);
  }

  :global(.dark-mode .lifetime-notice) {
    --glow: rgb(168 85 247 / 0.25);
    --glow-strong: rgb(192 132 252 / 0.6);
  }

  .lifetime-notice:hover {
    box-shadow: 0 0 26px var(--glow-strong);
  }

  .lifetime-notice:has(a:focus-visible) {
    outline: 2px solid var(--p-primary-500);
    outline-offset: 2px;
  }

  .lifetime-notice a::after {
    content: '';
    position: absolute;
    inset: 0;
  }

  .lifetime-notice__badge {
    box-shadow: 0 0 16px var(--glow-strong);
  }

  .flake {
    animation: flake-fall linear infinite;
  }

  @keyframes flake-fall {
    from {
      transform: translateY(-24px);
    }
    to {
      transform: translateY(100%);
    }
  }

  @media (prefers-reduced-motion: reduce) {
    .flake {
      animation-play-state: paused;
    }
  }
</style>
