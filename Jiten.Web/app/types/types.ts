import type { FranchiseSeries, FranchiseSetting, SeriesRef } from './series';
import type { FranchiseLine, MediaGroupKind, MediaGroupTitles } from './mediaGroup';
import type { AvatarStyle } from '~/utils/profileAppearance';
import type { FsrsAutoOptimiseOutcome, FsrsParametersSource } from '~/utils/fsrsProvenance';
import type {
  CardArchiveReason,
  CardBatchKind,
  CardSource,
  CardType,
  ComparisonOutcome,
  CommunityListStatus,
  ForumDiscussionStatus,
  MediaListEntryState,
  DeckRelationshipType,
  DeckStatus,
  FsrsRating,
  FsrsState,
  Genre,
  KanjiDeckOrder,
  KanjiDeckSource,
  KnownState,
  LinkType,
  MediaType,
  MediaTypeGroup,
  NotificationType,
  ReadingType,
  RequestAction,
  RequestKind,
  RequestMetadataStatus,
  RequestStatus,
  SortOrder,
  StudyDeckType,
  WordSetStateType,
} from '~/types';

/** Dates are yyyy-MM-dd calendar days; null means unknown. entryId and the per-pass fields are null when no entry is current. */
export interface MediaListEntrySummary {
  entryId: number | null;
  state: MediaListEntryState | null;
  startedOn: string | null;
  finishedOn: string | null;
  charactersRead: number | null;
  completedCount: number;
  entryCount: number;
  /** Volumes or episodes of a series that tracks them, with how many are completed. */
  unitCount?: number | null;
  completedUnits?: number | null;
  /** Characters a series' volumes or episodes add up to; the series counts this until it has a typed count of its own. */
  volumeCharacters?: number | null;
  /** Latest dated completion, whatever the current entry is. */
  lastCompletedOn?: string | null;
}

export interface MediaListEntry {
  id: number;
  state: MediaListEntryState;
  startedOn: string | null;
  finishedOn: string | null;
  charactersRead: number | null;
  coverageAtFinish: number | null;
  isCurrent: boolean;
}

/** A title's status and full history before a change; sent back to `user/media-list/restore` to undo it. */
export interface MediaListSnapshot {
  deckId: number;
  status: DeckStatus;
  entries: {
    id: number | null;
    state: MediaListEntryState;
    startedOn: string | null;
    finishedOn: string | null;
    charactersRead: number | null;
    isCurrent: boolean;
    seriesEntryId: number | null;
  }[];
}

export interface MediaListEntriesResponse {
  deckId: number;
  status: DeckStatus;
  /** Set when the change moved the status of the series the deck belongs to. */
  parentDeckId?: number | null;
  parentStatus?: DeckStatus | null;
  /** Set when the change left every volume of the series completed while the series is not. */
  allChildrenCompleted?: boolean;
  summary: MediaListEntrySummary | null;
  entries: MediaListEntry[];
  /** Set on deletions: the title and its series as they were before. */
  previous?: MediaListSnapshot[] | null;
}

export interface Deck {
  deckId: number;
  creationDate: Date;
  releaseDate: Date;
  coverName?: string;
  mediaType: MediaType;
  originalTitle: string;
  romajiTitle?: string;
  englishTitle?: string;
  description?: string;
  characterCount: number;
  wordCount: number;
  uniqueWordCount: number;
  uniqueWordUsedOnceCount: number;
  uniqueKanjiCount: number;
  uniqueKanjiUsedOnceCount: number;
  difficulty: number;
  difficultyRaw: number;
  difficultyOverride: number;
  difficultyAlgorithmic: number;
  averageSentenceLength: number;
  speechDuration: number;
  speechMoraCount: number;
  speechSpeed: number;
  runtimeSeconds?: number | null;
  medianChildRuntimeSeconds?: number | null;
  parentDeckId: number;
  deckWords: DeckWord[];
  links: Link[];
  aliases: string[];
  childrenDeckCount: number;
  discussionReplyCount: number;
  selectedWordOccurrences: number;
  dialoguePercentage: number;
  coverage: number;
  uniqueCoverage: number;
  youngCoverage: number;
  youngUniqueCoverage: number;
  /** Jiten+ only: percent of sentences with every content word known; null for free users and decks without a sentence profile. */
  readableSentences?: number | null;
  /** Jiten+ only: percent of sentences with exactly one unknown content word. */
  iPlusOneSentences?: number | null;
  hideDialoguePercentage: boolean;
  hideAverageSentenceLength: boolean;
  externalRating: number;
  popularityRank?: number | null;
  popularityGlobalRank?: number | null;
  isTrending?: boolean;
  popularityCounts?: { inLists: number; favourites: number; studyDecks: number } | null;
  exampleSentence?: ExampleSentence;
  genres?: Genre[];
  tags?: TagWithPercentage[];
  relationships?: DeckRelationship[];
  /** Series and settings the deck is listed in; deck detail endpoint only. */
  series?: SeriesRef[];
  /** Decks sharing a setting with this one but outside its franchise. */
  settingDecks?: DeckSummary[];
  /** Deck detail endpoint only; null when the deck has no franchise. */
  franchiseId?: number | null;
  status?: DeckStatus;
  isFavourite?: boolean;
  isIgnored?: boolean;
  /** Media list entry of the list owner (media list) or the viewer (deck page); absent elsewhere. */
  listEntry?: MediaListEntrySummary | null;
  distinctVoterCount: number;
  userAdjustment: number;
  adjustmentConfidence: number;
  originalFileName?: string | null;
}

/** A row of a media list (library); only that endpoint carries these fields. */
export interface MediaListDeck extends Deck {
  /** 1.0 to 10.0. */
  score?: number | null;
  /** Owner only. */
  note?: string | null;
  /** Owner only. */
  isPrivate?: boolean | null;
  /** Owner only. */
  isPinned?: boolean | null;
  /** Signed-in viewers other than the owner: their own status for the title. */
  viewerStatus?: DeckStatus | null;
}

export interface DeckDetail {
  parentDeck: Deck | null;
  mainDeck: Deck;
  subDecks: Deck[];
  /** The signed-in viewer's details for the main deck; null when they have none. */
  viewerDetails?: DeckDetails | null;
  /** Coverage percentage to the number of most frequent words that reach it; absent for subdecks and decks without computed stats. */
  coverageMilestones?: Record<number, number> | null;
}

export interface DeckCard {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string;
  englishTitle?: string;
  mediaType: MediaType;
  coverName?: string;
  parentDeckId?: number | null;
  characterCount: number;
  uniqueWordCount: number;
  speechDuration: number;
  difficulty: number;
  difficultyRaw: number;
  difficultyAlgorithmic: number;
  distinctVoterCount: number;
  userAdjustment: number;
  adjustmentConfidence: number;
  selectedWordOccurrences: number;
  coverage: number;
  uniqueCoverage: number;
  youngCoverage: number;
  youngUniqueCoverage: number;
  readableSentences?: number | null;
  iPlusOneSentences?: number | null;
}

export interface SharedShelfItem {
  deck: DeckCard;
  yourStatus: DeckStatus;
}

export interface SharedShelf {
  viewerHasList: boolean;
  sharedCount: number;
  theirsOnlyCount: number;
  shared: SharedShelfItem[];
  theirsOnly: SharedShelfItem[];
}

export interface SimilarDeck {
  deck: DeckCard;
  similarity: number;
  similarityPercent: number;
}

export interface DescriptionMatch {
  deck: Deck;
  similarity: number;
  similarityPercent: number;
}

export interface DescriptionSearchResponse {
  query: string;
  searchedText: string;
  detectedMediaType: MediaType | null;
  mediaType: MediaType | null;
  results: DescriptionMatch[];
}

export interface DeckVocabularyList {
  parentDeck: Deck | null;
  deck: Deck;
  words: Word[];
  appliedFrequencySource?: MediaType | null;
}

export interface MediaSuggestion {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string;
  englishTitle?: string;
  mediaType: MediaType;
  coverName: string;
}

export interface MediaSuggestionsResponse {
  suggestions: MediaSuggestion[];
  totalCount: number;
}

export interface DeckWord {
  deckId: number;
  originalText: string;
  wordId: number;
  readingType: string;
  readingIndex: number;
  conjugations: string[];
}

export interface ParseNormalisedResult {
  normalisedText: string;
  words: DeckWord[];
}

export interface Link {
  linkId: number;
  url: string;
  linkType: LinkType;
  deckId: number;
}

export interface TagWithPercentage {
  tagId: number;
  name: string;
  percentage: number;
}

export interface DeckSummary {
  deckId: number;
  originalTitle: string;
  romajiTitle: string;
  englishTitle: string;
  mediaType: MediaType;
  coverName: string;
  difficulty: number;
  characterCount: number;
  parentDeckId?: number | null;
}

export interface DeckRelationship {
  targetDeckId: number;
  targetDeck: DeckSummary;
  relationshipType: DeckRelationshipType;
  isInverse: boolean;
}

export interface DeckMetadataPatch {
  originalTitle?: string;
  romajiTitle?: string;
  englishTitle?: string;
  description?: string;
  mediaType?: MediaType;
  hideDialoguePercentage?: boolean;
  hideAverageSentenceLength?: boolean;
  genres?: Genre[];
  tags?: { tagId: number; percentage: number }[];
  links?: { linkType: LinkType; url: string }[];
  relationships?: { sourceDeckId: number; targetDeckId: number; relationshipType: DeckRelationshipType }[];
}

export interface DeckMetadataPatchResult {
  originalTitle: string;
  romajiTitle: string;
  englishTitle: string;
  description: string;
  mediaType: MediaType;
  hideDialoguePercentage: boolean;
  hideAverageSentenceLength: boolean;
  genres: Genre[];
  tags: TagWithPercentage[];
  links: Link[];
  relationships: DeckRelationship[];
}

export interface FranchiseNode {
  deckId: number;
  originalTitle: string;
  romajiTitle: string | null;
  englishTitle: string | null;
  coverName: string;
  mediaType: MediaType;
  releaseDate: string;
  difficulty: number;
  difficultyRaw: number;
  coverage: number;
  uniqueCoverage: number;
}

export interface FranchiseEdge {
  sourceDeckId: number;
  targetDeckId: number;
  relationshipType: DeckRelationshipType;
}

export interface Franchise {
  /** Null on a franchise builder response for a deck that belongs to no franchise yet. */
  franchiseId: number | null;
  /** Null with franchiseId. */
  originalTitle: string | null;
  romajiTitle: string | null;
  englishTitle: string | null;
  nameIsManual: boolean;
  nodes: FranchiseNode[];
  edges: FranchiseEdge[];
  lines: FranchiseLine[];
  series: FranchiseSeries[];
  settings: FranchiseSetting[];
  preferredView: 'timeline' | 'series';
  /** Franchise builder only: decks put on the board that are not in the franchise yet. */
  boardOnlyDeckIds?: number[];
}

export interface MetadataTag {
  name: string;
  percentage: number;
}

export interface Word {
  wordId: number;
  mainReading: Reading;
  alternativeReadings: Reading[];
  partsOfSpeech: string[];
  definitions: Definition[];
  occurrences: number;
  pitchAccents: number[];
  knownStates?: KnownState[];
  composedOf?: WordSummary[];
  usedIn?: WordSummary[];
  usedInTotal?: number;
  languageSources?: LanguageSource[];
  entryInfo?: string[];
  derivedFrom?: WordDerivationDto[];
  derives?: WordDerivationDto[];
  /** Present only when this form has no card of its own and an enabled derivation covers it. */
  redundantVia?: DerivationCoverDto | null;
}

export interface LanguageSource {
  lang: string;
  text: string;
  isWasei: boolean;
  isPartial: boolean;
}

export interface CrossReference {
  type: string; // see | ant | syn
  targetWordId?: number;
  targetReadingIndex?: number;
  targetText: string;
  targetKanji?: string;
  targetReading?: string;
  targetSenseIndex?: number;
}

export interface UsedInPage {
  items: WordSummary[];
  total: number;
  page: number;
  pageSize: number;
}

