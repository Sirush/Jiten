import { describe, expect, it } from 'vitest';
import { parseSavedPosFilter } from '../app/utils/posCategories';

describe('parseSavedPosFilter', () => {
  it('reads a missing filter as no tags', () => {
    expect(parseSavedPosFilter(null)).toEqual([]);
    expect(parseSavedPosFilter(undefined)).toEqual([]);
  });

  it('drops tags the list no longer offers', () => {
    expect(parseSavedPosFilter('["n","n-adv","n-t"]')).toEqual(['n']);
  });

  it('keeps a filter made only of retired tags, so it does not turn into every word', () => {
    expect(parseSavedPosFilter('["n-t"]')).toEqual(['n-t']);
  });
});
