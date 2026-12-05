const SCRIPT_PREFETCH_TAG = /<link rel="prefetch" as="script"[^>]*? href="([^"]+)"[^>]*>/g;

/** Must match the id read by app/plugins/09.deferred-prefetch.client.ts. */
export const DEFERRED_PREFETCH_ID = 'deferred-prefetch';

export function stripScriptPrefetches(head: (string | undefined)[]): string[] {
  const hrefs: string[] = [];
  for (let i = 0; i < head.length; i++) {
    const chunk = head[i];
    if (!chunk || !chunk.includes('rel="prefetch"')) continue;
    head[i] = chunk.replace(SCRIPT_PREFETCH_TAG, (_match, href) => {
      hrefs.push(href);
      return '';
    });
  }
  return hrefs;
}

export function deferredPrefetchTag(hrefs: string[]): string {
  return `<script type="application/json" id="${DEFERRED_PREFETCH_ID}">${JSON.stringify(hrefs).replaceAll('<', '\\u003C')}</script>`;
}
