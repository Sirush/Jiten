const collator = new Intl.Collator(undefined, { numeric: true, sensitivity: 'base' });

/** Numeric-aware and case-insensitive, so "ep2" sorts before "ep10". */
export function naturalCompare(a: string, b: string): number {
  return collator.compare(a, b);
}
