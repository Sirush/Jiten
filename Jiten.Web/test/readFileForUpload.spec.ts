import { describe, expect, it } from 'vitest';
import { readFileForUpload, UNREADABLE_FILE_MESSAGE } from '~/utils/readFileForUpload';

describe('readFileForUpload', () => {
  it('returns a copy with the same content and metadata', async () => {
    const original = new File(['食べる\n飲む'], 'words.csv', { type: 'text/csv', lastModified: 1234 });

    const copy = await readFileForUpload(original);

    expect(copy).not.toBe(original);
    expect(await copy.text()).toBe('食べる\n飲む');
    expect(copy.name).toBe('words.csv');
    expect(copy.type).toBe('text/csv');
    expect(copy.lastModified).toBe(1234);
  });

  it('reports a file the browser can no longer read', async () => {
    const file = new File(['x'], 'words.csv');
    file.arrayBuffer = () => Promise.reject(new DOMException('The requested file could not be read', 'NotReadableError'));

    await expect(readFileForUpload(file)).rejects.toThrow(UNREADABLE_FILE_MESSAGE);
  });
});
