import { computed, readonly, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import type { StudyCardDto } from '../app/types';

// The store and the composable rely on Nuxt auto-imports; provide the ones they touch, plus the DOM
// constructors the keydown guards test with `instanceof` (the suite runs in the node environment).
vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('readonly', readonly);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});
class NotAnInput {
  readonly stub = true;
}
vi.stubGlobal('HTMLInputElement', NotAnInput);
vi.stubGlobal('HTMLTextAreaElement', NotAnInput);
vi.stubGlobal('HTMLElement', NotAnInput);

type Listener = (e: Event) => void;
const listeners: Record<string, Listener | undefined> = {};
vi.stubGlobal('window', {
  addEventListener: (type: string, fn: Listener) => {
    listeners[type] = fn;
  },
  removeEventListener: () => {},
  history: {
    state: null as unknown,
    pushState(state: unknown) {
      this.state = state;
    },
    back: () => {},
  },
  location: { href: 'http://localhost/srs/study' },
});
vi.stubGlobal('onMounted', (fn: () => void) => fn());
vi.stubGlobal('onUnmounted', () => {});

let openOverlay: object | null = null;
let assertDialogSelector = false;
vi.stubGlobal('document', {
  querySelector: (selector: string) => {
    if (assertDialogSelector) {
      expect(selector).toContain('[role="dialog"][aria-modal="true"]');
      expect(selector).toContain('[role="alertdialog"]');
    }
    return openOverlay;
  },
});

function card(wordId: number): StudyCardDto {
  return {
    cardId: 0,
    wordId,
    readingIndex: 0,
    state: 0,
    isNewCard: true,
    lapses: 0,
    isLeech: false,
    wordText: `word${wordId}`,
    wordTextPlain: `word${wordId}`,
    readings: [],
    definitions: [],
    partsOfSpeech: [],
    frequencyRank: 0,
  } as unknown as StudyCardDto;
}

const $api = vi.fn((path: string) => {
  if (path.startsWith('srs/study-batch')) {
    return Promise.resolve({
      sessionId: 'session-1',
      cards: [card(1), card(2)],
      newCardsRemaining: 5,
      reviewsRemaining: 0,
      newCardsToday: 0,
      reviewsToday: 0,
    });
  }
  if (path === 'srs/card-examples') return Promise.resolve({ examples: {} });
  return Promise.resolve({});
});

vi.stubGlobal('useNuxtApp', () => ({ $api }));

const { useSrsStore } = await import('../app/stores/srsStore');
const { useStudyKeyboard, displayKeyName, normalizeKey, mouseToken, isMouseToken, DEFAULT_KEYBINDS } = await import(
  '../app/composables/useStudyKeyboard'
);

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

let now = 1_700_000_000_000;

function resetHarness() {
  for (const k of Object.keys(listeners)) listeners[k] = undefined;
  openOverlay = null;
  assertDialogSelector = false;
  now = 1_700_000_000_000;
  setActivePinia(createPinia());
}

function spies() {
  return {
    onGrade: vi.fn(),
    onBlacklist: vi.fn(),
    onForget: vi.fn(),
    onMaster: vi.fn(),
    onSuspend: vi.fn(),
    onBury: vi.fn(),
    onUndo: vi.fn(),
    onWrapUp: vi.fn(),
    onPauseTimer: vi.fn(),
    onReplayAudio: vi.fn(),
    onDictPrev: vi.fn(),
    onDictNext: vi.fn(),
    onContinueBatch: vi.fn(),
    onEndSession: vi.fn(),
  };
}

function press(key: string, over: Record<string, unknown> = {}) {
  const code = /^[0-9]$/.test(key) ? `Digit${key}` : key.length === 1 ? `Key${key.toUpperCase()}` : key;
  const preventDefault = vi.fn();
  listeners.keydown!({
    key,
    code,
    repeat: false,
    ctrlKey: false,
    altKey: false,
    metaKey: false,
    target: null,
    timeStamp: now,
    preventDefault,
    ...over,
  } as unknown as KeyboardEvent);
  return preventDefault;
}

type FakeMouseEvent = MouseEvent & { preventDefault: ReturnType<typeof vi.fn> };

function mouseEvent(button: number, over: Record<string, unknown> = {}): FakeMouseEvent {
  return {
    button,
    ctrlKey: false,
    altKey: false,
    metaKey: false,
    target: null,
    timeStamp: 0,
    preventDefault: vi.fn(),
    ...over,
  } as unknown as FakeMouseEvent;
}

function pressButton(button: number, type = 'mousedown', over: Record<string, unknown> = {}) {
  const e = mouseEvent(button, over);
  listeners[type]!(e);
  return e;
}

