import { describe, expect, it } from 'vitest';
import {
  DEFAULT_TTS_VOICES,
  STANDARD_TTS_VOICES,
  convertLegacyTtsVoice,
  createFirstTimeGate,
  effectiveTtsVoices,
  isTtsVoiceList,
  ownTtsVoice,
  parseTtsCatalogue,
  pickTtsVoice,
  playableTtsVoices,
  resolveTtsVoices,
  toggleTtsVoice,
  toggleTtsVoiceOfKind,
  ttsVoicesByGender,
  ttsVoicesFromLegacy,
  type TtsVoice,
} from '~/utils/ttsVoices';

const voice = (id: string, overrides: Partial<TtsVoice> = {}): TtsVoice => ({
  id,
  label: id.toUpperCase(),
  gender: 'female',
  supportsWords: true,
  supportsSentences: true,
  requiresPlus: false,
  ...overrides,
});

const catalogue: TtsVoice[] = [
  voice('f08'),
  voice('m06', { gender: 'male' }),
  voice('fwords', { supportsSentences: false }),
  voice('fsent', { supportsWords: false }),
  voice('fplus', { requiresPlus: true }),
  voice('mplus', { gender: 'male', requiresPlus: true }),
];

const standardIds = STANDARD_TTS_VOICES.map((v) => v.id);

describe('ttsVoicesFromLegacy', () => {
  it('turns a single standard voice into a set of one', () => {
    expect(ttsVoicesFromLegacy('female2')).toEqual(['female2']);
    expect(ttsVoicesFromLegacy('asmr')).toEqual(['asmr']);
  });

  it('turns random into the five standard voices', () => {
    expect(ttsVoicesFromLegacy('random')).toEqual(standardIds);
    expect(standardIds).toHaveLength(5);
  });

  it('keeps browser speech', () => {
    expect(ttsVoicesFromLegacy('system')).toEqual(['system']);
  });

  it('rejects anything else', () => {
    expect(ttsVoicesFromLegacy(undefined)).toBeNull();
    expect(ttsVoicesFromLegacy('f08')).toBeNull();
    expect(ttsVoicesFromLegacy(3)).toBeNull();
  });
});

describe('convertLegacyTtsVoice', () => {
  const freeFemale = { word: ['f08', 'fwords'], sentence: ['f08', 'fsent'] };
  const freeMale = { word: ['m06'], sentence: ['m06'] };
  const sorted = (ids: string[] | null) => [...(ids ?? [])].sort();

  it.each([
    ['female', freeFemale],
    ['female2', freeFemale],
    ['asmr', freeFemale],
    ['male', freeMale],
    ['male2', freeMale],
    ['random', { word: [...freeFemale.word, ...freeMale.word], sentence: [...freeFemale.sentence, ...freeMale.sentence] }],
  ])('maps %s onto the free voices that can say each kind', (legacy, expected) => {
    expect(sorted(convertLegacyTtsVoice(legacy, catalogue, 'word'))).toEqual(sorted(expected.word));
    expect(sorted(convertLegacyTtsVoice(legacy, catalogue, 'sentence'))).toEqual(sorted(expected.sentence));
  });

  it('never maps onto Plus voices', () => {
    expect(convertLegacyTtsVoice('random', catalogue, 'word')).not.toContain('fplus');
    expect(convertLegacyTtsVoice('male', catalogue, 'sentence')).not.toContain('mplus');
  });

  it('treats a missing or unknown value as the female default', () => {
    expect(convertLegacyTtsVoice(undefined, catalogue, 'word')).toEqual(freeFemale.word);
    expect(convertLegacyTtsVoice('bogus', catalogue, 'sentence')).toEqual(freeFemale.sentence);
  });

  it('keeps browser speech in both sets without needing the catalogue', () => {
    expect(convertLegacyTtsVoice('system', null, 'word')).toEqual(['system']);
    expect(convertLegacyTtsVoice('system', catalogue, 'sentence')).toEqual(['system']);
  });

  it('waits while the catalogue is unknown or empty', () => {
    expect(convertLegacyTtsVoice('female', null, 'word')).toBeNull();
    expect(convertLegacyTtsVoice('random', [], 'sentence')).toBeNull();
  });

  it('waits while the mapped gender has no free voice, even when the other gender has one', () => {
    const femaleOnly = [voice('f08'), voice('mplus', { gender: 'male', requiresPlus: true })];
    expect(convertLegacyTtsVoice('male', femaleOnly, 'word')).toBeNull();
    expect(convertLegacyTtsVoice('female', femaleOnly, 'word')).toEqual(['f08']);
  });

  it('waits per kind when no free voice of the gender can say it', () => {
    const wordsOnly = [voice('fwords', { supportsSentences: false })];
    expect(convertLegacyTtsVoice('female', wordsOnly, 'word')).toEqual(['fwords']);
    expect(convertLegacyTtsVoice('female', wordsOnly, 'sentence')).toBeNull();
  });

  it('waits while only Plus voices exist', () => {
    expect(convertLegacyTtsVoice('female', [voice('fplus', { requiresPlus: true })], 'word')).toBeNull();
  });
});

