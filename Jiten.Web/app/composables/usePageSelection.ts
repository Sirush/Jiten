import { computed, ref, toValue, watch, type MaybeRefOrGetter, type Ref } from 'vue';

/** Selection over a paged list; keys of items that leave the page are dropped unless `keepOffPage` is set. */
export function usePageSelection<T, K = string>(items: MaybeRefOrGetter<readonly T[]>, keyOf: (item: T) => K, options: { keepOffPage?: boolean } = {}) {
  const selected = ref(new Set<K>()) as Ref<Set<K>>;

  const isSelected = (item: T) => selected.value.has(keyOf(item));
  const selectedOnPage = computed(() => toValue(items).filter(isSelected));
  const allOnPage = computed(() => {
    const list = toValue(items);
    return list.length > 0 && list.every(isSelected);
  });

  function toggle(item: T) {
    const key = keyOf(item);
    if (!selected.value.delete(key)) selected.value.add(key);
  }

  function select(list: readonly T[]) {
    for (const item of list) selected.value.add(keyOf(item));
  }

  function deselect(list: readonly T[]) {
    for (const item of list) selected.value.delete(keyOf(item));
  }

  function togglePage() {
    if (allOnPage.value) deselect(toValue(items));
    else select(toValue(items));
  }

  function clear() {
    selected.value.clear();
  }

  if (!options.keepOffPage) {
    watch(
      () => toValue(items),
      (list) => {
        if (selected.value.size === 0) return;
        const onPage = new Set(list.map(keyOf));
        for (const key of [...selected.value]) if (!onPage.has(key)) selected.value.delete(key);
      }
    );
  }

  return { selected, isSelected, selectedOnPage, allOnPage, toggle, togglePage, select, deselect, clear };
}
