import { describe, expect, it } from 'vitest';
import { FsrsState } from '../app/types/enums';
import { classifyAnkiCard, filterAnkiReviews } from '../app/utils/ankiCardImport';

describe('classifyAnkiCard', () => {
  it('skips suspended cards', () => {
    expect(classifyAnkiCard({ queue: -1, type: 2 })).toBe('suspended');
    expect(classifyAnkiCard({ queue: -1, type: 0 })).toBe('suspended');
  });

  it('treats new and buried-new cards as new', () => {
    expect(classifyAnkiCard({ queue: 0, type: 0 })).toBe('new');
    expect(classifyAnkiCard({ queue: -2, type: 0 })).toBe('new');
    expect(classifyAnkiCard({ queue: -3, type: 0 })).toBe('new');
  });

  it('treats learning, relearning, and buried-learning cards as learning', () => {
    expect(classifyAnkiCard({ queue: 1, type: 1 })).toBe('learning');
    expect(classifyAnkiCard({ queue: 3, type: 1 })).toBe('learning');
    expect(classifyAnkiCard({ queue: 1, type: 3 })).toBe('learning');
    expect(classifyAnkiCard({ queue: -2, type: 1 })).toBe('learning');
    expect(classifyAnkiCard({ queue: -3, type: 3 })).toBe('learning');
  });

  it('treats normal and buried review cards as review', () => {
    expect(classifyAnkiCard({ queue: 2, type: 2 })).toBe('review');
    expect(classifyAnkiCard({ queue: -2, type: 2 })).toBe('review');
    expect(classifyAnkiCard({ queue: -3, type: 2 })).toBe('review');
  });
});

describe('filterAnkiReviews', () => {
  const t0 = Date.UTC(2025, 0, 1, 10, 0, 0);

  it('drops filtered-deck cram answers (type 3 with factor 0) while keeping rescheduled filtered reviews', () => {
    const result = filterAnkiReviews(
      [
        { id: t0, ease: 3, time: 2000, type: 0, factor: 2500 },
        { id: t0 + 86_400_000, ease: 3, time: 1500, type: 3, factor: 0 },
        { id: t0 + 2 * 86_400_000, ease: 3, time: 1800, type: 3, factor: 2500 },
        { id: t0 + 3 * 86_400_000, ease: 3, time: 1600, type: 3, factor: 100 },
      ],
      100
    );

    expect(result).not.toBeNull();
    expect(result!.kept.map((r) => r.ReviewDateTime.getTime())).toEqual([t0, t0 + 2 * 86_400_000, t0 + 3 * 86_400_000]);
    expect(result!.kept[0]!.State).toBe(FsrsState.Learning);
    expect(result!.kept[1]!.State).toBeUndefined();
    expect(result!.lastReview!.getTime()).toBe(t0 + 3 * 86_400_000);
  });

  it('drops manual/unrated rows (ease 0) so they do not become lastReview', () => {
    const result = filterAnkiReviews(
      [
        { id: t0, ease: 3, time: 2000, type: 1, factor: 2500 },
        { id: t0 + 10 * 86_400_000, ease: 0, time: 0, type: 4, factor: 2500 },
      ],
      100
    );

    expect(result).not.toBeNull();
    expect(result!.kept).toHaveLength(1);
    expect(result!.lastReview!.getTime()).toBe(t0);
  });

  it('returns null when every entry is a cram or manual row', () => {
    const result = filterAnkiReviews(
      [
        { id: t0, ease: 3, time: 1500, type: 3, factor: 0 },
        { id: t0 + 1000, ease: 0, time: 0, type: 4, factor: 0 },
      ],
      100
    );

    expect(result).toBeNull();
  });

  it('sorts oldest first, caps kept logs, and keeps lastReview from the untruncated history', () => {
    const result = filterAnkiReviews(
      [
        { id: t0 + 3000, ease: 4, time: 1000, type: 1, factor: 2500 },
        { id: t0 + 1000, ease: 3, time: 1000, type: 0, factor: 2500 },
        { id: t0 + 2000, ease: 2, time: 1000, type: 1, factor: 2500 },
      ],
      2
    );

    expect(result).not.toBeNull();
    expect(result!.kept.map((r) => r.ReviewDateTime.getTime())).toEqual([t0 + 1000, t0 + 2000]);
    expect(result!.lastReview!.getTime()).toBe(t0 + 3000);
  });
});
