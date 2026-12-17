// https://nuxt.com/docs/api/configuration/nuxt-config

import tailwindcss from '@tailwindcss/vite';
import { readFileSync } from 'node:fs';
import path from 'node:path';

const { devDependencies } = JSON.parse(readFileSync(path.resolve(__dirname, 'package.json'), 'utf8'));
const iconifyPackagePrefix = '@iconify-json/';
const installedIconCollections = Object.keys(devDependencies)
  .filter((name) => name.startsWith(iconifyPackagePrefix))
  .map((name) => name.slice(iconifyPackagePrefix.length));

export default defineNuxtConfig({
  compatibilityDate: '2025-07-14',
  devtools: { enabled: true },
  features: {
    inlineStyles: false,
  },
  runtimeConfig: {
    // Server-only: shared secret sent on SSR-originated API calls so the API can exempt
    // first-party server rendering from the per-IP anonymous rate limit. Empty in dev.
    ssrBypassKey: process.env.NUXT_SSR_BYPASS_KEY || '',
    kamiUrl: process.env.NUXT_KAMI_URL || '',
    kamiKey: process.env.NUXT_KAMI_KEY || '',
    public: {
      beatOnLocalhost: process.env.NUXT_PUBLIC_BEAT_ON_LOCALHOST === '1',
      baseURL: process.env.NUXT_PUBLIC_BASE_URL || 'https://localhost:7299/api/',
      googleSignInClientId: process.env.NUXT_PUBLIC_GOOGLE_SIGNIN_CLIENT_ID || '',
      communityUrl: process.env.NUXT_PUBLIC_COMMUNITY_URL || 'https://community.jiten.moe',
      legal: {
        publisherName: process.env.NUXT_PUBLIC_LEGAL_PUBLISHER_NAME || '',
        publicationDirector: process.env.NUXT_PUBLIC_LEGAL_PUBLICATION_DIRECTOR || '',
        siren: process.env.NUXT_PUBLIC_LEGAL_SIREN || '',
        siret: process.env.NUXT_PUBLIC_LEGAL_SIRET || '',
        address: process.env.NUXT_PUBLIC_LEGAL_ADDRESS || '',
      },
      ...(process.env.NUXT_PUBLIC_RECAPTCHA_V2_SITE_KEY
        ? {
            recaptcha: {
              v2SiteKey: process.env.NUXT_PUBLIC_RECAPTCHA_V2_SITE_KEY,
            },
          }
        : {}),
    },
  },
  modules: [
    '@nuxt/eslint',
    '@primevue/nuxt-module',
    '@nuxt/icon',
    '@pinia/nuxt',
    '@nuxtjs/seo',
    '@nuxt/fonts',
    '@nuxt/content',
    '@nuxt/scripts',
    ...(process.env.NUXT_PUBLIC_GOOGLE_SIGNIN_CLIENT_ID ? ['nuxt-vue3-google-signin'] : []),
    ...(process.env.NUXT_PUBLIC_RECAPTCHA_V2_SITE_KEY ? ['vue-recaptcha/nuxt'] : []),
    // @nuxtjs/mdc marks its `#mdc-imports`/`#mdc-configs` imports @vite-ignore, so the browser receives
    // the bare specifier and throws. Nuxt escalates that to app:chunkError and hard-reloads the page.
    (_options, nuxt) => {
      nuxt.hook('vite:extendConfig', (config, { isClient }) => {
        if (!isClient) return;
        config.plugins ||= [];
        config.plugins.push({
          name: 'jiten:mdc-resolve-virtual-imports',
          enforce: 'pre',
          transform(code: string, id: string) {
            if (!id.includes('@nuxtjs/mdc') || !id.includes('runtime/parser/index')) return;
            return { code: code.replace(/\s*\/\* @vite-ignore \*\//g, ''), map: null };
          },
        });
      });
    },
  ],
  content: {
    // Use Node 22.5+ built-in node:sqlite — no native better-sqlite3 build needed in dev,
    // CI, or the Alpine production image (which runs Node 23).
    experimental: { sqliteConnector: 'native' },
  },
  experimental: {
    // Each deploy ships a fresh image, so the previous build's hashed /_nuxt chunks 404 instantly.
    // The default 'automatic' only recovers on router navigation, leaving hydration-time preload
    // failures to render the error page
    emitRouteChunkError: 'automatic-immediate',
    // Nuxt's own poll fires app:manifest:update, which 'automatic-immediate' turns into a reload mid-review;
    // plugins/05.build-update.client.ts polls instead and prompts.
    checkOutdatedBuildInterval: false,
    // The import map keeps chunk hashes stable while their __vite__mapDeps still name the entry JS and CSS,
    // so the CDN serves stale chunks that inject a previous build's entry CSS over the current one.
    entryImportMap: false,
  },
  icon: {
    serverBundle: { collections: installedIconCollections },
    clientBundle: {
      scan: { globInclude: ['app/components/AppHeader*.vue'] },
    },
  },
  primevue: {
    // Build-time theme import; putting the preset in `options.theme` instead would serialise
    // ~134KB of design tokens into __NUXT__.config on every SSR response.
    importTheme: { from: '~/theme/jiten.ts' },
  },
  vite: {
    plugins: [tailwindcss()],
    $client: {
      build: {
        rolldownOptions: {
          output: {
            codeSplitting: {
              // Both groups are limited to what the entry imports statically, so lazily loaded code never lands on every page.
              groups: [
                // Only libraries that never import app or Nuxt virtual modules, so the chunk changes on upgrades and not on every deploy.
                {
                  name: 'vendor',
                  test: /node_modules[\\/](vue|@vue|vue-router|pinia|primevue|@primevue|@primeuix|unhead|@unhead|ofetch|ufo|defu|destr|hookable|ohash)[\\/]/,
                  tags: ['$initial'],
                  priority: 2,
                },
                { name: 'initial', tags: ['$initial'], priority: 1 },
              ],
            },
          },
        },
      },
    },
    build: {
      rollupOptions: {
        external: ['open'],
      },
    },
  },
  css: ['~/assets/css/main.css'],
  sitemap: {
    sources: ['/api/__sitemap__/urls'],
    // Member-only tools: thin or login-gated for crawlers, so a sitemap entry only earns a redirect report.
    exclude: ['/jiten-plus/frequency-lists', '/jiten-plus/immersion-plan', '/polls'],
  },
  nitro: {
    // SSR is CPU-bound, so a single process caps throughput at one core; NITRO_CLUSTER_WORKERS sets the count at runtime.
    preset: 'node-cluster',
    externals: {
      // satori loads hb.wasm through a runtime string, so the build trace misses it and og-image 500s.
      // harfbuzzjs is a direct dependency only so this specifier resolves; keep it pinned to satori's version.
      traceInclude: ['harfbuzzjs/hb.wasm'],
    },
  },
  routeRules: {
    '/_nuxt/**': { ssr: false },
    '/.well-known/**': { ssr: false },
    // Noindexed, per-user page hammered by scrapers that ignore robots.txt
    '/decks/media/*/vocabulary': { ssr: false },
    // FAQ migrated into the Guides system; preserve existing ranking/backlinks.
    '/faq': { redirect: { to: '/guides', statusCode: 301 } },
    // Frequency lists moved, old URL kept for Yomitan and other backlinks
    '/other': { redirect: { to: '/frequency-dictionaries', statusCode: 301 } },
    // Legacy numeric media-type list URLs; slugs are the canonical form. Keep in sync with mediaTypeSlugMap.
    '/decks/media/list/1': { redirect: { to: '/decks/media/list/anime', statusCode: 301 } },
    '/decks/media/list/2': { redirect: { to: '/decks/media/list/drama', statusCode: 301 } },
    '/decks/media/list/3': { redirect: { to: '/decks/media/list/movies', statusCode: 301 } },
    '/decks/media/list/4': { redirect: { to: '/decks/media/list/novels', statusCode: 301 } },
    '/decks/media/list/5': { redirect: { to: '/decks/media/list/non-fiction', statusCode: 301 } },
    '/decks/media/list/6': { redirect: { to: '/decks/media/list/video-games', statusCode: 301 } },
    '/decks/media/list/7': { redirect: { to: '/decks/media/list/visual-novels', statusCode: 301 } },
    '/decks/media/list/8': { redirect: { to: '/decks/media/list/web-novels', statusCode: 301 } },
    '/decks/media/list/9': { redirect: { to: '/decks/media/list/manga', statusCode: 301 } },
    '/decks/media/list/10': { redirect: { to: '/decks/media/list/audio', statusCode: 301 } },
    '/decks/media/list/11': { redirect: { to: '/decks/media/list/youtube', statusCode: 301 } },
    '/mentions-legales': { robots: 'noindex, follow' },
    '/cgv': { robots: 'noindex, follow' },
    '/cgv-fr': { robots: 'noindex, follow' },
  },
  $production: {
    routeRules: {
      /** Without includeSubDomains: browsers would force https on every jiten.moe subdomain for a year. */
      '/**': { headers: { 'Strict-Transport-Security': 'max-age=31536000' } },
    },
  },
  app: {
    head: {
      title: 'Jiten',
      htmlAttrs: {
        lang: 'en',
      },
      script: [
        {
          innerHTML: `(function(){try{var r=(document.cookie.match(/jiten-theme-mode=([^;]+)/)||[])[1];var m=r?decodeURIComponent(r).replace(/^"|"$/g,''):'auto';var d=m==='dark'||(m!=='light'&&window.matchMedia('(prefers-color-scheme:dark)').matches);if(d)document.documentElement.classList.add('dark-mode')}catch(e){}})()`,
          tagPosition: 'head',
        },
      ],
      link: [
        // Build assets carry `crossorigin`, so the warmed connection must be anonymous-CORS
        ...(process.env.NUXT_APP_CDN_URL ? [{ rel: 'preconnect', href: process.env.NUXT_APP_CDN_URL, crossorigin: 'anonymous' as const }] : []),
        { rel: 'icon', type: 'image/svg+xml', href: '/favicon.svg' },
        { rel: 'icon', type: 'image/png', sizes: '96x96', href: '/favicon-96x96.png' },
        { rel: 'icon', type: 'image/x-icon', sizes: '48x48', href: '/favicon.ico' },
        { rel: 'apple-touch-icon', sizes: '180x180', href: '/apple-touch-icon.png' },
        { rel: 'manifest', href: '/site.webmanifest' },
        { rel: 'preconnect', href: 'https://cdn.jiten.moe' },
      ],
    },
  },
  site: {
    url: 'https://jiten.moe',
    name: 'Jiten',
    description: 'Vocabulary lists and Anki decks for all your Japanese media.',
  },
  schemaOrg: {
    identity: {
      type: 'Organization',
      name: 'Jiten',
      url: 'https://jiten.moe',
      logo: 'https://jiten.moe/web-app-manifest-512x512.png',
      sameAs: ['https://github.com/Sirush/Jiten', 'https://discord.gg/cZWM7b4wzk', 'https://community.jiten.moe','https://patreon.com/JitenMoe', 'https://ko-fi.com/jiten'],
    },
  },
  ogImage: {
    runtimeCacheStorage: {
      driver: 'lruCache',
      // Allocated per cluster worker, so the real footprint is this times NITRO_CLUSTER_WORKERS.
      max: 150,
      maxSize: 32 * 1024 * 1024,
    },
    // OG components render Japanese deck titles; without the japanese subset Satori falls back to tofu.
    fontSubsets: ['latin', 'japanese'],
  },
  fonts: {
    // Present only for nuxt-og-image's Satori renderer, which requires @nuxt/fonts for any
    // non-Inter font. Site text keeps loading through @fontsource-variable/noto-sans-jp in
    // main.css; every provider but local is disabled so the module cannot inject fonts of its own.
    providers: {
      google: false,
      googleicons: false,
      bunny: false,
      fontshare: false,
      fontsource: false,
      adobe: false,
      npm: false,
    },
    families: [
      {
        name: 'Noto Sans JP',
        src: '/fonts/NotoSansJP-Regular.ttf',
        weight: 400,
        global: true,
      },
    ],
  },
  ...(process.env.NUXT_PUBLIC_GOOGLE_SIGNIN_CLIENT_ID
    ? {
        googleSignIn: {
          clientId: process.env.NUXT_PUBLIC_GOOGLE_SIGNIN_CLIENT_ID,
        },
      }
    : {}),
  devServer:
    process.env.NODE_ENV === 'development'
      ? {
          host: 'localhost',
          https: {
            key: path.resolve(__dirname, 'localhost-key.pem'),
            cert: path.resolve(__dirname, 'localhost.pem'),
          },
        }
      : {},
});
