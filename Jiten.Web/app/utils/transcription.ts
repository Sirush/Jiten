import { apiStatusCode } from '~/utils/apiErrorMessage';
import { formatBytes } from '~/utils/formatBytes';
import { isRateLimited } from '~/utils/isRateLimited';
import { pluralise } from '~/utils/pluralise';

export type TranscriptionStatus = 'uploading' | 'queued' | 'running' | 'active' | 'finishing' | 'done' | 'failed';
export type TranscriptionSource = 'web' | 'mpv' | 'youtube';
export type TranscriptionFormat = 'srt' | 'vtt' | 'txt';

export interface TranscriptionItem {
  id: string;
  source: TranscriptionSource;
  externalId: string | null;
  title: string;
  channel: string | null;
  method: 'whole' | 'passive' | 'stream';
  status: TranscriptionStatus;
  audioSeconds: number;
  declaredSeconds: number;
  lineCount: number;
  createdAt: string;
  completedAt: string | null;
  failureReason: string | null;
}

export interface TranscriptionLimits {
  maxFileBytes: number;
  maxFileSeconds: number;
  partBytes: number;
  titleMaxLength: number;
  fairUseHoursPerDay: number;
}

export interface TranscriptionListResponse {
  items: TranscriptionItem[];
  hasMore: boolean;
  limits: TranscriptionLimits;
}

export interface TranscriptionStatusResponse {
  items: TranscriptionItem[];
}

export interface TranscriptionStartResponse {
  id: string;
  status: string;
  methods: string[];
  complete: boolean;
}

export const TRANSCRIPTION_FORMATS: { format: TranscriptionFormat; label: string }[] = [
  { format: 'srt', label: 'SRT' },
  { format: 'vtt', label: 'VTT' },
  { format: 'txt', label: 'Text' },
];

export interface PartRange {
  number: number;
  start: number;
  end: number;
}

export function partRanges(totalBytes: number, partBytes: number): PartRange[] {
  const ranges: PartRange[] = [];
  for (let start = 0, number = 0; start < totalBytes; start += partBytes, number++) {
    ranges.push({ number, start, end: Math.min(start + partBytes, totalBytes) });
  }
  return ranges;
}

export function titleFromFileName(fileName: string, maxLength?: number): string {
  const withoutExtension = fileName.replace(/\.[^./\\]{1,8}$/, '');
  const title = (withoutExtension || fileName).trim();
  return maxLength ? title.slice(0, maxLength) : title;
}

export function isUnfinished(status: TranscriptionStatus): boolean {
  return status !== 'done' && status !== 'failed';
}

export const POLL_MIN_MS = 4000;
export const POLL_MAX_MS = 30_000;
/** Most ids one status request may carry; the API refuses more. */
export const POLL_MAX_IDS = 50;

export type PollOutcome = 'changed' | 'unchanged' | 'rate-limited';

/** Returns to the floor on a change and backs off while nothing moves; the floor is sized for several tabs polling one account. */
export function nextPollDelay(previousMs: number, outcome: PollOutcome): number {
  if (outcome === 'changed') return POLL_MIN_MS;
  const grown = Math.round(Math.max(previousMs, POLL_MIN_MS) * (outcome === 'rate-limited' ? 2 : 1.5));
  return Math.min(POLL_MAX_MS, grown);
}

function sameProgress(a: TranscriptionItem, b: TranscriptionItem): boolean {
  return (
    a.status === b.status &&
    a.lineCount === b.lineCount &&
    a.audioSeconds === b.audioSeconds &&
    a.completedAt === b.completedAt &&
    a.failureReason === b.failureReason &&
    a.title === b.title
  );
}

/** Polled ids missing from `fresh` no longer exist on the server and are dropped; rows that were not polled stay as they are. */
export function mergeStatus(
  items: TranscriptionItem[],
  polledIds: readonly string[],
  fresh: TranscriptionItem[]
): { items: TranscriptionItem[]; changed: boolean } {
  const polled = new Set(polledIds);
  const byId = new Map(fresh.map((item) => [item.id, item]));
  let changed = false;
  const next: TranscriptionItem[] = [];
  for (const item of items) {
    if (!polled.has(item.id)) {
      next.push(item);
      continue;
    }
    const update = byId.get(item.id);
    if (!update) {
      changed = true;
      continue;
    }
    if (!sameProgress(item, update)) changed = true;
    next.push(update);
  }
  return { items: changed ? next : items, changed };
}

function decodeExtendedValue(value: string): string | null {
  try {
    return decodeURIComponent(value.trim().replace(/^"(.*)"$/, '$1')) || null;
  } catch {
    return null;
  }
}

export function filenameFromContentDisposition(header: string | null | undefined, fallback: string): string {
  if (!header) return fallback;

  const extended = /filename\*\s*=\s*[^']*'[^']*'([^;]+)/i.exec(header);
  const decoded = extended?.[1] ? decodeExtendedValue(extended[1]) : null;
  if (decoded) return decoded;

  const plain = /filename\s*=\s*(?:"((?:[^"\\]|\\.)*)"|([^;\s]+))/i.exec(header);
  const name = plain?.[1]?.replace(/\\(.)/g, '$1') ?? plain?.[2];
  return name?.trim() || fallback;
}

type TagSeverity = 'success' | 'info' | 'warn' | 'danger' | 'secondary';

