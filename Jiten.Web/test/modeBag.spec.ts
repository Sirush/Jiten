import { computed } from 'vue';
import { describe, expect, it } from 'vitest';
import { createModeBag } from '../app/utils/modeBag';

describe('createModeBag', () => {
  it('deals every mode once before repeating one, and keeps the mode of a key', () => {
    const bag = createModeBag(() => ['a', 'b', 'c']);
    const first = ['1', '2', '3'].map((key) => bag.modeOf(key));
    expect([...first].sort()).toEqual(['a', 'b', 'c']);
    expect(bag.modeOf('2')).toBe(first[1]);
    expect(bag.assigned('4')).toBeUndefined();
  });

  it('keeps the fitted mode', () => {
    const bag = createModeBag(() => ['reading']);
    expect(bag.modeOf('1', () => 'meaning')).toBe('meaning');
    expect(bag.modeOf('1')).toBe('meaning');
  });

  it('recomputes what read a mode once reset', () => {
    let modes = ['a'];
    const bag = createModeBag(() => modes);
    const current = computed(() => bag.modeOf('1'));
    expect(current.value).toBe('a');
    modes = ['b'];
    bag.reset();
    expect(current.value).toBe('b');
  });
});
