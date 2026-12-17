import { describe, expect, it } from 'vitest';
import { KnownState } from '../app/types';
import { applyRubyMarks, convertToRubyWithFurigana, headwordFuriganaVisible, markRubyRange } from '../app/utils/convertToRuby';
import { stripRubyMarkup } from '../app/utils/stripRubyMarkup';
import { isKnownForFurigana, wordStateColourKey } from '../app/utils/wordState';

describe('headwordFuriganaVisible', () => {
  it('always and never ignore the word state', () => {
    expect(headwordFuriganaVisible('shown', [KnownState.Mature])).toBe(true);
    expect(headwordFuriganaVisible('hidden', [KnownState.New])).toBe(false);
  });

  it('hides the reading only for known words in unknown mode', () => {
    expect(headwordFuriganaVisible('unknown', [KnownState.Mature])).toBe(false);
    expect(headwordFuriganaVisible('unknown', [KnownState.New])).toBe(true);
    expect(headwordFuriganaVisible('unknown', [])).toBe(true);
  });

  it('shows the reading when the state is not available', () => {
    expect(headwordFuriganaVisible('unknown', undefined)).toBe(true);
    expect(headwordFuriganaVisible('unknown', null)).toBe(true);
  });
});

describe('convertToRubyWithFurigana', () => {
  it('drops the reading but keeps the ruby base when hidden', () => {
    expect(convertToRubyWithFurigana('猫[ねこ]', false)).toBe('<ruby lang="ja">猫</ruby>');
  });

  it('drops the reading of an iteration mark when hidden', () => {
    expect(convertToRubyWithFurigana('死[し] 屍[し] 累々[るいるい]', false)).toBe(
      '<ruby lang="ja">死</ruby> <ruby lang="ja">屍</ruby> <ruby lang="ja">累々</ruby>'
    );
  });

  it('keeps supplementary-plane kanji inside the ruby base', () => {
    expect(convertToRubyWithFurigana('\u{30EDE}\u{30EDE}麺[ビャンビャンめん]', true)).toBe(
      '<ruby lang="ja">\u{30EDE}\u{30EDE}麺<rp>(</rp><rt>ビャンビャンめん</rt><rp>)</rp></ruby>'
    );
  });
});

describe('stripRubyMarkup', () => {
  it('reads supplementary-plane kanji runs as their reading', () => {
    expect(stripRubyMarkup('\u{30EDE}\u{30EDE}麺[ビャンビャンめん]')).toBe('ビャンビャンめん');
  });

  it.each([
    ['候ふ[そうろう]', 'そうろう'],
    ['御[おん]入[い]り候ふ[そうろう]', 'おんいりそうろう'],
    ['食[た]べ物[もの]', 'たべもの'],
    ['何[なん]カ[か]月[げつ]', 'なんかげつ'],
    ['β[ベータ]線[せん]', 'ベータせん'],
    ['〆[しめ]', 'しめ'],
  ])('reads %s as %s', (markup, reading) => {
    expect(stripRubyMarkup(markup)).toBe(reading);
  });
});

describe('isKnownForFurigana', () => {
  it('matches the API rule for which states count as known', () => {
    expect(isKnownForFurigana([KnownState.Young])).toBe(true);
    expect(isKnownForFurigana([KnownState.Redundant])).toBe(true);
    expect(isKnownForFurigana([KnownState.Blacklisted])).toBe(true);
    expect(isKnownForFurigana([KnownState.Due])).toBe(false);
    expect(isKnownForFurigana([KnownState.Suspended])).toBe(false);
  });
});

describe('wordStateColourKey', () => {
  it('picks the most telling state', () => {
    expect(wordStateColourKey(undefined)).toBe('new');
    expect(wordStateColourKey([KnownState.Mature, KnownState.Suspended])).toBe('ignored');
    expect(wordStateColourKey([KnownState.Young, KnownState.Due])).toBe('due');
    expect(wordStateColourKey([KnownState.Mastered])).toBe('mature');
  });
});

describe('convertToRubyWithFurigana hover reveal', () => {
  it('renders a hidden reading invisible until hovered', () => {
    expect(convertToRubyWithFurigana('食[た]べる', false, true)).toBe('<ruby lang="ja">食<rp>(</rp><rt class="furigana-peek">た</rt><rp>)</rp></ruby>べる');
  });

  it('leaves a shown reading as a plain rt', () => {
    expect(convertToRubyWithFurigana('食[た]べる', true, true)).toBe('<ruby lang="ja">食<rp>(</rp><rt>た</rt><rp>)</rp></ruby>べる');
  });
});

describe('ruby bases that hold more than kanji', () => {
  const ruby = (base: string, reading: string) => `<ruby lang="ja">${base}<rp>(</rp><rt>${reading}</rt><rp>)</rp></ruby>`;

  it('covers kana only when the reading is written after them', () => {
    expect(convertToRubyWithFurigana('御[おん]入[い]り候ふ[そうろう]', true)).toBe(`${ruby('御', 'おん')}${ruby('入', 'い')}り${ruby('候ふ', 'そうろう')}`);
    expect(convertToRubyWithFurigana('食[た]べ物[もの]', true)).toBe(`${ruby('食', 'た')}べ${ruby('物', 'もの')}`);
  });

  it('covers counter kana and symbols', () => {
    expect(convertToRubyWithFurigana('何[なん]カ[か]月[げつ]', true)).toBe(`${ruby('何', 'なん')}${ruby('カ', 'か')}${ruby('月', 'げつ')}`);
    expect(convertToRubyWithFurigana('α[アルファ]', true)).toBe(ruby('α', 'アルファ'));
  });

  it('stays fast on a long kanji run with no reading', () => {
    const run = '漢'.repeat(2000);
    expect(convertToRubyWithFurigana(run, true)).toBe(run);
  });
});

describe('markRubyRange', () => {
  const render = (text: string, start: number, end: number) => applyRubyMarks(convertToRubyWithFurigana(markRubyRange(text, start, end), true), 'hl');
  const ruby = (base: string, reading: string) => `<ruby lang="ja">${base}<rp>(</rp><rt>${reading}</rt><rp>)</rp></ruby>`;

  it('keeps one reading over the whole kanji run when the range covers part of it', () => {
    expect(render('惨殺死体[ざんさつしたい]', 0, 2)).toBe(ruby('<span class="hl">惨殺</span>死体', 'ざんさつしたい'));
  });

  it('marks part of a base that ends in kana', () => {
    expect(render('候ふ[そうろう]', 0, 1)).toBe(ruby('<span class="hl">候</span>ふ', 'そうろう'));
    expect(render('候ふ[そうろう]', 1, 2)).toBe(ruby('候<span class="hl">ふ</span>', 'そうろう'));
  });

  it('marks a whole group inside its ruby', () => {
    expect(render('惨殺[ざんさつ]死体[したい]', 0, 8)).toBe(ruby('<span class="hl">惨殺</span>', 'ざんさつ') + ruby('死体', 'したい'));
  });

  it('marks kana and kanji separately when the range crosses a ruby boundary', () => {
    expect(render('お茶[ちゃ]', 0, 2)).toBe('<span class="hl">お</span>' + ruby('<span class="hl">茶</span>', 'ちゃ'));
  });
});
