import { formatWordRank } from '~/utils/frequencySource';

/** Filled by the unseen-rank plugin; null until it is known. */
export const useUnseenRank = () => useState<number | null>('unseen-rank', () => null);

/** `occurs` is for a word the page itself shows occurrences of, which the ranking may not have caught up with. */
export function useWordRankLabel() {
  const unseenRank = useUnseenRank();
  return (rank: number | null | undefined, occurs = false) => formatWordRank(rank, occurs ? null : unseenRank.value);
}
