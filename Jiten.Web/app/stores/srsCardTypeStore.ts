import { defineStore } from 'pinia';
import { CardType } from '~/types';
import { createCookieState } from '~/stores/jitenStore';

/** Read through useSrsCardType(), never directly. */
export const useSrsCardTypeStore = defineStore('srsCardType', () => {
  const preference = createCookieState<CardType>('srs-card-type', CardType.Word);
  /** Written with every due summary, so the server render already knows whether to show the switch. */
  const hasKanjiHint = createCookieState<boolean>('srs-has-kanji', false);

  return { preference, hasKanjiHint };
});