const STATUS_DISPLAY: Record<TranscriptionStatus, { label: string; severity: TagSeverity; icon: string }> = {
  uploading: { label: 'Uploading', severity: 'secondary', icon: 'pi pi-upload' },
  queued: { label: 'Queued', severity: 'secondary', icon: 'pi pi-clock' },
  running: { label: 'Transcribing', severity: 'info', icon: 'pi pi-spinner' },
  active: { label: 'In progress', severity: 'info', icon: 'pi pi-play' },
  finishing: { label: 'Finishing', severity: 'info', icon: 'pi pi-spinner' },
  done: { label: 'Ready', severity: 'success', icon: 'pi pi-check' },
  failed: { label: 'Failed', severity: 'danger', icon: 'pi pi-times' },
};

export function transcriptionStatusDisplay(status: string) {
  return STATUS_DISPLAY[status as TranscriptionStatus] ?? { label: status, severity: 'secondary' as const, icon: 'pi pi-circle' };
}

export function transcriptionFailureMessage(reason: string | null): string {
  return reason === 'unreadable' ? 'The audio could not be read.' : 'The transcription failed. Upload the file again.';
}

const SOURCE_DISPLAY: Record<TranscriptionSource, { label: string; icon: string }> = {
  web: { label: 'Upload', icon: 'pi pi-upload' },
  mpv: { label: 'mpv', icon: 'pi pi-desktop' },
  youtube: { label: 'YouTube', icon: 'pi pi-youtube' },
};

export function transcriptionSourceDisplay(source: string): { label: string; icon: string } {
  return SOURCE_DISPLAY[source as TranscriptionSource] ?? { label: source, icon: 'pi pi-file' };
}

export function transcriptionSourceLabel(source: string): string {
  return transcriptionSourceDisplay(source).label;
}

function countOf(count: number, unit: string): string {
  return `${count} ${pluralise(count, unit)}`;
}

export function formatRetryAfter(seconds: number): string {
  if (seconds < 90) return 'about a minute';
  if (seconds < 3600) return `about ${countOf(Math.ceil(seconds / 60), 'minute')}`;
  return `about ${countOf(Math.ceil(seconds / 3600), 'hour')}`;
}

export function formatLengthLimit(seconds: number): string {
  const hours = seconds / 3600;
  return Number.isInteger(hours) ? countOf(hours, 'hour') : countOf(Math.round(seconds / 60), 'minute');
}

export type TranscriptionLimitCode = 'too-large' | 'too-long';

export function transcriptionLimitMessage(code: TranscriptionLimitCode, limits: TranscriptionLimits | null | undefined): string {
  if (code === 'too-large') return limits ? `The audio is larger than ${formatBytes(limits.maxFileBytes)}.` : 'The audio is too large.';
  return limits ? `The audio is longer than ${formatLengthLimit(limits.maxFileSeconds)}.` : 'The audio is too long.';
}

export interface TranscriptionRefusal {
  /** `jiten-plus` and `signed-out` come from the status code; every other code is the API's own. */
  code: string;
  message: string;
}

const LIMIT_CODES: Record<string, TranscriptionLimitCode> = {
  'too-large': 'too-large',
  'part-too-large': 'too-large',
  'too-long': 'too-long',
};

const REFUSAL_MESSAGES: Record<string, string> = {
  'too-many-waiting': 'Too many files are waiting. Upload more when some have finished.',
  'storage-full': 'The account holds the maximum number of transcriptions. Delete some to add new ones.',
  language: 'Only Japanese audio can be transcribed.',
  'method-unavailable': 'Uploads are turned off at the moment. Try again later.',
  empty: 'The file holds no audio.',
};

const UPLOAD_FAILED = 'The upload failed. Try again in a moment.';

/** Wording comes from the error code, never from the response text, so every refusal reads the same way wherever it is raised. */
export function describeTranscriptionRefusal(error: unknown, limits?: TranscriptionLimits | null): TranscriptionRefusal {
  const status = apiStatusCode(error);
  const body = (error as { data?: unknown } | null)?.data;
  const data = (body && typeof body === 'object' ? body : {}) as { error?: unknown; retryAfterSeconds?: unknown; jitenPlus?: unknown };

  if (status === 401) return { code: 'signed-out', message: 'Sign in to transcribe audio.' };
  if (status === 403 && data.jitenPlus === true) return { code: 'jiten-plus', message: 'Transcription requires Jiten+.' };

  const code = typeof data.error === 'string' ? data.error : '';
  if (code === 'fair-use') {
    const retry = typeof data.retryAfterSeconds === 'number' && data.retryAfterSeconds > 0 ? ` Try again in ${formatRetryAfter(data.retryAfterSeconds)}.` : '';
    return { code, message: `The daily fair use limit for audio is reached.${retry}` };
  }
  if (!code && isRateLimited(error)) return { code: 'rate-limited', message: 'Too many requests. Try again in a minute.' };

  const limitCode = LIMIT_CODES[code];
  if (limitCode) return { code, message: transcriptionLimitMessage(limitCode, limits) };
  return { code: code || 'failed', message: REFUSAL_MESSAGES[code] ?? UPLOAD_FAILED };
}

export function formatAudioHours(seconds: number): string {
  if (!seconds || seconds <= 0) return '-';
  if (seconds < 3600) return `${Math.max(1, Math.round(seconds / 60))} min`;
  const hours = seconds / 3600;
  return `${hours < 100 ? hours.toFixed(1) : Math.round(hours)} h`;
}

export function formatWaitSeconds(seconds: number | null | undefined): string {
  if (seconds == null) return '-';
  if (seconds < 60) return countOf(Math.max(1, Math.round(seconds)), 'second');
  return countOf(Math.round(seconds / 60), 'minute');
}
