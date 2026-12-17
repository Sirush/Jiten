import { existsSync, readFileSync, readdirSync, realpathSync, writeFileSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const extra = path.join(root, 'scripts', 'third-party-licenses');
const rule = '='.repeat(80);

/** Frameworks and build tools whose own dependencies are tooling that never reaches a visitor; they are listed without them. */
const WITHOUT_DEPENDENCIES = new Set([
  '@nuxt/content',
  '@nuxt/fonts',
  '@nuxt/icon',
  '@nuxt/scripts',
  '@nuxtjs/mdc',
  '@nuxtjs/seo',
  '@pinia/nuxt',
  '@resvg/resvg-js',
  '@tailwindcss/vite',
  'fontless',
  'nuxt',
  'patch-package',
  'satori',
  'tailwindcss',
  'tailwindcss-primeui',
  'unifont',
  'vue-router',
]);

/** Icon sets that are fetched by name at build time and so have no installed package to read. */
const REMOTE_ICON_SETS = [
  { name: 'MingCute Icon', author: 'MingCute Design', url: 'https://github.com/Richard9394/MingCute', licence: 'Apache-2.0' },
  { name: 'Simple Icons', author: 'Simple Icons Collaborators', url: 'https://github.com/simple-icons/simple-icons', licence: 'CC0-1.0' },
  { name: 'SVG Spinners', author: 'Utkarsh Verma', url: 'https://github.com/n3r4zzurr0/svg-spinners', licence: 'MIT' },
];

const readJson = (file) => JSON.parse(readFileSync(file, 'utf8').replace(/^﻿/, ''));
const readText = (file) => readFileSync(file, 'utf8').replace(/^﻿/, '').replace(/\r\n?/g, '\n').replace(/^\n+/, '').trimEnd();

function findPackage(name, from) {
  for (let folder = from; ; folder = path.dirname(folder)) {
    const candidate = path.join(folder, 'node_modules', ...name.split('/'));
    if (existsSync(path.join(candidate, 'package.json'))) return realpathSync(candidate);
    if (folder === path.dirname(folder)) return null;
  }
}

function licenceName(meta) {
  if (typeof meta.license === 'string') return meta.license;
  if (meta.license?.type) return meta.license.type;
  if (Array.isArray(meta.licenses)) return meta.licenses.map((entry) => entry.type).join(' OR ');
  return 'not stated';
}

function sourceUrl(meta) {
  const repository = typeof meta.repository === 'string' ? meta.repository : meta.repository?.url;
  const url = repository
    ?.replace(/^git\+/, '')
    .replace(/^git:\/\//, 'https://')
    .replace(/^git@github\.com:/, 'https://github.com/')
    .replace(/^github:/, 'https://github.com/')
    .replace(/\.git$/, '');
  if (url && /^[\w.-]+\/[\w.-]+$/.test(url)) return `https://github.com/${url}`;
  return url || meta.homepage || `https://www.npmjs.com/package/${meta.name}`;
}

function licenceText(folder) {
  const files = readdirSync(folder)
    .filter((file) => /^(licen[cs]e|copying|notice)/i.test(file))
    .sort();
  return files.map((file) => readText(path.join(folder, file))).join('\n\n');
}

const manifest = readJson(path.join(root, 'package.json'));
const packages = new Map();

function collect(name, from, withDependencies) {
  const folder = findPackage(name, from);
  if (!folder) throw new Error(`${name} is not installed; run pnpm install first.`);
  const meta = readJson(path.join(folder, 'package.json'));
  if (packages.has(meta.name)) return;
  packages.set(meta.name, { meta, folder });
  if (!withDependencies) return;
  for (const dependency of Object.keys(meta.dependencies ?? {})) {
    if (!dependency.startsWith('@types/')) collect(dependency, folder, true);
  }
}

for (const name of Object.keys(manifest.dependencies)) collect(name, root, !WITHOUT_DEPENDENCIES.has(name));

const section = (title, lines, body) => [rule, title, ...lines, rule, '', body, ''].join('\n');
const sections = [];

sections.push(
  section(
    'RNNoise (noise reduction for voice recordings)',
    ['https://github.com/xiph/rnnoise', 'Licence: BSD-3-Clause'],
    readText(path.join(extra, 'rnnoise.txt'))
  )
);

sections.push(
  section(
    'Jiten Kanji Parts (font for rare kanji components)',
    ['https://github.com/notofonts/noto-cjk', 'https://github.com/Fitzgerald-Porthmouth-Koenigsegg/Plangothic_Project', 'Licence: OFL-1.1'],
    readText(path.join(extra, 'jiten-kanji-parts.txt'))
  )
);

const heif = packages.get('libheif-js');
sections.push(
  section(
    'libheif and libde265 (reading HEIC images)',
    ['https://github.com/strukturag/libheif', 'https://github.com/strukturag/libde265', 'Licence: LGPL-3.0'],
    [
      'The site reads HEIC images in the browser with libheif and libde265, unmodified, as',
      `built for the web by the libheif-js project (version ${heif.meta.version}):`,
      'https://github.com/catdad-experiments/libheif-js',
      '',
      'Both libraries are free software under the GNU Lesser General Public License,',
      'version 3. Their source code is available at the addresses above. The text of that',
      'licence follows, then the GNU General Public License it builds on.',
      '',
      licenceText(heif.folder),
      '',
      readText(path.join(extra, 'gpl-3.0.txt')),
    ].join('\n')
  )
);
packages.delete('libheif-js');

const byName = [...packages.values()].sort((a, b) => a.meta.name.localeCompare(b.meta.name));
for (const { meta, folder } of byName) {
  const text = licenceText(folder);
  const holder = typeof meta.author === 'string' ? meta.author : meta.author?.name;
  const fallback = holder ? `Copyright ${holder}. No licence file is included in the package.` : 'No licence file is included in the package.';
  sections.push(section(meta.name, [sourceUrl(meta), `Licence: ${licenceName(meta)}`], text || fallback));
}

const iconSets = Object.keys(manifest.devDependencies)
  .filter((name) => name.startsWith('@iconify-json/'))
  .map((name) => readJson(path.join(findPackage(name, root), 'info.json')))
  .map((info) => ({ name: info.name, author: info.author.name, url: info.author.url, licence: info.license.spdx }));
const icons = [...iconSets, ...REMOTE_ICON_SETS]
  .sort((a, b) => a.name.localeCompare(b.name))
  .map((set) => `${set.name}, by ${set.author}\n${set.url}\nLicence: ${set.licence}`)
  .join('\n\n');
sections.push(section('Icons', ['The site draws its icons from the sets below.'], icons));

const header = [
  'Open-source software used by jiten.moe',
  '',
  'The site includes the software below. Each entry gives the licence it is',
  'distributed under.',
  '',
  '',
].join('\n');

const output = path.join(root, 'public', 'licenses.txt');
writeFileSync(output, header + sections.join('\n'));
console.log(`${packages.size + 2} packages and ${iconSets.length + REMOTE_ICON_SETS.length} icon sets written to ${path.relative(root, output)}`);
