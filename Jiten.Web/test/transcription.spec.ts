import { describe, expect, it } from 'vitest';
import {
  describeTranscriptionRefusal,
  filenameFromContentDisposition,
  formatAudioHours,
  formatLengthLimit,
  formatRetryAfter,
  formatWaitSeconds,
  isUnfinished,
  mergeStatus,
  nextPollDelay,
  partRanges,
  POLL_MAX_MS,
  POLL_MIN_MS,
  titleFromFileName,
  transcriptionFailureMessage,
  transcriptionSourceDisplay,
  transcriptionSourceLabel,
  transcriptionStatusDisplay,
  type TranscriptionItem,
  type TranscriptionLimits,
} from '~/utils/transcription';
import { audioPreparationMessage, createBlobSink } from '~/utils/transcriptionAudio';

const LIMITS: TranscriptionLimits = {
  maxFileBytes: 300 * 1024 * 1024,
  maxFileSeconds: 6 * 3600,
  partBytes: 8 * 1024 * 1024,
  titleMaxLength: 300,
  fairUseHoursPerDay: 100,
};

function item(id: string, overrides: Partial<TranscriptionItem> = {}): TranscriptionItem {
  return {
    id,
    source: 'web',
    externalId: null,
    title: id,
    channel: null,
    method: 'whole',
    status: 'queued',
    audioSeconds: 0,
    declaredSeconds: 60,
    lineCount: 0,
    createdAt: '2026-12-05T10:00:00Z',
    completedAt: null,
    failureReason: null,
    ...overrides,
  };
}

describe('partRanges', () => {
  it('cuts a file into parts that cover it exactly once', () => {
    expect(partRanges(10, 4)).toEqual([
      { number: 0, start: 0, end: 4 },
      { number: 1, start: 4, end: 8 },
      { number: 2, start: 8, end: 10 },
    ]);
  });

  it('gives one part to a file that fits and none to an empty one', () => {
    expect(partRanges(4, 4)).toEqual([{ number: 0, start: 0, end: 4 }]);
    expect(partRanges(0, 4)).toEqual([]);
  });

  it('uses the part size the server sends', () => {
    const ranges = partRanges(20 * 1024 * 1024, LIMITS.partBytes);
    expect(ranges.map((range) => range.end - range.start)).toEqual([8 * 1024 * 1024, 8 * 1024 * 1024, 4 * 1024 * 1024]);
    expect(ranges.map((range) => range.number)).toEqual([0, 1, 2]);
  });
});

describe('titleFromFileName', () => {
  it('drops the extension only', () => {
    expect(titleFromFileName('Episode 01.mkv')).toBe('Episode 01');
    expect(titleFromFileName('show.s01e02.720p.mp4')).toBe('show.s01e02.720p');
    expect(titleFromFileName('第1話.m4a')).toBe('第1話');
  });

  it('keeps a name that is only an extension or has none', () => {
    expect(titleFromFileName('.opus')).toBe('.opus');
    expect(titleFromFileName('recording')).toBe('recording');
  });

  it('caps the length at the server limit, and only once it is known', () => {
    expect(titleFromFileName(`${'a'.repeat(400)}.mp3`, LIMITS.titleMaxLength)).toHaveLength(300);
    expect(titleFromFileName(`${'a'.repeat(400)}.mp3`)).toHaveLength(400);
  });
});

describe('status wording', () => {
  it('names every status the API sends', () => {
    expect(transcriptionStatusDisplay('running').label).toBe('Transcribing');
    expect(transcriptionStatusDisplay('done').label).toBe('Ready');
    expect(transcriptionStatusDisplay('queued').label).toBe('Queued');
    expect(transcriptionStatusDisplay('uploading').label).toBe('Uploading');
    expect(transcriptionStatusDisplay('active').label).toBe('In progress');
    expect(transcriptionStatusDisplay('finishing').label).toBe('Finishing');
    expect(transcriptionStatusDisplay('failed').severity).toBe('danger');
  });

  it('falls back to the raw value for an unknown status', () => {
    expect(transcriptionStatusDisplay('paused').label).toBe('paused');
  });

  it('treats only done and failed as finished', () => {
    expect(['uploading', 'queued', 'running', 'active', 'finishing'].every((status) => isUnfinished(status as never))).toBe(true);
    expect(isUnfinished('done')).toBe(false);
    expect(isUnfinished('failed')).toBe(false);
  });

  it('words the two failure reasons', () => {
    expect(transcriptionFailureMessage('unreadable')).toBe('The audio could not be read.');
    expect(transcriptionFailureMessage('failed')).toBe('The transcription failed. Upload the file again.');
    expect(transcriptionFailureMessage(null)).toBe('The transcription failed. Upload the file again.');
  });

  it('labels sources and gives each an icon', () => {
    expect(transcriptionSourceLabel('web')).toBe('Upload');
    expect(transcriptionSourceLabel('youtube')).toBe('YouTube');
    expect(transcriptionSourceLabel('other')).toBe('other');
    expect(transcriptionSourceDisplay('mpv')).toEqual({ label: 'mpv', icon: 'pi pi-desktop' });
    expect(transcriptionSourceDisplay('other').icon).toBe('pi pi-file');
  });
});

