import type { KnownState } from '~/types';
import type { HeadwordFuriganaMode } from '~/utils/displayProfile';
import { isKnownForFurigana } from '~/utils/wordState';

const MARK_OPEN = '\uE000';
const MARK_CLOSE = '\uE001';

const RUBY_MARKUP = /((?:\uE000?[㐀-䶿一-鿿\uF900-\uFAFF\u{20000}-\u{3FFFF}０-ｚ々ヵヶ]+\uE001?)+)\[([぀-ゟ゠-ヿ]+)\]/gu;

/** With `revealOnHover`, a hidden reading is still rendered but stays invisible until its word is hovered. */
export function convertToRubyWithFurigana(text: string, displayFurigana: boolean, revealOnHover = false): string {
  if (displayFurigana || revealOnHover) {
    const rt = displayFurigana ? '<rt>' : '<rt class="furigana-peek">';
    return text.replace(RUBY_MARKUP, (_match, kanji, furigana) => {
      return `<ruby lang="ja">${kanji}<rp>(</rp>${rt}${furigana}</rt><rp>)</rp></ruby>`;
    });
  }

  return text.replace(RUBY_MARKUP, (_match, kanji, _furigana) => {
    return `<ruby lang="ja">${kanji}</ruby>`;
  });
}

/** "Unknown words only" hides the reading only when the word's state is on hand and counts as known. */
export function headwordFuriganaVisible(mode: HeadwordFuriganaMode, knownStates: KnownState[] | null | undefined): boolean {
  if (mode === 'hidden') return false;
  if (mode === 'shown' || !knownStates) return true;
  return !isKnownForFurigana(knownStates);
}

/** Marks `[start, end)` of ruby source text without splitting a kanji run from its reading; `applyRubyMarks` turns the marks into spans after conversion. */
export function markRubyRange(text: string, start: number, end: number): string {
  const segments: [number, number][] = [];
  let cursor = 0;
  for (const match of text.matchAll(RUBY_MARKUP)) {
    const baseEnd = match.index + match[1]!.length;
    segments.push([cursor, match.index], [match.index, baseEnd]);
    cursor = match.index + match[0].length;
  }
  segments.push([cursor, text.length]);

  let marked = '';
  let copied = 0;
  for (const [from, to] of segments) {
    const lo = Math.max(from, start);
    const hi = Math.min(to, end);
    if (lo >= hi) continue;
    marked += text.slice(copied, lo) + MARK_OPEN + text.slice(lo, hi) + MARK_CLOSE;
    copied = hi;
  }
  return marked + text.slice(copied);
}

export function applyRubyMarks(html: string, className: string): string {
  return html.replaceAll(MARK_OPEN, `<span class="${className}">`).replaceAll(MARK_CLOSE, '</span>');
}
