import { describe, expect, it } from 'vitest';
import { KanjiDeckOrder, KanjiDeckSource, StudyDeckType, type StudyDeckDto } from '../app/types';
import {
  buildKanjiDeckRequest,
  buildKanjiDeckUpdate,
  customKanji,
  defaultKanjiDeckName,
  emptyKanjiDeckValues,
  isKanjiTextTooLong,
  kanjiDeckValuesFromDeck,
  kanjiOrderForSource,
  kanjiOrderOnSourceChange,
  kanjiOrderOptions,
  kanjiRangeToOptions,
  MAX_KANJI_DECK_TEXT,
  normaliseKanjiRange,
  type KanjiDeckFormValues,
  kanjiSourceForKind,
  kanjiSourceKind,
} from '../app/utils/srsKanjiDeckForm';
import {
  clampKanjiPageSize,
  deckFeedsMode,
  kanjiDeckStatusLabel,
  kanjiDeckTypeLabel,
  withoutDeckKanji,
  kanjiDeckJlptQuery,
  kanjiDeckRowMeta,
  kanjiDeckSortOptions,
  kanjiDeckStatusQuery,
} from '../app/utils/kanjiDeck';
import { FsrsState } from '../app/types';

function values(overrides: Partial<KanjiDeckFormValues> = {}): KanjiDeckFormValues {
  return {
    source: KanjiDeckSource.Jlpt,
    rangeFrom: 5,
    rangeTo: 5,
    includeRare: false,
    includeComponents: false,
    mediaDeckIds: [],
    minOccurrences: 1,
    customText: '',
    order: KanjiDeckOrder.ComponentOrder,
    name: ' N5 ',
    description: '',
    ...overrides,
  };
}

function deck(overrides: Partial<StudyDeckDto> = {}): StudyDeckDto {
  return {
    userStudyDeckId: 7,
    deckType: StudyDeckType.KanjiDynamic,
    name: 'My kanji',
    downloadType: 0,
    order: 0,
    minFrequency: 0,
    maxFrequency: 0,
    excludeKana: false,
    kanjiSource: KanjiDeckSource.Jlpt,
    kanjiOrder: KanjiDeckOrder.Curriculum,
    kanjiRangeFrom: 5,
    kanjiRangeTo: 3,
    ...overrides,
  } as StudyDeckDto;
}

describe('kanji deck range', () => {
  it('keeps a valid range and pulls To up to From when it falls before it', () => {
    expect(normaliseKanjiRange(KanjiDeckSource.Jlpt, 5, 3)).toEqual({ from: 5, to: 3 });
    expect(normaliseKanjiRange(KanjiDeckSource.Jlpt, 3, 5)).toEqual({ from: 3, to: 3 });
  });

  it('falls back to the first option when the bounds do not belong to the source', () => {
    expect(normaliseKanjiRange(KanjiDeckSource.Jlpt, 40, 50)).toEqual({ from: 5, to: 5 });
    expect(normaliseKanjiRange(KanjiDeckSource.WaniKani, null, null)).toEqual({ from: 1, to: 1 });
  });

  it('has no range for unranged sources', () => {
    expect(normaliseKanjiRange(KanjiDeckSource.Media, 1, 2)).toEqual({ from: null, to: null });
  });

  it('starts the To options at the chosen From', () => {
    expect(kanjiRangeToOptions(KanjiDeckSource.Jlpt, 3).map((o) => o.value)).toEqual([3, 2, 1]);
    expect(kanjiRangeToOptions(KanjiDeckSource.Grade, 1)).toHaveLength(6);
  });
});

describe('kanji deck order', () => {
  it('keeps an order the new source accepts and resets the others', () => {
    expect(kanjiOrderForSource(KanjiDeckSource.Jlpt, KanjiDeckOrder.Curriculum)).toBe(KanjiDeckOrder.Curriculum);
    expect(kanjiOrderForSource(KanjiDeckSource.Jouyou, KanjiDeckOrder.Curriculum)).toBe(KanjiDeckOrder.ComponentOrder);
    expect(kanjiOrderForSource(KanjiDeckSource.List, KanjiDeckOrder.Occurrences)).toBe(KanjiDeckOrder.ListOrder);
    expect(kanjiOrderForSource(KanjiDeckSource.Media, KanjiDeckOrder.ListOrder)).toBe(KanjiDeckOrder.ComponentOrder);
  });

  it('offers the source-specific orders only where they apply', () => {
    const values = (source: KanjiDeckSource) => kanjiOrderOptions(source).map((o) => o.value);
    expect(values(KanjiDeckSource.List)).toContain(KanjiDeckOrder.ListOrder);
    expect(values(KanjiDeckSource.Jlpt)).not.toContain(KanjiDeckOrder.ListOrder);
    expect(values(KanjiDeckSource.Media)).toContain(KanjiDeckOrder.Occurrences);
    expect(values(KanjiDeckSource.Grade)).not.toContain(KanjiDeckOrder.Curriculum);
  });
});

