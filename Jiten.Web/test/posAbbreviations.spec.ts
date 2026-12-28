import { describe, expect, it } from 'vitest';
import { abbreviatePos, isNameTag } from '~/utils/posAbbreviations';

describe('name tags', () => {
  it.each([
    ['female name', 'fem'],
    ['male name', 'masc'],
    ['name-masc', 'masc'],
    ['given name or forename, gender not specified', 'given'],
    ['family or surname', 'surname'],
    ['unclassified name', 'unclass'],
    ['full name of a particular person', 'person'],
    ['work of art, literature, music, etc. name', 'work'],
  ])('abbreviates %s', (pos, abbr) => {
    expect(abbreviatePos(pos)).toBe(abbr);
    expect(isNameTag(pos)).toBe(true);
  });

  it('does not treat an ordinary noun as a name', () => {
    expect(isNameTag('noun')).toBe(false);
  });
});