export interface Reading {
  text: string;
  readingType: ReadingType;
  readingIndex: number;
  frequencyRank: number;
  frequencyPercentage: number;
  usedInMediaAmount: number;
  usedInMediaAmountByType: Record<MediaType, number>;
  /** Absent while the caller is on the site-wide ranking. */
  frequencyRankSource?: FrequencyRankSource;
  /** Set only when the chosen media type had no rank and the global one stood in. */
  isFrequencyFallback?: boolean;
}

export type FrequencyRankSource = 'global' | 'mediaType' | 'list';

export interface FrequencyRankEntry {
  rank: number;
  percentage: number;
  amount: number;
}

export interface FrequencyListRank {
  id: number;
  name: string;
  /** 0 means the word is outside the list. */
  rank: number;
}

export interface ResolvedFrequencyRank {
  source: FrequencyRankSource;
  mediaType?: MediaType;
  listId?: number;
  listName?: string;
  rank: number;
  isFallback: boolean;
}

export interface WordFrequencyRanks {
  global: FrequencyRankEntry;
  /** Keyed by media type id; only the types that observed the form appear. */
  byType: Record<string, FrequencyRankEntry>;
  /** Only present for authenticated callers who asked for it. */
  lists?: FrequencyListRank[];
  resolved: ResolvedFrequencyRank;
}

export interface Definition {
  index: number;
  meanings: string[];
  partsOfSpeech: string[];
  restrictedToReadingIndices?: number[];
  dial?: string[];
  field?: string[];
  misc?: string[];
  senseInfo?: string[];
  glossTypes?: string[];
  crossReferences?: CrossReference[];
}

export interface CardBatchDetails {
  kind: CardBatchKind;
  deckId?: number;
  name?: string;
  minRank?: number;
  maxRank?: number;
  units?: number;
  listStatus?: DeckStatus;
  maxLevel?: number;
}

export interface CardBatchDeck {
  deckId: number;
  originalTitle: string;
  romajiTitle: string | null;
  englishTitle: string | null;
}

export interface CardBatch {
  batchId: string;
  source: CardSource;
  details: CardBatchDetails;
  deck: CardBatchDeck | null;
  createdAt: string;
  cardCount: number;
  wordCount: number;
  removableCount: number;
  undone: boolean;
}

export interface CardBatchUndoResult {
  removed: number;
  kept: number;
  alreadyUndone: boolean;
}

export interface PaginatedResponse<T> {
  data: T;
  totalItems: number;
  pageSize: number;
  currentOffset: number;
}

export interface DeckRankingRow {
  deckId: number;
  originalTitle: string;
  romajiTitle: string;
  englishTitle: string;
  difficulty: number;
  characterCount: number;
  releaseYear: number | null;
}

export interface GlobalStats {
  mediaByType: Record<MediaType, number>;
  totalMojis: number;
  totalMedia: number;
}

export interface FsrsParametersResponse {
  parameters: string;
  isDefault: boolean;
  desiredRetention: number;
  reviewCount: number;
  minimumReviewsForOptimize: number;
  version: number;
  defaultParameters: number[];
  source: FsrsParametersSource;
  fittedAtUtc: string | null;
  fittedReviewCount: number;
  autoOptimise: boolean;
  autoOptimiseCheckedAtUtc: string | null;
  autoOptimiseOutcome: FsrsAutoOptimiseOutcome;
  undoHistoryId: number | null;
}

export interface FsrsParameterHistoryEntry {
  id: number;
  parameters: string;
  version: number;
  source: FsrsParametersSource;
  loss: number | null;
  previousLoss: number | null;
  reviewCount: number;
  createdAtUtc: string;
  revertedAtUtc: string | null;
  isCurrent: boolean;
}

export interface ReschedulePreviewOption {
  desiredRetention: number;
  due: number;
  upcoming: number;
}

export interface ReschedulePreviewResponse {
  currentDue: number;
  // Cards not due now that come due within upcomingDays after today's cutoff.
  currentUpcoming: number;
  upcomingDays: number;
  // The first option is always the saved desired retention.
  options: ReschedulePreviewOption[];
}

export interface OptimizePreviewResponse {
  parameters: string;
  parameterValues: number[];
  loss: number;
  reviewCount: number;
  version: number;
  desiredRetention: number;
  preview: ReschedulePreviewResponse;
}

export interface SrsRecomputeBatchResponse {
  processed: number;
  total: number;
  lastCardId: number;
  done: boolean;
}

export interface FsrsHealthResponse {
  totalReviews: number;
  // [Again, Hard, Good, Easy]
  ratingCounts: number[];
  sameDayReviews: number;
  minimumReviewsForOptimize: number;
  meetsMinimum: boolean;
  neverUsesHard: boolean;
  neverUsesEasy: boolean;
  likelyHardAsFail: boolean;
}

export interface WorkloadCurvePoint {
  retention: number;
  reviewsPerDay: number;
  minutesPerDay: number;
  recallPct: number;
  multiplier: number;
}

export interface FsrsWorkloadCurveResponse {
  baseRetention: number;
  horizonDays: number;
  includeNewCards: boolean;
  sampled: number;
  total: number;
  learningSeconds: number;
  youngSeconds: number;
  matureSeconds: number;
  points: WorkloadCurvePoint[];
}

export interface MetadataRelation {
  externalId: string;
  linkType: number;
  relationshipType: number;
  targetMediaType?: number;
  swapDirection: boolean;
}

export interface Metadata {
  originalTitle: string;
  romajiTitle: string;
  englishTitle: string;
  image: string;
  releaseDate: string;
  description: string;
  links: Link[];
  aliases: string[];
  rating: number;
  genres?: string[];
  tags?: MetadataTag[];
  isAdultOnly?: boolean;
  isNotOriginallyJapanese?: boolean;
  relations?: MetadataRelation[];
  dictionaryEntries?: { surface: string }[];
}

export interface Issues {
  missingRomajiTitles: number[];
  missingLinks: number[];
  zeroCharacters: number[];
  missingReleaseDate: number[];
  missingDescription: number[];
  missingGenres: number[];
  missingTags: number[];
}

export interface WordFormSummary {
  readingIndex: number;
  text: string;
  rubyText: string;
  formType: number;
}

export interface MissingFuriganaItem {
  wordId: number;
  readingIndex: number;
  text: string;
  rubyText: string;
  formType: number;
  partsOfSpeech: string[];
  allForms: WordFormSummary[];
  frequencyRank: number | null;
}

export interface MissingFuriganaPaginatedResponse {
  items: MissingFuriganaItem[];
  totalCount: number;
}

export interface WordFormsResponse {
  wordId: number;
  partsOfSpeech: string[];
  forms: WordFormSummary[];
}

export interface LoginRequest {
  usernameOrEmail: string;
  password: string;
}

export interface TokenResponse {
  accessToken: string;
  accessTokenExpiration: Date;
  refreshToken: string;
}

export interface AccountInfo {
  userId: string;
  userName: string;
  email: string;
  emailConfirmed: boolean;
  hasPassword: boolean;
  createdAt: string;
  receivesNewsletter: boolean;
  rateLimitTier: string;
  roles: string[];
  displayName: string | null;
  /** When the display name can next be changed; null when it can be changed now. */
  displayNameChangeAvailableAt: string | null;
}

export interface DisplayNameUpdateResponse {
  displayName: string;
  displayNameChangeAvailableAt: string | null;
}

export interface ChangePasswordRequest {
  currentPassword: string;
  newPassword: string;
}

export interface SetPasswordRequest {
  newPassword: string;
}

export interface ChangeEmailRequest {
  newEmail: string;
  currentPassword?: string;
}

export interface ConfirmEmailChangeRequest {
  userId: string;
  newEmail: string;
  code: string;
}

export interface ResendConfirmationRequest {
  email: string;
  recaptchaResponse: string;
}

export interface UpdateAccountPreferencesRequest {
  receivesNewsletter: boolean;
}

export interface ExampleSentence {
  sentenceId: number;
  text: string;
  wordPosition: number;
  wordLength: number;
  difficulty: number;
  sourceDeck: StudyExampleSourceDto;
  sourceDeckParent?: StudyExampleSourceDto;
  fromStudyDeck?: boolean;
  isIPlusOne?: boolean;
  /** Unknown words besides the target; set only by the Jiten+ readable-sentence search. */
  unknownCount?: number | null;
  /** Where the other unknown words sit in text; set only by the Jiten+ readable-sentence search. */
  unknownSpans?: { position: number; length: number; wordId: number; readingIndex: number }[] | null;
  furigana?: SentenceFurigana[] | null;
  words?: SentenceWord[] | null;
}

export type ReadableSentenceSort = 'Random' | 'EasiestFirst' | 'HardestFirst';

export interface ReadableSentencesCursor {
  bucket: number;
  skip: number;
}

export interface ReadableSentencesResponse {
  sentences: ExampleSentence[];
  /** Null once every sentence holding the word has been checked. */
  next: ReadableSentencesCursor | null;
}

/** A ruby group over a sentence's text; `known` is the signed-in user's own state for the word. */
export interface SentenceFurigana {
  position: number;
  length: number;
  reading: string;
  wordId: number;
  known: boolean;
  /** The signed-in user's states for the word; null when signed out. */
  states?: KnownState[] | null;
}

export interface SentenceWord {
  position: number;
  length: number;
  wordId: number;
  states: KnownState[];
}

export type SentenceFuriganaMode = 'off' | 'unknown' | 'all' | 'exceptTarget';

export interface UserExampleSentenceDto {
  userExampleSentenceId: number;
  text: string;
  source?: string;
  sortOrder: number;
}

export interface UserCustomMeaningDto {
  wordId: number;
  text: string | null;
  cardNote: string | null;
}

export type WordNoteField = 'meaning' | 'cardNote';

export interface MovableWordNoteDto {
  wordId: number;
  reading: string | null;
  text: string;
}

export interface MovableWordNotesResponse {
  notes: MovableWordNoteDto[];
  bothFilled: number;
}

export interface UserHiddenDefinitionsDto {
  wordId: number;
  hiddenIndices: number[];
}

export interface ExampleSentencesByDifficultyResponse {
  minDifficulty: number;
  maxDifficulty: number;
  searchedBandMin: number;
  searchedBandMax: number;
  sentences: ExampleSentence[];
}

export interface GoogleSignInResponse {
  requiresRegistration?: boolean;
  tempToken?: string;
  email?: string;
  name?: string;
  picture?: string;
  accessToken?: string;
  refreshToken?: string;
}

export interface GoogleRegistrationData {
  tempToken: string;
  email: string;
  name: string;
  picture?: string;
  username: string;
}

export interface CompleteGoogleRegistrationRequest {
  tempToken: string;
  username: string;
  tosAccepted: boolean;
  ageConfirmed: boolean;
  receiveNewsletter: boolean;
  signupSource?: import('~/utils/firstTouch').SignupSource;
}

export interface UserMetadata {
  coverageRefreshedAt?: Date;
}

export interface ApiKeyInfo {
  id: number;
  createdAt: string;
  lastUsedAt?: string;
  expiresAt?: string;
  isRevoked: boolean;
  keyPreview: string;
}

export interface CreateApiKeyResponse {
  apiKey: string;
  id: number;
  message: string;
}

export interface FsrsReviewLogExportDto {
  rating: FsrsRating;
  reviewDateTime: Date;
  reviewDuration?: number;
}

export interface FsrsCardExportDto {
  wordId: number;
  readingIndex: number;
  state: FsrsState;
  step?: number;
  stability?: number;
  difficulty?: number;
  due: Date;
  lastReview?: Date;
  reviewLogs: FsrsReviewLogExportDto[];
}

export interface UserExampleSentenceExportDto {
  w: number;
  r: number;
  s: string;
  src?: string;
  o: number;
  ca: number;
}

export interface UserKanjiNoteDto {
  character: string;
  keyword: string | null;
  text: string | null;
  cardNote: string | null;
}

export interface UserCustomMeaningExportDto {
  w: number;
  m?: string;
  n?: string;
  ca: number;
  ua: number;
}

export interface FsrsExportDto {
  exportDate: Date;
  userId: string;
  totalCards: number;
  totalReviews: number;
  cards: FsrsCardExportDto[];
  customSentences?: UserExampleSentenceExportDto[];
  customMeanings?: UserCustomMeaningExportDto[];
  kanjiNotes?: { c: string; k?: string; m?: string; n?: string; ca: number; ua: number }[];
}

