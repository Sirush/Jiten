import { describe, expect, it } from 'vitest';
import type { StudyExampleSentenceDto, StudySettingsDto } from '~/types';
import {
  TTS_PREWARM_MAX_ITEMS,
  chunkPrewarmItems,
  collectPrewarmItems,
  createTtsVoicePins,
  isPrewarmableVoice,
  studyCardTtsClips,
  ttsClipKey,
  type StudyCardClipInput,
  type TtsClip,
  type TtsPrewarmItem,
} from '~/utils/ttsPrewarm';

function settings(overrides: Partial<StudySettingsDto> = {}): StudySettingsDto {
  return {
    autoPlayWord: true,
    autoPlaySentence: true,
    autoPlayWordOnFront: false,
    autoPlayWordOnFrontNewOnly: false,
    autoPlaySentenceOnFront: false,
    autoPlayCustomAudio: true,
    autoPlayCustomAudioPosition: 'Both',
    customAudioReplacesHeadword: true,
    customAudioReplacesSentence: true,
    ...overrides,
  } as StudySettingsDto;
}

const example = (sentenceId: number, isCustom = false) => ({ sentenceId, text: '例文', wordPosition: 0, wordLength: 1, isCustom }) as StudyExampleSentenceDto;

function input(overrides: Partial<StudyCardClipInput> = {}): StudyCardClipInput {
  return {
    settings: settings(),
    wordId: 1,
    readingIndex: 0,
    isNewCard: false,
    example: example(123),
    hasClip: false,
    frontHasSentence: false,
    ttsMuted: false,
    includeManual: false,
    ...overrides,
  };
}

const keys = (clips: TtsClip[]) => clips.map(ttsClipKey);
const autoplayOff = { autoPlayWord: false, autoPlaySentence: false, autoPlayWordOnFront: false, autoPlaySentenceOnFront: false };

describe('studyCardTtsClips', () => {
  it('takes the word and sentence that autoplay on the back', () => {
    expect(keys(studyCardTtsClips(input()))).toEqual(['word:1:0', 'sentence:123']);
  });

  it('takes nothing while audio is muted', () => {
    expect(studyCardTtsClips(input({ ttsMuted: true, includeManual: true }))).toEqual([]);
  });

  it('takes nothing when the card media audio replaces both', () => {
    expect(studyCardTtsClips(input({ hasClip: true, includeManual: true }))).toEqual([]);
  });

  it('keeps the sentence when the card media audio only replaces the headword', () => {
    expect(keys(studyCardTtsClips(input({ hasClip: true, settings: settings({ customAudioReplacesSentence: false }) })))).toEqual(['sentence:123']);
  });

  it('keeps the headword when the card media never plays automatically', () => {
    const clips = studyCardTtsClips(input({ hasClip: true, settings: settings({ autoPlayCustomAudio: false }) }));
    expect(keys(clips)).toEqual(['word:1:0', 'sentence:123']);
  });

  it('uses the user sentence id for a custom sentence', () => {
    expect(keys(studyCardTtsClips(input({ example: example(-5, true) })))).toEqual(['word:1:0', 'customSentence:5']);
  });

  it('leaves the sentence for later while the example is unknown, and skips it when there is none', () => {
    expect(keys(studyCardTtsClips(input({ example: undefined })))).toEqual(['word:1:0']);
    expect(keys(studyCardTtsClips(input({ example: null })))).toEqual(['word:1:0']);
  });

  it('takes clips that only play on a click for near cards only', () => {
    expect(studyCardTtsClips(input({ settings: settings(autoplayOff) }))).toEqual([]);
    expect(keys(studyCardTtsClips(input({ settings: settings(autoplayOff), includeManual: true })))).toEqual(['word:1:0', 'sentence:123']);
  });

  it('adds the manual sentence to an autoplaying headword for near cards', () => {
    const wordOnly = settings({ autoPlaySentence: false });
    expect(keys(studyCardTtsClips(input({ settings: wordOnly })))).toEqual(['word:1:0']);
    expect(keys(studyCardTtsClips(input({ settings: wordOnly, includeManual: true })))).toEqual(['word:1:0', 'sentence:123']);
  });

  it('follows the front autoplay of new cards only', () => {
    const frontNewOnly = settings({ ...autoplayOff, autoPlayWordOnFront: true, autoPlayWordOnFrontNewOnly: true });
    expect(keys(studyCardTtsClips(input({ settings: frontNewOnly, isNewCard: true })))).toEqual(['word:1:0']);
    expect(studyCardTtsClips(input({ settings: frontNewOnly, isNewCard: false }))).toEqual([]);
  });
});

