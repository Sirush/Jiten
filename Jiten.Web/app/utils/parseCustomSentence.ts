import { escapeHtml } from './sanitiseHtml';

export function parseCustomSentenceHtml(text: string): string {
  return escapeHtml(text).replace(/\*\*([^*]+)\*\*/g, '<span class="text-primary-500 dark:text-primary-500 font-bold">$1</span>');
}

export function hasMarkers(text: string): boolean {
  return /\*\*[^*]+\*\*/.test(text);
}

export function stripMarkers(text: string): string {
  return text.replace(/\*\*/g, '');
}

interface MarkableExample {
  text: string;
  wordPosition: number;
  wordLength: number;
  isCustom?: boolean;
  customText?: string | null;
}

/** The sentence with its headword wrapped in `**`; a custom sentence already carries its own markers. */
export function buildMarkedText(ex: MarkableExample): string {
  if (ex.isCustom && ex.customText) return ex.customText;
  const { text, wordPosition, wordLength } = ex;
  if (wordPosition < 0 || wordLength <= 0 || wordPosition >= text.length) return text;
  const before = text.substring(0, wordPosition);
  const word = text.substring(wordPosition, wordPosition + wordLength);
  const after = text.substring(wordPosition + wordLength);
  return `${before}**${word}**${after}`;
}
