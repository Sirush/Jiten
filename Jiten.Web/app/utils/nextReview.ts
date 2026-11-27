export function formatNextReview(at: string | null | undefined): string | null {
  if (!at) return null;
  const diffMs = new Date(at).getTime() - Date.now();
  if (diffMs <= 0) return 'now';
  const diffMin = Math.floor(diffMs / 60000);
  if (diffMin < 60) return `${diffMin}m`;
  const diffHr = Math.floor(diffMin / 60);
  if (diffHr < 24) return `${diffHr}h ${diffMin % 60}m`;
  return `${Math.floor(diffHr / 24)}d ${diffHr % 24}h`;
}
