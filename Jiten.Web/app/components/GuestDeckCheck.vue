<script setup lang="ts">
  const props = defineProps<{
    surface: string;
  }>();
  const emit = defineEmits<{ passed: [] }>();

  const LOAD_TIMEOUT_MS = 10_000;

  const { $api } = useNuxtApp();
  const { authLink } = useGuestPrompt();
  const captchaEnabled = !!useRuntimeConfig().public.recaptcha?.v2SiteKey;
  const CaptchaCheckbox = captchaEnabled ? resolveComponent('RecaptchaCheckbox') : null;
  if (captchaEnabled) useRecaptchaProvider();

  const theme = import.meta.client && document.documentElement.classList.contains('dark-mode') ? 'dark' : 'light';

  const captchaResponse = ref<string | null>(null);
  const state = ref<'loading' | 'ready' | 'verifying' | 'blocked'>('loading');
  const errorMessage = ref('');

  const captchaFrame = useTemplateRef<HTMLElement>('captchaFrame');
  let loadTimer: ReturnType<typeof setTimeout> | undefined;
  let widgetObserver: MutationObserver | undefined;

  /** Watches for Google's iframe because vue-recaptcha never emits `load` for the first widget of a page, whose id is 0. */
  function watchForWidget(frame: HTMLElement) {
    widgetObserver = new MutationObserver(() => {
      if (!frame.querySelector('iframe')) return;
      widgetObserver?.disconnect();
      clearTimeout(loadTimer);
      state.value = 'ready';
    });
    widgetObserver.observe(frame, { childList: true, subtree: true });
  }

  onMounted(() => {
    trackEvent('guest_check_shown', { surface: props.surface });
    if (!captchaFrame.value) return;
    watchForWidget(captchaFrame.value);
    loadTimer = setTimeout(() => {
      if (state.value === 'loading') state.value = 'blocked';
    }, LOAD_TIMEOUT_MS);
  });
  onBeforeUnmount(() => {
    clearTimeout(loadTimer);
    widgetObserver?.disconnect();
  });

  async function onSolved(response: string) {
    state.value = 'verifying';
    errorMessage.value = '';
    try {
      await $api('guest-pass', { method: 'POST', body: { recaptchaResponse: response } });
      trackEvent('guest_check_passed', { surface: props.surface });
      emit('passed');
    } catch (err) {
      errorMessage.value = apiErrorMessage(err, 'Check failed. Try again.');
      captchaResponse.value = null;
    } finally {
      state.value = 'ready';
    }
  }
</script>

<template>
  <section
    class="mx-auto flex w-full max-w-md flex-col items-center gap-4 rounded-xl border border-surface-200 bg-surface-0 px-4 py-6 text-center sm:px-6 dark:border-surface-700 dark:bg-surface-900"
    aria-labelledby="guest-check-title"
  >
    <div class="flex flex-col gap-2">
      <h2 id="guest-check-title" class="m-0 text-lg font-bold text-surface-900 dark:text-surface-0">
        {{ captchaEnabled ? 'Checking that you are human' : 'Log in to continue' }}
      </h2>
      <p v-if="captchaEnabled" class="m-0 text-sm text-surface-600 dark:text-surface-300">Tick the box to continue.</p>
    </div>

    <div v-if="CaptchaCheckbox" class="flex w-full flex-col items-center gap-2">
      <div
        ref="captchaFrame"
        class="relative flex [color-scheme:light] h-[78px] w-[304px] max-w-full items-center justify-center"
        :aria-busy="state === 'verifying'"
      >
        <component
          :is="CaptchaCheckbox"
          v-show="state !== 'blocked'"
          v-model="captchaResponse"
          :theme="theme"
          :class="state === 'verifying' ? 'pointer-events-none opacity-60' : ''"
          @success="onSolved"
        />
        <Skeleton v-if="state === 'loading'" width="100%" height="100%" class="!absolute inset-0" />
        <p v-else-if="state === 'blocked'" class="m-0 text-sm text-surface-700 dark:text-surface-200">
          The check did not load. Allow google.com in any content blocker and reload the page.
        </p>
      </div>
      <p v-if="errorMessage" role="alert" class="m-0 text-sm text-red-600 dark:text-red-400">{{ errorMessage }}</p>
    </div>

    <p class="m-0 text-sm text-surface-600 dark:text-surface-300">
      {{ captchaEnabled ? 'Or' : 'Please' }}
      <span class="whitespace-nowrap">
        <NuxtLink :to="authLink('/login')" class="font-medium !text-primary-700 hover:underline dark:!text-primary-300">log in</NuxtLink>
        or
        <NuxtLink
          :to="authLink('/register')"
          class="font-medium !text-primary-700 hover:underline dark:!text-primary-300"
          @click="markGuestPrompt(`guest_check_${surface}`)"
          >create an account</NuxtLink
        >
      </span>
    </p>
  </section>
</template>