export interface FsrsCardWithWordDto {
  cardId: number;
  wordId: number;
  readingIndex: number;
  state: FsrsState;
  step?: number;
  stability?: number;
  difficulty?: number;
  due: Date;
  lastReview?: Date;
  createdAt: Date;
  lapses: number;
  wordText: string;
  readingType: ReadingType;
  frequencyRank: number;
  wordTextPlain?: string;
}

export interface FsrsImportResultDto {
  cardsImported: number;
  cardsSkipped: number;
  cardsUpdated: number;
  reviewLogsImported: number;
  customSentencesImported: number;
  customSentencesSkipped: number;
  customMeaningsImported: number;
  customMeaningsSkipped: number;
  kanjiNotesImported?: number;
  kanjiNotesSkipped?: number;
  validationErrors: string[];
}

export interface Tag {
  tagId: number;
  name: string;
}

export interface TagUsage {
  deckCount: number;
  mappingCount: number;
}

export interface GenreMapping {
  externalGenreMappingId: number;
  provider: LinkType;
  providerName: string;
  externalGenreName: string;
  jitenGenre: Genre;
  jitenGenreName: string;
}

export interface TagMapping {
  externalTagMappingId: number;
  provider: LinkType;
  providerName: string;
  externalTagName: string;
  tagId: number;
  tagName: string;
}

export interface TagMappingSummary {
  totalMappings: number;
  mappingsByProvider: Record<string, number>;
}

export interface DeckCoverageStats {
  deckId: number;
  totalUniqueWords: number;
  computedAt: Date;
  rSquared: number;
  milestones: Record<string, number>;
}

export interface CurveDatum {
  rank: number;
  coverage: number;
}

export type ProfileSectionKey = 'library' | 'scores' | 'pinned' | 'vocabulary' | 'studyActivity' | 'stats' | 'activity' | 'social' | 'favouriteLists' | 'milestones';
export type ProfileViewAs = 'everyone';
export type ProfileFieldKey = 'wordsKnown' | 'kanjiKnown' | 'characters' | 'memberSince' | 'links' | 'currentlyReading' | 'titlesFinished';
export type ProfileVisibility = 'public' | 'friends' | 'private';
export type AudienceLevel = 'everyone' | 'friends' | 'onlyMe';

export interface ProfilePrivacy {
  profile: ProfileVisibility;
  sections: Record<ProfileSectionKey, AudienceLevel>;
  hiddenFields: ProfileFieldKey[];
  hideAdultTitles: boolean;
}

export interface ProfileHeader {
  /** Null only on your own profile before a display name was chosen. */
  displayName: string | null;
  isOwner: boolean;
  /** Set while the owner previews the profile as this audience; isOwner is false meanwhile. */
  previewAs: ProfileViewAs | null;
  isJitenPlus: boolean;
  bio: string | null;
  links: string[];
  avatarKanji: string | null;
  avatarColour: string | null;
  avatarStyle: AvatarStyle;
  /** KanjiVG paths of the avatar character for the stroke style; null when it has none. */
  avatarStrokes: string[] | null;
  headerColour: string | null;
  memberSince: string | null;
  sections: ProfileSectionKey[];
  /** Public lists written, or favourited lists this viewer may see. */
  hasLists: boolean;
  privacy: ProfilePrivacy | null;
}

export interface ProfileDeck {
  deck: DeckCard;
  status: DeckStatus;
  score: number | null;
  listEntry: MediaListEntrySummary | null;
}

export interface ProfileGenreShare {
  genre: Genre;
  characters: number;
  share: number;
}

export interface ProfileFavouriteWord {
  wordId: number;
  readingIndex: number;
  text: string;
  reading: string | null;
  meaning: string;
  senseIndex: number | null;
  /** Only on the owner's own list in settings. */
  senses?: ProfileWordSense[];
}

export interface ProfileWordSense {
  index: number;
  meaning: string;
}

export type MilestoneTier = 'ema' | 'zeni' | 'ichibu' | 'koban' | 'jade' | 'crystal' | 'lacquer' | 'shimenawa';

export interface ProfileMilestone {
  kind: 'characters' | 'titles' | 'words' | 'kanji' | 'kanjiLearned' | 'reviews' | 'streak' | 'studyDays' | 'votes';
  value: number;
  /** Null before the first tier. */
  tier: MilestoneTier | null;
  threshold: number | null;
  nextTier: MilestoneTier | null;
  nextThreshold: number | null;
}

export interface ProfileOverview {
  snapshot: { wordsKnown: number | null; kanjiKnown: number | null; characters: number | null; titlesFinished: number | null };
  currentlyReading: ProfileDeck[] | null;
  pinned: ProfileDeck[] | null;
  genres: ProfileGenreShare[] | null;
  favouriteWords: ProfileFavouriteWord[] | null;
  milestones: ProfileMilestone[] | null;
  /** The rolling study heatmap; null when study activity is hidden from this viewer. */
  heatmap?: StudyHeatmapResponse | null;
}

export interface ProfileCount {
  key: string;
  count: number;
  characters: number;
}

export type ProfileChartMeasure = 'titles' | 'characters';

/** Finished titles of one media type in one bucket of a stats chart. */
export interface ProfileBucket {
  key: string;
  mediaType: MediaType;
  count: number;
  /** Characters read in those titles, rereads included. */
  characters: number;
}

export interface ProfileMonth {
  /** yyyy-MM. */
  month: string;
  mediaType: MediaType;
  characters: number;
  /** Completions of whole titles that month; a reread counts again. */
  titles: number;
}

export interface ProfileLadderPoint {
  /** The volume's own id on a volume dot. */
  deckId: number | null;
  /** The series title on a volume dot. */
  title: string | null;
  romajiTitle: string | null;
  englishTitle: string | null;
  isVolume: boolean;
  volumeTitle: string | null;
  mediaType: MediaType;
  finishedOn: string;
  difficulty: number;
}

export interface ProfileLadder {
  points: ProfileLadderPoint[];
  /** Finished titles and completed volumes of split titles with no finish date, per media type. */
  undated: { mediaType: MediaType; titles: number; volumes: number }[];
  /** Media types with a completed volume or episode, the ones the chart can split. */
  volumeTypes: MediaType[];
}

export interface ProfileStats {
  titlesFinished: number | null;
  characters: number | null;
  meanScore: number | null;
  scoredCount: number;
  charactersByMonth: ProfileMonth[];
  mediaTypes: ProfileCount[];
  genres: ProfileGenreShare[] | null;
  genresByMediaType: { mediaType: MediaType; genres: ProfileGenreShare[] }[] | null;
  difficulty: ProfileBucket[];
  coverageAtFinish: ProfileBucket[];
  scores: ProfileBucket[];
  lengths: ProfileBucket[];
  releaseYears: ProfileBucket[];
  /** Null when hidden from this viewer or not computed yet. */
  readable: ProfileReadable | null;
}

export interface ProfileReadableType {
  /** Null for the whole catalogue. */
  mediaType: MediaType | null;
  titles: number;
  /** Titles at each of the levels or above. */
  mature: number[];
  withYoung: number[];
}

export interface ProfileReadable {
  computedAt: string;
  /** Coverage levels in percent, matching the mature and withYoung counts. */
  levels: number[];
  mediaTypes: ProfileReadableType[];
}

export interface ProfileColumn {
  key: string;
  label: string;
  value: number;
  tooltip: string;
  /** CSS colour for a column whose colour carries meaning, such as a difficulty band. */
  colour?: string;
}

export interface ProfileBar {
  key: string;
  label: string;
  /** 0 to 1 of the longest bar. */
  fraction: number;
  value: string;
  tooltip?: string;
  /** Background class for a bar whose colour carries meaning, such as a genre's swatch. */
  swatch?: string;
}

export interface DeckDetails {
  deckId: number;
  score: number | null;
  note: string | null;
  isPrivate: boolean;
  isPinned: boolean;
}

export interface UserAccomplishment {
  mediaType: MediaType | null;
  completedDeckCount: number;
  completedUnitCount: number;
  totalCharacterCount: number;
  /** Characters entered on in-progress and dropped entries; not part of totalCharacterCount. */
  unfinishedCharacterCount: number;
  totalWordCount: number;
  uniqueWordCount: number;
  uniqueWordUsedOnceCount: number;
  uniqueKanjiCount: number;
  lastComputedAt: string;
}

export interface ProfileVocabularyStats {
  young: number;
  mature: number;
  mastered: number;
  wordSetMastered: number;
}

export interface AccomplishmentVocabularyDto {
  words: Word[];
}

export interface KanjiReadingWords {
  reading: string;
  totalWords: number;
  words: WordSummary[];
}

export interface Kanji {
  character: string;
  onReadings: string[];
  kunReadings: string[];
  meanings: string[];
  strokeCount: number;
  jlptLevel: number | null;
  grade: number | null;
  frequencyRank: number | null;
  topWords?: WordSummary[];
  wordsByReading?: KanjiReadingWords[];
  components?: KanjiComponent[];
  nestedRadical?: KanjiNestedRadical | null;
  usedIn?: KanjiUsedIn[];
  usedInTotal?: number;
  strokes?: KanjiStrokes | null;
}

export interface KanjiComponent {
  character: string;
  original: string | null;
  linkCharacter: string | null;
  meaning: string | null;
  isRadical: boolean;
  isPhonetic: boolean;
}

export interface KanjiNestedRadical {
  character: string;
  original: string | null;
  linkCharacter: string | null;
  meaning: string | null;
  inside: string;
}

export interface KanjiUsedIn {
  character: string;
  meaning: string | null;
}

export interface KanjiStrokes {
  paths: string[];
  numberPositions: number[];
}

export interface KanjiWritingWord {
  wordId: number;
  readingIndex: number;
  text: string;
  reading: string;
  /** UTF-16 index in `text` of the first occurrence of the kanji. */
  kanjiStart: number;
  gloss: string | null;
}

export interface KanjiWritingWordPage {
  items: KanjiWritingWordItem[];
  nextOffset?: number | null;
}

export interface KanjiWritingWordItem {
  wordId: number;
  readingIndex: number;
  text: string;
  reading: string;
  gloss: string | null;
  /** Every kanji of the word in writing order; `index` is its UTF-16 position in `text`. */
  kanji: { character: string; index: number }[];
}

export interface KanjiWritingSentence {
  sentenceId: number;
  text: string;
  /** UTF-16 span in `text` of the word as it is inflected there. */
  wordStart: number;
  wordLength: number;
  /** That span in kana. */
  reading: string;
}

/** A sentence that asks for one kanji in a study session. */
export interface KanjiCardSentence extends KanjiWritingSentence {
  word: KanjiWritingWord;
  /** One of the user's own example sentences; `sentenceId` is then negative. */
  isSaved: boolean;
}

export interface KanjiDrawSentenceState {
  sentence: KanjiCardSentence | null;
  pending: boolean;
  canReroll: boolean;
  rerolling: boolean;
}

export interface KanjiWritingDeck {
  deckId: number;
  originalTitle: string;
  romajiTitle: string | null;
  englishTitle: string | null;
}

/** KanjiVG stroke paths with the stroke type of each. */
export interface KanjiStrokeSource {
  paths: string[];
  strokeTypes: string[];
}

export interface KanjiWritingVariant extends KanjiStrokeSource {
  name: string;
}

export interface KanjiWritingConfusable extends KanjiStrokeSource {
  character: string;
}

export interface KanjiWritingPrompt {
  character: string;
  meanings: string[];
  onReadings: string[];
  kunReadings: string[];
  strokeCount: number;
  /** Null for a kanji without stroke data, which only the learner can grade. */
  reference: (KanjiStrokes & KanjiStrokeSource) | null;
  variants: KanjiWritingVariant[];
  confusables: KanjiWritingConfusable[];
  exampleWord: KanjiWritingWord | null;
}

export interface KanjiList {
  character: string;
  meanings: string[];
  strokeCount: number;
  jlptLevel: number | null;
  grade: number | null;
  frequencyRank: number | null;
}

export interface WordSummary {
  wordId: number;
  readingIndex: number;
  reading: string;
  readingFurigana: string;
  mainDefinition: string | null;
  frequencyRank: number | null;
  matchSurface?: string | null;
  isGrammatical?: boolean;
}

