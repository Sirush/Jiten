import { CardType } from '~/types';
import { useSrsCardTypeStore } from '~/stores/srsCardTypeStore';
import { CARD_TYPES } from '~/utils/cardTypes';
import { resolveSrsCardType } from '~/utils/srsSessionMode';

/** One value for every SRS screen and tab, kept per browser; users without kanji always get words. */
export function useSrsCardType() {
  const prefs = useSrsCardTypeStore();

  const hasKanji = computed<boolean>(() => prefs.hasKanjiHint);

  const cardType = computed<CardType>({
    get: () => resolveSrsCardType(prefs.preference, hasKanji.value),
    set: (value) => {
      prefs.preference = value;
    },
  });

  const isKanji = computed(() => cardType.value === CardType.Kanji);
  const cardTypeInfo = computed(() => CARD_TYPES[cardType.value]);
  const cardTypeQuery = computed(() => cardTypeInfo.value.query);

  return { cardType, isKanji, hasKanji, cardTypeInfo, cardTypeQuery };
}
