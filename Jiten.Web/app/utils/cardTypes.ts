import { CardType, type DueSummaryDto, type StudySessionMode, type StudySettingsDto } from '~/types';

export type CardRef = { type: CardType.Word; wordId: number; readingIndex: number } | { type: CardType.Kanji; character: string };

export const wordRef = (wordId: number, readingIndex: number): CardRef => ({ type: CardType.Word, wordId, readingIndex });
export const kanjiRef = (character: string): CardRef => ({ type: CardType.Kanji, character });

/** The ref alone, without the fields of the entry it came from; entries saved before refs carried a type are words. */
export const cardRefOnly = (ref: CardRef): CardRef => (ref.type === CardType.Kanji ? kanjiRef(ref.character) : wordRef(ref.wordId, ref.readingIndex));

interface CardTypeInfo {
  /** The session mode that studies this type alone. */
  sessionMode: Exclude<StudySessionMode, 'Interleaved'>;
  /** Spread into a request's query; empty for words so word requests stay as they were. */
  query: { cardType?: 'Kanji' };
  /** This type's part of an interleaved due summary. */
  summaryPart: keyof Pick<DueSummaryDto, 'words' | 'kanji'>;
  limits: {
    newCards: keyof Pick<StudySettingsDto, 'newCardsPerDay' | 'kanjiNewCardsPerDay'>;
    reviews: keyof Pick<StudySettingsDto, 'maxReviewsPerDay' | 'kanjiMaxReviewsPerDay'>;
  };
  endpoints: { review: string; undoReview: string; setState: string };
  copy: {
    titleWord: string;
    cards: string;
    reviews: string;
    knownUnit: string;
    noCards: string;
    fsrsTitle: string;
    remapHardMessage: string;
    forgetConfirm: string;
    historyRestored: string;
    meaningPlaceholder: string;
    readingPlaceholder: string;
    readingHint: string;
  };
}

export const CARD_TYPES: Readonly<Record<CardType, CardTypeInfo>> = {
  [CardType.Word]: {
    sessionMode: 'Words',
    query: {},
    summaryPart: 'words',
    limits: { newCards: 'newCardsPerDay', reviews: 'maxReviewsPerDay' },
    endpoints: { review: 'srs/review', undoReview: 'srs/undo-review', setState: 'srs/set-vocabulary-state' },
    copy: {
      titleWord: 'Word',
      cards: 'cards',
      reviews: 'reviews',
      knownUnit: 'words',
      noCards: 'No cards yet.',
      fsrsTitle: 'FSRS for Words',
      remapHardMessage:
        'This rewrites every historical Hard rating to Again and reschedules your cards. Use this only if you have been pressing Hard for cards you actually failed. This cannot be undone.',
      forgetConfirm:
        'Forget this card? The card will leave your collection, but your review history will be kept and can be restored at any time from Recently Removed in your vocabulary settings, or deleted completely there.',
      historyRestored: 'Brought back the review history of a card this word had replaced.',
      meaningPlaceholder: 'Type the meaning',
      readingPlaceholder: 'Type the reading',
      readingHint: 'Romaji, kana or kanji',
    },
  },
  [CardType.Kanji]: {
    sessionMode: 'Kanji',
    query: { cardType: 'Kanji' },
    summaryPart: 'kanji',
    limits: { newCards: 'kanjiNewCardsPerDay', reviews: 'kanjiMaxReviewsPerDay' },
    endpoints: { review: 'srs/kanji/review', undoReview: 'srs/kanji/undo-review', setState: 'srs/kanji/set-state' },
    copy: {
      titleWord: 'Kanji',
      cards: 'kanji cards',
      reviews: 'kanji reviews',
      knownUnit: 'kanji',
      noCards: 'No kanji cards yet. A kanji becomes a card after its first review.',
      fsrsTitle: 'FSRS for Kanji',
      remapHardMessage:
        'This rewrites every historical Hard rating, for words and kanji, to Again and reschedules your cards. Use this only if you have been pressing Hard for cards you actually failed. This cannot be undone.',
      forgetConfirm:
        'Forget this kanji? The card will leave your collection, but its review history will be kept. It can be restored at any time from Recently Removed in your vocabulary settings, or deleted completely there.',
      historyRestored: "Brought back this kanji's earlier review history.",
      meaningPlaceholder: 'Type a meaning',
      readingPlaceholder: 'Type a reading',
      readingHint: 'On or kun reading, in romaji or kana',
    },
  },
};