export interface DeckVocabularyPreviewWord {
  wordId: number;
  readingIndex: number;
  reading: string;
  readingFurigana: string;
  mainDefinition: string | null;
  frequencyRank: number | null;
  occurrences: number;
}

export interface KanjiGridReading {
  reading: string;
  known: number;
  required: number;
  weight: number;
}

export interface KanjiGridItem {
  character: string;
  frequencyRank: number | null;
  jlptLevel: number | null;
  grade: number | null;
  strokeCount: number;
  score: number;
  wordCount: number;
  readings: KanjiGridReading[] | null;
}

export interface KanjiGridResponse {
  kanji: KanjiGridItem[];
  totalKanjiCount: number;
  seenKanjiCount: number;
  lastComputedAt: string | null;
}

export interface ProgressionSegmentDto {
  segment: number;
  difficulty: number;
  peak: number;
  childStartOrder?: number;
  childEndOrder?: number;
}

export interface DeckDifficultyDto {
  difficulty: number;
  peak: number;
  deciles: Record<string, number>;
  progression: ProgressionSegmentDto[];
  lastUpdated: Date;
  distinctVoterCount: number;
  userAdjustment: number;
  adjustmentConfidence: number;
}

export interface WordSetDto {
  setId: number;
  slug: string;
  name: string;
  description?: string;
  wordCount: number;
  formCount: number;
}

export interface UserWordSetSubscriptionDto {
  setId: number;
  slug: string;
  name: string;
  description?: string;
  state: WordSetStateType;
  wordCount: number;
  formCount: number;
  subscribedAt: string;
}

export interface WordSetSubscribeRequest {
  state: WordSetStateType;
}

export interface DictionaryEntry {
  wordId: number;
  readingIndex: number;
  text: string;
  rubyText: string;
  primaryKanjiText?: string;
  partsOfSpeech: string[];
  meanings: string[];
  matchedSenseIndex?: number;
  senses?: DictionarySense[];
  frequencyRank: number;
}

export interface DictionarySense {
  index: number;
  meanings: string[];
  partsOfSpeech: string[];
  misc: string[];
}

export interface StaticDeckWordDto extends DictionaryEntry {
  occurrences: number;
  deckSortOrder: number;
}

export interface StaticDeckWordsResponse {
  deckName: string;
  words: StaticDeckWordDto[];
}

export interface DictionarySearchResult {
  query: string;
  queryType: string;
  results: DictionaryEntry[];
  dictionaryResults: DictionaryEntry[];
  hasMore: boolean;
}

export interface MediaRequestDto {
  id: number;
  title: string;
  kind: RequestKind;
  mediaType: MediaType;
  externalUrl?: string;
  externalLinkType?: LinkType;
  description?: string;
  status: RequestStatus;
  adminNote?: string;
  targetDeckId?: number;
  targetDeckTitle?: string;
  fulfilledDeckId?: number;
  fulfilledDeckTitle?: string;
  upvoteCount: number;
  boostCount: number;
  commentCount: number;
  uploadCount: number;
  hasUserUpvoted: boolean;
  hasUserBoosted: boolean;
  isSubscribed: boolean;
  isOwnRequest: boolean;
  requesterName?: string;
  createdAt: string;
  completedAt?: string;
  originalTitle?: string;
  romajiTitle?: string;
  englishTitle?: string;
  releaseDate?: string;
  metadataStatus: RequestMetadataStatus;
  genres: Genre[];
  tags: TagWithPercentage[];
  possibleDuplicateOfRequestId?: number;
  possibleDuplicateOfTitle?: string;
  possibleDuplicateDeckId?: number;
  possibleDuplicateDeckTitle?: string;
}

export interface MediaRequestCommentDto {
  id: number;
  text?: string;
  role: 'Requester' | 'Contributor' | 'Admin';
  isOwnComment: boolean;
  isAdminComment?: boolean;
  userName?: string;
  upload?: MediaRequestUploadDto;
  createdAt: string;
  updatedAt?: string;
  adminComments?: MediaRequestCommentDto[];
}

export interface MediaRequestUploadDto {
  id: number;
  fileSize: number;
  originalFileCount: number;
  createdAt: string;
}

export interface MediaRequestUploadAdminDto extends MediaRequestUploadDto {
  fileName: string;
  uploaderName?: string;
  adminReviewed: boolean;
  adminNote?: string;
  fileDeleted: boolean;
}

export interface DuplicateCheckResultDto {
  existingDecks: DuplicateCheckDeckDto[];
  existingRequests: DuplicateCheckRequestDto[];
  existingUpdateRequests: DuplicateCheckRequestDto[];
}

export interface DuplicateCheckDeckDto {
  deckId: number;
  title: string;
  romajiTitle?: string | null;
  englishTitle?: string | null;
  mediaType: MediaType;
  isExactMatch: boolean;
}

export interface DuplicateCheckRequestDto {
  id: number;
  title: string;
  mediaType: MediaType;
  status: RequestStatus;
  upvoteCount: number;
  isExactMatch: boolean;
}

export interface RequestActivityLogDto {
  id: number;
  mediaRequestId?: number;
  requestTitle?: string;
  userId: string;
  userName?: string;
  targetUserId?: string;
  action: RequestAction;
  detail?: string;
  createdAt: string;
}

export interface RequestUserSummaryDto {
  requestCount: number;
  upvoteCount: number;
  boostCount: number;
  subscriptionCount: number;
  uploadCount: number;
  fulfilledCount: number;
}

export interface NotificationDto {
  id: number;
  type: NotificationType;
  title: string;
  message: string;
  linkUrl?: string;
  isRead: boolean;
  readAt?: string;
  createdAt: string;
}

export interface DifficultyVoteDto {
  id: number;
  deckA: DeckSummaryDto;
  deckB: DeckSummaryDto;
  outcome: ComparisonOutcome;
  createdAt: string;
}

export interface DifficultyRatingDto {
  id: number;
  deckId: number;
  deckTitle: string;
  romajiTitle?: string;
  englishTitle?: string;
  coverUrl: string | null;
  mediaType: MediaType;
  rating: number;
  createdAt: string;
}

export interface DeckSummaryDto {
  id: number;
  title: string;
  romajiTitle?: string;
  englishTitle?: string;
  coverUrl: string;
  difficulty: number;
  mediaType: MediaType;
}

export interface ComparisonSuggestionDto {
  deckA: DeckSummaryDto;
  deckB: DeckSummaryDto;
}

export interface VotingStatsDto {
  totalComparisons: number;
  totalRatings: number;
  percentile: number | null;
}

export interface CompletedDecksResponse {
  decks: DeckSummaryDto[];
  votedPairs: number[][];
}

export interface BlacklistedDeckDto {
  deckId: number;
  title: string;
  romajiTitle?: string;
  englishTitle?: string;
  coverUrl: string | null;
  mediaType: MediaType;
  createdAt: string;
}

export interface DifficultyRankGroupDto {
  id: number;
  sortIndex: number;
  decks: DeckSummaryDto[];
}

export interface DifficultyRankingSectionDto {
  group: MediaTypeGroup;
  groups: DifficultyRankGroupDto[];
  unranked: DeckSummaryDto[];
}

export interface StudyDeckDto {
  userStudyDeckId: number;
  deckType: StudyDeckType;
  name: string;
  description?: string;
  deckId?: number;
  title: string;
  romajiTitle?: string;
  englishTitle?: string;
  coverName?: string;
  mediaType: MediaType;
  sortOrder: number;
  isActive: boolean;
  downloadType: number;
  order: number;
  minFrequency: number;
  maxFrequency: number;
  targetPercentage?: number;
  startFromKnown: boolean;
  minOccurrences?: number;
  maxOccurrences?: number;
  excludeKana: boolean;
  minGlobalFrequency?: number;
  maxGlobalFrequency?: number;
  posFilter?: string;
  frequencyMediaType?: MediaType;
  frequencyListId?: number;
  frequencySourceName?: string;
  totalWords: number;
  unseenCount: number;
  learningCount: number;
  reviewCount: number;
  youngCount: number;
  matureCount: number;
  masteredCount: number;
  blacklistedCount: number;
  suspendedCount: number;
  dueReviewCount: number;
  warning?: string;
  building?: boolean;
  lastRebuiltAt?: string | null;
  parentDeckId?: number;
  parentTitle?: string;
  parentRomajiTitle?: string;
  parentEnglishTitle?: string;
  parentCoverName?: string;
  groupKind?: MediaGroupKind | null;
  groupId?: number | null;
  /** Null when the group no longer exists. */
  groupTitles?: MediaGroupTitles | null;
  groupFranchiseId?: number | null;
  /** Null means every media type. */
  groupMediaTypes?: MediaType[] | null;
  groupExcludedDeckIds?: number[] | null;
  /** Front cover first. */
  groupCoverNames?: string[] | null;
  kanjiOrder?: KanjiDeckOrder;
  kanjiSource?: KanjiDeckSource;
  kanjiRangeFrom?: number;
  kanjiRangeTo?: number;
  kanjiIncludeRare?: boolean;
  kanjiIncludeComponents?: boolean;
  /** Component kanji from outside the deck's source still to learn; part of unseenCount, not of totalWords. */
  kanjiComponentCount?: number;
  kanjiSourceDeckIds?: number[];
  /** The media decks of kanjiSourceDeckIds that still exist. */
  kanjiSourceDecks?: KanjiSourceDeck[];
}

export interface KanjiSourceDeck {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string | null;
  englishTitle?: string | null;
  coverName?: string | null;
  mediaType: MediaType;
}

export interface SmartDeckSettings {
  enabled: boolean;
  promoDismissed: boolean;
  weighPlanning: boolean;
  lookaheadUnits: number;
  lookaheadByMediaType: Record<string, number>;
  targetPercentage: number;
  restTargetPercentage: number;
  recencyHalfLifeDays: number;
  pinnedDeckIds: number[];
  includedDeckIds: number[];
  excludedDeckIds: number[];
  sequenceOverrides: Record<number, boolean>;
}

export interface SmartDeckUnitDto {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string | null;
  englishTitle?: string | null;
  deckOrder: number;
}

export interface SmartDeckTitleDto {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string | null;
  englishTitle?: string | null;
  coverName?: string | null;
  mediaType: MediaType;
  status: DeckStatus;
  weight: number;
  pinned: boolean;
  boosted: boolean;
  planning: boolean;
  manuallyIncluded: boolean;
  lastActivity: string;
  cursorDeckId?: number | null;
  window: SmartDeckUnitDto[];
  completedUnits: number;
  totalUnits: number;
  sequential: boolean;
  windowSource: 'none' | 'ongoing' | 'sequence';
}

export interface SmartDeckStatusDto {
  locked: boolean;
  exists: boolean;
  isActive: boolean;
  userStudyDeckId?: number | null;
  settings: SmartDeckSettings;
  excludeKana: boolean;
  minGlobalFrequency?: number | null;
  maxGlobalFrequency?: number | null;
  posFilter?: string | null;
  titles: SmartDeckTitleDto[];
  listedTitles: SmartDeckUnitDto[];
  titlesBeyondCap: number;
  wordCount: number;
  lastRebuiltAt?: string | null;
  building: boolean;
  /** Only present when the request carried preview values. */
  preview?: { words: number; newWords: number; windowWords: number } | null;
  maxPins: number;
  maxTitles: number;
}

export interface SmartDeckReasonDto {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string | null;
  englishTitle?: string | null;
  occurrences: number;
  unitDeckId?: number | null;
  unitOriginalTitle?: string | null;
  unitRomajiTitle?: string | null;
  unitEnglishTitle?: string | null;
  unitOccurrences: number;
  share: number;
}

export interface SmartDeckUnitReportDto {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string | null;
  englishTitle?: string | null;
  parentDeckId?: number | null;
  parentOriginalTitle?: string | null;
  parentRomajiTitle?: string | null;
  parentEnglishTitle?: string | null;
  totalWords: number;
  trackedWords: number;
  learnedLast7Days: number;
  learning: number;
  young: number;
  mature: number;
  notYetStudied: number;
  learnedLast7DaysExamples: DictionaryEntry[];
  learningExamples: DictionaryEntry[];
  youngExamples: DictionaryEntry[];
  matureExamples: DictionaryEntry[];
  computedAt: string;
}

