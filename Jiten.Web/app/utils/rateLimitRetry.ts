/** ofetch does not retry POSTs, so a bulk import honours the server's rate policy itself: five attempts, waiting out Retry-After or a growing backoff. */
export async function sendWithRateLimitRetry<T>(send: () => Promise<T>, beforeAttempt?: () => Promise<void>): Promise<T | null> {
  for (let attempt = 0; attempt < 5; attempt++) {
    if (beforeAttempt) await beforeAttempt();
    try {
      return await send();
    } catch (error) {
      const err = error as { status?: number; response?: { status?: number; headers?: Headers } };
      const status = err.status ?? err.response?.status;
      if (status !== 429 || attempt === 4) throw error;
      const retryAfter = Number(err.response?.headers?.get?.('Retry-After'));
      const delay = Number.isFinite(retryAfter) && retryAfter > 0 ? retryAfter * 1000 : 2000 * (attempt + 1);
      await new Promise((resolve) => setTimeout(resolve, delay));
    }
  }
  return null;
}
