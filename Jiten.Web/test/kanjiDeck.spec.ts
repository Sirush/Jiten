import { describe, expect, it } from 'vitest';
import { KanjiDeckOrder, KanjiDeckSource } from '../app/types';
import {
  defaultKanjiDeckOrder,
  hasKanjiCurriculum,
  isRangedKanjiSource,
  kanjiDeckOrders,
  kanjiDeckRangeLabel,
  kanjiDeckRangeOptions,
  kanjiDeckSourceLabel,
} from '../app/utils/kanjiDeck';
import { jlptLevelLabel } from '../app/utils/kanjiLevelLabels';
import { practiceGroupOptions } from '../app/utils/kanjiWriting/sources';

describe('kanji deck ranges', () => {
  it('stores JLPT bounds as the level, N5 first', () => {
    expect(kanjiDeckRangeOptions(KanjiDeckSource.Jlpt)).toEqual([
      { label: 'N5', value: 5 },
      { label: 'N4', value: 4 },
      { label: 'N3', value: 3 },
      { label: 'N2', value: 2 },
      { label: 'N1', value: 1 },
    ]);
  });

  it('stores school grades 1 to 6 as the grade', () => {
    const options = kanjiDeckRangeOptions(KanjiDeckSource.Grade);
    expect(options.map((o) => o.value)).toEqual([1, 2, 3, 4, 5, 6]);
    expect(options[0]!.label).toBe('Grade 1');
  });

  it('stores the other scales by 1-based group position with the practice page labels', () => {
    const options = kanjiDeckRangeOptions(KanjiDeckSource.Kanken);
    const practice = practiceGroupOptions('kanken');
    expect(options.map((o) => o.label)).toEqual(practice.map((o) => o.label));
    expect(options.map((o) => o.value)).toEqual(practice.map((_, i) => i + 1));
    expect(kanjiDeckRangeOptions(KanjiDeckSource.WaniKani)).toHaveLength(60);
  });

  it('has no range for unranged sources', () => {
    for (const source of [KanjiDeckSource.All, KanjiDeckSource.Jouyou, KanjiDeckSource.Media, KanjiDeckSource.List]) {
      expect(isRangedKanjiSource(source)).toBe(false);
      expect(kanjiDeckRangeOptions(source)).toEqual([]);
    }
  });

  it('labels a range as the server reads it', () => {
    expect(kanjiDeckRangeLabel(KanjiDeckSource.Jlpt, 5, 3)).toBe('N5 to N3');
    expect(kanjiDeckRangeLabel(KanjiDeckSource.Jlpt, 4, null)).toBe('N4');
    expect(kanjiDeckRangeLabel(KanjiDeckSource.Jlpt, 3, 5)).toBe('N3');
    expect(kanjiDeckRangeLabel(KanjiDeckSource.Jlpt, 7, 3)).toBeNull();
  });
});

describe('kanji deck orders', () => {
  it('offers list, occurrence and course order only where the server accepts them', () => {
    expect(kanjiDeckOrders(KanjiDeckSource.List)).toContain(KanjiDeckOrder.ListOrder);
    expect(kanjiDeckOrders(KanjiDeckSource.Media)).toContain(KanjiDeckOrder.Occurrences);
    expect(kanjiDeckOrders(KanjiDeckSource.Jlpt)).toContain(KanjiDeckOrder.Curriculum);
    expect(kanjiDeckOrders(KanjiDeckSource.Grade)).not.toContain(KanjiDeckOrder.Curriculum);
    expect(kanjiDeckOrders(KanjiDeckSource.All)).toEqual([
      KanjiDeckOrder.ComponentOrder,
      KanjiDeckOrder.StrokeCount,
      KanjiDeckOrder.FrequencyRank,
      KanjiDeckOrder.Grade,
      KanjiDeckOrder.Jlpt,
    ]);
    expect(hasKanjiCurriculum(KanjiDeckSource.Tmw)).toBe(true);
  });

  it('defaults to list order for lists and component order elsewhere', () => {
    expect(defaultKanjiDeckOrder(KanjiDeckSource.List)).toBe(KanjiDeckOrder.ListOrder);
    expect(defaultKanjiDeckOrder(KanjiDeckSource.Media)).toBe(KanjiDeckOrder.ComponentOrder);
  });
});

describe('kanji deck labels', () => {
  it('reuses the practice page names for scales and the custom list', () => {
    expect(kanjiDeckSourceLabel(KanjiDeckSource.Grade)).toBe('School grade');
    expect(kanjiDeckSourceLabel(KanjiDeckSource.Rtk)).toBe('RTK');
    expect(kanjiDeckSourceLabel(KanjiDeckSource.List)).toBe('Custom list');
    expect(kanjiDeckSourceLabel(KanjiDeckSource.All)).toBe('All kanji');
  });

  it('labels the five-level JLPT value', () => {
    expect(jlptLevelLabel(5)).toBe('N5');
    expect(jlptLevelLabel(null)).toBeNull();
    expect(jlptLevelLabel(0)).toBeNull();
  });
});
