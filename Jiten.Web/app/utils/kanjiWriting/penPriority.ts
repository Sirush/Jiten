/** Module state, not canvas state: each card mounts its own canvas and the palm is still resting on the screen. */
let lastPenAt = -Infinity;

const PEN_PRIORITY_MS = 30_000;

export function notePenActivity(timeStamp: number) {
  lastPenAt = timeStamp;
}

/** A resting palm must not draw, so touch is ignored for a while after the pen last moved. */
export function touchYieldsToPen(timeStamp: number): boolean {
  return timeStamp - lastPenAt < PEN_PRIORITY_MS;
}
