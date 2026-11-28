import type { JitenPlusStatus } from '~/composables/useJitenPlus';

/** Header data is optional for the render, so a slow API must not hold the page. */
const HEADER_DATA_TIMEOUT_MS = 2000;

export default defineNuxtPlugin(async (nuxtApp) => {
  const authStore = useAuthStore();

  if (import.meta.server) {
    /** Resolved before the first await: the server loses the Nuxt context after one. */
    const { setStatusFromServer } = useJitenPlus();
    const { setUnreadCountFromServer } = useNotifications();

    authStore.syncTokensFromCookies();

    if (authStore.isAuthenticated) {
      if (authStore.isTokenExpired(authStore.accessToken!)) {
        await authStore.ensureValidToken();
      }

      if (authStore.isAuthenticated && !authStore.isTokenExpired(authStore.accessToken!)) {
        const headerData = Promise.allSettled([
          nuxtApp.$api<JitenPlusStatus>('/jiten-plus/status', { timeout: HEADER_DATA_TIMEOUT_MS }),
          nuxtApp.$api<{ count: number }>('notifications/unread-count', { timeout: HEADER_DATA_TIMEOUT_MS }),
        ]);

        try {
          await authStore.fetchCurrentUser();
        } catch (error: any) {
          // Token looked valid but API rejected it — try refreshing
          if (error?.status === 401 && authStore.refreshToken) {
            const refreshed = await authStore.refreshAccessToken();
            if (refreshed) {
              try {
                await authStore.fetchCurrentUser();
              } catch {}
            }
          }
        }

        const [plusStatus, unread] = await headerData;
        if (authStore.user) {
          if (plusStatus.status === 'fulfilled' && plusStatus.value) setStatusFromServer(plusStatus.value);
          if (unread.status === 'fulfilled' && typeof unread.value?.count === 'number') setUnreadCountFromServer(unread.value.count);
        }
      }
    }
  } else if (!authStore.user) {
    try {
      await authStore.ensureValidToken();

      if (authStore.isAuthenticated) {
        await authStore.fetchCurrentUser();
      }
    } catch (error) {
      console.error('Error initialising auth in plugin:', error);
    }
  }
});