describe('createTtsVoicePins', () => {
  const always = () => true;

  it('keeps the first random pick of a clip', () => {
    const pins = createTtsVoicePins();
    let n = 0;
    const choose = () => ['f08', 'f06', 'm08'][n++ % 3]!;
    const first = pins.pick('word:1:0', choose, always);
    expect([pins.pick('word:1:0', choose, always), pins.pick('word:1:0', choose, always)]).toEqual([first, first]);
  });

  it('picks independently for different clips', () => {
    const pins = createTtsVoicePins();
    let n = 0;
    const choose = () => ['f08', 'f06'][n++ % 2]!;
    expect([pins.pick('word:1:0', choose, always), pins.pick('word:2:0', choose, always)]).toEqual(['f08', 'f06']);
  });

  it('picks again when the pinned voice is no longer playable', () => {
    const pins = createTtsVoicePins();
    pins.pick('word:1:0', () => 'fplus', always);
    expect(
      pins.pick(
        'word:1:0',
        () => 'f08',
        (v) => v !== 'fplus'
      )
    ).toBe('f08');
  });

  it('forgets the oldest picks past its limit, and everything on clear', () => {
    const pins = createTtsVoicePins(2);
    pins.pick('a', () => 'f08', always);
    pins.pick('b', () => 'f08', always);
    pins.pick('c', () => 'f08', always);
    expect(pins.size).toBe(2);
    expect(pins.pick('a', () => 'm06', always)).toBe('m06');
    pins.clear();
    expect(pins.size).toBe(0);
  });
});

describe('collectPrewarmItems', () => {
  const word = (wordId: number): TtsClip => ({ kind: 'word', wordId, readingIndex: 0 });
  const sentence = (sentenceId: number): TtsClip => ({ kind: 'sentence', sentenceId });

  it('sends each clip at most once, in the pinned voice', async () => {
    const considered = new Set<string>();
    const pins = createTtsVoicePins();
    let n = 0;
    const voiceFor = async (clip: TtsClip) =>
      pins.pick(
        ttsClipKey(clip),
        () => ['f08', 'm06'][n++ % 2]!,
        () => true
      );

    const first = await collectPrewarmItems([word(1), sentence(10)], considered, voiceFor);
    expect(first).toEqual([
      { kind: 'word', wordId: 1, readingIndex: 0, voice: 'f08' },
      { kind: 'sentence', sentenceId: 10, voice: 'm06' },
    ]);
    expect(await collectPrewarmItems([word(1), sentence(10)], considered, voiceFor)).toEqual([]);
    expect(await voiceFor(word(1))).toBe('f08');
  });

  it('sends only the newcomer when the window moves or the queue reorders', async () => {
    const considered = new Set<string>();
    const voiceFor = async () => 'f08';
    await collectPrewarmItems([word(1), word(2), word(3)], considered, voiceFor);
    expect((await collectPrewarmItems([word(2), word(3), word(4)], considered, voiceFor)).map(ttsClipKey)).toEqual(['word:4:0']);
    expect(await collectPrewarmItems([word(3), word(2), word(4)], considered, voiceFor)).toEqual([]);
  });

  it('starts over after a settings change clears the picks and the sent clips', async () => {
    const considered = new Set<string>();
    const pins = createTtsVoicePins();
    let voice = 'f08';
    const voiceFor = async (clip: TtsClip) =>
      pins.pick(
        ttsClipKey(clip),
        () => voice,
        () => true
      );
    await collectPrewarmItems([word(1)], considered, voiceFor);
    voice = 'm06';
    pins.clear();
    considered.clear();
    expect(await collectPrewarmItems([word(1)], considered, voiceFor)).toEqual([{ kind: 'word', wordId: 1, readingIndex: 0, voice: 'm06' }]);
  });

  it('never sends legacy or browser voices, and does not ask again', async () => {
    const considered = new Set<string>();
    const asked: string[] = [];
    const voiceFor = async (clip: TtsClip) => {
      asked.push(ttsClipKey(clip));
      return clip.kind === 'word' ? 'female' : null;
    };
    expect(await collectPrewarmItems([word(1), sentence(10)], considered, voiceFor)).toEqual([]);
    expect(await collectPrewarmItems([word(1), sentence(10)], considered, voiceFor)).toEqual([]);
    expect(asked).toEqual(['word:1:0', 'sentence:10']);
  });
});

describe('prewarm helpers', () => {
  it('only treats catalogue voices as worth warming', () => {
    expect(isPrewarmableVoice('f08')).toBe(true);
    expect(isPrewarmableVoice('female')).toBe(false);
    expect(isPrewarmableVoice('male2')).toBe(false);
    expect(isPrewarmableVoice('system')).toBe(false);
    expect(isPrewarmableVoice(null)).toBe(false);
  });

  it('splits requests at the server limit', () => {
    const items: TtsPrewarmItem[] = Array.from({ length: 25 }, (_, i) => ({ kind: 'sentence', sentenceId: i, voice: 'f08' }));
    expect(chunkPrewarmItems(items).map((c) => c.length)).toEqual([TTS_PREWARM_MAX_ITEMS, TTS_PREWARM_MAX_ITEMS, 1]);
  });
});