describe('describeTranscriptionRefusal', () => {
  it('gives the retry time for the fair use limit', () => {
    const refusal = describeTranscriptionRefusal({ statusCode: 429, data: { error: 'fair-use', message: 'ignored', retryAfterSeconds: 7300 } });
    expect(refusal).toEqual({ code: 'fair-use', message: 'The daily fair use limit for audio is reached. Try again in about 3 hours.' });
  });

  it('omits the retry time when the API sends none', () => {
    expect(describeTranscriptionRefusal({ statusCode: 429, data: { error: 'fair-use' } }).message).toBe('The daily fair use limit for audio is reached.');
  });

  it('words the limits and the language refusal', () => {
    const message = (error: string, statusCode = 400) => describeTranscriptionRefusal({ statusCode, data: { error } }, LIMITS).message;
    expect(message('too-many-waiting', 429)).toBe('Too many files are waiting. Upload more when some have finished.');
    expect(message('storage-full', 429)).toBe('The account holds the maximum number of transcriptions. Delete some to add new ones.');
    expect(message('too-large')).toBe('The audio is larger than 300 MB.');
    expect(message('part-too-large')).toBe('The audio is larger than 300 MB.');
    expect(message('too-long')).toBe('The audio is longer than 6 hours.');
    expect(message('language')).toBe('Only Japanese audio can be transcribed.');
    expect(message('method-unavailable', 409)).toBe('Uploads are turned off at the moment. Try again later.');
  });

  it('takes the numbers in limit refusals from the server limits', () => {
    const limits = { ...LIMITS, maxFileBytes: 1024 * 1024 * 1024, maxFileSeconds: 3600 };
    expect(describeTranscriptionRefusal({ statusCode: 400, data: { error: 'too-large' } }, limits)).toEqual({
      code: 'too-large',
      message: 'The audio is larger than 1.0 GB.',
    });
    expect(describeTranscriptionRefusal({ statusCode: 400, data: { error: 'too-long' } }, limits).message).toBe('The audio is longer than 1 hour.');
    expect(describeTranscriptionRefusal({ statusCode: 400, data: { error: 'too-long' } }, { ...LIMITS, maxFileSeconds: 5400 }).message).toBe(
      'The audio is longer than 90 minutes.'
    );
  });

  it('leaves the number out of a limit refusal before the limits are known', () => {
    expect(describeTranscriptionRefusal({ statusCode: 400, data: { error: 'too-large' } }).message).toBe('The audio is too large.');
    expect(describeTranscriptionRefusal({ statusCode: 400, data: { error: 'too-long' } }, null).message).toBe('The audio is too long.');
  });

  it('words preparation failures the same way as refusals', () => {
    expect(audioPreparationMessage('too-large', LIMITS)).toBe('The audio is larger than 300 MB.');
    expect(audioPreparationMessage('too-long', LIMITS)).toBe('The audio is longer than 6 hours.');
    expect(audioPreparationMessage('no-audio', null)).toBe('The file has no audio track.');
  });

  it('recognises the Jiten+ gate and a signed-out request by status', () => {
    expect(describeTranscriptionRefusal({ statusCode: 403, data: { jitenPlus: true, requiredTier: 'trial' } }).code).toBe('jiten-plus');
    expect(describeTranscriptionRefusal({ statusCode: 401 }).code).toBe('signed-out');
  });

  it('falls back to a generic failure, also for the request limiter', () => {
    expect(describeTranscriptionRefusal(new Error('network'))).toEqual({ code: 'failed', message: 'The upload failed. Try again in a moment.' });
    expect(describeTranscriptionRefusal({ statusCode: 409, data: { error: 'out-of-order' } }).message).toBe('The upload failed. Try again in a moment.');
    expect(describeTranscriptionRefusal({ statusCode: 429 }).code).toBe('rate-limited');
  });
});

describe('formatting', () => {
  it('rounds a retry time up and handles the singular', () => {
    expect(formatRetryAfter(60)).toBe('about a minute');
    expect(formatRetryAfter(100)).toBe('about 2 minutes');
    expect(formatRetryAfter(3600)).toBe('about 1 hour');
    expect(formatRetryAfter(3601)).toBe('about 2 hours');
  });

  it('shows audio as minutes under an hour and hours above', () => {
    expect(formatAudioHours(0)).toBe('-');
    expect(formatAudioHours(20)).toBe('1 min');
    expect(formatAudioHours(1800)).toBe('30 min');
    expect(formatAudioHours(5400)).toBe('1.5 h');
    expect(formatAudioHours(360_000)).toBe('100 h');
  });

  it('words a length limit in hours or minutes', () => {
    expect(formatLengthLimit(6 * 3600)).toBe('6 hours');
    expect(formatLengthLimit(3600)).toBe('1 hour');
    expect(formatLengthLimit(1800)).toBe('30 minutes');
  });

  it('shows a wait in seconds or minutes', () => {
    expect(formatWaitSeconds(null)).toBe('-');
    expect(formatWaitSeconds(1)).toBe('1 second');
    expect(formatWaitSeconds(42)).toBe('42 seconds');
    expect(formatWaitSeconds(60)).toBe('1 minute');
    expect(formatWaitSeconds(200)).toBe('3 minutes');
  });
});

