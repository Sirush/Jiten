import type { JitenPlusPricingInfo } from '~/types';

export function useJitenPlusPricing() {
  const { data: pricing, status, refresh } = useApiFetch<JitenPlusPricingInfo>('/jiten-plus/pricing');

  /** Nuxt keeps a failed server-side fetch on hydration, which would leave the prices missing. */
  function retryFailedSsrFetch() {
    if (status.value === 'error') refresh();
  }
  onMounted(retryFailedSsrFetch);

  return { pricing };
}
