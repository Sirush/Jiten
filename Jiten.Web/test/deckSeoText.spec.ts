import { describe, expect, it } from 'vitest';
import { deckDifficultyValue, deckMetaDescription, deckOverviewHeading, deckOverviewParagraphs, deckSeoTitle } from '../app/utils/deckSeoText';
import { MediaType } from '../app/types/enums';
import type { Deck } from '../app/types';

const deck = (overrides: Partial<Deck>) =>
  ({
    originalTitle: '',
    releaseDate: '0001-01-01T00:00:00',
    characterCount: 0,
    uniqueWordCount: 0,
    uniqueKanjiCount: 0,
    difficulty: -1,
    difficultyRaw: -1,
    childrenDeckCount: 0,
    distinctVoterCount: 0,
    speechSpeed: 0,
    ...overrides,
  }) as unknown as Deck;

const yotsuba = deck({
  mediaType: MediaType.Manga,
  originalTitle: 'よつばと！',
  romajiTitle: 'Yotsuba to!',
  englishTitle: 'Yotsuba&!',
  releaseDate: '2003-03-21T00:00:00' as unknown as Date,
  characterCount: 167600,
  uniqueWordCount: 7342,
  uniqueKanjiCount: 1201,
  difficulty: 0,
  difficultyRaw: 0.9,
  childrenDeckCount: 15,
  distinctVoterCount: 21,
});

const longNovel = deck({
  mediaType: MediaType.Novel,
  originalTitle: '修学旅行で仲良くないグループに入りました',
  releaseDate: '2024-12-20T00:00:00' as unknown as Date,
  characterCount: 176803,
  uniqueWordCount: 8470,
  uniqueKanjiCount: 1670,
  difficulty: 2,
  difficultyRaw: 2.16,
  childrenDeckCount: 2,
});
const longNovelTitle = 'Shuugakuryokou de Nakayokunai Group ni Hairimashita';

const frieren = deck({
  mediaType: MediaType.Anime,
  originalTitle: '葬送のフリーレン',
  englishTitle: 'Frieren: Beyond Journey’s End',
  releaseDate: '2023-09-29T00:00:00' as unknown as Date,
  characterCount: 102481,
  uniqueWordCount: 5239,
  uniqueKanjiCount: 1395,
  difficulty: 2,
  difficultyRaw: 2.73,
  childrenDeckCount: 28,
  distinctVoterCount: 35,
  speechSpeed: 279.09,
});

describe('deckSeoTitle', () => {
  it('leads with the work, its Japanese title and the media type', () => {
    expect(deckSeoTitle('Yotsuba to!', yotsuba)).toBe('Yotsuba to! (よつばと！): Manga Vocabulary, Difficulty & Anki Deck');
  });

  it('shortens the tail until a long name fits', () => {
    expect(deckSeoTitle(longNovelTitle, longNovel)).toBe(`${longNovelTitle}: Japanese Novel`);
    expect(deckSeoTitle('A Long Romanised Light Novel Name', longNovel)).toBe('A Long Romanised Light Novel Name: Novel Vocabulary & Difficulty');
  });

  it('omits the Japanese title when it is the one shown', () => {
    expect(deckSeoTitle('よつばと！', yotsuba)).toBe('よつばと！: Manga Vocabulary, Difficulty & Anki Deck');
  });
});

describe('deckMetaDescription', () => {
  it('names every title and leads with facts about the work', () => {
    expect(deckMetaDescription('Yotsuba to!', yotsuba)).toBe(
      'Yotsuba to! (よつばと！, Yotsuba&!) is a 2003 Japanese manga: 15 volumes, 167,600 characters. Beginner difficulty, 0.9 out of 5. Vocabulary list and free Anki deck.'
    );
  });

  it('drops the alternate titles and shortens the offer for a long name', () => {
    expect(deckMetaDescription(longNovelTitle, longNovel)).toBe(
      `${longNovelTitle} is a 2024 Japanese novel: 2 volumes, 176,803 characters. Average difficulty, 2.2 out of 5. Free Anki deck.`
    );
  });

  it('counts episodes, not characters, for spoken media', () => {
    expect(deckMetaDescription('Sousou no Frieren', frieren)).toBe(
      'Sousou no Frieren (葬送のフリーレン, Frieren: Beyond Journey’s End) is a 2023 Japanese anime: 28 episodes. Average difficulty, 2.7 out of 5. Free Anki deck.'
    );
  });

  it('never exceeds 160 characters', () => {
    for (const [title, d] of [
      ['Yotsuba to!', yotsuba],
      [longNovelTitle, longNovel],
      ['Sousou no Frieren', frieren],
      ['x'.repeat(200), longNovel],
    ] as const) {
      expect(deckMetaDescription(title, d).length).toBeLessThanOrEqual(160);
    }
  });

  it('says nothing about year, size or difficulty when they are unknown', () => {
    expect(deckMetaDescription('Untitled', deck({ mediaType: MediaType.Novel, originalTitle: 'Untitled' }))).toBe(
      'Untitled is a Japanese novel. Vocabulary list and free Anki deck.'
    );
  });
});

describe('deckOverviewParagraphs', () => {
  it('describes the work, its difficulty and its vocabulary load', () => {
    expect(deckOverviewHeading('Yotsuba to!', yotsuba)).toBe('How hard is Yotsuba to! in Japanese?');
    expect(deckOverviewParagraphs('Yotsuba to!', yotsuba, { 80: 980, 90: 2412 })).toEqual([
      'Yotsuba to! (よつばと！, Yotsuba&!) is a Japanese manga from 2003 in 15 volumes. Its difficulty on Jiten is beginner, 0.9 out of 5, based on its text and 21 learner votes.',
      'It runs to 167,600 characters, about 11,200 per volume, with 7,342 unique words and 1,201 different kanji. The 980 most common words cover 80% of the text, and 2,412 cover 90%. You can study the full vocabulary list on Jiten or download it as an Anki deck.',
    ]);
  });

  it('leaves out votes and coverage it has no data for, and adds speech speed for spoken media', () => {
    const [about, study] = deckOverviewParagraphs(longNovelTitle, longNovel, null);
    expect(about).toBe(
      `${longNovelTitle} (修学旅行で仲良くないグループに入りました) is a Japanese novel from 2024 in 2 volumes. Its difficulty on Jiten is average, 2.2 out of 5.`
    );
    expect(study).not.toContain('cover 80%');
    expect(deckOverviewParagraphs('Sousou no Frieren', frieren)[1]).toContain('Speech averages 279 mora per minute.');
  });

  it('falls back to a neutral heading without a difficulty', () => {
    expect(deckOverviewHeading('Untitled', deck({ mediaType: MediaType.Novel }))).toBe('Japanese study overview');
  });
});

describe('deckDifficultyValue', () => {
  it('reports the value the page shows, not the rounded band', () => {
    expect(deckDifficultyValue(yotsuba)).toBe(0.9);
    expect(deckDifficultyValue(deck({ difficulty: -1, difficultyRaw: -1 }))).toBeNull();
  });
});