export type SmartDeckSourceAction = 'pin' | 'unpin' | 'include' | 'exclude' | 'clear';

export type StudyMoreMode = 'extraNew' | 'extraReview' | 'ahead' | 'mistakes';

export interface StudyMoreParams {
  mode: StudyMoreMode;
  sessionMode?: StudySessionMode;
  extraNewCards?: number;
  extraReviews?: number;
  aheadMinutes?: number;
  mistakeDays?: number;
  // Server time of the session's first batch; later fetches skip cards reviewed after it.
  reviewedBefore?: string;
}

export interface StudyBatchResponse {
  sessionId: string;
  cards: StudyBatchCard[];
  newCardsRemaining: number;
  reviewsRemaining: number;
  newCardsToday: number;
  reviewsToday: number;
  serverTime: string;
  /** Absent on word sessions. */
  mode?: StudySessionMode;
}

/** Word items carry no cardType; tell them apart with isKanjiStudyCard. */
export type StudyBatchCard = StudyCardDto | StudyKanjiCardDto;

export interface StudyCardDto {
  cardId: number;
  wordId: number;
  readingIndex: number;
  state: number;
  isNewCard: boolean;
  due?: string | null;
  lastReview?: string | null;
  lapses: number;
  isLeech: boolean;
  wordText: string;
  wordTextPlain: string;
  reading?: string;
  readings: StudyReadingDto[];
  definitions: StudyDefinitionDto[];
  partsOfSpeech: string[];
  pitchAccents?: number[];
  frequencyRank: number;
  exampleSentence?: StudyExampleSentenceDto;
  intervalPreview?: IntervalPreviewDto;
  deckOccurrences?: StudyDeckOccurrenceDto[];
  sourceDeckName?: string;
  /** A new word the component gate locks until this word is learned. */
  neededFor?: string | null;
  smartReason?: SmartDeckReasonDto;
  confusableReadings?: string[];
  cardNote?: string | null;
  dueAt?: number;
}

export interface StudyDeckOccurrenceDto {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string;
  englishTitle?: string;
  occurrences: number;
  parentOriginalTitle?: string;
  parentRomajiTitle?: string;
  parentEnglishTitle?: string;
}

export interface IntervalPreviewDto {
  againSeconds: number;
  hardSeconds: number;
  goodSeconds: number;
  easySeconds: number;
  hardIsStep?: boolean;
  goodIsStep?: boolean;
  easyIsStep?: boolean;
}

export interface StudyReadingDto {
  text: string;
  rubyText: string;
  readingIndex: number;
  formType: number;
}

export interface StudyDefinitionDto {
  index: number;
  meanings: string[];
  partsOfSpeech: string[];
}

export interface StudyExampleSentenceDto {
  sentenceId: number;
  text: string;
  wordPosition: number;
  wordLength: number;
  sourceDeck?: StudyExampleSourceDto;
  sourceParent?: StudyExampleSourceDto;
  isCustom?: boolean;
  customSource?: string;
  customText?: string;
  isIPlusOne?: boolean;
  furigana?: SentenceFurigana[] | null;
  words?: SentenceWord[] | null;
}

export interface StudyExampleSourceDto {
  deckId: number;
  originalTitle: string;
  romajiTitle?: string;
  englishTitle?: string;
  mediaType: MediaType;
}

export type StudyInterleaving = 'Mixed' | 'NewFirst' | 'ReviewsFirst';
export type StudyNewCardGathering = 'TopDeck' | 'RoundRobin' | 'CrossDeckFrequency';
export type StudyReviewFrom = 'AllTracked' | 'StudyDecksOnly';
export type StudyReviewSortOrder =
  | 'RetrievabilityAscending'
  | 'RetrievabilityDescending'
  | 'DifficultyDescending'
  | 'DifficultyAscending'
  | 'FrequencyRankAscending'
  | 'FrequencyRankDescending'
  | 'Random';
// What the question-side timer does when it expires.
// Reveal = flip to the answer; FailLearn = reveal + lock + auto-fail after a beat; Nudge = alert only.
export type TimedRevealAction = 'Reveal' | 'FailLearn' | 'Nudge';
// What the answer-side timer does when it expires.
// SoftFail = arm Again with an overridable grace; HardFail = grade Again immediately.
export type TimedAnswerAction = 'SoftFail' | 'HardFail';
export type ExampleSentencePosition = 'Hidden' | 'Back' | 'Front';

export type CardImageLayout = 'beside' | 'below' | 'background';
export type CardImagePosition = 'Front' | 'Back';
export type CardAudioAutoPlayPosition = 'Front' | 'Back' | 'Both';
export type ExampleSentenceSorting = 'Random' | 'EasiestFirst' | 'HardestFirst';
export type ExampleSentenceSource = 'StudyDecks' | 'Random';

/** "Speed Focus" timed-review preferences. Behaviour is entirely client-side; the server round-trips it. */
export interface TimedReviewSettings {
  enabled: boolean;
  showTimer: boolean;
  skipNewCards: boolean;
  revealEnabled: boolean;
  revealSeconds: number;
  revealAction: TimedRevealAction;
  answerEnabled: boolean;
  answerSeconds: number;
  answerAction: TimedAnswerAction;
  alertSound: boolean;
}

// Write-in review: what happens when the typed answer is wrong.
// Reveal = flip to the answer and suggest Again; Retry = shake the field and let the user try again or give up.
export type WriteInWrongBehavior = 'Reveal' | 'Retry';

/** "Write-in review" preferences. Behaviour is entirely client-side; the server round-trips it. */
export interface WriteInReviewSettings {
  modalitySrs: boolean;
  modalityReading: boolean;
  modalityMeaning: boolean;
  inlineInput: boolean;
  wrongBehavior: WriteInWrongBehavior;
  romajiInput: boolean;
  meaningShowReading: boolean;
  skipNewCards: boolean;
  autoAdvance: boolean;
  autoAdvanceWrong: boolean;
  autoAdvanceSeconds: number;
  sound: boolean;
  timed: boolean;
}

export interface StudyKeybinds {
  grade1: string;
  grade2: string;
  grade3: string;
  grade4: string;
  flipCard: string;
  blacklist: string;
  forget: string;
  master: string;
  suspend: string;
  bury: string;
  undo: string;
  wrapUp: string;
  pauseTimer: string;
  replayAudio: string;
  dictPrev: string;
  dictNext: string;
}

/** The tier a kanji card must reach before words written with that kanji are offered as new cards. */
export type KanjiGate = 'Off' | 'Young' | 'Mature';

export interface KanjiGateEntryDto {
  character: string;
  state: 'new' | 'learning';
  wordCount: number;
  words: string[];
}

export interface KanjiGateListDto {
  gate: KanjiGate;
  lockedWords: number;
  totalKanji: number;
  kanji: KanjiGateEntryDto[];
}

/** The tier a component word must reach before the compounds built from it are offered as new cards. */
export type ComponentGate = 'Off' | 'Young' | 'Mature';

export interface ComponentGateEntryDto {
  wordId: number;
  readingIndex: number;
  text: string;
  state: 'new' | 'learning';
  wordCount: number;
  words: string[];
}

export interface ComponentGateListDto {
  gate: ComponentGate;
  lockedWords: number;
  totalComponents: number;
  components: ComponentGateEntryDto[];
}

export interface StudySettingsDto {
  newCardsPerDay: number;
  maxReviewsPerDay: number;
  kanjiNewCardsPerDay: number;
  kanjiMaxReviewsPerDay: number;
  pauseNewCardsOverReviewLimit?: boolean;
  kanjiStudyEnabled?: boolean;
  kanjiGate?: KanjiGate;
  componentGate?: ComponentGate;
  /** A component word past this frequency rank does not lock a word; 0 lifts the limit. */
  componentGateMaxRank?: number;
  kanjiCardLayout?: KanjiCardLayoutSettings;
  kanjiReviewStyles?: KanjiReviewStyles;
  batchSize: number;
  pauseBetweenBatches: boolean;
  gradingButtons: number;
  interleaving: StudyInterleaving;
  newCardGathering: StudyNewCardGathering;
  reviewFrom: StudyReviewFrom;
  reviewSortOrder: StudyReviewSortOrder;
  showPitchAccent: boolean;
  exampleSentencePosition: ExampleSentencePosition;
  exampleSentenceSorting: ExampleSentenceSorting;
  exampleSentenceSource: ExampleSentenceSource;
  blurExampleSentence: boolean;
  cardImageLayout: CardImageLayout;
  cardImagePosition: CardImagePosition;
  blurCardImage: boolean;
  showFrequencyRank: boolean;
  showKanjiBreakdown: boolean;
  showWordComposition: boolean;
  showWordUsedIn: boolean;
  showNextInterval: boolean;
  showKeybinds: boolean;
  showElapsedTime: boolean;
  tapCardToReveal: boolean;
  enableSwipeGesture: boolean;
  swipeVibration: boolean;
  countFailedReviews: boolean;
  showCardStatus: boolean;
  showFuriganaOnFront: boolean;
  furiganaOnFrontNewOnly: boolean;
  autoPlayWord: boolean;
  autoPlaySentence: boolean;
  autoPlayWordOnFront: boolean;
  autoPlayWordOnFrontNewOnly: boolean;
  autoPlaySentenceOnFront: boolean;
  autoPlayCustomAudio: boolean;
  autoPlayCustomAudioPosition: CardAudioAutoPlayPosition;
  customAudioReplacesHeadword: boolean;
  customAudioReplacesSentence: boolean;
  /** Below the server's current version the custom-audio fields are overwritten with the current defaults. */
  audioDefaultsVersion: number;
  cardLayoutVersion: number;
  showReviewActivity: boolean;
  showReviewForecast: boolean;
  timezone: string | null;
  showConfusableReadings: boolean;
  dayBoundaryScheduling: boolean;
  loadBalancing: boolean;
  /** Per-weekday Easy Days load weights, index 0=Sunday…6=Saturday, each in [0,1]. Null = off. */
  easyDays: number[] | null;
  /** Derivation category keys treated as redundant. Empty = feature off; omitted on a save = leave unchanged. */
  derivationalRedundancyCategories?: string[] | null;
  /** Media type whose ranking replaces the global one everywhere. Omitted on a save = unchanged; 0 = back to global. */
  defaultFrequencyMediaType?: number | null;
  /** Custom frequency list whose ranking replaces the global one. Same omitted/0 rules as the media type. */
  defaultFrequencyListId?: number | null;
  /** Learning step lengths in minutes; empty = FSRS picks the first interval. Omitted on a save = unchanged. */
  learningSteps?: number[] | null;
  /** Relearning step lengths in minutes; same rules as learningSteps. */
  relearningSteps?: number[] | null;
  /** Learning cards due within this many minutes are served as due. */
  learnAheadMinutes: number;
  leechThreshold: number;
  leechAction: LeechAction;
  againBuryThreshold: number;
  timedReview: TimedReviewSettings;
  writeInReview: WriteInReviewSettings;
  keybinds: StudyKeybinds;
  // Null/absent = derive the card layout from the legacy display toggles above. Once the layout editor
  // writes an explicit layout it takes precedence and those toggles no longer drive the card display.
  cardLayout?: CardLayout | null;
  cardLayoutPresets?: CardLayoutPreset[];
}

export type LeechAction = 'Suspend' | 'NotifyOnly';

export interface DerivationCategoryDto {
  key: string;
  label: string;
  exampleBase: string;
  exampleDerived: string;
  explanation: string;
  pairCount: number;
}

export interface DerivationCategoryGroupDto {
  key: string;
  label: string;
  explanation: string;
  pairCount: number;
  categories: DerivationCategoryDto[];
}

/** Per-group marginal coverage for the viewer's own vocabulary. */
export interface DerivationPersonalSummaryDto {
  totalCoveredWords: number;
  groups: DerivationGroupPersonalDto[];
}

export interface DerivationGroupPersonalDto {
  key: string;
  enabled: boolean;
  /** Enabled: words covered thanks to this group; disabled: words enabling it would newly cover. */
  coveredWords: number;
}

/** Per-user marking for one group's preview list. Keys are (wordId << 8) | readingIndex, matching a shown row. */
export interface DerivationPersonalPairsDto {
  /** Forms already redundant under the current selection, whichever group earns them. */
  redundantKeys: number[];
  /** This group's own marginal contribution, matching its count in the personal summary. */
  addedByGroupKeys: number[];
  /** Forms in this group that already count as known, on either side of the arrow. */
  studiedKeys: number[];
}

