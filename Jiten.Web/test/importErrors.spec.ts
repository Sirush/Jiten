import { describe, expect, it } from 'vitest';
import { assertImportFileSize, importErrorMessage } from '~/utils/importErrors';

function thrownBy(run: () => void): unknown {
  try {
    run();
  } catch (error) {
    return error;
  }
  throw new Error('expected a throw');
}

function fileOfSize(size: number): File {
  const file = new File(['x'], 'words.csv');
  Object.defineProperty(file, 'size', { value: size });
  return file;
}

describe('importErrorMessage', () => {
  it('names the size limit and accepts a file exactly at it', () => {
    const limit = 50 * 1024 * 1024;
    expect(() => assertImportFileSize(fileOfSize(limit))).not.toThrow();
    expect(importErrorMessage(thrownBy(() => assertImportFileSize(fileOfSize(limit + 1))))).toContain('50 MB');
  });

  it('hides the request details when there was no response', () => {
    const error = Object.assign(new Error('[POST] "https://api.jiten.moe/preview": <no response> Failed to fetch'), { name: 'FetchError' });
    expect(importErrorMessage(error)).toBe('Could not reach the server. Check the connection and try again.');
  });

  it('keeps the message the API wrote', () => {
    expect(importErrorMessage({ statusCode: 400, data: 'No words found in this file.' })).toBe('No words found in this file.');
  });

  it('ignores the body of a server or proxy error', () => {
    expect(importErrorMessage({ statusCode: 502, data: 'Bad Gateway' })).toBe('The server could not complete the import. Try again later.');
  });

  it('never shows an object or an internal error', () => {
    expect(importErrorMessage({ statusCode: 400, data: { title: 'Bad Request' } })).toBe('Something went wrong. Try again.');
    expect(importErrorMessage(new TypeError('x is undefined'))).toBe('Something went wrong. Try again.');
  });
});
