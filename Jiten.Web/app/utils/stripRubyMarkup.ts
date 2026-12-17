import { RUBY_BASE, RUBY_KANA } from '~/utils/rubyMarkup';

const RUBY_GROUP = new RegExp(`${RUBY_BASE}\\[([${RUBY_KANA}]+)\\]`, 'gu');

export function stripRubyMarkup(text: string): string {
  return text.replace(RUBY_GROUP, '$1');
}
