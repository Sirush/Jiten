import { useJitenStore } from '~/stores/jitenStore';
import { localiseSummaryTitleWithLanguage, localiseTitleWithLanguage } from '~/utils/localiseTitle';

export function useLocaliseTitle() {
  const store = useJitenStore();

  return (deck: { originalTitle: string; romajiTitle?: string | null; englishTitle?: string | null }): string => {
    return localiseTitleWithLanguage(deck, store.titleLanguage);
  };
}

export function useLocaliseSummaryTitle() {
  const store = useJitenStore();

  return (deck: { title: string; romajiTitle?: string | null; englishTitle?: string | null }): string => {
    return localiseSummaryTitleWithLanguage(deck, store.titleLanguage);
  };
}