describe('filenameFromContentDisposition', () => {
  it('prefers the UTF-8 name', () => {
    expect(filenameFromContentDisposition(`attachment; filename=_1_.srt; filename*=UTF-8''%E7%AC%AC1%E8%A9%B1.srt`, 'transcript.srt')).toBe('第1話.srt');
  });

  it('reads a quoted or bare plain name', () => {
    expect(filenameFromContentDisposition('attachment; filename="Episode 01.vtt"', 'transcript.vtt')).toBe('Episode 01.vtt');
    expect(filenameFromContentDisposition('attachment; filename="say \\"hi\\".txt"', 'transcript.txt')).toBe('say "hi".txt');
    expect(filenameFromContentDisposition('attachment; filename=episode.srt', 'transcript.srt')).toBe('episode.srt');
  });

  it('falls back when the header is missing or unusable', () => {
    expect(filenameFromContentDisposition(null, 'transcript.srt')).toBe('transcript.srt');
    expect(filenameFromContentDisposition('attachment', 'transcript.srt')).toBe('transcript.srt');
    expect(filenameFromContentDisposition(`attachment; filename*=UTF-8''%E7%AC`, 'transcript.srt')).toBe('transcript.srt');
    expect(filenameFromContentDisposition(`attachment; filename*=UTF-8''%E7%AC; filename="plain.srt"`, 'transcript.srt')).toBe('plain.srt');
  });
});

describe('polling', () => {
  it('backs off while nothing changes, up to the ceiling', () => {
    const delays: number[] = [];
    let delay = POLL_MIN_MS;
    for (let tick = 0; tick < 8; tick++) {
      delay = nextPollDelay(delay, 'unchanged');
      delays.push(delay);
    }
    expect(delays).toEqual([6000, 9000, 13_500, 20_250, 30_000, 30_000, 30_000, 30_000]);
  });

  it('returns to the floor on a change and backs off harder when rate limited', () => {
    expect(nextPollDelay(POLL_MAX_MS, 'changed')).toBe(POLL_MIN_MS);
    expect(nextPollDelay(POLL_MIN_MS, 'rate-limited')).toBe(8000);
    expect(nextPollDelay(20_000, 'rate-limited')).toBe(POLL_MAX_MS);
  });

  it('never polls more than 15 times a minute', () => {
    expect(60_000 / nextPollDelay(0, 'changed')).toBeLessThanOrEqual(15);
    expect(nextPollDelay(0, 'unchanged')).toBeGreaterThanOrEqual(POLL_MIN_MS);
  });

  it('merges polled rows, drops polled rows that are gone, and keeps the rest', () => {
    const rows = [item('a'), item('b', { status: 'running' }), item('c', { status: 'done', lineCount: 10 })];
    const result = mergeStatus(rows, ['a', 'b'], [item('b', { status: 'done', lineCount: 42 })]);
    expect(result.changed).toBe(true);
    expect(result.items.map((row) => [row.id, row.status, row.lineCount])).toEqual([
      ['b', 'done', 42],
      ['c', 'done', 10],
    ]);
  });

  it('reports no change and keeps the same array when nothing moved', () => {
    const rows = [item('a', { status: 'running' })];
    const result = mergeStatus(rows, ['a'], [item('a', { status: 'running' })]);
    expect(result.changed).toBe(false);
    expect(result.items).toBe(rows);
  });
});

describe('createBlobSink', () => {
  async function bytesOf(blob: Blob) {
    return [...new Uint8Array(await blob.arrayBuffer())];
  }

  async function writeAll(writes: { data: number[]; position: number }[]) {
    const sink = createBlobSink();
    const writer = sink.writable.getWriter();
    for (const { data, position } of writes) await writer.write({ data: new Uint8Array(data), position });
    await writer.close();
    return bytesOf(sink.toBlob());
  }

  it('appends sequential writes', async () => {
    expect(
      await writeAll([
        { data: [1, 2, 3], position: 0 },
        { data: [4, 5], position: 3 },
      ])
    ).toEqual([1, 2, 3, 4, 5]);
  });

  it('patches earlier bytes, also across part boundaries', async () => {
    expect(
      await writeAll([
        { data: [0, 0, 0, 0], position: 0 },
        { data: [5, 6, 7, 8], position: 4 },
        { data: [9, 9], position: 1 },
        { data: [1, 2, 3], position: 3 },
      ])
    ).toEqual([0, 9, 9, 1, 2, 3, 7, 8]);
  });

  it('extends the output when a patch runs past the end and pads a gap with zeros', async () => {
    expect(
      await writeAll([
        { data: [1, 2], position: 0 },
        { data: [3, 4, 5], position: 1 },
        { data: [6], position: 6 },
      ])
    ).toEqual([1, 3, 4, 5, 0, 0, 6]);
  });
});