/** One base→derived mapping in the settings-page preview list. */
export interface DerivationPairDto {
  baseWordId: number;
  baseReadingIndex: number;
  baseText: string;
  baseDefinition: string | null;
  derivedWordId: number;
  derivedReadingIndex: number;
  derivedText: string;
  derivedDefinition: string | null;
  /** The derived form's rank; 0 when unranked. */
  frequencyRank: number;
  categoryLabel: string;
  /** False on one-way pairs: the base covers the derived form but not the reverse. */
  bidirectional: boolean;
}

/** One end of a derivation link shown on the word page. */
export interface WordDerivationDto {
  wordId: number;
  readingIndex: number;
  text: string;
  rubyText: string;
  categoryKey: string;
  categoryLabel: string;
  /** True when the viewer has this category enabled, so the link currently confers knowledge; null when signed out. */
  enabled: boolean | null;
}

export interface DerivationCoverDto {
  wordId: number;
  readingIndex: number;
  text: string;
  categoryKey: string;
  categoryLabel: string;
}

export interface CardExamplesResponse {
  examples: Record<string, StudyExampleSentenceDto>;
}

export interface DueSummaryDto {
  reviewsDue: number;
  newCardsAvailable: number;
  reviewsToday: number;
  newCardsToday: number;
  reviewBudgetLeft: number;
  nextReviewAt: string | null;
  hasStudyDecks: boolean;
  /** New cards are held back until the due reviews fit the daily limit; on an interleaved summary, read it from each part. */
  newCardsPaused?: boolean;
  /** New words the kanji gate locks; absent when none. */
  lockedWords?: number;
  /** Kanji those locked words wait for. */
  lockedBehindKanji?: number;
  /** New words the component gate locks; absent when none. */
  componentLockedWords?: number;
  /** Component words those locked words wait for. */
  lockedBehindWords?: number;
  /** Kanji without a card that the gate adds to the new kanji. */
  gateKanji?: number;
  /** The decks today's new cards come from; only sent while a gate is on. */
  newCardDeckIds?: number[];
  /** Absent when false. */
  hasKanji?: boolean;
  /** The mode the counts cover; absent means Words. */
  sessionMode?: StudySessionMode;
  /** Interleaved only: each type's own counts. The totals sum them, but each type has its own review budget. */
  words?: DueSummaryDto;
  kanji?: DueSummaryDto;
}

export interface ReviewForecastDto {
  dueWithinHour: number;
  dueToday: number;
  dueTomorrow: number;
  nextReviewAt: string | null;
  dayBoundaryScheduling: boolean;
}

export interface ReviewForecast30dDto {
  days: { date: string; count: number }[];
}

export interface SessionStreakDto {
  currentStreak: number;
  longestStreak: number;
  isNewRecord: boolean;
}

export interface DeckStreakDto {
  currentStreak: number;
  longestStreak: number;
  isNewRecord: boolean;
  totalReviewDays: number;
  recentDays: { date: string; count: number }[];
}

export interface RetentionBucketDto {
  total: number;
  passed: number;
  retention: number | null;
}

export interface RetentionWindowDto {
  overall: RetentionBucketDto;
  young: RetentionBucketDto;
  mature: RetentionBucketDto;
}

export interface PeriodRetentionDto {
  period: string;
  overall: RetentionBucketDto;
  young: RetentionBucketDto;
  mature: RetentionBucketDto;
  grades: number[];
}

// The three time-window views of a per-window stats block.
export interface StatWindows<T> {
  last30: T;
  last90: T;
  all: T;
}

export interface AnswerButtonsDto {
  // Each array is indexed [again, hard, good, easy].
  learning: number[];
  young: number[];
  mature: number[];
}

export interface HourlyReviewDto {
  count: number;
  retention: RetentionBucketDto;
}

// Per-window review-time stats; bucketLabels are window-invariant (top level).
export interface ReviewTimeWindowDto {
  buckets: number[];
  averageSeconds: number | null;
  totalHours: number;
  count: number;
}

export interface ReviewTimeDto extends StatWindows<ReviewTimeWindowDto> {
  bucketLabels: string[];
}

export interface RetentionTodayDto {
  reviews: number;
  again: number;
  retention: RetentionBucketDto;
  minutes: number;
  newCards: number;
}

export interface RetentionResponseDto {
  desiredRetention: number;
  matureThresholdDays: number;
  windows: {
    last30: RetentionWindowDto;
    last90: RetentionWindowDto;
    all: RetentionWindowDto;
  };
  weekly: PeriodRetentionDto[];
  monthly: PeriodRetentionDto[];
  answerButtons: StatWindows<AnswerButtonsDto>;
  hourly: StatWindows<HourlyReviewDto[]>;
  reviewTime: ReviewTimeDto;
  today: RetentionTodayDto;
}

export interface CardStateCountsDto {
  new: number;
  learning: number;
  relearning: number;
  young: number;
  mature: number;
  suspended: number;
  mastered: number;
  blacklisted: number;
  total: number;
}

export interface DifficultyStatsDto {
  buckets: number[];
  medianPct: number | null;
  count: number;
}

export interface StabilityStatsDto {
  buckets: number[];
  bucketLabels: string[];
  medianDays: number | null;
  count: number;
}

export interface RetrievabilityStatsDto {
  buckets: number[];
  averagePct: number | null;
  estimatedKnowledge: number;
  count: number;
  masteredCount: number;
}

export interface CardStatsResponseDto {
  stateCounts: CardStateCountsDto;
  difficulty: DifficultyStatsDto;
  stability: StabilityStatsDto;
  retrievability: RetrievabilityStatsDto;
  leeches: LeechStatsDto;
}

export interface LeechStatsDto {
  threshold: number;
  active: number;
  suspended: number;
  recovered: number;
  top: LeechTopCardDto[];
}

export interface LeechTopCardDto {
  wordId: number;
  readingIndex: number;
  wordText: string;
  lapses: number;
  state: number;
}

export interface StudyHeatmapResponse {
  year: number;
  days: HeatmapDay[];
  currentStreak: number;
  longestStreak: number;
  totalReviewDays: number;
  totalReviews: number;
}

export interface HeatmapDay {
  date: string;
  reviewCount: number;
  correctCount: number;
}

export interface ReviewHistoryDto {
  card?: {
    state: FsrsState;
    stability?: number;
    difficulty?: number;
    due: string;
    lastReview?: string;
    createdAt: string;
    lapses: number;
  };
  reviews: {
    rating: FsrsRating;
    reviewDateTime: string;
    reviewDuration?: number;
  }[];
}

export interface RecentReviewDto {
  wordId: number;
  readingIndex: number;
  wordText: string;
  rating: FsrsRating;
  reviewDateTime: string;
  reviewDuration?: number;
  cardState: FsrsState;
}

export type StudySessionMode = 'Words' | 'Kanji' | 'Interleaved';

/** Back sections of the kanji study card; meanings always show. */
export interface KanjiCardLayoutSettings {
  showReadings: boolean;
  showComponents: boolean;
  showKnownWords: boolean;
  showStrokeOrder: boolean;
  showBadges: boolean;
}

export type KanjiDrawMode = 'Strict' | 'Permissive' | 'SelfGraded' | 'Paper';
export type KanjiDrawPrompt = 'Word' | 'Sentence';

/** Review styles kanji cards rotate through; the write-in behaviour options are shared with words. */
export interface KanjiReviewStyles {
  standard: boolean;
  meaning: boolean;
  reading: boolean;
  draw: boolean;
  drawMode: KanjiDrawMode;
  drawPrompt: KanjiDrawPrompt;
  drawShowInk: boolean;
  /** A new kanji is introduced before its first review. */
  learnNew: boolean;
}

export interface KanjiCardComponentDto extends KanjiComponent {
  /** The user knows the component kanji (linkCharacter); always false when linkCharacter is null. */
  known: boolean;
}

/** The back of a kanji card. jlptLevel is the five-level value, 5 = N5. */
export interface KanjiCardContentDto {
  character: string;
  meanings: string[];
  onReadings: string[];
  kunReadings: string[];
  strokeCount: number;
  grade: number | null;
  jlptLevel: number | null;
  components: KanjiCardComponentDto[];
  nestedRadical: KanjiNestedRadical | null;
  /** Words with this kanji the user has at Young or better, grouped by the kanji's reading; at most 5 per reading. */
  knownWords: KanjiReadingWords[];
  /** Frequent words with this kanji that the user has not learned, the anchor word first; at most 3. */
  commonWords?: WordSummary[];
}

export interface StudyKanjiCardDto {
  cardType: CardType.Kanji;
  /** 0 for an unseen candidate, which becomes a card on its first review. */
  cardId: number;
  character: string;
  state: number;
  isNewCard: boolean;
  due?: string | null;
  lastReview?: string | null;
  lapses: number;
  isLeech: boolean;
  kanji: KanjiCardContentDto;
  intervalPreview?: IntervalPreviewDto;
  sourceDeckName?: string | null;
  /** The deck kanji a new card was added for as a component. */
  componentOf?: string | null;
  /** A new word the kanji gate locks until this kanji is learned. */
  neededFor?: string | null;
  cardNote?: string | null;
  dueAt?: number;
}

export interface CardStateDto {
  state: FsrsState;
  stability?: number | null;
  difficulty?: number | null;
  due: string;
  lastReview?: string | null;
  createdAt: string;
  lapses: number;
}

export interface SrsReviewResult {
  success: boolean;
  nextDue: string;
  newState: FsrsState;
  stability: number;
  difficulty: number | null;
  leechDetected: boolean;
  leechSuspended: boolean;
  autoBuried: boolean;
  isLeech: boolean;
  lapses: number;
  intervalPreview: IntervalPreviewDto;
}

export interface UndoReviewResult {
  success: boolean;
  /** True when the undone review was the card's only one. */
  cardDeleted: boolean;
}

export type KanjiStateAction =
  | 'neverForget-add'
  | 'neverForget-remove'
  | 'blacklist-add'
  | 'blacklist-remove'
  | 'suspend-add'
  | 'suspend-remove'
  | 'forget-add'
  | 'bury-add'
  | 'bury-remove'
  | 'reset-schedule'
  | 'clear-lapses';

export type KanjiBulkStateAction = Exclude<KanjiStateAction, 'forget-add' | 'bury-add' | 'bury-remove'>;

export interface SetKanjiStateResult {
  success: boolean;
}

export interface BulkSetKanjiStateResult {
  success: boolean;
  affectedCount: number;
  skippedUnknown: number;
}

export interface RecentKanjiReviewDto {
  character: string;
  rating: FsrsRating;
  reviewDateTime: string;
  reviewDuration?: number | null;
  cardState: FsrsState;
}

export interface KanjiCardListItemDto {
  cardId: number;
  character: string;
  state: FsrsState;
  due: string;
  lastReview: string | null;
  /** Days until recall falls to 90%. */
  stability: number | null;
  difficulty: number | null;
  lapses: number;
  createdAt: string;
  meanings: string[];
  grade: number | null;
  jlptLevel: number | null;
}

export type KanjiCardDateType = 'created' | 'due' | 'lastReview';
export type KanjiCardSortField = 'due' | 'lastReview' | 'stability' | 'difficulty' | 'lapses' | 'created' | 'state' | 'character';

export interface KanjiCardFilter {
  stateFilter?: FsrsState[];
  dateType?: KanjiCardDateType;
  /** yyyy-MM-dd, in the user's study timezone. */
  dateFrom?: string;
  dateTo?: string;
  minLapses?: number;
  maxLapses?: number;
}

export interface KanjiCardListQuery extends KanjiCardFilter {
  sortBy?: KanjiCardSortField;
  sortOrder?: SortOrder;
  search?: string;
  offset?: number;
  limit?: number;
}

export type KanjiMassAction = 'change-state' | 'push-due' | 'reset-schedule' | 'restore-state' | 'clear-lapses';

export interface KanjiMassActionRequest extends KanjiCardFilter {
  action: KanjiMassAction;
  /** change-state only: Learning, Blacklisted, Mastered or Suspended. */
  targetState?: FsrsState;
  /** push-due only, -365 to 365. */
  pushDays?: number;
  staggerBatchSize?: number;
  offset?: number;
  limit?: number;
}

