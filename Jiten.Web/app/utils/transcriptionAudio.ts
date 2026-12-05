import { transcriptionLimitMessage, type TranscriptionLimits } from '~/utils/transcription';

export interface PreparedAudio {
  blob: Blob;
  /** 0 when the file's length could not be read. */
  durationSeconds: number;
}

export type AudioPreparationFailure = 'no-audio' | 'unreadable' | 'too-large' | 'too-long' | 'canceled';

export class AudioPreparationError extends Error {
  constructor(public readonly code: AudioPreparationFailure) {
    super(code);
  }
}

const OPUS_BITRATE = 32_000;
const OUTPUT_CHUNK_BYTES = 4 * 1024 * 1024;
const JAPANESE_LANGUAGE_CODES = new Set(['ja', 'jpn']);

interface PrepareOptions {
  onProgress?: (progress: number) => void;
  signal?: AbortSignal;
  limits?: TranscriptionLimits | null;
}

interface PositionedWrite {
  data: Uint8Array<ArrayBuffer>;
  position: number;
}

/** Holds written output as Blob parts so the bytes exist once; a write behind the end (the muxer's closing header patch) replaces that range by slicing, which copies nothing. */
export function createBlobSink() {
  let parts: Blob[] = [];
  let size = 0;

  function overwrite(data: Uint8Array<ArrayBuffer>, position: number) {
    const end = position + data.byteLength;
    const next: Blob[] = [];
    let offset = 0;
    let placed = false;
    for (const part of parts) {
      const partEnd = offset + part.size;
      if (partEnd <= position || offset >= end) {
        next.push(part);
      } else {
        if (offset < position) next.push(part.slice(0, position - offset));
        if (!placed) next.push(new Blob([data]));
        placed = true;
        if (partEnd > end) next.push(part.slice(end - offset));
      }
      offset = partEnd;
    }
    if (!placed) next.push(new Blob([data]));
    parts = next;
    size = Math.max(size, end);
  }

  function write({ data, position }: PositionedWrite) {
    if (position > size) {
      parts.push(new Blob([new Uint8Array(position - size)]));
      size = position;
    }
    if (position < size) {
      overwrite(data, position);
      return;
    }
    parts.push(new Blob([data]));
    size += data.byteLength;
  }

  return {
    writable: new WritableStream<PositionedWrite>({ write }),
    toBlob: () => new Blob(parts),
  };
}

/** Only one audio track leaves the device: re-encoded to mono Opus, else copied as it is, else the untouched file for containers that cannot be read. */
export async function prepareAudio(file: File, { onProgress, signal, limits }: PrepareOptions = {}): Promise<PreparedAudio> {
  const media = await import('mediabunny');
  const { ALL_FORMATS, BlobSource, Conversion, ConversionCanceledError, Input, MkvOutputFormat, Output, Quality, StreamTarget, WebMOutputFormat } = media;

  const openInput = () => new Input({ formats: ALL_FORMATS, source: new BlobSource(file) });
  const throwIfCanceled = () => {
    if (signal?.aborted) throw new AudioPreparationError('canceled');
  };
  const tooLarge = (bytes: number) => !!limits && bytes > limits.maxFileBytes;

  const original = (durationSeconds: number): PreparedAudio => {
    if (tooLarge(file.size)) throw new AudioPreparationError('unreadable');
    return { blob: file, durationSeconds };
  };

  let trackId: number;
  let durationSeconds = 0;
  const probe = openInput();
  try {
    const tracks = await probe.getAudioTracks();
    if (tracks.length === 0) throw new AudioPreparationError('no-audio');

    const languages = await Promise.all(tracks.map((track) => track.getLanguageCode().catch(() => '')));
    const japanese = tracks.find((_, index) => JAPANESE_LANGUAGE_CODES.has(languages[index] ?? ''));
    const chosen = japanese ?? tracks[0]!;
    trackId = chosen.id;
    durationSeconds = (await chosen.computeDuration().catch(() => 0)) || 0;
  } catch (error) {
    if (error instanceof AudioPreparationError) throw error;
    return original(0);
  } finally {
    probe.dispose();
  }

  throwIfCanceled();
  if (limits && durationSeconds > limits.maxFileSeconds) throw new AudioPreparationError('too-long');

  const convert = async (mode: 'opus' | 'copy'): Promise<PreparedAudio | null> => {
    const input = openInput();
    const sink = createBlobSink();
    const target = new StreamTarget(sink.writable, { chunked: true, chunkSize: OUTPUT_CHUNK_BYTES });
    const output = new Output({ format: mode === 'opus' ? new WebMOutputFormat() : new MkvOutputFormat(), target });
    const abort = { run: () => {} };
    try {
      const conversion = await Conversion.init({
        input,
        output,
        video: { discard: true },
        audio: (track) => {
          if (track.id !== trackId) return { discard: true };
          return mode === 'opus' ? { codec: 'opus', quality: new Quality({ bitrate: OPUS_BITRATE }), numberOfChannels: 1, forceTranscode: true } : {};
        },
        showWarnings: false,
      });
      if (!conversion.isValid || conversion.utilizedTracks.length === 0) return null;

      abort.run = () => void conversion.cancel();
      signal?.addEventListener('abort', abort.run, { once: true });
      throwIfCanceled();

      conversion.onProgress = (progress) => onProgress?.(progress);
      await conversion.execute();

      const blob = sink.toBlob();
      return blob.size > 0 ? { blob, durationSeconds } : null;
    } catch (error) {
      if (error instanceof ConversionCanceledError || signal?.aborted) throw new AudioPreparationError('canceled');
      if (error instanceof AudioPreparationError) throw error;
      return null;
    } finally {
      signal?.removeEventListener('abort', abort.run);
      input.dispose();
    }
  };

  const prepared = (await convert('opus')) ?? (await convert('copy')) ?? original(durationSeconds);
  if (tooLarge(prepared.blob.size)) throw new AudioPreparationError('too-large');
  return prepared;
}

export function audioPreparationMessage(code: Exclude<AudioPreparationFailure, 'canceled'>, limits: TranscriptionLimits | null | undefined): string {
  if (code === 'too-large' || code === 'too-long') return transcriptionLimitMessage(code, limits);
  if (code === 'no-audio') return 'The file has no audio track.';
  return 'The file cannot be read. Try another format, such as MP4, MKV, MP3, or M4A.';
}
