export function usageColor(current: number, max: number): string {
  const ratio = current / max;
  if (ratio >= 0.95) return 'text-red-500 dark:text-red-400';
  if (ratio >= 0.8) return 'text-yellow-500 dark:text-yellow-400';
  return 'text-gray-500 dark:text-gray-400';
}
