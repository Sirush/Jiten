import { Chart } from 'chart.js';

const WEB_FONT = '12px "Noto Sans JP Variable"';

function siteFontStack(): string {
  return getComputedStyle(document.documentElement).getPropertyValue('--font-noto-sans').trim() || 'sans-serif';
}

/** Canvas text is never repainted when a web font arrives, so charts start on sans-serif and switch once it has loaded. Chart.js caches label widths by font name, so the name has to change for them to be remeasured. */
export async function applyChartFont(): Promise<void> {
  if (document.fonts.check(WEB_FONT)) {
    Chart.defaults.font.family = siteFontStack();
    return;
  }

  Chart.defaults.font.family = 'sans-serif';
  try {
    await document.fonts.load(WEB_FONT);
  } catch {
    return;
  }
  Chart.defaults.font.family = siteFontStack();
  for (const chart of Object.values(Chart.instances)) chart.update('none');
}

if (typeof document !== 'undefined') void applyChartFont();
