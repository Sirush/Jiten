import { shallowRef } from 'vue';

export function chunk<T>(items: T[], size: number): T[][] {
  const chunks: T[][] = [];
  for (let i = 0; i < items.length; i += size) chunks.push(items.slice(i, i + size));
  return chunks;
}

/** One value per character, fetched in chunks; a character is never requested twice at once, and a failed chunk can be tried again. */
export function createCharacterLoader<T>(chunkSize: number) {
  /** Null once the server has nothing for the character; absent while it is not loaded. */
  const values = shallowRef(new Map<string, T | null>());
  const failed = shallowRef(new Set<string>());
  const requests = new Map<string, Promise<void>>();

  async function load(characters: string[], fetchChunk: (characters: string[]) => Promise<Map<string, T>>): Promise<void> {
    const wanted = [...new Set(characters)];
    const missing = wanted.filter((c) => !values.value.has(c) && !requests.has(c));
    if (missing.some((c) => failed.value.has(c))) failed.value = new Set([...failed.value].filter((c) => !missing.includes(c)));

    for (const group of chunk(missing, chunkSize)) {
      const request = fetchChunk(group)
        .then((found) => {
          const next = new Map(values.value);
          for (const c of group) next.set(c, found.get(c) ?? null);
          values.value = next;
        })
        .catch(() => {
          failed.value = new Set([...failed.value, ...group]);
        })
        .finally(() => group.forEach((c) => requests.delete(c)));
      for (const c of group) requests.set(c, request);
    }

    await Promise.all(wanted.flatMap((c) => requests.get(c) ?? []));
  }

  return {
    load,
    get: (character: string): T | null | undefined => values.value.get(character),
    hasFailed: (character: string): boolean => failed.value.has(character),
  };
}

/** Keeps what `build` made for the most recently used keys only. */
export function recentMemo<K, V>(capacity: number) {
  const entries = new Map<K, V>();
  return (key: K, build: (key: K) => V): V => {
    let value = entries.get(key);
    if (value === undefined) value = build(key);
    else entries.delete(key);
    entries.set(key, value);
    if (entries.size > capacity) entries.delete(entries.keys().next().value as K);
    return value;
  };
}
