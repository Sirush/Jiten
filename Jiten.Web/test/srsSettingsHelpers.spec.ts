import { describe, expect, it } from 'vitest';
import { hasKeybindConflict, keybindConflict } from '../app/utils/studyKeybindEntries';
import type { StudyKeybinds } from '../app/types';

describe('keybind conflicts', () => {
  const keybinds = {
    grade1: '1',
    grade2: '2',
    grade3: '3',
    grade4: '4',
    flipCard: ' ',
    blacklist: 'b',
    bury: 'h',
    forget: 'f',
    master: 'm',
    suspend: 's',
    undo: 'z',
    wrapUp: 'w',
    pauseTimer: 'p',
    replayAudio: 'r',
    dictPrev: 'ArrowLeft',
    dictNext: 'ArrowRight',
  } as StudyKeybinds;

  it('names the other binding on the same key', () => {
    const clash = { ...keybinds, undo: 'f' };
    expect(keybindConflict(clash, 4, 'undo')).toBe('Forget');
    expect(hasKeybindConflict(clash, 4)).toBe(true);
    expect(hasKeybindConflict(keybinds, 4)).toBe(false);
  });

  it('ignores grade keys that are not shown with two buttons', () => {
    const clash = { ...keybinds, undo: '4' };
    expect(hasKeybindConflict(clash, 4)).toBe(true);
    expect(hasKeybindConflict(clash, 2)).toBe(false);
  });
});
