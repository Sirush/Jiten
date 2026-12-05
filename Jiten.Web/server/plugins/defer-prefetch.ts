/** Prefetch hints in the head queue ahead of the render-blocking stylesheets in the browser cache and delay first paint, so they are replayed after hydration instead. */
export default defineNitroPlugin((nitroApp) => {
  nitroApp.hooks.hook('render:html', (html) => {
    const hrefs = stripScriptPrefetches(html.head);
    if (hrefs.length > 0) html.bodyAppend.push(deferredPrefetchTag(hrefs));
  });
});
