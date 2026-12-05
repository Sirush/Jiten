import { nextTick, ref } from 'vue';
import { describe, expect, it } from 'vitest';
import { usePageSelection } from '../app/composables/usePageSelection';

type Row = { id: string };
const rows = (...ids: string[]): Row[] => ids.map((id) => ({ id }));

describe('usePageSelection', () => {
  it('toggles single items and the whole page', () => {
    const page = ref(rows('a', 'b', 'c'));
    const selection = usePageSelection(page, (r) => r.id);

    selection.toggle(page.value[0]!);
    expect(selection.isSelected(page.value[0]!)).toBe(true);
    expect(selection.allOnPage.value).toBe(false);

    selection.togglePage();
    expect(selection.allOnPage.value).toBe(true);
    expect(selection.selectedOnPage.value.map((r) => r.id)).toEqual(['a', 'b', 'c']);

    selection.togglePage();
    expect(selection.selected.value.size).toBe(0);

    selection.toggle(page.value[1]!);
    selection.toggle(page.value[1]!);
    expect(selection.isSelected(page.value[1]!)).toBe(false);
  });

  it('never reports an empty page as fully selected', () => {
    const selection = usePageSelection(ref<Row[]>([]), (r) => r.id);
    expect(selection.allOnPage.value).toBe(false);
  });

  it('drops keys that leave the page', async () => {
    const page = ref(rows('a', 'b'));
    const selection = usePageSelection(page, (r) => r.id);
    selection.togglePage();

    page.value = rows('b', 'c');
    await nextTick();

    expect([...selection.selected.value]).toEqual(['b']);
  });

  it('keeps keys from other pages when asked to', async () => {
    const page = ref(rows('a', 'b'));
    const selection = usePageSelection(page, (r) => r.id, { keepOffPage: true });
    selection.togglePage();

    page.value = rows('c');
    await nextTick();
    selection.select(page.value);

    expect([...selection.selected.value].sort()).toEqual(['a', 'b', 'c']);
    expect(selection.allOnPage.value).toBe(true);

    selection.deselect(rows('a'));
    selection.clear();
    expect(selection.selected.value.size).toBe(0);
  });
});
