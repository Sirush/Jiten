import { isReportableError } from '~/utils/beatErrorFilter';
import { API_TIMING_SAMPLE_RATE, apiTimingSample } from '~/utils/apiTiming';

type Payload = Record<string, unknown>;

const ENDPOINT = '/api/jr';
const FLUSH_MS = 1500;
const IDLE_MS = 60_000;
const MAX_ERRORS_PER_VIEW = 10;
const API_FLUSH_MS = 30_000;
const MAX_API_PER_FLUSH = 30;
const API_SAMPLE_KEY = 'jr-api';

let enabled = false;
let queue: Payload[] = [];
let flushTimer: number | undefined;

let viewId = '';
let viewPath = '';
let viewErrors = 0;
let firstView = true;
let vitalsSent = false;

let engagedSince: number | null = null;
let activeMs = 0;
let lastInput = 0;

let userIdSource: () => string | undefined = () => undefined;

let apiQueue: Payload[] = [];

function id(): string {
  const bytes = new Uint8Array(6);
  crypto.getRandomValues(bytes);
  return Array.from(bytes, (b) => b.toString(16).padStart(2, '0')).join('');
}

function push(item: Payload): void {
  if (!enabled) return;
  queue.push({ ...item, at: Date.now() });
  if (queue.length >= 20) flush();
  else if (flushTimer === undefined) flushTimer = window.setTimeout(flush, FLUSH_MS);
}

function flush(): void {
  if (flushTimer !== undefined) {
    window.clearTimeout(flushTimer);
    flushTimer = undefined;
  }
  if (queue.length === 0) return;
  const now = Date.now();
  const events = queue.map(({ at, ...rest }) => ({ ...rest, dt: Math.max(0, now - Number(at)) }));
  queue = [];
  const body = JSON.stringify({ s: location.hostname, e: events });
  try {
    if (navigator.sendBeacon && navigator.sendBeacon(ENDPOINT, new Blob([body], { type: 'text/plain' }))) return;
  } catch {}
  fetch(ENDPOINT, { method: 'POST', body, keepalive: true, headers: { 'content-type': 'text/plain' }, credentials: 'omit' }).catch(() => {});
}

function closeEngagement(now: number): void {
  if (engagedSince !== null) {
    activeMs += now - engagedSince;
    engagedSince = null;
  }
}

function onInput(): void {
  const now = Date.now();
  lastInput = now;
  if (engagedSince === null && document.visibilityState === 'visible') engagedSince = now;
}

function idleCheck(): void {
  const now = Date.now();
  if (engagedSince !== null && now - lastInput > IDLE_MS) closeEngagement(now);
}

/** Flushes the active time of the current view as an increment; the server sums increments per view. */
function sendLeave(): void {
  if (!viewId) return;
  const now = Date.now();
  closeEngagement(now);
  if (activeMs > 0) {
    push({ t: 'leave', v: viewId, p: viewPath, val: Math.round(activeMs) });
    activeMs = 0;
  }
  if (document.visibilityState === 'visible') engagedSince = now;
}

function sendVitals(): void {
  if (vitalsSent || !firstViewId) return;
  vitalsSent = true;
  const base = { t: 'vital', v: firstViewId, p: firstViewPath, r: firstViewRoute };
  const nav = performance.getEntriesByType('navigation')[0] as PerformanceNavigationTiming | undefined;
  if (nav && nav.responseStart > 0) push({ ...base, n: 'TTFB', val: Math.round(nav.responseStart) });
  if (vitals.fcp !== null && vitals.fcp < firstHiddenTime) push({ ...base, n: 'FCP', val: Math.round(vitals.fcp) });
  if (vitals.lcp !== null && vitals.lcp < firstHiddenTime) push({ ...base, n: 'LCP', val: Math.round(vitals.lcp) });
  push({ ...base, n: 'CLS', val: Math.round(vitals.cls * 1000) / 1000 });
  if (vitals.inp !== null) push({ ...base, n: 'INP', val: Math.round(vitals.inp), ...(slowestInteraction ? { d: slowestInteraction } : {}) });
}

const MAX_TARGET_LENGTH = 120;

/** Tag, id and classes only for privacy */
function describeTarget(target: unknown): string {
  const element = target as { tagName?: unknown; id?: unknown; getAttribute?: (name: string) => string | null } | null;
  if (!element || typeof element.tagName !== 'string') return '';
  const id = typeof element.id === 'string' && element.id ? `#${element.id}` : '';
  const classes = (element.getAttribute?.('class') ?? '').split(/\s+/).filter(Boolean);
  return `${element.tagName.toLowerCase()}${id}${classes.map((c) => `.${c}`).join('')}`.slice(0, MAX_TARGET_LENGTH);
}

const vitals = { lcp: null as number | null, cls: 0, inp: null as number | null, fcp: null as number | null };
let slowestInteraction: { event: string; target: string; path: string } | null = null;
let firstViewId = '';
let firstViewPath = '';
let firstViewRoute = '';
let firstHiddenTime = Infinity;

