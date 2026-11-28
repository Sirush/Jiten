import { describe, expect, it } from 'vitest';
import { DEFERRED_PREFETCH_ID, deferredPrefetchTag, stripScriptPrefetches } from '../server/utils/deferredPrefetch';

const prefetch = (href: string) => `<link rel="prefetch" as="script" crossorigin href="${href}">`;

describe('deferred prefetch', () => {
  it('removes script prefetch links and returns their hrefs in order', () => {
    const head = [`<meta charset="utf-8">${prefetch('https://cdn.test/_nuxt/a.js')}${prefetch('/_nuxt/b.js')}<title>t</title>`];
    const hrefs = stripScriptPrefetches(head);

    expect(hrefs).toEqual(['https://cdn.test/_nuxt/a.js', '/_nuxt/b.js']);
    expect(head[0]).toBe('<meta charset="utf-8"><title>t</title>');
  });

  it('keeps modulepreload, stylesheet and non-script prefetch links', () => {
    const kept =
      '<link rel="modulepreload" as="script" crossorigin href="/_nuxt/entry.js">' +
      '<link rel="stylesheet" href="/_nuxt/entry.css" crossorigin>' +
      '<link rel="prefetch" as="image" type="image/svg+xml" href="/_nuxt/icons.svg">';
    const head = [kept + prefetch('/_nuxt/a.js')];

    expect(stripScriptPrefetches(head)).toEqual(['/_nuxt/a.js']);
    expect(head[0]).toBe(kept);
  });

  it('handles empty chunks and heads without prefetch links', () => {
    const head = [undefined, '<meta charset="utf-8">'];
    expect(stripScriptPrefetches(head)).toEqual([]);
    expect(head).toEqual([undefined, '<meta charset="utf-8">']);
  });

  it('serialises hrefs into an inert json script', () => {
    const tag = deferredPrefetchTag(['/_nuxt/a.js', '/_nuxt/</script>.js']);

    expect(tag.startsWith(`<script type="application/json" id="${DEFERRED_PREFETCH_ID}">`)).toBe(true);
    expect(tag.match(/<\/script>/g)).toHaveLength(1);
    const json = tag.slice(tag.indexOf('>') + 1, tag.lastIndexOf('</script>'));
    expect(JSON.parse(json)).toEqual(['/_nuxt/a.js', '/_nuxt/</script>.js']);
  });
});
