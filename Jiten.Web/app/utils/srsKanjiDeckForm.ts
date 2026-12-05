import {
  KanjiDeckSource,
  StudyDeckType,
  type AddStudyDeckRequest,
  type KanjiDeckOrder,
  type StudyDeckDto,
  type UpdateStudyDeckRequest,
} from '~/types';
import {
  defaultKanjiDeckOrder,
  isRangedKanjiSource,
  kanjiDeckOrders,
  kanjiDeckRangeOptions,
  kanjiDeckRangeText,
  kanjiDeckSourceLabel,
  KANJI_DECK_ORDER_LABELS,
} from '~/utils/kanjiDeck';
import { parseKanjiList } from '~/utils/kanjiWriting/session';

export const MAX_KANJI_DECK_TEXT = 200_000;

export interface KanjiDeckFormValues {
  source: KanjiDeckSource;
  rangeFrom: number | null;
  rangeTo: number | null;
  includeRare: boolean;
  includeComponents: boolean;
  mediaDeckIds: number[];
  minOccurrences: number;
  customText: string;
  order: KanjiDeckOrder;
  name: string;
  description: string;
}

/** The range selects' bounds after a source or From change: both stay inside the source's options and To never comes before From. */
export function normaliseKanjiRange(source: KanjiDeckSource, from: number | null, to: number | null): { from: number | null; to: number | null } {
  const options = kanjiDeckRangeOptions(source);
  if (options.length === 0) return { from: null, to: null };
  const start = Math.max(
    0,
    options.findIndex((o) => o.value === from)
  );
  const end = options.findIndex((o) => o.value === to);
  return { from: options[start]!.value, to: options[end >= start ? end : start]!.value };
}

export type KanjiSourceKind = 'set' | 'media' | 'list';

export function kanjiSourceKind(source: KanjiDeckSource): KanjiSourceKind {
  if (source === KanjiDeckSource.Media) return 'media';
  return source === KanjiDeckSource.List ? 'list' : 'set';
}

/** The source a kind opens on: media and list are sources themselves, a set returns to the last one chosen. */
export function kanjiSourceForKind(kind: KanjiSourceKind, lastSet: KanjiDeckSource): KanjiDeckSource {
  if (kind === 'media') return KanjiDeckSource.Media;
  return kind === 'list' ? KanjiDeckSource.List : lastSet;
}

export function kanjiRangeToOptions(source: KanjiDeckSource, from: number | null): { label: string; value: number }[] {
  const options = kanjiDeckRangeOptions(source);
  return options.slice(
    Math.max(
      0,
      options.findIndex((o) => o.value === from)
    )
  );
}

export function kanjiOrderOptions(source: KanjiDeckSource): { label: string; value: KanjiDeckOrder }[] {
  return kanjiDeckOrders(source).map((value) => ({ label: KANJI_DECK_ORDER_LABELS[value], value }));
}

/** Keeps the order when the new source accepts it, else the server's default for that source. */
export function kanjiOrderForSource(source: KanjiDeckSource, order: KanjiDeckOrder): KanjiDeckOrder {
  return kanjiDeckOrders(source).includes(order) ? order : defaultKanjiDeckOrder(source);
}

export function kanjiOrderOnSourceChange(source: KanjiDeckSource, order: KanjiDeckOrder, orderChosen: boolean): KanjiDeckOrder {
  return orderChosen ? kanjiOrderForSource(source, order) : defaultKanjiDeckOrder(source);
}

export function customKanji(text: string): string[] {
  return text.length > MAX_KANJI_DECK_TEXT ? [] : parseKanjiList(text);
}

export function isKanjiTextTooLong(text: string): boolean {
  return text.length > MAX_KANJI_DECK_TEXT;
}

const MAX_NAME_TITLE = 60;

