import { afterAll, beforeAll, describe, expect, it, vi } from 'vitest';

type Listener = (e?: unknown) => void;

const windowListeners = new Map<string, Listener[]>();
const observers = new Map<string, (entries: unknown[]) => void>();
const beacons: Blob[] = [];

class FakePerformanceObserver {
  constructor(private readonly callback: (list: { getEntries: () => unknown[] }) => void) {}

  observe(options: { type: string }) {
    observers.set(options.type, (entries) => this.callback({ getEntries: () => entries }));
  }
}

function element(tagName: string, id: string, classes: string) {
  return { tagName, id, getAttribute: (name: string) => (name === 'class' ? classes : null), textContent: 'typed by the user' };
}

beforeAll(() => {
  vi.stubGlobal('window', {
    addEventListener: (type: string, fn: Listener) => windowListeners.set(type, [...(windowListeners.get(type) ?? []), fn]),
    setTimeout: () => 1,
    clearTimeout: () => {},
    setInterval: () => 1,
  });
  vi.stubGlobal('document', { visibilityState: 'visible', referrer: '', addEventListener: () => {} });
  vi.stubGlobal('navigator', {
    language: 'en',
    webdriver: false,
    sendBeacon: (_url: string, body: Blob) => {
      beacons.push(body);
      return true;
    },
  });
  vi.stubGlobal('screen', { width: 412, height: 915 });
  vi.stubGlobal('location', { hostname: 'jiten.moe', pathname: '/', href: 'https://jiten.moe/' });
  vi.stubGlobal('sessionStorage', { getItem: () => '0', setItem: () => {} });
  vi.stubGlobal('PerformanceObserver', FakePerformanceObserver);
});

afterAll(() => {
  vi.unstubAllGlobals();
});

describe('beat interaction delay', () => {
  it('reports what the slowest interaction hit and the page it happened on', async () => {
    const { beatStart, beatView } = await import('~/utils/beat');
    beatStart({ userId: () => undefined, apiBase: 'https://api.jiten.moe/api' });
    const interact = observers.get('event')!;

    beatView({ path: '/', route: '/', title: 'Home', search: '' });
    interact([{ name: 'pointerup', interactionId: 1, duration: 80, target: element('A', '', 'nav-link') }]);

    beatView({ path: '/kanji-practice', route: '/kanji-practice', title: 'Kanji Writing Practice', search: '' });
    interact([
      { name: 'pointerdown', interactionId: 2, duration: 3200, target: element('BUTTON', 'start', `p-button ${'wide '.repeat(60)}`) },
      { name: 'keydown', interactionId: 3, duration: 120, target: element('INPUT', 'practice-count', '') },
      { name: 'mousemove', interactionId: 0, duration: 9000, target: element('DIV', '', '') },
    ]);

    beatView({ path: '/settings', route: '/settings', title: 'Settings', search: '' });
    windowListeners.get('pagehide')?.forEach((fn) => fn());

    const events = (await Promise.all(beacons.map(async (b) => JSON.parse(await b.text()).e as Record<string, unknown>[]))).flat();
    const inp = events.find((e) => e.t === 'vital' && e.n === 'INP') as { val: number; p: string; d: { event: string; target: string; path: string } };

    expect(inp.val).toBe(3200);
    expect(inp.p).toBe('/');
    expect(inp.d.event).toBe('pointerdown');
    expect(inp.d.path).toBe('/kanji-practice');
    expect(inp.d.target.startsWith('button#start.p-button.wide')).toBe(true);
    expect(inp.d.target.length).toBe(120);
    expect(inp.d.target).not.toContain('typed');
  });
});