describe('resolveTtsVoices', () => {
  it('uses the legacy equivalent until the conversion is possible', () => {
    expect(resolveTtsVoices(null, 'female2', null, 'word')).toEqual(['female2']);
    expect(resolveTtsVoices(null, 'random', [], 'sentence')).toEqual(standardIds);
    expect(resolveTtsVoices(null, 'male', [voice('f08')], 'word')).toEqual(['male']);
    expect(resolveTtsVoices(null, undefined, null, 'sentence')).toEqual(['female']);
  });

  it('uses the converted set once the catalogue has matching free voices', () => {
    expect(resolveTtsVoices(null, 'male', catalogue, 'word')).toEqual(['m06']);
    expect(resolveTtsVoices(null, undefined, catalogue, 'word')).toEqual(['f08', 'fwords']);
    expect(resolveTtsVoices(null, undefined, catalogue, 'sentence')).toEqual(['f08', 'fsent']);
  });

  it('never converts over an explicit set, even one of legacy voices only', () => {
    expect(resolveTtsVoices(['female', 'male2'], 'male', catalogue, 'word')).toEqual(['female', 'male2']);
    expect(resolveTtsVoices(['male'], 'random', catalogue, 'sentence')).toEqual(['male']);
  });

  it('resolves each set on its own', () => {
    expect(resolveTtsVoices(['system'], 'male', catalogue, 'word')).toEqual(['system']);
    expect(resolveTtsVoices(null, 'male', catalogue, 'sentence')).toEqual(['m06']);
  });
});

describe('isTtsVoiceList', () => {
  it('accepts a non-empty list of distinct ids', () => {
    expect(isTtsVoiceList(['female', 'f08'])).toBe(true);
    expect(isTtsVoiceList(['system'])).toBe(true);
  });

  it('rejects empty, duplicate, malformed and mixed browser sets', () => {
    expect(isTtsVoiceList([])).toBe(false);
    expect(isTtsVoiceList(['female', 'female'])).toBe(false);
    expect(isTtsVoiceList(['bad id'])).toBe(false);
    expect(isTtsVoiceList(['system', 'female'])).toBe(false);
    expect(isTtsVoiceList('female')).toBe(false);
  });
});

describe('effectiveTtsVoices', () => {
  it('drops ids missing from a loaded catalogue', () => {
    expect(effectiveTtsVoices(['f08', 'gone', 'male'], catalogue)).toEqual(['f08', 'male']);
  });

  it('keeps every id while the catalogue is unknown', () => {
    expect(effectiveTtsVoices(['f08', 'gone'], null)).toEqual(['f08', 'gone']);
  });

  it('never ends up empty', () => {
    expect(effectiveTtsVoices(['gone'], catalogue)).toEqual([...DEFAULT_TTS_VOICES]);
    expect(effectiveTtsVoices('corrupt', catalogue)).toEqual([...DEFAULT_TTS_VOICES]);
    expect(effectiveTtsVoices([], null)).toEqual([...DEFAULT_TTS_VOICES]);
  });
});

describe('picking from the two sets', () => {
  it('picks word voices from the word set and sentence voices from the sentence set', () => {
    const wordSet = ['m06', 'male'];
    const sentenceSet = ['f08'];
    for (const r of [0, 0.5, 0.99]) {
      expect(wordSet).toContain(pickTtsVoice(wordSet, 'word', { catalogue, isPlus: false, random: () => r }));
      expect(pickTtsVoice(sentenceSet, 'sentence', { catalogue, isPlus: false, random: () => r })).toBe('f08');
    }
  });
});

