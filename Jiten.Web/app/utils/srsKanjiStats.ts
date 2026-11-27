import { CardType, type FsrsState, type KanjiLeechTopCardDto, type LeechTopCardDto } from '~/types';
import { cardRefKey, cardRefLink, cardRefOfRow } from '~/utils/studyCard';

export interface LeechChip {
  key: string;
  to: string;
  text: string;
  lapses: number;
  state: FsrsState | number;
}

export function leechChips(top: ReadonlyArray<LeechTopCardDto | KanjiLeechTopCardDto> | null | undefined): LeechChip[] {
  return (top ?? []).map((leech) => {
    const ref = cardRefOfRow(leech);
    return {
      key: cardRefKey(ref),
      to: cardRefLink(ref),
      text: ref.type === CardType.Kanji ? ref.character : (leech as LeechTopCardDto).wordText,
      lapses: leech.lapses,
      state: leech.state,
    };
  });
}
