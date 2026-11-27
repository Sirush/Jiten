import { describe, expect, it, vi } from 'vitest';
import { chunk, createCharacterLoader, recentMemo } from '../app/utils/kanjiWriting/characterLoader';

describe('createCharacterLoader', () => {
  it('fetches in chunks, maps characters without data to null and never asks twice at once', async () => {
    const loader = createCharacterLoader<string>(2);
    const fetchChunk = vi.fn(async (characters: string[]) => new Map(characters.filter((c) => c !== '三').map((c) => [c, `${c}!`])));

    await Promise.all([loader.load(['一', '二', '三'], fetchChunk), loader.load(['二', '三'], fetchChunk)]);

    expect(fetchChunk.mock.calls).toEqual([[['一', '二']], [['三']]]);
    expect(loader.get('一')).toBe('一!');
    expect(loader.get('三')).toBeNull();
    expect(loader.get('四')).toBeUndefined();

    await loader.load(['一'], fetchChunk);
    expect(fetchChunk).toHaveBeenCalledTimes(2);
  });

  it('marks a failed chunk and tries it again on the next load', async () => {
    const loader = createCharacterLoader<string>(40);
    await loader.load(['一'], () => Promise.reject(new Error('offline')));
    expect(loader.hasFailed('一')).toBe(true);
    expect(loader.get('一')).toBeUndefined();

    await loader.load(['一'], async () => new Map([['一', 'one']]));
    expect(loader.hasFailed('一')).toBe(false);
    expect(loader.get('一')).toBe('one');
  });
});

describe('recentMemo', () => {
  it('builds once per key and forgets the least recently used', () => {
    const memo = recentMemo<string, { key: string }>(2);
    const build = vi.fn((key: string) => ({ key }));
    const a = memo('a', build);
    memo('b', build);
    expect(memo('a', build)).toBe(a);
    memo('c', build);
    expect(memo('a', build)).toBe(a);
    memo('b', build);
    expect(build).toHaveBeenCalledTimes(4);
  });
});

describe('chunk', () => {
  it('splits into groups of the given size', () => {
    expect(chunk([1, 2, 3], 2)).toEqual([[1, 2], [3]]);
    expect(chunk([1, 2, 3, 4, 5], 2)).toEqual([[1, 2], [3, 4], [5]]);
    expect(chunk([], 2)).toEqual([]);
  });
});