async function storeWithBatch() {
  const store = useSrsStore();
  store.studySettings.batchSize = 2;
  store.studySettings.pauseBetweenBatches = true;
  await store.fetchBatch();
  return store;
}

async function storeAtCheckpoint() {
  const store = await storeWithBatch();

  store.revealCard();
  store.gradeCard(3);
  await flush();
  store.revealCard();
  store.gradeCard(3);
  await flush();
  await flush();

  expect(store.batchComplete).toBe(true);
  return store;
}

describe('batch-complete checkpoint keyboard', () => {
  beforeEach(() => {
    resetHarness();
    vi.spyOn(Date, 'now').mockImplementation(() => now);
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  // Grading the last card sets batchComplete in the same tick, so a fast double-tap of Enter would
  // otherwise grade Good and continue past a checkpoint the user never saw.
  it('ignores Enter inside the dwell window of the checkpoint appearing', async () => {
    await storeAtCheckpoint();
    const cb = spies();
    useStudyKeyboard(cb);

    press('Enter');
    expect(cb.onContinueBatch).not.toHaveBeenCalled();

    now += 350;
    press('Enter');
    expect(cb.onContinueBatch).toHaveBeenCalledTimes(1);
  });

  it('does not skip the checkpoint when Enter grades the last card and is tapped again', async () => {
    const store = await storeWithBatch();

    const cb = { ...spies(), onGrade: (rating: number) => store.gradeCard(rating), onContinueBatch: vi.fn() };
    useStudyKeyboard(cb);

    let stamp = 0;
    for (let i = 0; i < 2; i++) {
      press('Enter', { timeStamp: stamp });
      stamp += 400;
      press('Enter', { timeStamp: stamp });
      stamp += 400;
      await flush();
    }
    await flush();

    expect(store.batchComplete).toBe(true);
    press('Enter', { timeStamp: stamp });
    expect(cb.onContinueBatch).not.toHaveBeenCalled();
  });

  it('ignores a held Enter', async () => {
    await storeAtCheckpoint();
    const cb = spies();
    useStudyKeyboard(cb);

    now += 400;
    press('Enter', { repeat: true });

    expect(cb.onContinueBatch).not.toHaveBeenCalled();
  });

  it('ends the session on Escape, not through wrap-up', async () => {
    await storeAtCheckpoint();
    const cb = spies();
    useStudyKeyboard(cb);

    press('Escape');

    expect(cb.onEndSession).toHaveBeenCalledTimes(1);
    expect(cb.onWrapUp).not.toHaveBeenCalled();
  });

  it('ends the session on the wrap-up keybind', async () => {
    await storeAtCheckpoint();
    const cb = spies();
    useStudyKeyboard(cb);

    press('w');

    expect(cb.onEndSession).toHaveBeenCalledTimes(1);
    expect(cb.onWrapUp).not.toHaveBeenCalled();
  });

  it('leaves no checkpoint residue when Escape ends the session', async () => {
    const store = await storeAtCheckpoint();
    const cb = { ...spies(), onEndSession: () => store.endSessionFromBatch() };
    useStudyKeyboard(cb);

    press('Escape');

    expect(store.isSessionComplete).toBe(true);
    expect(store.batchComplete).toBe(false);
    expect(store.isWrappingUp).toBe(false);
  });

  it('swallows every other study key at the checkpoint', async () => {
    await storeAtCheckpoint();
    const cb = spies();
    useStudyKeyboard(cb);

    for (const key of ['1', '2', '3', '4', ' ', 'z', 'p', 'r', 'b', 'f', 'm', 's', 'h']) press(key);

    for (const [name, spy] of Object.entries(cb)) {
      expect(spy, name).not.toHaveBeenCalled();
    }
  });

  it('leaves mid-card keys unchanged', async () => {
    const store = await storeWithBatch();

    const cb = spies();
    useStudyKeyboard(cb);

    press('Enter', { timeStamp: 0 });
    expect(store.isFlipped).toBe(true);
    expect(cb.onGrade).not.toHaveBeenCalled();

    press('Enter', { timeStamp: 400 });
    expect(cb.onGrade).toHaveBeenCalledTimes(1);

    press('Escape');
    expect(cb.onWrapUp).toHaveBeenCalledTimes(1);
    expect(cb.onEndSession).not.toHaveBeenCalled();
  });
});

describe('study keyboard with an open dialog', () => {
  async function flippedStore() {
    const store = useSrsStore();
    await store.fetchBatch();
    store.revealCard();
    return store;
  }

  beforeEach(() => {
    resetHarness();
    assertDialogSelector = true;
    now = 10_000;
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  // Forget opens a ConfirmDialog with Accept focused; Enter must activate that button, not grade Good.
  it('lets Enter reach the confirm button instead of grading', async () => {
    await flippedStore();
    const cb = spies();
    useStudyKeyboard(cb);

    openOverlay = {};
    const preventDefault = press('Enter');

    expect(cb.onGrade).not.toHaveBeenCalled();
    expect(preventDefault).not.toHaveBeenCalled();
  });

  it('does not toggle wrap-up when Escape closes a dialog', async () => {
    await flippedStore();
    const cb = spies();
    useStudyKeyboard(cb);

    openOverlay = {};
    press('Escape');

    expect(cb.onWrapUp).not.toHaveBeenCalled();
  });

  it('ignores grade and action keys while a dialog is open', async () => {
    await flippedStore();
    const cb = spies();
    useStudyKeyboard(cb);

    openOverlay = {};
    press('3');
    press('f');
    press(' ');

    expect(cb.onGrade).not.toHaveBeenCalled();
    expect(cb.onForget).not.toHaveBeenCalled();
  });

  it('resumes handling once the dialog is gone', async () => {
    await flippedStore();
    const cb = spies();
    useStudyKeyboard(cb);

    openOverlay = {};
    press('3');
    openOverlay = null;
    press('3');

    expect(cb.onGrade).toHaveBeenCalledTimes(1);
  });
});

describe('study keyboard on a write-in reveal', () => {
  async function revealedStore() {
    const store = useSrsStore();
    await store.fetchBatch();
    return store;
  }

  beforeEach(() => {
    resetHarness();
    vi.spyOn(performance, 'now').mockReturnValue(1000);
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('commits the suggested Again on Enter instead of Good', async () => {
    const store = await revealedStore();
    const cb = { ...spies(), suggestedRating: () => 1 as const };
    useStudyKeyboard(cb);
    store.revealCard();

    press('Enter', { timeStamp: 2000 });

    expect(cb.onGrade).toHaveBeenCalledWith(1);
  });

  it('commits the suggested Again on Space with two grading buttons', async () => {
    const store = await revealedStore();
    store.studySettings.gradingButtons = 2;
    const cb = { ...spies(), suggestedRating: () => 1 as const };
    useStudyKeyboard(cb);
    store.revealCard();

    press(' ', { code: 'Space', timeStamp: 2000 });

    expect(cb.onGrade).toHaveBeenCalledWith(1);
  });

  it('grades Good when nothing is suggested', async () => {
    const store = await revealedStore();
    const cb = { ...spies(), suggestedRating: () => null };
    useStudyKeyboard(cb);
    store.revealCard();

    press('Enter', { timeStamp: 2000 });

    expect(cb.onGrade).toHaveBeenCalledWith(3);
  });

  // The write-in submit reveals from inside the input, so the global handler never sees that keypress.
  it('ignores Enter inside the dwell window of a reveal it did not handle', async () => {
    const store = await revealedStore();
    const cb = { ...spies(), suggestedRating: () => 1 as const };
    useStudyKeyboard(cb);
    store.revealCard();

    press('Enter', { timeStamp: 1100 });
    expect(cb.onGrade).not.toHaveBeenCalled();

    press('Enter', { timeStamp: 1400 });
    expect(cb.onGrade).toHaveBeenCalledWith(1);
  });
});

describe('mouse tokens', () => {
  it('maps bindable buttons to tokens and labels', () => {
    expect(mouseToken(0)).toBeNull();
    expect(mouseToken(5)).toBeNull();
    expect(mouseToken(1)).toBe('Mouse1');
    expect(isMouseToken('Mouse4')).toBe(true);
    expect(isMouseToken('m')).toBe(false);
    expect(displayKeyName('Mouse1')).toBe('Middle click');
    expect(displayKeyName('Mouse2')).toBe('Right click');
    expect(displayKeyName('Mouse3')).toBe('Back button');
    expect(displayKeyName('Mouse4')).toBe('Forward button');
  });

  it('leaves keyboard normalisation and display unchanged', () => {
    expect(normalizeKey({ code: 'Digit3', key: '3' } as KeyboardEvent)).toBe('3');
    expect(normalizeKey({ code: 'Numpad3', key: '3' } as KeyboardEvent)).toBe('3');
    expect(normalizeKey({ code: 'KeyB', key: 'B' } as KeyboardEvent)).toBe('b');
    expect(normalizeKey({ code: 'Space', key: ' ' } as KeyboardEvent)).toBe(' ');
    expect(normalizeKey({ code: 'ArrowLeft', key: 'ArrowLeft' } as KeyboardEvent)).toBe('ArrowLeft');
    expect(displayKeyName(' ')).toBe('Space');
    expect(displayKeyName('b')).toBe('B');
    expect(displayKeyName('ArrowLeft')).toBe('←');
  });
});

describe('mouse bindings during review', () => {
  beforeEach(() => {
    resetHarness();
  });

  afterEach(() => {
    vi.restoreAllMocks();
  });

  it('grades on a bound button once the card is flipped, not before', async () => {
    const store = await storeWithBatch();
    store.studySettings.keybinds = { ...DEFAULT_KEYBINDS, grade1: 'Mouse3' };
    const cb = spies();
    useStudyKeyboard(cb);

    const before = pressButton(3);
    expect(cb.onGrade).not.toHaveBeenCalled();
    expect(before.preventDefault).toHaveBeenCalled();

    store.revealCard();
    pressButton(3);
    expect(cb.onGrade).toHaveBeenCalledWith(1);
  });

  it('flips on a bound button and grades Good after the dwell window', async () => {
    const store = await storeWithBatch();
    store.studySettings.keybinds = { ...DEFAULT_KEYBINDS, flipCard: 'Mouse1' };
    const cb = spies();
    useStudyKeyboard(cb);

    pressButton(1, 'mousedown', { timeStamp: 0 });
    expect(store.isFlipped).toBe(true);
    pressButton(1, 'mousedown', { timeStamp: 100 });
    expect(cb.onGrade).not.toHaveBeenCalled();
    pressButton(1, 'mousedown', { timeStamp: 400 });
    expect(cb.onGrade).toHaveBeenCalledWith(3);
  });

  it('ignores an unbound button and leaves its default alone', async () => {
    await storeWithBatch();
    const cb = spies();
    useStudyKeyboard(cb);

    for (const button of [0, 1, 2, 3, 4]) {
      expect(pressButton(button).preventDefault).not.toHaveBeenCalled();
      expect(pressButton(button, 'mouseup').preventDefault).not.toHaveBeenCalled();
      expect(pressButton(button, 'auxclick').preventDefault).not.toHaveBeenCalled();
    }
    expect(pressButton(2, 'contextmenu').preventDefault).not.toHaveBeenCalled();
    for (const [name, spy] of Object.entries(cb)) expect(spy, name).not.toHaveBeenCalled();
  });

  it('suppresses the context menu and follow-up events only for a bound button', async () => {
    const store = await storeWithBatch();
    store.studySettings.keybinds = { ...DEFAULT_KEYBINDS, undo: 'Mouse2' };
    useStudyKeyboard(spies());

    expect(pressButton(2, 'contextmenu').preventDefault).toHaveBeenCalled();
    expect(pressButton(2, 'mouseup').preventDefault).toHaveBeenCalled();
    expect(pressButton(2, 'auxclick').preventDefault).toHaveBeenCalled();
    expect(pressButton(1, 'mouseup').preventDefault).not.toHaveBeenCalled();
  });

  it('respects isBusy and gradeLock', async () => {
    const store = await storeWithBatch();
    store.studySettings.keybinds = { ...DEFAULT_KEYBINDS, grade3: 'Mouse4' };
    const cb = spies();
    useStudyKeyboard(cb);
    store.revealCard();

    store.gradeLock = true;
    pressButton(4);
    expect(cb.onGrade).not.toHaveBeenCalled();
    store.gradeLock = false;

    store.isBusy = true;
    pressButton(4);
    expect(cb.onGrade).not.toHaveBeenCalled();
    store.isBusy = false;

    pressButton(4);
    expect(cb.onGrade).toHaveBeenCalledTimes(1);
  });

  it('flashes the bound token for the on-screen hint', async () => {
    const store = await storeWithBatch();
    store.studySettings.keybinds = { ...DEFAULT_KEYBINDS, grade2: 'Mouse1' };
    const { pressedKey } = useStudyKeyboard(spies());
    store.revealCard();

    pressButton(1);
    expect(pressedKey.value).toBe('Mouse1');
  });

  it('at the checkpoint swallows every mouse binding except wrap-up', async () => {
    const store = await storeWithBatch();
    store.studySettings.keybinds = { ...DEFAULT_KEYBINDS, grade1: 'Mouse1', undo: 'Mouse3', wrapUp: 'Mouse4' };
    const cb = spies();
    useStudyKeyboard(cb);

    store.revealCard();
    store.gradeCard(3);
    await flush();
    store.revealCard();
    store.gradeCard(3);
    await flush();
    await flush();
    expect(store.batchComplete).toBe(true);

    pressButton(1);
    pressButton(3);
    expect(cb.onGrade).not.toHaveBeenCalled();
    expect(cb.onUndo).not.toHaveBeenCalled();

    pressButton(4);
    expect(cb.onEndSession).toHaveBeenCalledTimes(1);
    expect(cb.onWrapUp).not.toHaveBeenCalled();
  });
});
