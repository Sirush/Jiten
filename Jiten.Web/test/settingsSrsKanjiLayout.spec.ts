import { describe, expect, it } from 'vitest';
import { KANJI_LAYOUT_OPTIONS, resolveKanjiLayout, withKanjiLayoutFlag } from '../app/utils/settingsSrsKanji';

describe('resolveKanjiLayout', () => {
  it('turns every back section on when nothing is stored', () => {
    expect(resolveKanjiLayout(undefined)).toEqual({
      showReadings: true,
      showComponents: true,
      showKnownWords: true,
      showStrokeOrder: true,
      showBadges: true,
    });
  });

  it('keeps stored flags and fills missing ones', () => {
    expect(resolveKanjiLayout({ showBadges: false })).toMatchObject({ showBadges: false, showReadings: true });
  });
});

describe('withKanjiLayoutFlag', () => {
  it('changes one flag and returns a complete layout', () => {
    const next = withKanjiLayoutFlag(undefined, 'showStrokeOrder', false);
    expect(next.showStrokeOrder).toBe(false);
    expect(Object.keys(next)).toHaveLength(5);
  });

  it('does not mutate the stored layout', () => {
    const stored = { showReadings: true, showComponents: true, showKnownWords: true, showStrokeOrder: true, showBadges: true };
    withKanjiLayoutFlag(stored, 'showReadings', false);
    expect(stored.showReadings).toBe(true);
  });
});

describe('KANJI_LAYOUT_OPTIONS', () => {
  it('lists the five back sections once each', () => {
    expect(KANJI_LAYOUT_OPTIONS.map((o) => o.key).sort()).toEqual(
      ['showBadges', 'showComponents', 'showKnownWords', 'showReadings', 'showStrokeOrder'].sort()
    );
  });
});
