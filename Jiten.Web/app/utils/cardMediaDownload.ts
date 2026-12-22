export type CardMediaFetch = { ok: true; blob: Blob } | { ok: false; expired: boolean };

const RESERVED_FILE_CHARS = /[<>:"/\\|?*]/g;

/** The extension comes from the signed URL's path, since the stored file keeps the one it was saved with. */
export function cardMediaFileName(wordText: string, wordId: number, url: string): string {
  const name = wordText.replace(RESERVED_FILE_CHARS, '_').trim() || `word-${wordId}`;
  const extension = url.split(/[?#]/)[0]!.match(/\.[a-z0-9]+$/i)?.[0] ?? '';
  return name + extension;
}

export async function fetchCardMedia(url: string): Promise<CardMediaFetch> {
  try {
    const res = await fetch(url, { cache: 'no-store' });
    if (!res.ok) return { ok: false, expired: res.status === 401 || res.status === 403 };
    return { ok: true, blob: await res.blob() };
  } catch {
    return { ok: false, expired: false };
  }
}
