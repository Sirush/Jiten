import { describe, expect, it } from 'vitest';
import { readingFromField, wordFromField } from '../app/utils/ankiWordField';

describe('wordFromField', () => {
  it.each([
    ['<font color="#3474ff">それ</font>', 'それ'],
    ['<span style="color: rgb(214, 40, 57);">二</span>', '二'],
    ['<div><b>猫</b><br></div>', '猫'],
    ['<ruby>食<rt>た</rt></ruby>べる', '食べる'],
    ['下[くだ]さる', '下さる'],
    ['&nbsp;猫&nbsp;', '猫'],
    ['猫', '猫'],
    ['<img src="cat.jpg">', ''],
    ['', ''],
  ])('%s gives %s', (html, expected) => {
    expect(wordFromField(html)).toBe(expected);
  });
});

describe('readingFromField', () => {
  const graph = '<svg class="pitch" width="102px" height="75px"><text x="5" y="67.5" style="font-size:20px;">そ</text><text x="40" y="67.5">れ</text><path d="m 16,30 35,-25" style="fill:none;"></path><circle r="5" cx="16" cy="30"></circle></svg>';

  it.each([
    ['<font color="#3474ff">それ</font>', 'それ'],
    ['下[くだ]さる', 'くださる'],
    ['取[と]り 上[あ]げる', 'とりあげる'],
    ['<b>下[くだ]</b>さる', 'くださる'],
    ['お<ruby>金<rp>(</rp><rt>かね</rt><rp>)</rp></ruby>', 'おかね'],
    ['くだ&nbsp;さる', 'くださる'],
    ['', ''],
  ])('%s gives %s', (html, expected) => {
    expect(readingFromField(html)).toBe(expected);
  });

  it('reads a field holding only a pitch graph', () => {
    expect(readingFromField(graph)).toBe('それ');
  });

  it('does not repeat a reading that sits beside its pitch graph', () => {
    expect(readingFromField(`それ<br>${graph}`)).toBe('それ');
    expect(readingFromField(`${graph}それ`)).toBe('それ');
  });

  it('ignores a graph whose text is not kana', () => {
    expect(readingFromField('<svg><text>LHH</text></svg>')).toBe('');
  });
});
