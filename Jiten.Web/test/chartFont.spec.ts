import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath } from 'node:url';
import { Chart } from 'chart.js';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { applyChartFont } from '../app/utils/chartFont';

const STACK = "'Noto Sans JP Variable', sans-serif";

function stubPage(loaded: boolean, load: () => Promise<unknown>) {
  vi.stubGlobal('document', { documentElement: {}, fonts: { check: () => loaded, load } });
  vi.stubGlobal('getComputedStyle', () => ({ getPropertyValue: () => ` ${STACK}` }));
}

describe('applyChartFont', () => {
  const update = vi.fn();
  const instances = Chart.instances as Record<string, unknown>;

  afterEach(() => {
    vi.unstubAllGlobals();
    update.mockReset();
    delete instances.test;
  });

  it('uses the site font at once when it is already loaded', () => {
    stubPage(true, () => Promise.resolve([]));
    void applyChartFont();
    expect(Chart.defaults.font.family).toBe(STACK);
  });

  it('starts on sans-serif and redraws open charts once the font arrives', async () => {
    let arrive = (_: unknown) => {};
    stubPage(false, () => new Promise((resolve) => (arrive = resolve)));
    instances.test = { update };

    const applied = applyChartFont();
    expect(Chart.defaults.font.family).toBe('sans-serif');
    expect(update).not.toHaveBeenCalled();

    arrive([]);
    await applied;
    expect(Chart.defaults.font.family).toBe(STACK);
    expect(update).toHaveBeenCalledWith('none');
  });

  it('stays on sans-serif when the font fails to load', async () => {
    stubPage(false, () => Promise.reject(new Error('offline')));
    await applyChartFont();
    expect(Chart.defaults.font.family).toBe('sans-serif');
  });
});

describe('chart components', () => {
  const app = fileURLToPath(new URL('../app', import.meta.url));
  const charts = readdirSync(app, { recursive: true, encoding: 'utf8' })
    .filter((file) => file.endsWith('.vue'))
    .map((file) => ({ file, source: readFileSync(join(app, file), 'utf8') }))
    .filter(({ source }) => source.includes("from 'vue-chartjs'"));

  it.each(charts)('$file loads the chart font', ({ source }) => {
    expect(source).toContain("import '~/utils/chartFont';");
  });
});
