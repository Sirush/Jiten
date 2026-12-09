const ENDPOINT = 'stats/unseen-rank';
const REFRESH_MS = 10 * 60_000;
const RETRY_MS = 30_000;

let cached: number | null = null;
let refreshAt = 0;

/** Never awaited, so a slow API cannot hold up a render; the first renders after a boot go without it. */
function refreshCached(baseURL: string) {
  if (Date.now() < refreshAt) return;
  refreshAt = Date.now() + RETRY_MS;
  $fetch<number | undefined>(ENDPOINT, { baseURL, timeout: 8000, retry: 0 })
    .then((rank) => {
      cached = rank ?? null;
      refreshAt = Date.now() + REFRESH_MS;
    })
    .catch(() => {});
}

export default defineNuxtPlugin((nuxtApp) => {
  const unseenRank = useUnseenRank();

  if (import.meta.server) {
    refreshCached(useRuntimeConfig().public.baseURL);
    unseenRank.value = cached;
    return;
  }

  if (unseenRank.value !== null) return;
  nuxtApp.hook('app:mounted', () => {
    nuxtApp
      .$api<number | undefined>(ENDPOINT)
      .then((rank) => (unseenRank.value = rank ?? null))
      .catch(() => {});
  });
});
