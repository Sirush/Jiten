import { afterEach, describe, expect, it, vi } from 'vitest';
import { cardMediaFileName, fetchCardMedia } from '../app/utils/cardMediaDownload';

afterEach(() => vi.unstubAllGlobals());

describe('cardMediaFileName', () => {
  it('names the file after the word and keeps the stored extension', () => {
    expect(cardMediaFileName('食べる', 1, 'https://cdn.example/u/1-0.mp3?token=a.b&expires=1')).toBe('食べる.mp3');
  });

  it('replaces characters file systems refuse', () => {
    expect(cardMediaFileName('A/B?', 1, 'https://cdn.example/x.webp')).toBe('A_B_.webp');
  });

  it('falls back to the word id, and to no extension', () => {
    expect(cardMediaFileName('', 42, 'https://cdn.example/file')).toBe('word-42');
  });
});

describe('fetchCardMedia', () => {
  it.each([
    [403, true],
    [404, false],
  ])('reports status %i as expired: %s', async (status, expired) => {
    vi.stubGlobal('fetch', vi.fn().mockResolvedValue(new Response(null, { status })));
    expect(await fetchCardMedia('https://cdn.example/a.mp3')).toEqual({ ok: false, expired });
  });

  it('reports a network failure without throwing', async () => {
    vi.stubGlobal('fetch', vi.fn().mockRejectedValue(new TypeError('Failed to fetch')));
    expect(await fetchCardMedia('https://cdn.example/a.mp3')).toEqual({ ok: false, expired: false });
  });
});
