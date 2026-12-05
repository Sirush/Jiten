import { resampleByStep, type Point, type Stroke } from './geometry';

export const PATH_SAMPLE_STEP = 2;

const CURVE_SEGMENTS = 24;
const TOKEN = /([MmCcSs])|(-?(?:\d+\.?\d*|\.\d+)(?:[eE][-+]?\d+)?)/g;
const ARGUMENTS: Record<string, number> = { M: 2, C: 6, S: 4 };

const PATH_START = /^M\s*(-?[\d.]+)[,\s]+(-?[\d.]+)/i;

/** Where a KanjiVG stroke begins, read from its opening move without sampling the path. */
export function pathStart(d: string): Point | null {
  const match = PATH_START.exec(d);
  return match ? { x: Number(match[1]), y: Number(match[2]) } : null;
}

function cubic(from: Point, c1: Point, c2: Point, to: Point, into: Stroke): void {
  for (let i = 1; i <= CURVE_SEGMENTS; i++) {
    const t = i / CURVE_SEGMENTS;
    const u = 1 - t;
    const a = u * u * u;
    const b = 3 * u * u * t;
    const c = 3 * u * t * t;
    const d = t * t * t;
    into.push({
      x: a * from.x + b * c1.x + c * c2.x + d * to.x,
      y: a * from.y + b * c1.y + c * c2.y + d * to.y,
    });
  }
}

/** The centreline of one KanjiVG stroke as points at most `step` apart. KanjiVG only uses M, C and S, in both cases. */
export function sampleStrokePath(d: string, step: number = PATH_SAMPLE_STEP): Stroke {
  const line: Stroke = [];
  let current: Point = { x: 0, y: 0 };
  let lastControl: Point | null = null;
  let command = '';
  let values: number[] = [];

  const flush = () => {
    const relative = command === command.toLowerCase();
    const base = relative ? current : { x: 0, y: 0 };
    const at = (i: number): Point => ({ x: base.x + values[i]!, y: base.y + values[i + 1]! });

    switch (command.toUpperCase()) {
      case 'M':
        current = at(0);
        line.push(current);
        lastControl = null;
        break;
      case 'C': {
        const c2 = at(2);
        const to = at(4);
        cubic(current, at(0), c2, to, line);
        lastControl = c2;
        current = to;
        break;
      }
      case 'S': {
        const c1: Point = lastControl ? { x: 2 * current.x - lastControl.x, y: 2 * current.y - lastControl.y } : current;
        const c2 = at(0);
        const to = at(2);
        cubic(current, c1, c2, to, line);
        lastControl = c2;
        current = to;
        break;
      }
    }
    values = [];
  };

  for (const match of d.matchAll(TOKEN)) {
    if (match[1]) {
      if (values.length > 0) throw new Error(`Incomplete "${command}" in stroke path: ${d}`);
      command = match[1];
      continue;
    }
    if (!command) throw new Error(`Stroke path does not start with a command: ${d}`);

    values.push(Number(match[2]));
    if (values.length === ARGUMENTS[command.toUpperCase()]) flush();
  }

  if (values.length > 0) throw new Error(`Incomplete "${command}" in stroke path: ${d}`);
  if (d.replace(TOKEN, '').replace(/[\s,]/g, '') !== '') throw new Error(`Unsupported command in stroke path: ${d}`);
  if (line.length === 0) throw new Error(`Empty stroke path: ${d}`);

  return resampleByStep(line, step);
}