function observeVitals(): void {
  if (typeof PerformanceObserver === 'undefined') return;
  if (document.visibilityState === 'hidden') firstHiddenTime = 0;
  window.addEventListener('pageshow', (e) => {
    if (e.persisted) vitalsSent = true;
  });
  const observe = (type: string, cb: (entries: PerformanceEntry[]) => void, extra?: PerformanceObserverInit) => {
    try {
      const po = new PerformanceObserver((list) => cb(list.getEntries()));
      po.observe({ type, buffered: true, ...extra } as PerformanceObserverInit);
    } catch {}
  };
  observe('largest-contentful-paint', (entries) => {
    const last = entries[entries.length - 1];
    if (last) vitals.lcp = last.startTime;
  });
  observe('paint', (entries) => {
    for (const e of entries) if (e.name === 'first-contentful-paint') vitals.fcp = e.startTime;
  });
  observe('layout-shift', (entries) => {
    for (const e of entries as (PerformanceEntry & { hadRecentInput?: boolean; value?: number })[]) {
      if (!e.hadRecentInput) vitals.cls += e.value ?? 0;
    }
  });
  observe(
    'event',
    (entries) => {
      for (const e of entries as (PerformanceEntry & { interactionId?: number; target?: unknown })[]) {
        if (!e.interactionId || e.duration <= (vitals.inp ?? 0)) continue;
        vitals.inp = e.duration;
        slowestInteraction = { event: e.name, target: describeTarget(e.target), path: viewPath };
      }
    },
    { durationThreshold: 40 } as PerformanceObserverInit
  );
}

/** Decided once per tab so a sampled visit keeps reporting across reloads. */
function apiTimingSampled(): boolean {
  try {
    let decision = sessionStorage.getItem(API_SAMPLE_KEY);
    if (decision === null) {
      decision = Math.random() < API_TIMING_SAMPLE_RATE ? '1' : '0';
      sessionStorage.setItem(API_SAMPLE_KEY, decision);
    }
    return decision === '1';
  } catch {
    return false;
  }
}

function observeApiTimings(apiBase: string): void {
  if (typeof PerformanceObserver === 'undefined' || !apiTimingSampled()) return;
  const base = new URL(apiBase, location.href).href;
  try {
    const po = new PerformanceObserver((list) => {
      for (const entry of list.getEntries() as PerformanceResourceTiming[]) {
        if (apiQueue.length >= MAX_API_PER_FLUSH) return;
        const sample = apiTimingSample(entry, base, performance.timeOrigin);
        if (!sample) continue;
        const item: Payload = { t: 'api', ...sample, p: viewPath, v: viewId };
        const u = userIdSource();
        if (u) item.u = u;
        apiQueue.push(item);
      }
    });
    po.observe({ type: 'resource', buffered: true });
  } catch {
    return;
  }
  window.setInterval(flushApiTimings, API_FLUSH_MS);
}

function flushApiTimings(): void {
  if (apiQueue.length === 0) return;
  flush();
  queue = apiQueue;
  apiQueue = [];
  flush();
}

export interface ViewInfo {
  path: string;
  route: string;
  title: string;
  search: string;
}

export function beatView(info: ViewInfo): void {
  if (!enabled) return;
  sendLeave();
  viewId = id();
  viewPath = info.path;
  viewErrors = 0;
  const now = Date.now();
  lastInput = now;
  engagedSince = document.visibilityState === 'visible' ? now : null;
  activeMs = 0;
  const item: Payload = {
    t: 'view',
    v: viewId,
    p: info.path,
    r: info.route,
    ti: info.title,
    q: info.search,
    sc: `${screen.width}x${screen.height}`,
    l: navigator.language,
  };
  const u = userIdSource();
  if (u) item.u = u;
  if (firstView) {
    firstView = false;
    firstViewId = viewId;
    firstViewPath = info.path;
    firstViewRoute = info.route;
    item.ref = document.referrer || '';
    if (navigator.webdriver) item.d = { hl: '1' };
  }
  push(item);
}

export function beatEvent(name: string, data?: Record<string, string | number | boolean>): void {
  if (!enabled) return;
  const item: Payload = { t: 'event', n: name, p: viewPath || location.pathname, v: viewId };
  if (data) item.d = data;
  const u = userIdSource();
  if (u) item.u = u;
  push(item);
}

export function beatError(source: 'vue' | 'window' | 'promise', error: unknown): void {
  if (!enabled || viewErrors >= MAX_ERRORS_PER_VIEW) return;
  const err = error as { name?: unknown; message?: unknown; stack?: unknown } | null;
  const message = String(err?.message ?? error ?? 'Unknown error').slice(0, 200);
  const stack = typeof err?.stack === 'string' ? err.stack.slice(0, 1500) : '';
  const report = { name: String(err?.name ?? ''), message, stack, userAgent: navigator.userAgent, automated: navigator.webdriver === true };
  if (!isReportableError(report)) return;
  viewErrors++;
  const u = userIdSource();
  const item: Payload = { t: 'error', n: message, p: viewPath, v: viewId, d: { stack, source } };
  if (u) item.u = u;
  push(item);
}

export function beatStart(options: { userId: () => string | undefined; apiBase: string }): void {
  if (enabled) return;
  enabled = true;
  userIdSource = options.userId;
  observeVitals();
  observeApiTimings(options.apiBase);
  const passive = { passive: true, capture: true } as AddEventListenerOptions;
  for (const type of ['pointerdown', 'keydown', 'scroll', 'touchstart', 'mousemove']) window.addEventListener(type, onInput, passive);
  window.setInterval(idleCheck, 5000);
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'hidden') {
      firstHiddenTime = Math.min(firstHiddenTime, performance.now());
      sendVitals();
      sendLeave();
      flush();
      flushApiTimings();
    } else {
      onInput();
    }
  });
  window.addEventListener('pagehide', () => {
    sendVitals();
    sendLeave();
    flush();
    flushApiTimings();
  });
  window.addEventListener('error', (e) => beatError('window', e.error ?? e.message));
  window.addEventListener('unhandledrejection', (e) => beatError('promise', e.reason));
}
