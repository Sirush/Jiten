/** Quartiles of the non-zero day counts, linearly interpolated; [1, 2, 3] when every day is empty. */
export function heatmapQuartiles(dayCounts: number[]): [number, number, number] {
  const counts = dayCounts.filter((c) => c > 0).sort((a, b) => a - b);
  if (counts.length === 0) return [1, 2, 3];
  const quantile = (q: number) => {
    const pos = (counts.length - 1) * q;
    const base = Math.floor(pos);
    const lo = counts[base]!;
    return lo + ((counts[base + 1] ?? lo) - lo) * (pos - base);
  };
  return [quantile(0.25), quantile(0.5), quantile(0.75)];
}
