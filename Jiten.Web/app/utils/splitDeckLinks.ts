import type { LinkedDeck } from '~/types/types';

/** Keep in step with DeckLinkParser.cs, which looks up the titles. */
const DECK_LINK =
  /https?:\/\/(?:www\.)?jiten\.moe\/decks\/media\/([0-9]{1,9})(?:\/detail)?\/?(?:\?[A-Za-z0-9_\-=&%]*)?(?:#[A-Za-z0-9_\-=&%]*)?(?![A-Za-z0-9_/-])/gi;

export type DeckLinkSegment = { text: string; deck?: undefined } | { text?: undefined; deck: LinkedDeck };

/** Cuts text at its Jiten media URLs; a URL whose title is unknown stays plain text. */
export function splitDeckLinks(text: string, decks: LinkedDeck[]): DeckLinkSegment[] {
  const byId = new Map(decks.map((d) => [d.deckId, d]));
  const segments: DeckLinkSegment[] = [];
  let end = 0;

  for (const match of text.matchAll(DECK_LINK)) {
    const deck = byId.get(Number(match[1]));
    if (!deck) continue;
    if (match.index > end) segments.push({ text: text.slice(end, match.index) });
    segments.push({ deck });
    end = match.index + match[0].length;
  }

  if (end < text.length) segments.push({ text: text.slice(end) });
  return segments;
}

/** For places that can't hold a link, such as meta tags and preview images. */
export function deckLinksToTitles(text: string, decks: LinkedDeck[], titleOf: (deck: LinkedDeck) => string): string {
  return splitDeckLinks(text, decks)
    .map((s) => (s.deck ? titleOf(s.deck) : s.text))
    .join('');
}
