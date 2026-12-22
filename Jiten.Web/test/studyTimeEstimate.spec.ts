import { describe, expect, it } from 'vitest';
import { studyTimeEstimate } from '../app/utils/studyTimeEstimate';

describe('studyTimeEstimate', () => {
  it.each([
    [1, 20, '1 day'],
    [21, 20, '2 days'],
    [1200, 20, '60 days'],
    [1220, 20, '2 months'],
    [4312, 20, '7 months'],
    [7305, 10, '2 years'],
    [9131, 10, '2.5 years'],
  ])('%i words at %i per day last %s', (words, perDay, expected) => {
    expect(studyTimeEstimate(words, perDay)).toBe(expected);
  });

  it('gives no estimate without words or without new cards', () => {
    expect(studyTimeEstimate(0, 20)).toBeNull();
    expect(studyTimeEstimate(100, 0)).toBeNull();
  });
});
