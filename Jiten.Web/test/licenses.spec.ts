import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

const read = (file: string) => readFileSync(fileURLToPath(new URL(`../${file}`, import.meta.url)), 'utf8').replace(/\r\n/g, '\n');

describe('public/licenses.txt', () => {
  const notices = read('public/licenses.txt');
  const titles = new Set(notices.split('\n'));
  const manifest = JSON.parse(read('package.json')) as { dependencies: Record<string, string>; devDependencies: Record<string, string> };

  it('has an entry for every dependency; run `pnpm generate-licenses` after adding one', () => {
    const missing = Object.keys(manifest.dependencies).filter((name) => !titles.has(name) && !notices.includes(`the ${name} project`));
    expect(missing).toEqual([]);
  });

  it('lists every installed icon set', () => {
    const sets = Object.keys(manifest.devDependencies).filter((name) => name.startsWith('@iconify-json/'));
    const listed = notices.slice(notices.indexOf('\nIcons\n')).match(/^Licence: /gm) ?? [];
    expect(listed.length).toBeGreaterThanOrEqual(sets.length);
  });
});
