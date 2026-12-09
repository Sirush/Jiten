import { extractSentenceFromField, fieldText } from '~/utils/ankiSentenceExtract';

const KANA_ONLY = /^[ぁ-ゟァ-ヿ]+$/;

/** The word an Anki field holds, without its markup or furigana. */
export const wordFromField = (html: string) => extractSentenceFromField(html).text;

/** Rewrites `<ruby>下<rt>くだ</rt></ruby>` as Anki's ` 下[くだ]`. */
const rubyToBrackets = (html: string) =>
  html
    .replace(/<ruby\b[^>]*>/gi, ' ')
    .replace(/<rp\b[^>]*>.*?<\/rp>/gis, '')
    .replace(/<rt\b[^>]*>/gi, '[')
    .replace(/<\/rt>/gi, ']');

const furiganaToReading = (text: string) => text.replace(/([^[\]\s]+)\[([^[\]]*)\]/g, '$2').replace(/\s+/g, '');

/** The full kana reading an Anki field holds: `下[くだ]さる` becomes `くださる`. A pitch graph's own kana is read only when nothing else is there, since it usually repeats the reading beside it. */
export function readingFromField(html: string): string {
  const reading = furiganaToReading(fieldText(rubyToBrackets(html)));
  if (reading) return reading;

  const graphText = fieldText(html.replace(/<\/?svg\b[^>]*>/gi, '')).replace(/\s+/g, '');
  return KANA_ONLY.test(graphText) ? graphText : '';
}
