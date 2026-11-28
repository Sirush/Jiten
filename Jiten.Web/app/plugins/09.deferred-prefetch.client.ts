/** Must match DEFERRED_PREFETCH_ID in server/utils/deferredPrefetch.ts. */
const DEFERRED_PREFETCH_ID = 'deferred-prefetch';

export default defineNuxtPlugin(() => {
  onNuxtReady(() => {
    const source = document.getElementById(DEFERRED_PREFETCH_ID);
    if (!source?.textContent) return;

    let hrefs: unknown;
    try {
      hrefs = JSON.parse(source.textContent);
    } catch {
      return;
    }
    if (!Array.isArray(hrefs)) return;

    const links = document.createDocumentFragment();
    for (const href of hrefs) {
      if (typeof href !== 'string') continue;
      const link = document.createElement('link');
      link.rel = 'prefetch';
      link.as = 'script';
      link.crossOrigin = 'anonymous';
      link.href = href;
      links.appendChild(link);
    }
    document.head.appendChild(links);
  });
});