export function defaultKanjiDeckName(values: Pick<KanjiDeckFormValues, 'source' | 'rangeFrom' | 'rangeTo' | 'mediaDeckIds'>, mediaTitle?: string): string {
  const { source } = values;
  if (isRangedKanjiSource(source)) return kanjiDeckRangeText(source, values.rangeFrom, values.rangeTo) ?? `${kanjiDeckSourceLabel(source)} kanji`;
  if (source === KanjiDeckSource.Media) {
    const title = mediaTitle?.trim();
    if (title) return `${title.length > MAX_NAME_TITLE ? `${title.slice(0, MAX_NAME_TITLE).trimEnd()}…` : title} kanji`;
    return 'Media kanji';
  }
  if (source === KanjiDeckSource.List) return 'Custom kanji list';
  if (source === KanjiDeckSource.Jouyou) return 'Jouyou kanji';
  return 'All kanji';
}

function kanjiSourceFields(values: KanjiDeckFormValues) {
  const { source } = values;
  const ranged = isRangedKanjiSource(source);
  const to = values.rangeTo !== null && values.rangeTo !== values.rangeFrom ? values.rangeTo : undefined;
  return {
    kanjiRangeFrom: ranged ? (values.rangeFrom ?? undefined) : undefined,
    kanjiRangeTo: ranged ? to : undefined,
    kanjiIncludeRare: source === KanjiDeckSource.All ? values.includeRare : undefined,
    kanjiIncludeComponents: values.includeComponents,
    kanjiSourceDeckIds: source === KanjiDeckSource.Media ? values.mediaDeckIds : undefined,
    minOccurrences: source === KanjiDeckSource.Media ? values.minOccurrences : undefined,
  };
}

export function buildKanjiDeckRequest(values: KanjiDeckFormValues): AddStudyDeckRequest {
  return {
    deckType: StudyDeckType.KanjiDynamic,
    name: values.name.trim(),
    description: values.description.trim() || undefined,
    kanjiSource: values.source,
    kanjiOrder: values.order,
    ...kanjiSourceFields(values),
    kanjiText: values.source === KanjiDeckSource.List && values.customText.trim() ? values.customText : undefined,
  };
}

/** The server keeps a stored bound that an update omits, so a single group goes out as To equal to From. */
export function buildKanjiDeckUpdate(values: KanjiDeckFormValues): UpdateStudyDeckRequest {
  const { deckType, kanjiText, ...update } = buildKanjiDeckRequest(values);
  if (!isRangedKanjiSource(values.source)) return update;
  return { ...update, kanjiRangeTo: values.rangeTo ?? values.rangeFrom ?? undefined };
}

export function emptyKanjiDeckValues(source: KanjiDeckSource): KanjiDeckFormValues {
  const range = normaliseKanjiRange(source, null, null);
  return {
    source,
    rangeFrom: range.from,
    rangeTo: range.to,
    includeRare: false,
    includeComponents: false,
    mediaDeckIds: [],
    minOccurrences: 1,
    customText: '',
    order: defaultKanjiDeckOrder(source),
    name: '',
    description: '',
  };
}

export function kanjiDeckValuesFromDeck(deck: StudyDeckDto): KanjiDeckFormValues {
  const source = deck.kanjiSource ?? KanjiDeckSource.Jlpt;
  const range = normaliseKanjiRange(source, deck.kanjiRangeFrom ?? null, deck.kanjiRangeTo ?? null);
  const defaults = emptyKanjiDeckValues(source);
  return {
    ...defaults,
    rangeFrom: range.from,
    rangeTo: range.to,
    includeRare: deck.kanjiIncludeRare ?? defaults.includeRare,
    includeComponents: deck.kanjiIncludeComponents ?? defaults.includeComponents,
    mediaDeckIds: (deck.kanjiSourceDeckIds ?? []).slice(0, 1),
    minOccurrences: deck.minOccurrences ?? defaults.minOccurrences,
    order: deck.kanjiOrder ?? defaults.order,
    name: deck.name,
    description: deck.description ?? '',
  };
}
