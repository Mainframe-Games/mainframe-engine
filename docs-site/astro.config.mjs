// The engine's website (docs/tools/docs-site.md): a landing page at / (src/pages/index.astro) and, under /docs/, Astro
// Starlight over the repository's Markdown, which scripts/sync-docs.mjs turns into src/content/docs. Deployed to GitHub
// Pages by .github/workflows/docs.yml.
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import { unified } from '@astrojs/markdown-remark';
import remarkMath from 'remark-math';
import rehypeKatex from 'rehype-katex';
import starlightSiteGraph from 'starlight-site-graph';
import remarkMermaid from './src/plugins/remark-mermaid.mjs';
import { base, listAreas, listRedirects, proposalsFolder, repoUrl, version } from './scripts/sync-docs.mjs';

export default defineConfig({
  site: process.env.DOCS_SITE ?? 'https://engine.mainframe.games',
  base,
  trailingSlash: 'always',
  // Math is Obsidian's: sync-docs.mjs turns `$x$` into `$$x$$`, so a single dollar in prose (a price) stays text.
  markdown: {
    processor: unified({
      remarkPlugins: [remarkMermaid, [remarkMath, { singleDollarTextMath: false }]],
      rehypePlugins: [rehypeKatex],
    }),
  },
  // Mermaid is one large lazy chunk, loaded only on pages with diagrams.
  vite: {
    build: { chunkSizeWarningLimit: 4096 },
    // The graph's link matcher (picomatch, inside starlight-site-graph) reads these two from Node's `process`, which
    // a browser does not have.
    // __DOCS_REDIRECTS__: the old addresses src/pages/docs/design/[name].astro forwards (redirects.json, resolved here
    // because the built page cannot read the repository).
    define: {
      'process.platform': '"browser"',
      'process.version': '"v22.0.0"',
      __DOCS_REDIRECTS__: JSON.stringify(listRedirects()),
    },
  },
  integrations: [
    starlight({
      // Obsidian's backlinks and graph view, in the right sidebar under the table of contents.
      plugins: [starlightSiteGraph()],
      title: `Mainframe Engine ${version}`,
      description: 'Design documentation for Mainframe Engine: a C# game engine on Vulkan with a Godot-style node tree.',
      logo: { src: './src/assets/logo.svg', alt: 'Mainframe Engine' },
      favicon: '/favicon.svg',
      head: [
        { tag: 'link', attrs: { rel: 'icon', href: base + 'logo-512.png', type: 'image/png', sizes: '512x512' } },
        { tag: 'meta', attrs: { name: 'theme-color', content: '#15171c' } },
      ],
      social: [{ icon: 'github', label: 'GitHub', href: repoUrl }],
      customCss: ['katex/dist/katex.min.css', './src/styles/theme.css', './src/styles/landing.css'],
      components: {
        Head: './src/components/Head.astro',
        Hero: './src/components/Hero.astro',
        Search: './src/components/Search.astro',
        SocialIcons: './src/components/SocialIcons.astro',
      },
      tableOfContents: { minHeadingLevel: 2, maxHeadingLevel: 3 },
      expressiveCode: {
        themes: ['github-dark-default', 'github-light'],
        shiki: { langAlias: { slang: 'hlsl' } }, // the engine's shaders (Slang is HLSL-derived)
        styleOverrides: {
          borderRadius: '6px',
          borderColor: 'var(--sl-color-hairline)',
          codeBackground: 'var(--mf-field)',
          codeFontFamily: "'Roboto Mono', ui-monospace, monospace",
          uiFontFamily: "'Lato', sans-serif",
          frames: { editorTabBarBackground: 'var(--mf-raised)', terminalTitlebarBackground: 'var(--mf-raised)' },
        },
      },
      sidebar: [
        {
          label: 'Start',
          items: [
            { label: 'Overview', link: '/docs/' },
            { label: 'Getting started', slug: 'docs/getting-started' },
            { label: 'Milestones', slug: 'docs/milestones' },
            { label: 'Brand', slug: 'docs/brand' },
          ],
        },
        // One section per engine area: a folder of docs/, labelled by its README.md (its Overview page).
        ...listAreas().map((area) => ({ label: area.label, collapsed: true, items: [{ autogenerate: { directory: area.route } }] })),
        { label: 'Proposals', collapsed: true, items: [{ autogenerate: { directory: `docs/${proposalsFolder}` } }] },
      ],
    }),
  ],
});
