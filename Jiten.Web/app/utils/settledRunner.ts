/** Runs a task once triggers have been quiet for `delay` ms, never twice at once; a trigger during a run leads to one more run. */
export function settledRunner(task: (isCurrent: () => boolean) => Promise<void>) {
  let timer: ReturnType<typeof setTimeout> | undefined;
  let running = false;
  let stopped = false;
  let latest = 0;
  let nextDelay = 0;

  async function run() {
    const started = latest;
    running = true;
    try {
      await task(() => !stopped && started === latest);
    } finally {
      running = false;
      if (!stopped && started !== latest) schedule();
    }
  }

  function schedule() {
    clearTimeout(timer);
    timer = setTimeout(() => void run(), nextDelay);
  }

  return {
    trigger(delay: number) {
      if (stopped) return;
      latest++;
      nextDelay = delay;
      if (!running) schedule();
    },
    stop() {
      stopped = true;
      clearTimeout(timer);
    },
  };
}
