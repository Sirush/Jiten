import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { settledRunner } from '../app/utils/settledRunner';

describe('settledRunner', () => {
  beforeEach(() => void vi.useFakeTimers());
  afterEach(() => void vi.useRealTimers());

  function slowTask(duration: number) {
    let active = 0;
    const stats = { runs: 0, mostAtOnce: 0, current: [] as boolean[] };
    const runner = settledRunner(async (isCurrent) => {
      stats.runs++;
      stats.mostAtOnce = Math.max(stats.mostAtOnce, ++active);
      await new Promise((resolve) => setTimeout(resolve, duration));
      active--;
      stats.current.push(isCurrent());
    });
    return { runner, stats };
  }

  it('runs once for a burst of triggers', async () => {
    const { runner, stats } = slowTask(50);
    for (let i = 0; i < 200; i++) {
      runner.trigger(1000);
      await vi.advanceTimersByTimeAsync(300);
    }
    expect(stats.runs).toBe(0);
    await vi.runAllTimersAsync();
    expect(stats).toEqual({ runs: 1, mostAtOnce: 1, current: [true] });
  });

  it('never overlaps a slow run and follows it with a single run', async () => {
    const { runner, stats } = slowTask(60_000);
    runner.trigger(0);
    await vi.advanceTimersByTimeAsync(10);
    for (let i = 0; i < 20; i++) {
      runner.trigger(1000);
      await vi.advanceTimersByTimeAsync(2000);
    }
    expect(stats.runs).toBe(1);
    await vi.runAllTimersAsync();
    expect(stats).toEqual({ runs: 2, mostAtOnce: 1, current: [false, true] });
  });

  it('starts nothing after it is stopped', async () => {
    const { runner, stats } = slowTask(50);
    runner.trigger(1000);
    runner.stop();
    runner.trigger(0);
    await vi.runAllTimersAsync();
    expect(stats.runs).toBe(0);
  });
});