describe('order on source change', () => {
  it('follows the default of the new source until an order is chosen', () => {
    expect(kanjiOrderOnSourceChange(KanjiDeckSource.List, KanjiDeckOrder.ComponentOrder, false)).toBe(KanjiDeckOrder.ListOrder);
    expect(kanjiOrderOnSourceChange(KanjiDeckSource.Jlpt, KanjiDeckOrder.ListOrder, false)).toBe(KanjiDeckOrder.ComponentOrder);
  });

  it('keeps a chosen order the new source accepts', () => {
    expect(kanjiOrderOnSourceChange(KanjiDeckSource.List, KanjiDeckOrder.FrequencyRank, true)).toBe(KanjiDeckOrder.FrequencyRank);
    expect(kanjiOrderOnSourceChange(KanjiDeckSource.Jlpt, KanjiDeckOrder.ListOrder, true)).toBe(KanjiDeckOrder.ComponentOrder);
  });
});

describe('default deck name', () => {
  it('names a ranged deck after its range', () => {
    expect(defaultKanjiDeckName(values({ rangeFrom: 5, rangeTo: 3 }))).toBe('JLPT N5 to N3');
    expect(defaultKanjiDeckName(values({ source: KanjiDeckSource.Grade, rangeFrom: 1, rangeTo: 3 }))).toBe('Grade 1 to Grade 3');
    expect(defaultKanjiDeckName(values({ source: KanjiDeckSource.WaniKani, rangeFrom: 2, rangeTo: 2 }))).toBe('WaniKani Level 2');
  });

  it('names the other sources', () => {
    expect(defaultKanjiDeckName(values({ source: KanjiDeckSource.Jouyou }))).toBe('Jouyou kanji');
    expect(defaultKanjiDeckName(values({ source: KanjiDeckSource.All }))).toBe('All kanji');
    expect(defaultKanjiDeckName(values({ source: KanjiDeckSource.List }))).toBe('Custom kanji list');
  });

  it('names a single media title and falls back for several', () => {
    expect(defaultKanjiDeckName(values({ source: KanjiDeckSource.Media, mediaDeckIds: [1] }), 'Steins;Gate')).toBe('Steins;Gate kanji');
    expect(defaultKanjiDeckName(values({ source: KanjiDeckSource.Media, mediaDeckIds: [1] }))).toBe('Media kanji');
  });

  it('shortens a very long title', () => {
    const name = defaultKanjiDeckName(values({ source: KanjiDeckSource.Media, mediaDeckIds: [1] }), 'x'.repeat(200));
    expect(name.length).toBeLessThan(80);
  });
});

describe('create request', () => {
  it('sends the trimmed name and the kanji settings', () => {
    const request = buildKanjiDeckRequest(values());
    expect(request).toMatchObject({
      deckType: StudyDeckType.KanjiDynamic,
      name: 'N5',
      kanjiSource: KanjiDeckSource.Jlpt,
      kanjiOrder: KanjiDeckOrder.ComponentOrder,
      kanjiRangeFrom: 5,
    });
    expect(request.description).toBeUndefined();
  });

  it('sends To only when it comes after From', () => {
    expect(buildKanjiDeckRequest(values({ rangeFrom: 5, rangeTo: 5 })).kanjiRangeTo).toBeUndefined();
    expect(buildKanjiDeckRequest(values({ rangeFrom: 5, rangeTo: 3 })).kanjiRangeTo).toBe(3);
  });

  it('sends only the fields of the chosen source', () => {
    const media = buildKanjiDeckRequest(
      values({ source: KanjiDeckSource.Media, mediaDeckIds: [4], minOccurrences: 3, includeRare: true, customText: '日' })
    );
    expect(media).toMatchObject({ kanjiSourceDeckIds: [4], minOccurrences: 3 });
    expect(media.kanjiRangeFrom).toBeUndefined();
    expect(media.kanjiIncludeRare).toBeUndefined();
    expect(media.kanjiText).toBeUndefined();

    const all = buildKanjiDeckRequest(values({ source: KanjiDeckSource.All, includeRare: true, mediaDeckIds: [4] }));
    expect(all.kanjiIncludeRare).toBe(true);
    expect(all.kanjiIncludeComponents).toBe(false);
    expect(buildKanjiDeckRequest(values({ source: KanjiDeckSource.List, includeComponents: true })).kanjiIncludeComponents).toBe(true);
    expect(buildKanjiDeckUpdate(values({ source: KanjiDeckSource.Jouyou, includeComponents: true })).kanjiIncludeComponents).toBe(true);
    expect(all.kanjiSourceDeckIds).toBeUndefined();
  });

  it('sends the pasted text as the initial list of a custom list', () => {
    const list = buildKanjiDeckRequest(values({ source: KanjiDeckSource.List, customText: '日本語 text' }));
    expect(list.kanjiText).toBe('日本語 text');
    expect(buildKanjiDeckRequest(values({ source: KanjiDeckSource.List, customText: '  ' })).kanjiText).toBeUndefined();
  });
});

