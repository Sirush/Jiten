/** Kanji and the characters that stand in kanji runs, as a regex class body. */
export const RUBY_KANJI = '㐀-䶿一-鿿\\uF900-\\uFAFF\\u{20000}-\\u{3FFFF}０-ｚ々〆〇〻ヵヶ';

export const RUBY_KANA = '぀-ゟ゠-ヿ';

/** Counter kana and symbols that take a reading one character at a time (カ[か]月, β[ベータ]線). */
export const RUBY_SINGLE = 'カケ\\u0370-\\u03FF\\u2E80-\\u2EFF\\u337B-\\u337E㋿○◎△〃〒〼＆ℓ⌀';

/** The text a reading covers, including kana written before the bracket (候ふ[そうろう]). Must match BasePattern in RubyTextHelper.cs. */
export const RUBY_BASE = `(?:[${RUBY_KANJI}]+[${RUBY_KANA}]*|[${RUBY_SINGLE}])`;
