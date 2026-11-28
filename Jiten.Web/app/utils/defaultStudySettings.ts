import type { KanjiCardLayoutSettings, KanjiReviewStyles, StudySettingsDto } from '~/types';

/**
 * Default values for the card-display toggles that {@link buildLayoutFromLegacySettings} reads. Shared
 * between the store's initial settings and the `Default` layout preset so both agree on what a default
 * card looks like without either hand-writing a block list.
 */
// Values hardcode the server defaults from Jiten.Api/Dtos/StudySettingsDto.cs and must be kept in sync
// with them, so the Default preset and a fresh account render the same card.
export const DEFAULT_CARD_DISPLAY_SETTINGS = {
  showCardStatus: true,
  showFuriganaOnFront: false,
  furiganaOnFrontNewOnly: false,
  exampleSentencePosition: 'Back',
  blurExampleSentence: false,
  showConfusableReadings: true,
  showFrequencyRank: true,
  showPitchAccent: true,
  showKanjiBreakdown: true,
  showWordComposition: true,
  showWordUsedIn: true,
} as const satisfies Partial<StudySettingsDto>;

/** Matches KanjiCardLayoutDto's server defaults: every back section on. */
export const DEFAULT_KANJI_CARD_LAYOUT: Readonly<KanjiCardLayoutSettings> = {
  showReadings: true,
  showComponents: true,
  showKnownWords: true,
  showStrokeOrder: true,
  showBadges: true,
};

/** Matches KanjiReviewStylesDto's server defaults. */
export const DEFAULT_KANJI_REVIEW_STYLES: Readonly<KanjiReviewStyles> = {
  standard: true,
  meaning: false,
  reading: false,
  draw: false,
  drawMode: 'Strict',
  drawPrompt: 'Word',
};

export const DEFAULT_STUDY_SETTINGS: Omit<StudySettingsDto, 'keybinds'> = {
  ...DEFAULT_CARD_DISPLAY_SETTINGS,
  newCardsPerDay: 20,
  maxReviewsPerDay: 200,
  kanjiNewCardsPerDay: 5,
  kanjiMaxReviewsPerDay: 100,
  kanjiStudyEnabled: false,
  kanjiGate: 'Off',
  kanjiCardLayout: { ...DEFAULT_KANJI_CARD_LAYOUT },
  kanjiReviewStyles: { ...DEFAULT_KANJI_REVIEW_STYLES },
  batchSize: 100,
  pauseBetweenBatches: true,
  gradingButtons: 4,
  interleaving: 'Mixed',
  newCardGathering: 'TopDeck',
  reviewFrom: 'AllTracked',
  reviewSortOrder: 'RetrievabilityAscending',
  exampleSentenceSorting: 'Random',
  exampleSentenceSource: 'StudyDecks',
  cardImageLayout: 'beside',
  cardImagePosition: 'Back',
  blurCardImage: true,
  showNextInterval: true,
  showKeybinds: true,
  showElapsedTime: true,
  enableSwipeGesture: true,
  swipeVibration: true,
  countFailedReviews: true,
  autoPlayWord: true,
  autoPlaySentence: true,
  autoPlayWordOnFront: false,
  autoPlayWordOnFrontNewOnly: false,
  autoPlaySentenceOnFront: false,
  autoPlayCustomAudio: true,
  autoPlayCustomAudioPosition: 'Back',
  customAudioReplacesHeadword: true,
  customAudioReplacesSentence: true,
  audioDefaultsVersion: 1,
  showReviewActivity: true,
  showReviewForecast: true,
  timezone: 'Europe/London',
  dayBoundaryScheduling: false,
  loadBalancing: true,
  easyDays: null,
  derivationalRedundancyCategories: [],
  defaultFrequencyMediaType: null,
  defaultFrequencyListId: null,
  learningSteps: [10],
  relearningSteps: [10],
  learnAheadMinutes: 20,
  leechThreshold: 8,
  againBuryThreshold: 0,
  leechAction: 'NotifyOnly',
  timedReview: {
    enabled: false,
    showTimer: true,
    skipNewCards: true,
    revealEnabled: true,
    revealSeconds: 8,
    revealAction: 'Reveal',
    answerEnabled: true,
    answerSeconds: 4,
    answerAction: 'SoftFail',
    alertSound: true,
  },
  writeInReview: {
    modalitySrs: true,
    modalityReading: false,
    modalityMeaning: false,
    inlineInput: false,
    wrongBehavior: 'Reveal',
    romajiInput: true,
    meaningShowReading: false,
    skipNewCards: true,
    autoAdvance: false,
    autoAdvanceWrong: false,
    autoAdvanceSeconds: 2,
    sound: false,
    timed: false,
  },
};