export interface KanjiMassActionResult {
  success: boolean;
  affectedCount: number;
}

export interface KanjiLeechTopCardDto {
  character: string;
  lapses: number;
  state: FsrsState;
}

export type KanjiCardStatsResponseDto = Omit<CardStatsResponseDto, 'leeches'> & {
  leeches: Omit<LeechStatsDto, 'top'> & { top: KanjiLeechTopCardDto[] };
  /** Matches the cards the due chip of the kanji card list shows. */
  dueCount: number;
};

export interface ArchivedKanjiCardDto {
  character: string;
  meanings: string[];
  archivedAt: string;
  reason: CardArchiveReason;
  state: FsrsState;
  reviewCount: number;
  firstReview: string | null;
  lastReview: string | null;
  lapses: number;
  historyTruncated: boolean;
}

export type ArchivedKanjiLookupDto =
  | { found: false }
  | { found: true; character: string; archivedAt: string; reason: CardArchiveReason; reviewCount: number; state: FsrsState; historyTruncated: boolean };

export interface KanjiRestoreOutcome {
  character: string;
  restored: boolean;
  reviewsRestored: number;
  historyTruncated: boolean;
  error: string | null;
}

export interface RestoreArchivedKanjiRequest {
  characters?: string[];
  /** Restores every archived kanji (up to 2,000 per call), optionally narrowed by reason. */
  all?: boolean;
  reason?: CardArchiveReason;
}

export interface RestoreArchivedKanjiResult {
  restored: number;
  skipped: number;
  /** Left over after an `all` restore hit the per-call cap. */
  remaining: number;
  results: KanjiRestoreOutcome[];
}

export interface ForgetArchivedKanjiRequest {
  /** Empty means every archived kanji, optionally narrowed by reason. */
  characters?: string[];
  reason?: CardArchiveReason;
}

export interface DeckKanjiItemDto {
  character: string;
  meanings: string[];
  grade: number | null;
  jlptLevel: number | null;
  frequencyRank: number | null;
  /** Occurrences in the deck's media; null for every source but media. */
  occurrences: number | null;
  status: KanjiDeckStatus;
  /** The user's kanji card state; null without a card. */
  state: FsrsState | null;
  /** The deck kanji this one was added for as a component. */
  componentOf?: string | null;
}

export type KanjiDeckStatus = 'new' | 'learning' | 'young' | 'mature' | 'mastered' | 'suspended' | 'blacklisted';

export interface DeckKanjiQuery {
  offset?: number;
  limit?: number;
  search?: string;
  sortBy?: string;
  sortOrder?: SortOrder;
  /** Comma-separated KanjiDeckStatus values. */
  status?: string;
  /** Comma-separated JLPT levels, 5 = N5. */
  jlpt?: string;
  jouyou?: 'only' | 'exclude';
}

export interface DeckKanjiPageDto {
  /** Kanji matching the search and filters. */
  total: number;
  deckTotal: number;
  offset: number;
  kanji: DeckKanjiItemDto[];
}

export interface MediaDeckKanjiDto {
  deck: Deck;
  parentDeck: Deck | null;
  page: DeckKanjiPageDto;
}

export interface KanjiListDeckMembershipDto {
  userStudyDeckId: number;
  name: string;
  contains: boolean;
}

export interface BatchAddDeckKanjiResult {
  added: number;
  skipped: number;
  unknown: number;
}

export interface KanjiDeckPreviewCount {
  total: number;
  /** Kanji the deck would still offer as new, components included. */
  unlearned: number;
  /** Of unlearned, the component kanji from outside the deck's source. */
  components: number;
}

export interface AddStudyDeckRequest {
  deckType: StudyDeckType;
  name?: string;
  description?: string;
  deckId?: number;
  downloadType?: number;
  order?: number;
  minFrequency?: number;
  maxFrequency?: number;
  targetPercentage?: number;
  startFromKnown?: boolean;
  minOccurrences?: number;
  maxOccurrences?: number;
  excludeKana?: boolean;
  minGlobalFrequency?: number;
  maxGlobalFrequency?: number;
  posFilter?: string;
  frequencyMediaType?: MediaType;
  frequencyListId?: number;
  groupKind?: MediaGroupKind;
  groupId?: number;
  groupMediaTypes?: MediaType[];
  groupExcludedDeckIds?: number[];
  kanjiOrder?: KanjiDeckOrder;
  kanjiSource?: KanjiDeckSource;
  kanjiRangeFrom?: number;
  kanjiRangeTo?: number;
  kanjiIncludeRare?: boolean;
  kanjiIncludeComponents?: boolean;
  kanjiSourceDeckIds?: number[];
  /** List decks only: initial kanji, added like the batch-add endpoint. */
  kanjiCharacters?: string[];
  /** List decks only: every kanji in this text is added after kanjiCharacters. */
  kanjiText?: string;
}

export interface BatchAddStudyDecksRequest {
  deckIds: number[];
  downloadType: number;
  minOccurrences: number;
  deactivateOthers: boolean;
  addToTop: boolean;
}

export interface BatchAddStudyDecksResult {
  added: number[];
  skipped: number[];
  notFound: number[];
  stoppedAtCap: boolean;
  limit: number;
}

export interface UpdateStudyDeckRequest {
  name?: string;
  description?: string;
  downloadType?: number;
  order?: number;
  minFrequency?: number;
  maxFrequency?: number;
  targetPercentage?: number;
  startFromKnown?: boolean;
  minOccurrences?: number;
  maxOccurrences?: number;
  excludeKana?: boolean;
  minGlobalFrequency?: number;
  maxGlobalFrequency?: number;
  posFilter?: string;
  frequencyMediaType?: MediaType;
  frequencyListId?: number;
  groupMediaTypes?: MediaType[];
  groupExcludedDeckIds?: number[];
  /** Kanji decks: an omitted field keeps its stored value. */
  kanjiOrder?: KanjiDeckOrder;
  kanjiSource?: KanjiDeckSource;
  kanjiRangeFrom?: number;
  kanjiRangeTo?: number;
  kanjiIncludeRare?: boolean;
  kanjiIncludeComponents?: boolean;
  /** Replaces the media decks; omitted keeps them. */
  kanjiSourceDeckIds?: number[];
}

export interface CorpusSnippet {
  html: string;
  text: string;
  deckId: number;
  deckTitle: string;
  parentTitle: string | null;
  mediaType: MediaType;
  difficulty: number;
  releaseYear: number;
}

export interface CorpusMediaBreakdown {
  mediaType: MediaType;
  deckCount: number;
  totalCharacters: number;
  occurrences: number;
  hitsPerMillion: number;
  percentage: number;
}

export interface CorpusTrendPoint {
  year: number;
  occurrences: number;
  totalCharsInYear: number;
  percentage: number;
}

export interface CorpusDifficultyBucket {
  bucketMin: number;
  bucketMax: number;
  deckCount: number;
}

export interface CorpusTopDeck {
  deckId: number;
  title: string;
  parentTitle: string | null;
  mediaType: MediaType;
  occurrences: number;
  perMillion: number;
}

export interface CorpusTermResult {
  term: string;
  excludedTerms: string[];
  totalOccurrences: number;
  matchingDecks: number;
  hitsPerMillion: number;
  worksMatched: number;
  worksTotal: number;
  workRangePercentage: number;
  dispersion: number;
  snippets: CorpusSnippet[];
  mediaBreakdown: CorpusMediaBreakdown[];
  trends: CorpusTrendPoint[];
  difficultyDistribution: CorpusDifficultyBucket[];
  topDecks: CorpusTopDeck[];
  dialogueWeightedAvg: number;
}

export interface CorpusStats {
  totalDecks: number;
  totalCharacters: number;
  decksWithRawText: number;
  totalWorks: number;
}

export interface CorpusFilteredScope {
  hasFilters: boolean;
  decks: number;
  works: number;
  characters: number;
}

export interface CorpusSearchResponse {
  results: CorpusTermResult[];
  corpusStats: CorpusStats;
  filteredScope: CorpusFilteredScope;
}

export interface CorpusCoOccurrence {
  termA: string;
  termB: string;
  sharedDecks: number;
}

export type CardMediaKind = 'image' | 'audio';

export interface CardMediaDto {
  kind: CardMediaKind;
  url: string;
  contentType: string;
  fileSizeBytes: number;
  createdAt: string;
  inherited: boolean;
  sourceReadingIndex: number;
}

export interface CardMediaQuotaDto {
  usedBytes: number;
  maxBytes: number;
}

export interface CardMediaUploadResponse {
  media: CardMediaDto;
  quota: CardMediaQuotaDto;
}

export interface CardMediaEntry {
  wordId: number;
  readingIndex: number;
  image: CardMediaDto | null;
  audio: CardMediaDto | null;
}

export interface CardMediaBatchResponse {
  items: CardMediaEntry[];
}

export interface CardMediaManageFile {
  url: string;
  fileSizeBytes: number;
  createdAt: string;
  contentType: string;
}

export interface CardMediaManageItem {
  wordId: number;
  readingIndex: number;
  wordText: string;
  totalBytes: number;
  image: CardMediaManageFile | null;
  audio: CardMediaManageFile | null;
}

export interface CardMediaManageSummary {
  totalForms: number;
  imageCount: number;
  imageBytes: number;
  audioCount: number;
  audioBytes: number;
  usedBytes: number;
  maxBytes: number;
}

export interface CardMediaManageResponse {
  items: CardMediaManageItem[];
  page: number;
  pageSize: number;
  totalForms: number;
  summary: CardMediaManageSummary;
}

export type CardMediaSort = 'size' | 'date_desc' | 'date_asc';
export type CardMediaKindFilter = 'all' | 'image' | 'audio';

export interface CardMediaDeleteTarget {
  wordId: number;
  readingIndex: number;
  kind: CardMediaKind;
}

export interface CardMediaDeleteBatchResponse {
  deleted: number;
  quota: CardMediaQuotaDto;
}

export type CardBlockType =
  | 'cardStatus'
  | 'headword'
  | 'cardNote'
  | 'cardImage'
  | 'exampleSentence'
  | 'confusableReadings'
  | 'frequencyRank'
  | 'etymology'
  | 'definitions'
  | 'customMeaning'
  | 'pitchAccent'
  | 'kanjiBreakdown'
  | 'wordComposition'
  | 'wordUsedIn'
  | 'deckOccurrences'
  | 'divider';

export type HeadwordFurigana = 'hidden' | 'shown' | 'newOnly' | 'afterFlip';

export type CardTextSize = 'small' | 'medium' | 'large';

export interface HeadwordBlockOptions {
  furigana: HeadwordFurigana;
  showAudioButton: boolean;
  size: CardTextSize;
}

export type ExampleSentenceBlockFurigana = SentenceFuriganaMode | 'inherit';

export interface ExampleSentenceBlockOptions {
  blur: boolean;
  showSource: boolean;
  showActions: boolean;
  unblurOnFlip: boolean;
  size: CardTextSize;
  furigana: ExampleSentenceBlockFurigana;
}

export interface FrequencyRankBlockOptions {
  onlyAfterFlip: boolean;
}

export interface DefinitionsBlockOptions {
  maxDefinitions: number | null;
  size: CardTextSize;
  spoiler: boolean;
  hideCrossReferences: boolean;
}

export interface CustomMeaningBlockOptions {
  size: CardTextSize;
  spoiler: boolean;
}

export interface CardNoteBlockOptions {
  size: CardTextSize;
  spoiler: boolean;
}

export interface EtymologyBlockOptions {
  spoiler: boolean;
}

export interface ConfusableReadingsBlockOptions {
  spoiler: boolean;
}

export interface PitchAccentBlockOptions {
  hideHeading: boolean;
  spoiler: boolean;
  besideAnswer: boolean;
}

export interface KanjiBreakdownBlockOptions {
  hideHeading: boolean;
  spoiler: boolean;
  besideAnswer: boolean;
}

export interface WordCompositionBlockOptions {
  hideHeading: boolean;
  spoiler: boolean;
  besideAnswer: boolean;
}

export interface WordUsedInBlockOptions {
  hideHeading: boolean;
  spoiler: boolean;
  besideAnswer: boolean;
}

