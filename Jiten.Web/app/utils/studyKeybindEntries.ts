import type { StudyKeybinds } from '~/types';

type KeybindEntry = readonly [keyof StudyKeybinds, string];

const GRADE_ENTRIES_4: readonly KeybindEntry[] = [
  ['grade1', 'Again'],
  ['grade2', 'Hard'],
  ['grade3', 'Good'],
  ['grade4', 'Easy'],
];

const GRADE_ENTRIES_2: readonly KeybindEntry[] = [
  ['grade1', 'Again'],
  ['grade2', 'Good'],
];

export const ACTION_KEYBIND_ENTRIES: readonly KeybindEntry[] = [
  ['flipCard', 'Flip card / Grade Good'],
  ['blacklist', 'Blacklist'],
  ['bury', 'Bury for a day'],
  ['forget', 'Forget'],
  ['master', 'Master'],
  ['suspend', 'Suspend'],
  ['undo', 'Undo'],
  ['wrapUp', 'Wrap up'],
  ['pauseTimer', 'Pause/resume timer'],
  ['replayAudio', 'Replay audio'],
  ['dictPrev', 'Previous dictionary'],
  ['dictNext', 'Next dictionary'],
];

export function gradeKeybindEntries(gradingButtons: number): readonly KeybindEntry[] {
  return gradingButtons === 4 ? GRADE_ENTRIES_4 : GRADE_ENTRIES_2;
}

export function keybindConflict(keybinds: StudyKeybinds, gradingButtons: number, forKey: keyof StudyKeybinds): string | null {
  const other = [...gradeKeybindEntries(gradingButtons), ...ACTION_KEYBIND_ENTRIES].find(([key]) => key !== forKey && keybinds[key] === keybinds[forKey]);
  return other ? other[1] : null;
}

export function hasKeybindConflict(keybinds: StudyKeybinds, gradingButtons: number): boolean {
  return [...gradeKeybindEntries(gradingButtons), ...ACTION_KEYBIND_ENTRIES].some(([key]) => keybindConflict(keybinds, gradingButtons, key) !== null);
}
