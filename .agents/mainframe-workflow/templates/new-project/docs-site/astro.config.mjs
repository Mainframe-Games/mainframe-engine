// @ts-check
import { execSync } from 'node:child_process';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { slug } from 'github-slugger';
import { defineConfig } from 'astro/config';
import starlight from '@astrojs/starlight';
import mermaid from 'astro-mermaid';
import { unified } from '@astrojs/markdown-remark';
import remarkStripH1 from './plugins/remark-strip-h1.mjs';
import remarkDocsLinks from './plugins/remark-docs-links.mjs';
import remarkWikilinks from './plugins/remark-wikilinks.mjs';

// The site's name in the header and the browser tab.
const title = 'TODO: project name';

// The pages live in ../docs (Obsidian-style Markdown, the source of truth); this project only renders them.
const repoRoot = fileURLToPath(new URL('..', import.meta.url)).replace(/\/$/, '');
const docsRoot = `${repoRoot}/docs`;
// The GitHub page for links that leave docs/, read from `origin`. None means those links stay as written.
const repoUrl = (() => {
	try {
		const origin = execSync('git remote get-url origin', { cwd: repoRoot, stdio: ['ignore', 'pipe', 'ignore'] })
			.toString()
			.trim();
		const match = origin.match(/github\.com[:/](.+?)(\.git)?$/);
		return match ? `https://github.com/${match[1]}` : undefined;
	} catch {
		return undefined;
	}
})();

const h1 = (file) => readFileSync(file, 'utf-8').match(/^#[ \t]+(.+?)[ \t#]*$/m)?.[1];
// The sidebar label is the page's H1 up to the first dash or bracket ("Physics — how it works" -> "Physics").
const label = (file, fallback) => (h1(file) ?? fallback).split(/\s+[—–-]\s+|\s*\(/)[0].trim();
const md = (name) => name.endsWith('.md') && name !== 'index.md' && name !== 'README.md';

// Starlight's `autogenerate` only finds pages under src/content/docs/, which pages loaded from ../docs never are, so
// list them ourselves: each top-level .md is a link and each folder with .md files a group, in alphabetical order.
// Adding a page or a folder needs no config change.
// shortcut: only one folder level is listed; pages deeper down build but have no sidebar link. Recurse if a project
// needs nesting.
const entries = readdirSync(docsRoot, { withFileTypes: true }).sort((a, b) => a.name.localeCompare(b.name));
const pages = entries
	.filter((e) => e.isFile() && md(e.name))
	.map((e) => ({ label: label(`${docsRoot}/${e.name}`, e.name), link: `/${slug(e.name.replace(/\.md$/, ''))}/` }));
const groups = entries
	.filter((e) => e.isDirectory())
	.map((e) => ({
		label: e.name.charAt(0).toUpperCase() + e.name.slice(1).replace(/[-_]/g, ' '),
		collapsed: true, // Starlight still opens the group holding the current page
		items: readdirSync(`${docsRoot}/${e.name}`)
			.filter(md)
			.map((f) => ({
				slug: `${e.name}/${slug(f.replace(/\.md$/, ''))}`, // the glob loader's entry id
				label: label(`${docsRoot}/${e.name}/${f}`, f),
			}))
			.sort((a, b) => a.label.localeCompare(b.label)),
	}))
	.filter((g) => g.items.length);

const favicon = ['ico', 'svg', 'png'].find((ext) => existsSync(`${docsRoot}/images/favicon.${ext}`));

export default defineConfig({
	// Astro 7 defaults to the Sätteri processor; these are remark plugins, so use the unified one
	// (Starlight and astro-mermaid both add their own plugins to whichever processor is configured).
	markdown: {
		processor: unified({
			// Wikilinks first: they become ordinary links that remarkDocsLinks then routes.
			remarkPlugins: [remarkStripH1, [remarkWikilinks, { docsRoot, repoRoot }], [remarkDocsLinks, { docsRoot, repoRoot, repoUrl }]],
		}),
	},
	integrations: [
		// Must come before starlight so its remark step sees ```mermaid fences before Expressive Code does.
		mermaid({ autoTheme: true }),
		starlight({
			title,
			...(favicon && { favicon: `/favicon.${favicon}` }), // copied by scripts/copy-assets.mjs
			...(repoUrl && { social: [{ icon: 'github', label: 'GitHub', href: repoUrl }] }),
			sidebar: [{ label: 'Home', link: '/' }, ...pages, ...groups],
		}),
	],
	// The dev server reads Markdown and images from ../docs.
	vite: { server: { fs: { allow: [repoRoot] } } },
});
