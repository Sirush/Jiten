const MAX_PLAIN_BODY_LENGTH = 400;

/** JSON binding errors are keyed by a "$." path and read as converter internals, so those fall back to the problem title. */
function validationMessages(errors: object): string[] {
  return Object.entries(errors)
    .filter(([key]) => !key.startsWith('$'))
    .flatMap(([, messages]) => (Array.isArray(messages) ? messages : [messages]))
    .filter((message): message is string => typeof message === 'string' && message.trim().length > 0);
}

export function apiErrorMessage(error: unknown, fallback: string): string {
  const e = error as { statusCode?: number; data?: unknown } | null;
  const data = e?.data;
  if (typeof data === 'string' && data.trim() && data.length < MAX_PLAIN_BODY_LENGTH) return data;
  if (data && typeof data === 'object') {
    const body = data as { message?: unknown; error_message?: unknown; error?: unknown; detail?: unknown; title?: unknown; errors?: unknown };
    for (const field of [body.message, body.error_message, body.error, body.detail]) {
      if (typeof field === 'string' && field.trim()) return field;
    }
    if (body.errors && typeof body.errors === 'object') {
      const messages = validationMessages(body.errors);
      if (messages.length > 0) return messages.join(' ');
      if (typeof body.title === 'string' && body.title.trim()) return body.title;
    }
  }
  return fallback;
}

export function apiStatusCode(error: unknown): number | undefined {
  return (error as { statusCode?: number } | null)?.statusCode;
}
