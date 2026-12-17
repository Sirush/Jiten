import { describe, expect, it } from 'vitest';
import { deckLinksToTitles, splitDeckLinks } from '../app/utils/splitDeckLinks';

const muvLuv = { deckId: 95422, originalTitle: 'マブラヴ', romajiTitle: 'Muv-Luv', englishTitle: null };
const split = (text: string) => splitDeckLinks(text, [muvLuv]);

describe('splitDeckLinks', () => {
  it('replaces a media URL and keeps the text around it', () => {
    expect(split('Read https://jiten.moe/decks/media/95422/detail, then this.')).toEqual([{ text: 'Read ' }, { deck: muvLuv }, { text: ', then this.' }]);
  });

  it.each([
    'https://jiten.moe/decks/media/95422',
    'https://jiten.moe/decks/media/95422/',
    'http://www.jiten.moe/decks/media/95422/detail/',
    'https://jiten.moe/decks/media/95422/detail?tab=stats#top',
  ])('accepts %s', (url) => {
    expect(split(url)).toEqual([{ deck: muvLuv }]);
  });

  it('ends the URL where Japanese text starts', () => {
    expect(split('https://jiten.moe/decks/media/95422/detailの続編')).toEqual([{ deck: muvLuv }, { text: 'の続編' }]);
  });

  it.each([
    'https://jiten.moe/decks/media/1/detail',
    'https://jiten.moe/decks/media/95422/vocabulary',
    'https://jiten.moe/decks/media/954220000000',
    'https://example.com/decks/media/95422/detail',
    'https://jiten.moe.example.com/decks/media/95422/detail',
  ])('leaves %s as text', (url) => {
    expect(split(url)).toEqual([{ text: url }]);
  });

  it('links the same title every time it appears', () => {
    const url = 'https://jiten.moe/decks/media/95422';
    expect(split(`${url} ${url}`)).toEqual([{ deck: muvLuv }, { text: ' ' }, { deck: muvLuv }]);
  });
});

describe('deckLinksToTitles', () => {
  it('writes the title in place of each known link', () => {
    const text = 'Start with https://jiten.moe/decks/media/95422/detail\nnot https://jiten.moe/decks/media/1/detail';
    expect(deckLinksToTitles(text, [muvLuv], (d) => d.romajiTitle ?? d.originalTitle)).toBe('Start with Muv-Luv\nnot https://jiten.moe/decks/media/1/detail');
  });
});
