import { computed, ref, watch } from 'vue';
import { createPinia, setActivePinia } from 'pinia';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { CardType, type DueSummaryDto } from '../app/types';

const cookies = new Map<string, ReturnType<typeof ref>>();
let dueSummary: DueSummaryDto | null = null;

vi.stubGlobal('ref', ref);
vi.stubGlobal('computed', computed);
vi.stubGlobal('watch', watch);
vi.stubGlobal('trackActivation', () => {});
vi.stubGlobal('trackEvent', () => {});
vi.stubGlobal('useNuxtApp', () => ({ $api: vi.fn((path: string) => Promise.resolve(path === 'srs/due-summary' ? dueSummary : {})) }));
vi.stubGlobal('useCookie', (name: string) => {
  if (!cookies.has(name)) cookies.set(name, ref(undefined));
  return cookies.get(name);
});

const { useSrsStore } = await import('../app/stores/srsStore');
const { useSrsCardType } = await import('../app/composables/useSrsCardType');

function summary(hasKanji: boolean): DueSummaryDto {
  return { reviewsDue: 0, newCardsAvailable: 0, reviewsToday: 0, newCardsToday: 0, reviewBudgetLeft: 0, nextReviewAt: null, hasStudyDecks: true, hasKanji };
}

const tick = () => new Promise((resolve) => setTimeout(resolve, 0));

async function loadSummary(hasKanji: boolean) {
  dueSummary = summary(hasKanji);
  await useSrsStore().fetchDueSummary();
}

describe('useSrsCardType', () => {
  beforeEach(() => {
    cookies.clear();
    setActivePinia(createPinia());
  });

  it('shows words and no switch to a user without kanji', async () => {
    await loadSummary(false);
    const { cardType, hasKanji, cardTypeQuery } = useSrsCardType();
    cardType.value = CardType.Kanji;

    expect(cardType.value).toBe(CardType.Word);
    expect(hasKanji.value).toBe(false);
    expect(cardTypeQuery.value).toEqual({});
  });

  it('switches every reader at once and sends the kanji card type', async () => {
    await loadSummary(true);
    const first = useSrsCardType();
    const second = useSrsCardType();
    first.cardType.value = CardType.Kanji;
    await tick();

    expect(second.isKanji.value).toBe(true);
    expect(second.cardTypeQuery.value).toEqual({ cardType: 'Kanji' });
    expect(cookies.get('jiten-srs-card-type')!.value).toBe(CardType.Kanji);
  });

  it('names the card type in titles only when it can be switched', async () => {
    const title = () => useSrsCardType().typeTitle((type) => `${type} SRS Stats`, 'SRS Stats');

    await loadSummary(false);
    expect(title()).toBe('SRS Stats');

    await loadSummary(true);
    expect(title()).toBe('Word SRS Stats');
    useSrsCardType().cardType.value = CardType.Kanji;
    expect(title()).toBe('Kanji SRS Stats');
  });

  it('remembers whether the user has kanji for the next page load', async () => {
    const { hasKanji } = useSrsCardType();
    expect(hasKanji.value).toBe(false);

    await loadSummary(true);
    expect(hasKanji.value).toBe(true);
    expect(cookies.get('jiten-srs-has-kanji')!.value).toBe(true);
  });

  it('trusts the remembered answer until the summary loads', () => {
    cookies.set('jiten-srs-has-kanji', ref(true));
    cookies.set('jiten-srs-card-type', ref(CardType.Kanji));
    const { hasKanji, cardType } = useSrsCardType();

    expect(hasKanji.value).toBe(true);
    expect(cardType.value).toBe(CardType.Kanji);
  });

  it('falls back to words once the summary says the kanji are gone', async () => {
    cookies.set('jiten-srs-has-kanji', ref(true));
    cookies.set('jiten-srs-card-type', ref(CardType.Kanji));
    const { cardType } = useSrsCardType();
    await loadSummary(false);

    expect(cardType.value).toBe(CardType.Word);
    expect(cookies.get('jiten-srs-has-kanji')!.value).toBe(false);
  });
});