describe('pickTtsVoice', () => {
  const sequence = (...values: number[]) => {
    let i = 0;
    return () => values[i++ % values.length]!;
  };

  it('picks among every ticked voice at random', () => {
    const random = sequence(0, 0.5, 0.99);
    const picks = [0, 1, 2].map(() => pickTtsVoice(['female', 'f08', 'male'], 'word', { catalogue, isPlus: false, random }));
    expect(picks).toEqual(['female', 'f08', 'male']);
  });

  it('only picks voices that support words for a word', () => {
    for (const r of [0, 0.5, 0.99]) {
      expect(pickTtsVoice(['fsent', 'fwords'], 'word', { catalogue, isPlus: false, random: () => r })).toBe('fwords');
    }
  });

  it('only picks voices that support sentences for a sentence', () => {
    for (const r of [0, 0.5, 0.99]) {
      expect(pickTtsVoice(['fwords', 'fsent'], 'sentence', { catalogue, isPlus: false, random: () => r })).toBe('fsent');
    }
  });

  it('falls back to the legacy voice of the first ticked gender when stale ids support no kind', () => {
    const maleWordsOnly = [...catalogue, voice('mwords', { gender: 'male', supportsSentences: false })];
    expect(pickTtsVoice(['mwords'], 'sentence', { catalogue: maleWordsOnly, isPlus: false })).toBe('male');
    expect(pickTtsVoice(['fwords'], 'sentence', { catalogue, isPlus: false })).toBe('female');
  });

  it('skips Plus voices without Jiten+', () => {
    for (const r of [0, 0.5, 0.99]) {
      expect(pickTtsVoice(['fplus', 'male2'], 'word', { catalogue, isPlus: false, random: () => r })).toBe('male2');
    }
  });

  it('plays Plus voices with Jiten+', () => {
    expect(pickTtsVoice(['fplus', 'male2'], 'word', { catalogue, isPlus: true, random: () => 0 })).toBe('fplus');
  });

  it('plays a free voice of the same gender when every ticked voice is locked', () => {
    for (const r of [0, 0.5, 0.99]) {
      expect(pickTtsVoice(['mplus'], 'word', { catalogue, isPlus: false, random: () => r })).toBe('m06');
      expect(pickTtsVoice(['fplus'], 'sentence', { catalogue, isPlus: false, random: () => r })).not.toBe('female');
    }
  });

  it('falls back to a legacy voice when no free voice of that gender exists', () => {
    const plusOnly = [voice('fplus', { requiresPlus: true }), voice('mplus', { gender: 'male', requiresPlus: true })];
    expect(pickTtsVoice(['mplus'], 'word', { catalogue: plusOnly, isPlus: false })).toBe('male');
    expect(pickTtsVoice(['fplus'], 'word', { catalogue: plusOnly, isPlus: false })).toBe('female');
  });

  it('ignores ids the catalogue no longer has', () => {
    expect(pickTtsVoice(['gone', 'm06'], 'word', { catalogue, isPlus: false, random: () => 0 })).toBe('m06');
  });

  it('still tries unknown ids when the catalogue failed to load', () => {
    expect(pickTtsVoice(['f08'], 'word', { catalogue: null, isPlus: false })).toBe('f08');
  });
});

describe('playableTtsVoices', () => {
  it('keeps the ticked voices the account may play', () => {
    expect(playableTtsVoices(['fplus', 'male2'], 'word', { catalogue, isPlus: false })).toEqual(['male2']);
    expect(playableTtsVoices(['fplus', 'male2'], 'word', { catalogue, isPlus: true })).toEqual(['fplus', 'male2']);
  });

  it('stands free voices of the locked genders in, per kind', () => {
    expect(playableTtsVoices(['fplus'], 'word', { catalogue, isPlus: false })).toEqual(['f08', 'fwords']);
    expect(playableTtsVoices(['fplus'], 'sentence', { catalogue, isPlus: false })).toEqual(['f08', 'fsent']);
    expect(playableTtsVoices(['mplus'], 'word', { catalogue, isPlus: false })).toEqual(['m06']);
    expect(playableTtsVoices(['fplus', 'mplus'], 'sentence', { catalogue, isPlus: false })).toEqual(['f08', 'm06', 'fsent']);
  });

  it('stands free female voices in for a locked voice with no gender', () => {
    const withOwn = [...catalogue, ownTtsVoice('u17', 'Evening voice')];
    expect(playableTtsVoices(['u17'], 'word', { catalogue: withOwn, isPlus: false })).toEqual(['f08', 'fwords']);
    expect(playableTtsVoices(['u17'], 'word', { catalogue: withOwn, isPlus: true })).toEqual(['u17']);
  });
});

