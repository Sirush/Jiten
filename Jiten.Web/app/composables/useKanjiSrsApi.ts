import type {
  AddStudyDeckRequest,
  ArchivedKanjiCardDto,
  BatchAddDeckKanjiResult,
  BulkSetKanjiStateResult,
  CardArchiveReason,
  CardStateDto,
  ComponentGateListDto,
  DeckKanjiPageDto,
  DeckKanjiQuery,
  ForgetArchivedKanjiRequest,
  KanjiBulkStateAction,
  KanjiCardListItemDto,
  KanjiCardListQuery,
  KanjiDeckPreviewCount,
  KanjiGateListDto,
  KanjiListDeckMembershipDto,
  KanjiMassActionRequest,
  KanjiMassActionResult,
  KanjiStateAction,
  PaginatedResponse,
  RestoreArchivedKanjiRequest,
  RestoreArchivedKanjiResult,
  ReviewHistoryDto,
  SetKanjiStateResult,
} from '~/types';
import { useSrsStore } from '~/stores/srsStore';
import type { BulkCardAction } from '~/utils/srsBulkActions';

/** Calls that change cards or decks mark an open study session stale. */
export function useKanjiSrsApi() {
  const { $api } = useNuxtApp();
  const srsStore = useSrsStore();

  const path = (character: string) => encodeURIComponent(character);

  async function mutate<T>(request: Promise<T>): Promise<T> {
    const result = await request;
    srsStore.invalidateSession();
    return result;
  }

  const setKanjiStateBulk = (characters: string[], state: KanjiBulkStateAction) =>
    mutate($api<BulkSetKanjiStateResult>('srs/kanji/set-state-bulk', { method: 'POST', body: { characters, state } }));

  return {
    getKanjiGate: () => $api<KanjiGateListDto>('srs/kanji-gate'),
    getComponentGate: () => $api<ComponentGateListDto>('srs/component-gate'),

    getKanjiReviewHistory: (character: string) => $api<ReviewHistoryDto>(`srs/kanji/review-history/${path(character)}`),

    getKanjiCardState: (character: string) => $api<{ card: CardStateDto | null }>(`srs/kanji/state/${path(character)}`),

    /** A state change outside a study session; the session's own quick actions go through srsStore.quickAction. */
    setKanjiState: (character: string, state: KanjiStateAction, restoreDue?: string | null) =>
      mutate($api<SetKanjiStateResult>('srs/kanji/set-state', { method: 'POST', body: { character, state, restoreDue: restoreDue ?? undefined } })),

    setKanjiStateBulk,

    /** The bulk bar's submit for kanji; Forget is hidden for kanji, so it does nothing here. */
    submitBulkAction: async (action: BulkCardAction, characters: string[]) => {
      if (action !== 'forget-add') await setKanjiStateBulk(characters, action);
    },

    getKanjiCards: (query: KanjiCardListQuery = {}) => $api<PaginatedResponse<KanjiCardListItemDto[]>>('srs/kanji/cards', { query }),

    previewKanjiMassAction: (request: KanjiMassActionRequest) =>
      $api<PaginatedResponse<KanjiCardListItemDto[]>>('srs/kanji/mass-action/preview', { method: 'POST', body: request }),

    executeKanjiMassAction: (request: KanjiMassActionRequest) =>
      mutate($api<KanjiMassActionResult>('srs/kanji/mass-action/execute', { method: 'POST', body: request })),

    getArchivedKanji: (options: { reason?: CardArchiveReason; offset?: number; limit?: number } = {}) =>
      $api<PaginatedResponse<ArchivedKanjiCardDto[]>>('srs/kanji/archive', { query: options }),

    restoreArchivedKanji: (request: RestoreArchivedKanjiRequest) =>
      mutate($api<RestoreArchivedKanjiResult>('srs/kanji/archive/restore', { method: 'POST', body: request })),

    /** Permanent; with no characters it drops every archived kanji (of the reason, if given). */
    forgetArchivedKanji: (request: ForgetArchivedKanjiRequest) => mutate($api<{ removed: number }>('srs/kanji/archive', { method: 'DELETE', body: request })),

    getDeckKanji: (deckId: number, query: DeckKanjiQuery = {}) => $api<DeckKanjiPageDto>(`srs/study-decks/${deckId}/kanji`, { query }),

    addDeckKanjiBatch: (deckId: number, input: { characters?: string[]; text?: string }) =>
      mutate(
        $api<BatchAddDeckKanjiResult>(`srs/study-decks/${deckId}/kanji/batch`, {
          method: 'POST',
          body: { characters: input.characters ?? [], text: input.text },
        })
      ),

    removeDeckKanjiBatch: (deckId: number, characters: string[]) =>
      mutate($api<{ removed: number }>(`srs/study-decks/${deckId}/kanji/batch-delete`, { method: 'POST', body: { characters } })),

    getKanjiListDecks: (character: string) => $api<KanjiListDeckMembershipDto[]>(`srs/kanji/${path(character)}/decks`),

    /** The count a kanji deck would hold, before creating it. Create it with srsStore.addStudyDeck. */
    previewKanjiDeckCount: (request: AddStudyDeckRequest) => $api<KanjiDeckPreviewCount>('srs/study-decks/preview-count', { method: 'POST', body: request }),
  };
}
