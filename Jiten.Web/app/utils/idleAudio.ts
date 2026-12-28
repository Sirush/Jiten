export interface IdleAudio {
  /** Schedules the nodes the callback returns; each must have a stop time or end by itself. */
  play(schedule: (ctx: AudioContext) => AudioScheduledSourceNode[]): void;
  /** Resolves true once the browser lets the context produce sound; needs a user gesture on most browsers. */
  unlock(): Promise<boolean>;
  close(): void;
}

/** Suspends its AudioContext between sounds: a running one holds the audio output open and can lower other apps' volume. */
export function createIdleAudio(): IdleAudio {
  let context: AudioContext | null = null;
  let playing = 0;

  function getContext(): AudioContext | null {
    if (context) return context;
    if (typeof window === 'undefined') return null;
    const Ctor = window.AudioContext ?? (window as unknown as { webkitAudioContext?: typeof AudioContext }).webkitAudioContext;
    if (!Ctor) return null;
    try {
      context = new Ctor();
    } catch {
      return null;
    }
    return context;
  }

  function start(ctx: AudioContext, schedule: (ctx: AudioContext) => AudioScheduledSourceNode[]): Promise<void> {
    const resumed = ctx.resume();
    for (const node of schedule(ctx)) {
      playing++;
      node.onended = () => {
        playing--;
        if (playing === 0 && context === ctx) ctx.suspend().catch(() => {});
      };
    }
    return resumed;
  }

  function play(schedule: (ctx: AudioContext) => AudioScheduledSourceNode[]) {
    const ctx = getContext();
    if (!ctx) return;
    try {
      start(ctx, schedule).catch(() => {});
    } catch {
      return;
    }
  }

  async function unlock(): Promise<boolean> {
    const ctx = getContext();
    if (!ctx) return false;
    try {
      await start(ctx, (c) => {
        const source = c.createBufferSource();
        source.buffer = c.createBuffer(1, 1, 22050);
        source.connect(c.destination);
        source.start(0);
        return [source];
      });
      return true;
    } catch {
      return false;
    }
  }

  function close() {
    const ctx = context;
    context = null;
    playing = 0;
    ctx?.close().catch(() => {});
  }

  return { play, unlock, close };
}