describe('toggleTtsVoice', () => {
  it('adds and removes voices', () => {
    expect(toggleTtsVoice(['female'], 'f08')).toEqual(['female', 'f08']);
    expect(toggleTtsVoice(['female', 'f08'], 'female')).toEqual(['f08']);
  });

  it('never unticks the last voice', () => {
    expect(toggleTtsVoice(['female'], 'female')).toEqual(['female']);
  });

  it('does not count locked voices as playable', () => {
    const locked = new Set(['fplus']);
    expect(toggleTtsVoice(['fplus', 'female'], 'female', locked)).toEqual(['fplus', 'female']);
    expect(toggleTtsVoice(['fplus', 'female', 'male'], 'female', locked)).toEqual(['fplus', 'male']);
  });

  it('refuses a voice that cannot say the kind of its set', () => {
    const wordsOnly = catalogue.find((v) => v.id === 'fwords')!;
    const sentencesOnly = catalogue.find((v) => v.id === 'fsent')!;
    expect(toggleTtsVoiceOfKind(['female'], wordsOnly, 'sentence')).toEqual(['female']);
    expect(toggleTtsVoiceOfKind(['female'], sentencesOnly, 'word')).toEqual(['female']);
    expect(toggleTtsVoiceOfKind(['female'], wordsOnly, 'word')).toEqual(['female', 'fwords']);
  });

  it('keeps browser speech and the never-empty rule per set', () => {
    const female = STANDARD_TTS_VOICES[0]!;
    expect(toggleTtsVoiceOfKind(['female'], 'system', 'word')).toEqual(['system']);
    expect(toggleTtsVoiceOfKind(['female'], female, 'sentence')).toEqual(['female']);
    expect(toggleTtsVoiceOfKind(['system'], 'system', 'sentence')).toEqual(['system']);
    expect(toggleTtsVoiceOfKind(['system'], female, 'word')).toEqual(['female']);
  });

  it('keeps browser speech on its own', () => {
    expect(toggleTtsVoice(['female', 'male'], 'system')).toEqual(['system']);
    expect(toggleTtsVoice(['system'], 'male')).toEqual(['male']);
    expect(toggleTtsVoice(['system'], 'system')).toEqual(['system']);
  });
});

describe('voice catalogue', () => {
  it('drops malformed entries and ids that clash with standard or browser voices', () => {
    const parsed = parseTtsCatalogue([
      { id: 'f08', label: 'Aoi', gender: 'female', supportsWords: true, supportsSentences: true, requiresPlus: false },
      { id: 'female', label: 'Clash', gender: 'female' },
      { id: 'system', label: 'Clash', gender: 'male' },
      { id: 'x', label: 'No gender' },
      { id: 'f08', label: 'Duplicate', gender: 'female' },
      null,
    ]);
    expect(parsed.map((v) => v.id)).toEqual(['f08']);
    expect(parseTtsCatalogue({ error: true })).toEqual([]);
  });

  it('orders each gender as free, then Plus, then standard voices', () => {
    expect(ttsVoicesByGender(catalogue, 'female').map((v) => v.id)).toEqual(['f08', 'fwords', 'fsent', 'fplus', 'female', 'female2', 'asmr']);
    expect(ttsVoicesByGender(catalogue, 'male').map((v) => v.id)).toEqual(['m06', 'mplus', 'male', 'male2']);
    expect(ttsVoicesByGender(null, 'male').map((v) => v.id)).toEqual(['male', 'male2']);
  });
});

describe('fallback notice', () => {
  it('fires once per page load', () => {
    const isFirst = createFirstTimeGate();
    expect([isFirst(), isFirst(), isFirst()]).toEqual([true, false, false]);
  });
});
