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

export function isGuestCheckRequired(error: unknown): boolean {
  const data = (error as { data?: unknown } | null)?.data;
  return apiStatusCode(error) === 403 && (data as { guestCheck?: boolean } | null)?.guestCheck === true;
}

/** Reads the JSON body of a failed request that asked for a file, whose error data arrives as a Blob. */
export async function withParsedBlobBody(error: unknown): Promise<unknown> {
  const e = error as { data?: unknown } | null;
  if (!(e?.data instanceof Blob)) return error;
  const text = (await e.data.text()).trim();
  let data: unknown;
  try {
    data = JSON.parse(text);
  } catch {
    data = text;
  }
  return { statusCode: apiStatusCode(error), data };
}

export function apiStatusCode(error: unknown): number | undefined {
  return (error as { statusCode?: number } | null)?.statusCode;
}