describe('word deck fields', () => {
  const wordFields = ['downloadType', 'order', 'minFrequency', 'maxFrequency', 'excludeKana'];

  it('are never sent for a kanji deck', () => {
    const create = buildKanjiDeckRequest(values());
    const update = buildKanjiDeckUpdate(values());
    for (const field of wordFields) {
      expect(field in create).toBe(false);
      expect(field in update).toBe(false);
    }
  });
});

describe('update request', () => {
  it('sends the kanji settings and never an initial list', () => {
    const request = buildKanjiDeckUpdate(values({ source: KanjiDeckSource.List, customText: '日' }));
    expect(request).toMatchObject({ name: 'N5', kanjiSource: KanjiDeckSource.List });
    expect('kanjiText' in request).toBe(false);
    expect('deckType' in request).toBe(false);
  });

  it('sends To even for a single group, so a stored upper bound is cleared', () => {
    expect(buildKanjiDeckUpdate(values({ rangeFrom: 5, rangeTo: 5 })).kanjiRangeTo).toBe(5);
    expect(buildKanjiDeckUpdate(values({ rangeFrom: 5, rangeTo: 3 })).kanjiRangeTo).toBe(3);
    expect(buildKanjiDeckUpdate(values({ source: KanjiDeckSource.Jouyou })).kanjiRangeTo).toBeUndefined();
  });

  it('matches the create request apart from the deck type and initial list', () => {
    const form = values({ rangeFrom: 5, rangeTo: 3, description: ' d ' });
    const { deckType, kanjiText, ...create } = buildKanjiDeckRequest(form);
    expect(deckType).toBe(StudyDeckType.KanjiDynamic);
    expect(kanjiText).toBeUndefined();
    expect(buildKanjiDeckUpdate(form)).toEqual(create);
  });
});

describe('empty form values', () => {
  it('start at the first group of the source with its default order', () => {
    expect(emptyKanjiDeckValues(KanjiDeckSource.Jlpt)).toMatchObject({ rangeFrom: 5, rangeTo: 5, order: KanjiDeckOrder.ComponentOrder, name: '' });
    expect(emptyKanjiDeckValues(KanjiDeckSource.List)).toMatchObject({ rangeFrom: null, rangeTo: null, order: KanjiDeckOrder.ListOrder });
  });
});

describe('form values from a deck', () => {
  it('reads the stored settings', () => {
    const form = kanjiDeckValuesFromDeck(deck({ description: 'd' }));
    expect(form).toMatchObject({
      source: KanjiDeckSource.Jlpt,
      rangeFrom: 5,
      rangeTo: 3,
      order: KanjiDeckOrder.Curriculum,
      name: 'My kanji',
      description: 'd',
    });
  });

  it('reads the media deck and the threshold, keeping one deck of an older multi-deck setting', () => {
    const form = kanjiDeckValuesFromDeck(
      deck({ kanjiSource: KanjiDeckSource.Media, kanjiSourceDeckIds: [3, 8], minOccurrences: 4, kanjiOrder: KanjiDeckOrder.Occurrences })
    );
    expect(form.mediaDeckIds).toEqual([3]);
    expect(form.minOccurrences).toBe(4);
  });
});

describe('custom list text', () => {
  it('extracts each kanji once, in order', () => {
    expect(customKanji('日本語 and 日 text 本')).toEqual(['日', '本', '語']);
  });

  it('refuses a text over the server limit', () => {
    const long = '日'.repeat(MAX_KANJI_DECK_TEXT + 1);
    expect(isKanjiTextTooLong(long)).toBe(true);
    expect(customKanji(long)).toEqual([]);
    expect(isKanjiTextTooLong('日'.repeat(MAX_KANJI_DECK_TEXT))).toBe(false);
  });
});

