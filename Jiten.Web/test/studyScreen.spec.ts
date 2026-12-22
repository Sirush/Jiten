import { describe, expect, it } from 'vitest';
import {
  compactHeadwordSize,
  defaultStudyScreen,
  isStudyTheme,
  parseStudyCardWidth,
  parseStudyScreen,
  studyCardWidthClass,
  type StudyScreenContext,
} from '../app/utils/studyScreen';

const context = (overrides: Partial<StudyScreenContext> = {}): StudyScreenContext => ({
  width: 1920,
  height: 950,
  mixedCardLayout: false,
  compactBar: false,
  ...overrides,
});

describe('defaultStudyScreen', () => {
  it('keeps the standard screen in a tall desktop window', () => {
    expect(defaultStudyScreen(context())).toEqual({ mode: 'standard', reason: 'default' });
  });

  it('starts phones in compact, whatever the card layout', () => {
    expect(defaultStudyScreen(context({ width: 390, height: 664 }))).toEqual({ mode: 'compact', reason: 'phone' });
    expect(defaultStudyScreen(context({ width: 767, height: 1000, mixedCardLayout: true })).mode).toBe('compact');
    expect(defaultStudyScreen(context({ width: 768, height: 1000 })).mode).toBe('standard');
  });

  it('starts short desktop windows in compact unless the card layout mixes details into the answer', () => {
    expect(defaultStudyScreen(context({ width: 1366, height: 650 }))).toEqual({ mode: 'compact', reason: 'short_window' });
    expect(defaultStudyScreen(context({ height: 799 })).mode).toBe('compact');
    expect(defaultStudyScreen(context({ height: 800 })).mode).toBe('standard');
    expect(defaultStudyScreen(context({ height: 650, mixedCardLayout: true })).mode).toBe('standard');
  });

  it('carries over the compact bar', () => {
    expect(defaultStudyScreen(context({ compactBar: true, mixedCardLayout: true }))).toEqual({ mode: 'compact', reason: 'compact_bar' });
  });
});

describe('parseStudyScreen', () => {
  it('reads a saved mode back', () => {
    expect(parseStudyScreen('{"mode":"compact","noticePending":true}')).toEqual({ mode: 'compact', noticePending: true });
    expect(parseStudyScreen('{"mode":"standard"}')).toEqual({ mode: 'standard', noticePending: false });
  });

  it('never asks about a switch that did not happen', () => {
    expect(parseStudyScreen('{"mode":"standard","noticePending":true}')).toEqual({ mode: 'standard', noticePending: false });
  });

  it('ignores missing and damaged values', () => {
    for (const raw of [null, '', '1', 'null', '{', '{"mode":"tiny"}']) expect(parseStudyScreen(raw)).toBeNull();
  });
});

describe('device preferences', () => {
  it('falls back to the first card width', () => {
    expect(parseStudyCardWidth('2')).toBe(2);
    for (const raw of [null, 'x', '-1', '3', '1.5']) expect(parseStudyCardWidth(raw)).toBe(0);
    expect(studyCardWidthClass('compact', 9)).toBe(studyCardWidthClass('compact', 0));
  });

  it('accepts known themes only', () => {
    expect(isStudyTheme('mono')).toBe(true);
    expect(isStudyTheme('neon')).toBe(false);
    expect(isStudyTheme(null)).toBe(false);
  });

  it('leaves more room beside the word for each audio button', () => {
    expect(compactHeadwordSize(9, 40, 1)).toBe('clamp(24px, calc((100vw - 108px) / 9), 40px)');
    expect(compactHeadwordSize(0, 32, 2)).toBe('clamp(24px, calc((100vw - 152px) / 1), 32px)');
  });
});
