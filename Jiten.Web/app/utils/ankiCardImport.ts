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
const JITEN_ID_COMMENT = /<!--\s*jiten:(\d+):(\d+)\s*-->/i;

/**
 * Reads an embedded `<!-- jiten:wordId:readingIndex -->` marker from an Anki note's fields.
 * Server-side import validates the ID against the card's current word.
 */
export function extractJitenWordId(fields: Record<string, { value?: string } | undefined> | null | undefined): { wordId: number; readingIndex: number } | null {
  if (!fields) return null;
  for (const entry of Object.values(fields)) {
    const raw = entry?.value;
    if (!raw) continue;
    const match = JITEN_ID_COMMENT.exec(raw);
    if (!match) continue;
    const wordId = Number(match[1]);
    const readingIndex = Number(match[2]);
    if (wordId > 0 && readingIndex >= 0 && readingIndex <= 255) {
      return { wordId, readingIndex };
    }
  }
  return null;
}

export type AnkiDedupeCard = {
  Card: {
    Word: string;
    Reading?: string;
    WordId?: number;
    ReadingIndex?: number;
  };
};

/**
 * Deduplicates Anki import payloads in original order before chunked upload. Cards with an
 * embedded ID deduplicate by `(WordId, ReadingIndex, Word, Reading)` so homographs with distinct
 * IDs survive and differently edited cards sharing a stale ID both reach server-side validation;
 * cards without an ID are skipped when the same `(Word, Reading)` was already kept.
 */
export function dedupeAnkiPayloads<T extends AnkiDedupeCard>(payloads: T[]): T[] {
  const seenIds = new Set<string>();
  const seenText = new Set<string>();
  const kept: T[] = [];

  for (const payload of payloads) {
    const textKey = `${payload.Card.Word} ${payload.Card.Reading || ''}`;
    if (payload.Card.WordId !== undefined && payload.Card.ReadingIndex !== undefined) {
      const idKey = `${payload.Card.WordId}:${payload.Card.ReadingIndex}:${textKey}`;
      if (seenIds.has(idKey)) continue;
      seenIds.add(idKey);
      seenText.add(textKey);
      kept.push(payload);
    } else {
      if (seenText.has(textKey)) continue;
      seenText.add(textKey);
      kept.push(payload);
    }
  }

  return kept;
}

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

export const ankiCandidateKey = (word: string, reading: string) => `${word} ${reading}`;
