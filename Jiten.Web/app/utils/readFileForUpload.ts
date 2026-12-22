export const UNREADABLE_FILE_MESSAGE = 'Could not read the file. Try it again, or save a copy to this device first.';

/** Uploads must send this in-memory copy: a file that changed or became unavailable after selection otherwise fails as a generic "Failed to fetch". */
export async function readFileForUpload(file: File): Promise<File> {
  let bytes: ArrayBuffer;
  try {
    bytes = await file.arrayBuffer();
  } catch (cause) {
    throw new Error(UNREADABLE_FILE_MESSAGE, { cause });
  }
  return new File([bytes], file.name, { type: file.type, lastModified: file.lastModified });
}
