import { apiErrorMessage, apiStatusCode } from '~/utils/apiErrorMessage';
import { UploadFileError } from '~/utils/readFileForUpload';

const MAX_IMPORT_FILE_BYTES = 50 * 1024 * 1024;

const FILE_TOO_LARGE_MESSAGE = 'The file is larger than 50 MB. Choose a smaller file.';

export function assertImportFileSize(file: File) {
  if (file.size > MAX_IMPORT_FILE_BYTES) throw new UploadFileError(FILE_TOO_LARGE_MESSAGE);
}

export function importErrorMessage(error: unknown): string {
  if (error instanceof UploadFileError) return error.message;

  const status = apiStatusCode(error);
  if (status === undefined && (error as Error | null)?.name === 'FetchError') return 'Could not reach the server. Check the connection and try again.';
  if (status === 413) return FILE_TOO_LARGE_MESSAGE;
  if (status !== undefined && status >= 500) return 'The server could not complete the import. Try again later.';

  return apiErrorMessage(error, 'Something went wrong. Try again.');
}
