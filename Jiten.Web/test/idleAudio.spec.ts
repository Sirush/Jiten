import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { createIdleAudio } from '~/utils/idleAudio';

class FakeNode {
  buffer: unknown = null;
  onended: (() => void) | null = null;
  connect() {}
  start() {}
}

class FakeAudioContext {
  static created: FakeAudioContext[] = [];
  static resumeBlocked = false;
  state = 'suspended';
  destination = {};
  nodes: FakeNode[] = [];

  constructor() {
    FakeAudioContext.created.push(this);
  }

  createBuffer() {
    return {};
  }

  createBufferSource() {
    const node = new FakeNode();
    this.nodes.push(node);
    return node;
  }

  async resume() {
    if (FakeAudioContext.resumeBlocked) throw new Error('NotAllowedError');
    this.state = 'running';
  }

  async suspend() {
    this.state = 'suspended';
  }

  async close() {
    this.state = 'closed';
  }
}

const oneNode = (ctx: AudioContext) => [ctx.createBufferSource()];

describe('idle audio', () => {
  beforeEach(() => {
    FakeAudioContext.created = [];
    FakeAudioContext.resumeBlocked = false;
    vi.stubGlobal('window', { AudioContext: FakeAudioContext });
  });
  afterEach(() => vi.unstubAllGlobals());

  it('opens no audio output until a sound is needed', () => {
    createIdleAudio();
    expect(FakeAudioContext.created).toHaveLength(0);
  });

  it('suspends only once every overlapping sound has ended', () => {
    const audio = createIdleAudio();
    audio.play(oneNode);
    audio.play(oneNode);
    const ctx = FakeAudioContext.created[0]!;

    ctx.nodes[0]!.onended?.();
    expect(ctx.state).toBe('running');
    ctx.nodes[1]!.onended?.();
    expect(ctx.state).toBe('suspended');
  });

  it('resumes the same context for the next sound', () => {
    const audio = createIdleAudio();
    audio.play(oneNode);
    const ctx = FakeAudioContext.created[0]!;
    ctx.nodes[0]!.onended?.();

    audio.play(oneNode);
    expect(FakeAudioContext.created).toHaveLength(1);
    expect(ctx.state).toBe('running');
  });

  it('releases the output after unlocking and reports a blocked unlock', async () => {
    const audio = createIdleAudio();
    expect(await audio.unlock()).toBe(true);
    const ctx = FakeAudioContext.created[0]!;
    ctx.nodes[0]!.onended?.();
    expect(ctx.state).toBe('suspended');

    FakeAudioContext.resumeBlocked = true;
    expect(await audio.unlock()).toBe(false);
  });

  it('closes the context', () => {
    const audio = createIdleAudio();
    audio.play(oneNode);
    audio.close();
    expect(FakeAudioContext.created[0]!.state).toBe('closed');
  });
});
