import { describe, expect, it } from 'vitest';
import { clampRange, rangeChipLabel } from '../app/utils/rangeFilters';

describe('coverage range normalization', () => {
  it('clamps a total coverage range to 0-100', () => {
    expect(clampRange(-20, 140, 0, 100)).toEqual({ min: 0, max: 100 });
  });

  it('pushes max up to min when the user drags min past it', () => {
    expect(clampRange(80, 40, 0, 100)).toEqual({ min: 80, max: 80 });
  });

  it('leaves an open-ended range open', () => {
    expect(clampRange(70, null, 0, 100)).toEqual({ min: 70, max: null });
    expect(clampRange(null, null, 0, 100)).toEqual({ min: null, max: null });
  });
});

describe('coverage filter chips', () => {
  const percent = (value: number) => `${value}%`;

  it('has no chip when neither bound is set', () => {
    expect(rangeChipLabel('Total coverage', null, null, percent)).toBeNull();
  });

  it('labels each bound shape', () => {
    expect(rangeChipLabel('Total coverage', 70, null, percent)).toBe('Total coverage 70% and up');
    expect(rangeChipLabel('Unique total coverage', null, 30, percent)).toBe('Unique total coverage up to 30%');
    expect(rangeChipLabel('Total coverage', 70, 90, percent)).toBe('Total coverage 70% - 90%');
    expect(rangeChipLabel('Total coverage', 70, 70, percent)).toBe('Total coverage 70%');
  });
});