describe('deck row labels', () => {
  it('describes each source', () => {
    expect(kanjiDeckTypeLabel(deck())).toBe('JLPT: N5 to N3');
    expect(kanjiDeckTypeLabel(deck({ kanjiSource: KanjiDeckSource.Grade, kanjiRangeFrom: 2, kanjiRangeTo: 2 }))).toBe('School grade: Grade 2');
    expect(kanjiDeckTypeLabel(deck({ kanjiSource: KanjiDeckSource.Media, kanjiSourceDeckIds: [1] }))).toBe('Media');
    expect(kanjiDeckTypeLabel(deck({ kanjiSource: KanjiDeckSource.All, kanjiIncludeRare: true }))).toBe('All kanji, with rare');
    expect(kanjiDeckTypeLabel(deck({ kanjiSource: KanjiDeckSource.Jouyou }))).toBe('Jouyou kanji');
    expect(kanjiDeckTypeLabel(deck({ kanjiSource: KanjiDeckSource.List }))).toBe('Custom list');
  });
});

describe('session mode and decks', () => {
  const wordDeck = { deckType: StudyDeckType.MediaDeck };
  const kanjiDeck = { deckType: StudyDeckType.KanjiDynamic };

  it('feeds word decks to the word lane and kanji decks to the kanji lane', () => {
    expect(deckFeedsMode(wordDeck, 'Words')).toBe(true);
    expect(deckFeedsMode(wordDeck, 'Kanji')).toBe(false);
    expect(deckFeedsMode(kanjiDeck, 'Words')).toBe(false);
    expect(deckFeedsMode(kanjiDeck, 'Kanji')).toBe(true);
    for (const d of [wordDeck, kanjiDeck]) expect(deckFeedsMode(d, 'Interleaved')).toBe(true);
  });
});

describe('deck kanji list', () => {
  it('labels a kanji without a card as new', () => {
    expect(kanjiDeckStatusLabel('new')).toBe('New');
    expect(kanjiDeckStatusLabel('mature')).toBe('Mature');
  });

  it('drops removed kanji and lowers the total', () => {
    const page = {
      total: 5,
      deckTotal: 9,
      offset: 0,
      kanji: [
        { character: '日', meaning: 'day', grade: 1, jlptLevel: 5, position: 1, frequencyRank: 3, occurrences: null, status: 'new' as const, state: null },
        { character: '月', meaning: 'month', grade: 1, jlptLevel: 5, position: 2, frequencyRank: 40, occurrences: null, status: 'young' as const, state: FsrsState.Review },
      ],
    };
    const next = withoutDeckKanji(page, new Set(['日', '火']));
    expect(next.kanji.map((k) => k.character)).toEqual(['月']);
    expect(next.total).toBe(4);
    expect(next.deckTotal).toBe(8);
  });

  it('sends the known statuses, and nothing for an unfiltered list', () => {
    expect(kanjiDeckStatusQuery([])).toBeUndefined();
    expect(kanjiDeckStatusQuery(['mature', 'new', 'bogus'])).toBe('new,mature');
    expect(kanjiDeckJlptQuery(['1', '5', '9'])).toBe('5,1');
  });

  it('offers the occurrences sort to media decks only', () => {
    expect(kanjiDeckSortOptions(KanjiDeckSource.Media).map((o) => o.value)).toContain('occurrences');
    expect(kanjiDeckSortOptions(KanjiDeckSource.Jlpt).map((o) => o.value)).not.toContain('occurrences');
  });

  it('labels a row with its occurrences and rank, whichever it has', () => {
    expect(kanjiDeckRowMeta({ occurrences: 2340, frequencyRank: 109 })).toBe('x2,340 | Rank #109');
    expect(kanjiDeckRowMeta({ occurrences: null, frequencyRank: 1200 })).toBe('Rank #1,200');
    expect(kanjiDeckRowMeta({ occurrences: null, frequencyRank: null })).toBeNull();
  });

  it('splits sources into a set, media, or a custom list, and a set reopens on the last one chosen', () => {
    expect(kanjiSourceKind(KanjiDeckSource.Kanken)).toBe('set');
    expect(kanjiSourceKind(KanjiDeckSource.All)).toBe('set');
    expect(kanjiSourceKind(KanjiDeckSource.Media)).toBe('media');
    expect(kanjiSourceKind(KanjiDeckSource.List)).toBe('list');
    expect(kanjiSourceForKind('media', KanjiDeckSource.Kanken)).toBe(KanjiDeckSource.Media);
    expect(kanjiSourceForKind('set', KanjiDeckSource.Kanken)).toBe(KanjiDeckSource.Kanken);
  });

  it('clamps the page size to the endpoint bounds', () => {
    expect(clampKanjiPageSize(undefined)).toBe(200);
    expect(clampKanjiPageSize('5000')).toBe(1000);
    expect(clampKanjiPageSize('0')).toBe(200);
    expect(clampKanjiPageSize('abc')).toBe(200);
    expect(clampKanjiPageSize('50')).toBe(50);
  });
});
