import { shallowRef } from 'vue';
import { shuffleInPlace } from '~/utils/srsWriteIn';

/** Deals modes from a shuffled bag that refills when empty, so a batch gets each mode equally often without a fixed cycle; a card keeps its mode until reset. */
export function createModeBag<M>(enabled: () => readonly M[]) {
  const assignedModes = shallowRef(new Map<string, M>());
  let bag: M[] = [];

  const assigned = (key: string): M | undefined => assignedModes.value.get(key);

  /** `fit` adjusts a freshly drawn mode to the card before it is kept. */
  function modeOf(key: string, fit: (drawn: M) => M = (drawn) => drawn): M {
    const known = assigned(key);
    if (known !== undefined) return known;
    if (!bag.length) bag = shuffleInPlace([...enabled()]);
    const mode = fit(bag.pop()!);
    assignedModes.value.set(key, mode);
    return mode;
  }

  function reset() {
    assignedModes.value = new Map();
    bag = [];
  }

  return { assigned, modeOf, reset };
}