export interface DeckOccurrencesBlockOptions {
  collapsed: boolean;
}

export interface CardImageBlockOptions {
  layout: CardImageLayout;
  blur: boolean;
  showEditButton: boolean;
}

export interface DividerBlockOptions {
  style: 'line' | 'space';
  label?: string;
}

export type CardBlockOptions = Partial<
  HeadwordBlockOptions &
    ExampleSentenceBlockOptions &
    FrequencyRankBlockOptions &
    DefinitionsBlockOptions &
    CustomMeaningBlockOptions &
    CardNoteBlockOptions &
    EtymologyBlockOptions &
    ConfusableReadingsBlockOptions &
    PitchAccentBlockOptions &
    KanjiBreakdownBlockOptions &
    WordCompositionBlockOptions &
    WordUsedInBlockOptions &
    DeckOccurrencesBlockOptions &
    CardImageBlockOptions &
    DividerBlockOptions
>;

export interface CardLayoutBlock {
  id: string;
  type: CardBlockType;
  options?: CardBlockOptions;
}

export interface CardLayout {
  version: 1;
  front: CardLayoutBlock[];
  back: CardLayoutBlock[];
}

export interface CardLayoutPreset {
  name: string;
  layout: CardLayout;
}

export interface JitenPlusLimitPair {
  free: number;
  plus: number;
}

export interface JitenPlusPricingInfo {
  lifetimeWindowEnd: string;
  lifetimeAvailable: boolean;
  prices: { monthlyCents: number; yearlyCents: number; lifetimeCents: number };
  renewalTerms: { monthly: string; yearly: string };
  cardMediaStorage: { trialBytes: number; fullBytes: number };
  limits: {
    studyDecks: JitenPlusLimitPair;
    studyDeckWords: JitenPlusLimitPair;
    importWords: JitenPlusLimitPair;
    activeMediaRequests: JitenPlusLimitPair;
    customSentencesPerWord: JitenPlusLimitPair;
    communityLists: JitenPlusLimitPair;
    communityListItems: JitenPlusLimitPair;
  };
}

export interface SiteUpdate {
  id: number;
  title: string;
  bodyMarkdown: string;
  publishedAt: string;
  updatedAt?: string | null;
}

export interface AdminSiteUpdate {
  id: number;
  title: string;
  bodyMarkdown: string;
  notificationTeaser?: string | null;
  createdAt: string;
  updatedAt?: string | null;
  publishedAt?: string | null;
  notifiedAt?: string | null;
}

export interface PollOption {
  id: number;
  text: string;
  sortOrder: number;
  /** Null until results are visible to the caller. */
  voteCount: number | null;
}

export interface Poll {
  id: number;
  question: string;
  descriptionMarkdown?: string | null;
  maxSelections: number;
  publishedAt?: string | null;
  closesAt?: string | null;
  isClosed: boolean;
  myOptionIds: number[];
  resultsVisible: boolean;
  totalVoters: number | null;
  options: PollOption[];
}

export interface AdminPollOption {
  id: number;
  text: string;
  sortOrder: number;
  voteCount: number;
}

export interface AdminPoll {
  id: number;
  question: string;
  descriptionMarkdown?: string | null;
  maxSelections: number;
  createdAt: string;
  updatedAt?: string | null;
  publishedAt?: string | null;
  closesAt?: string | null;
  closedAt?: string | null;
  isClosed: boolean;
  totalVoters: number;
  options: AdminPollOption[];
}

export type JourneyGranularity = 'weekly' | 'monthly';

export interface GrowthPoint {
  date: string;
  knownWords: number;
  knownWordsCombined: number;
  priorKnownWords?: number;
}

export interface JourneyPoint extends GrowthPoint {
  coverage: number;
  combinedCoverage: number;
  uniqueCoverage: number;
  combinedUniqueCoverage: number;
  priorCoverage?: number;
  priorUniqueCoverage?: number;
}

export interface JourneyMilestone {
  threshold: number;
  reachedAt: string;
  unique: boolean;
}

export interface CoverageJourney {
  deckId: number;
  granularity: JourneyGranularity;
  points: JourneyPoint[];
  milestones: JourneyMilestone[];
  startDate: string | null;
  startCoverage: number;
  currentCoverage: number;
  startUniqueCoverage: number;
  currentUniqueCoverage: number;
  hasEnoughHistory: boolean;
  asOf: string | null;
}

export interface KnowledgeGrowth {
  granularity: JourneyGranularity;
  points: GrowthPoint[];
  hasEnoughHistory: boolean;
  recentGain: number;
}

export interface ResolvedWord {
  word: string;
  reading: string;
  wordId: number;
  readingIndex: number;
  forms: string[];
}

export interface ResolveWordsResponse {
  resolved: ResolvedWord[];
}

export interface ImportExampleSentenceItem {
  index: number;
  wordId: number;
  readingIndex: number;
  text: string;
  source?: string;
}

export type ImportExampleSentenceStatus = 'ok' | 'duplicate' | 'limit_reached' | 'no_marker' | 'too_long' | 'invalid';

export interface ImportExampleSentenceResult {
  index: number;
  status: ImportExampleSentenceStatus;
  userExampleSentenceId?: number;
}

export interface ImportExampleSentencesResponse {
  results: ImportExampleSentenceResult[];
  limitPerWord: number;
}

export interface CardMediaBatchEntry {
  kind: 'image' | 'audio';
  url: string;
  contentType: string;
  fileSizeBytes: number;
  createdAt: string;
  inherited: boolean;
  sourceReadingIndex: number;
}

export interface CardMediaBatchItem {
  wordId: number;
  readingIndex: number;
  image: CardMediaBatchEntry | null;
  audio: CardMediaBatchEntry | null;
}

export interface CardMediaBatchResponse {
  items: CardMediaBatchItem[];
}

export type CardMediaImportStatus = 'ok' | 'conflict' | 'invalid' | 'too_large' | 'quota_exceeded' | 'not_tracked' | 'upload_failed';

export interface CardMediaImportResult {
  index: number;
  status: CardMediaImportStatus;
  kind?: 'image' | 'audio';
  storedBytes?: number;
}

export interface CardMediaImportResponse {
  results: CardMediaImportResult[];
  usedBytes: number;
  maxBytes: number;
}

export interface WatchInfo {
  deckId: number;
  parentDeckId: number | null;
  videoId: string;
  runtimeSeconds: number | null;
  cueCount: number;
}

export interface WatchCue {
  index: number;
  start: number;
  end: number;
  text: string;
  /** [wordId, readingIndex, start, length, conjugationIndex] per token; the last is -1 when unconjugated */
  tokens: number[][];
}

export interface WatchWord {
  wordId: number;
  readingIndex: number;
  spelling: string;
  reading: string;
  frequencyRank: number | null;
  knownStates: KnownState[];
}

export interface WatchWindow {
  cueCount: number;
  lines: WatchCue[];
  words: Record<string, WatchWord>;
  /** Conjugation chains the tokens index into, innermost first */
  conjugations: string[][];
}

export interface WatchTimeline {
  totalMs: number;
  counts: number[];
  /** Start (ms) of the first line with unknown words in each bucket; -1 when the bucket has none */
  starts: number[];
  unknownWords: number;
}

export interface SentenceSegment {
  index: number;
  /** 1-based positions of the first and last part; both 0 when the segment is a slice of one text. */
  firstPart: number;
  lastPart: number;
  title?: string | null;
  total: number;
  readable: number;
  oneUnknown: number;
  twoUnknown: number;
}

export interface SentenceSegmentBar {
  label: string;
  tooltipTitle: string;
  total: number;
  readable: number;
  oneUnknown: number;
  twoUnknown: number;
}

export interface SentenceLearnStep {
  word: WordSummary;
  unlocked: number;
  readableAfter: number;
}

export interface SentenceProjectionPoint {
  words: number;
  greedy: number;
  byFrequency: number;
}

export interface SentenceMilestone {
  percent: number;
  words: number | null;
}

export interface DeckSentenceStats {
  hasData: boolean;
  total: number;
  readable: number;
  oneUnknown: number;
  twoUnknown: number;
  threeOrMoreUnknown: number;
  unknownWords: number;
  profiledParts: number;
  totalParts: number;
  segmentsArePart: boolean;
  segments: SentenceSegment[];
  learnNext: SentenceLearnStep[];
  projection: SentenceProjectionPoint[];
  milestones: SentenceMilestone[];
}

export interface DeckIPlusOneSentence {
  sentence: ExampleSentence;
  word: WordSummary;
  wordSentences: number;
}

export interface DeckIPlusOneSentencesResponse {
  sentences: DeckIPlusOneSentence[];
  total: number;
  checked: number;
}

export interface CommunityListProfile {
  written: CommunityListSummary[];
  /** Null when the owner keeps the lists they favourited to themselves. */
  favourited: CommunityListSummary[] | null;
}

export interface CommunityListSummary {
  listId: number;
  slug: string;
  name: string;
  description: string | null;
  ownerDisplayName: string | null;
  canOpenOwnerProfile: boolean;
  genres: Genre[];
  tags: Tag[];
  favouriteCount: number;
  itemCount: number;
  updatedAt: string;
  publishedAt: string | null;
  previewCoverNames: string[];
  isFavourited: boolean;
  isOwner: boolean;
  /** Only sent to the owner and admins. */
  status: CommunityListStatus | null;
}

export interface CommunityListCoverageSummary {
  /** Viewer's mature coverage of every item, highest first. */
  values: number[];
  /** Null when the viewer has no coverage on any item. */
  easiest: { deckId: number; originalTitle: string; romajiTitle: string | null; englishTitle: string | null; coverage: number } | null;
}

export interface CommunityListItem {
  /** 1-based rank in curator order, whatever order the page is sorted in. */
  position: number;
  note: string | null;
  /** Titles of the Jiten media the note links to. */
  noteDecks: LinkedDeck[];
  deck: Deck;
}

export interface LinkedDeck {
  deckId: number;
  originalTitle: string;
  romajiTitle: string | null;
  englishTitle: string | null;
}

export interface CommunityListDetail extends CommunityListSummary {
  canEdit: boolean;
  /** Titles of the Jiten media the description links to. */
  descriptionDecks: LinkedDeck[];
  coverage: CommunityListCoverageSummary | null;
  statusCounts: { status: DeckStatus; count: number }[] | null;
  items: PaginatedResponse<CommunityListItem[]>;
}

export interface CommunityListQuota {
  maxLists: number;
  maxItems: number;
  fullMaxLists: number;
  fullMaxItems: number;
  maxGenres: number;
  maxTags: number;
  listCount: number;
  canCreate: boolean;
}

export interface CommunityListMembership {
  listId: number;
  slug: string;
  name: string;
  status: CommunityListStatus;
  itemCount: number;
  /** How many of the asked titles the list already holds. */
  contained: number;
}

export interface CommunityListEditItem {
  deckId: number;
  note: string | null;
  originalTitle: string;
  romajiTitle: string | null;
  englishTitle: string | null;
  mediaType: MediaType;
  coverName: string;
  genres: Genre[];
  tags: TagWithPercentage[];
}

export interface CommunityListEdit {
  listId: number;
  slug: string;
  name: string;
  description: string | null;
  status: CommunityListStatus;
  favouriteCount: number;
  genres: Genre[];
  tags: Tag[];
  items: CommunityListEditItem[];
  quota: CommunityListQuota;
}

export interface CommunityListBrowsePage extends PaginatedResponse<CommunityListSummary[]> {
  seed: number | null;
}

export interface CommunityListFacets {
  genres: Record<number, number>;
  tags: Record<number, number>;
}

export interface ForumPost {
  postId: number;
  username: string;
  avatarUrl: string;
  createdAt: string;
  /** Sanitised by the API, every link absolute. */
  html: string;
  replyToUsername: string | null;
  url: string;
}

export interface ForumThread {
  post: ForumPost;
  /** Every reply below the post, however deep, in posting order. */
  replies: ForumPost[];
}

export interface ForumDiscussion {
  status: ForumDiscussionStatus;
  topicUrl: string | null;
  replyCount: number;
  /** Latest activity first. */
  threads: ForumThread[];
  /** Cursor for the next page of threads; null once the last one is loaded. */
  nextBefore: number | null;
}
