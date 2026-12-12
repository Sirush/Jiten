import { FsrsState } from '~/types/enums';

export type AnkiRawReview = {
  ease: number;
  id: number;
  time: number;
  type: number;
  factor?: number;
};

export type KeptReview = {
  Rating: number;
  ReviewDateTime: Date;
  ReviewDuration: number;
  State?: FsrsState;
};

export type CardReviews = {
  kept: KeptReview[];
  lastReview: Date | null;
};

export type AnkiCardKind = 'suspended' | 'new' | 'learning' | 'review';

// Anki revlog types 0-2; filtered-deck, manual and rescheduled entries stay unknown.
const ANKI_REVLOG_STATE: Record<number, FsrsState> = {
  0: FsrsState.Learning,
  1: FsrsState.Review,
  2: FsrsState.Relearning,
};

const REVLOG_FILTERED = 3;

/**
 * Classifies an Anki card for import. Checking `card.type` alongside `card.queue` ensures buried
 * cards (queue -2/-3) keep their underlying state—so buried unstudied cards stay skipped as new
 * and buried learning/relearning cards aren't promoted to Review.
 */
export function classifyAnkiCard(card: { queue: number; type?: number }): AnkiCardKind {
  if (card.queue === -1) return 'suspended';
  if (card.queue === 0 || card.type === 0) return 'new';
  if (card.queue === 1 || card.queue === 3 || card.type === 1 || card.type === 3) return 'learning';
  return 'review';
}

/**
 * Filters Anki revlog rows down to real FSRS-relevant reviews (oldest first, capped at `maxReviews`).
 * Drops manual/rescheduled rows (`ease` outside 1–4) and filtered-deck cram answers with rescheduling
 * disabled (`type === 3 && factor === 0`), matching Anki's own FSRS history rules.
 */
export function filterAnkiReviews(reviews: AnkiRawReview[], maxReviews: number): CardReviews | null {
  const mapped: KeptReview[] = [];
  for (const r of reviews) {
    if (r.ease < 1 || r.ease > 4) continue;
    if (r.type === REVLOG_FILTERED && r.factor === 0) continue;
    mapped.push({
      Rating: r.ease,
      ReviewDateTime: new Date(r.id),
      ReviewDuration: r.time,
      State: ANKI_REVLOG_STATE[r.type],
    });
  }

  if (mapped.length === 0) return null;

  mapped.sort((a, b) => a.ReviewDateTime.getTime() - b.ReviewDateTime.getTime());
  // The window MUST start at the card's first review: the optimiser builds its first training entry at
  // deltaT 0 and the SRS replay starts from a New card, so a head-truncated history cannot be replayed.
  return {
    kept: mapped.length > maxReviews ? mapped.slice(0, maxReviews) : mapped,
    lastReview: mapped[mapped.length - 1]!.ReviewDateTime,
  };
}
