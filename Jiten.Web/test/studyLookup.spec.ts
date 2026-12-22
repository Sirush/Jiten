import { computed, ref, shallowRef } from 'vue';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { KnownState } from '../app/types';
import { knownStateLabel, parseStudyLookupPath, studyLookupFromClick, studyLookupPath } from '../app/utils/studyLookup';

type PopHandler = (event: PopStateEvent) => void;
let onPop: PopHandler | null = null;
let entries: Record<string, unknown>[] = [];
let index = 0;
let routerPops = 0;

function travel(delta: number) {
  index += delta;
  let stopped = false;
  onPop?.({ state: entries[index], stopImmediatePropagation: () => (stopped = true) } as unknown as PopStateEvent);
  if (!stopped) routerPops++;
}

vi.stubGlobal('ref', ref);
vi.stubGlobal('shallowRef', shallowRef);
vi.stubGlobal('computed', computed);
vi.stubGlobal('onMounted', (fn: () => void) => fn());
vi.stubGlobal('onUnmounted', () => {});
vi.stubGlobal('window', {
  location: { href: 'https://jiten.moe/srs/study', origin: 'https://jiten.moe' },
  addEventListener: (_type: string, fn: PopHandler) => (onPop = fn),
  removeEventListener: () => {},
  history: {
    get state() {
      return entries[index];
    },
    pushState(state: Record<string, unknown>) {
      entries = [...entries.slice(0, index + 1), state];
      index++;
    },
    back: () => travel(-1),
    go: (delta: number) => travel(delta),
  },
});

const { useStudyLookup } = await import('../app/composables/useStudyLookup');

const strong = { kind: 'kanji', character: '強' } as const;
const study = { kind: 'word', wordId: 1512670, readingIndex: 0 } as const;
const diligent = { kind: 'kanji', character: '勉' } as const;

describe('study lookup links', () => {
  it('reads kanji and word pages, encoded or not', () => {
    expect(parseStudyLookupPath('/kanji/%E5%BC%B7')).toEqual(strong);
    expect(parseStudyLookupPath('/kanji/強')).toEqual(strong);
    expect(parseStudyLookupPath('/vocabulary/1512670/0')).toEqual(study);
    expect(parseStudyLookupPath(studyLookupPath(strong))).toEqual(strong);
    expect(parseStudyLookupPath(studyLookupPath(study))).toEqual(study);
  });

  it('accepts a kanji outside the basic plane', () => {
    expect(parseStudyLookupPath('/kanji/𠮟')).toEqual({ kind: 'kanji', character: '𠮟' });
  });

  it('leaves every other page alone', () => {
    for (const path of ['/vocabulary/1/0/reviews', '/vocabulary/1/0/custom-sentences', '/kanji/強弱', '/kanji/%E5', '/kanji-practice', '/decks/media/1/detail'])
      expect(parseStudyLookupPath(path)).toBeNull();
  });

  function click(anchor: Record<string, unknown> | null, event: Partial<MouseEvent> = {}) {
    return studyLookupFromClick({ button: 0, target: { closest: () => anchor }, ...event } as unknown as MouseEvent);
  }
  const anchor = { origin: 'https://jiten.moe', pathname: '/kanji/%E5%BC%B7', dataset: {} };

  it('takes plain clicks only', () => {
    expect(click(anchor)).toEqual(strong);
    expect(click(anchor, { ctrlKey: true })).toBeNull();
    expect(click(anchor, { metaKey: true })).toBeNull();
    expect(click(anchor, { button: 1 })).toBeNull();
    expect(click(null)).toBeNull();
  });

  it('lets full-page and other-site links through', () => {
    expect(click({ ...anchor, dataset: { fullPage: '' } })).toBeNull();
    expect(click({ ...anchor, origin: 'https://example.com' })).toBeNull();
  });
});

describe('study lookup history', () => {
  beforeEach(() => {
    entries = [{ position: 3 }, { position: 4 }];
    index = 1;
    routerPops = 0;
  });

  it('steps back through what was opened, then closes, without reaching the router', () => {
    const lookup = useStudyLookup();
    lookup.open(strong);
    lookup.open(study);
    expect(lookup.previous.value).toEqual(strong);

    travel(-1);
    expect(lookup.current.value).toEqual(strong);
    travel(-1);
    expect(lookup.current.value).toBeNull();
    expect(index).toBe(1);
    expect(routerPops).toBe(0);
  });

  it('closes everything at once and gives the history entries back', () => {
    const lookup = useStudyLookup();
    lookup.open(strong);
    lookup.open(study);
    lookup.open(diligent);
    lookup.close();
    expect(lookup.current.value).toBeNull();
    expect(index).toBe(1);

    travel(-1);
    expect(routerPops).toBe(1);
  });

  it('goes back instead of stacking the kanji it came from', () => {
    const lookup = useStudyLookup();
    lookup.open(strong);
    lookup.open(study);
    lookup.open(strong);
    expect(lookup.current.value).toEqual(strong);
    expect(lookup.previous.value).toBeNull();
    expect(index).toBe(2);
  });

  it('ignores what is already showing', () => {
    const lookup = useStudyLookup();
    lookup.open(strong);
    lookup.open({ ...strong });
    expect(index).toBe(2);
  });

  it('leaves a jump to another page to the router', () => {
    const lookup = useStudyLookup();
    lookup.open(strong);
    travel(-2);
    expect(lookup.current.value).toBeNull();
    expect(routerPops).toBe(1);
  });

  it('does nothing when closed', () => {
    useStudyLookup().close();
    expect(index).toBe(1);
  });
});

describe('known state label', () => {
  it('names the state that decides how the word is treated', () => {
    expect(knownStateLabel([])).toBe('New');
    expect(knownStateLabel([KnownState.Due, KnownState.Mature])).toBe('Mature');
    expect(knownStateLabel([KnownState.Due, KnownState.Young])).toBe('Young');
    expect(knownStateLabel([KnownState.Mastered, KnownState.Blacklisted])).toBe('Blacklisted');
    expect(knownStateLabel([KnownState.Redundant])).toBe('Redundant');
  });
});
