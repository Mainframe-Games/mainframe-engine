// Rewrites the relative links docs/ pages use on GitHub into links that work on the Starlight site:
//   - `other.md#anchor`         -> `/section/other/#anchor` (slugified like Astro's glob loader ids)
//   - a docs/ folder with an index.md -> its route; one without -> the folder on GitHub
//   - anything outside docs/ (`../README.md`) -> the file on GitHub, or left as is when there is no remote
//   - other files inside docs/ (a PDF) -> absolute path, served from public/ by copy-assets.mjs; a PDF downloads
// Images are `image` nodes, not links, and are left to Astro's asset pipeline.
import { existsSync, statSync } from 'node:fs';
import path from 'node:path';
import { slug } from 'github-slugger';
import { visit } from 'unist-util-visit';

const external = /^([a-z][a-z0-9+.-]*:|\/|#)/i;

export default function remarkDocsLinks({ docsRoot, repoRoot, repoUrl, base = '/' }) {
	const site = (p) => base.replace(/\/$/, '') + p;
	const github = (abs, url) => {
		if (!repoUrl) return url;
		const kind = statSync(abs).isDirectory() ? 'tree' : 'blob';
		const rel = path.relative(repoRoot, abs).split(path.sep).map(encodeURIComponent).join('/');
		return `${repoUrl}/${kind}/HEAD/${rel}`;
	};
	// `design/overview.md` -> `/design/overview/`, `index.md` -> `/`
	const route = (relMd) => {
		const id = relMd.replace(/\.md$/, '').split(path.sep).map((s) => slug(s)).join('/');
		const trimmed = id.replace(/(^|\/)index$/, '');
		return site(trimmed ? `/${trimmed}/` : '/');
	};

	const rewrite = (url, file) => {
		if (!url || external.test(url)) return url;
		const [, target, suffix = ''] = url.match(/^([^?#]*)(.*)$/);
		let decoded = target;
		try {
			decoded = decodeURI(target);
		} catch {}
		const abs = path.resolve(path.dirname(file.path), decoded);
		// A typo'd link would otherwise 404 silently; failing here breaks `just docs-build` instead.
		if (!existsSync(abs)) file.fail(`Broken link "${url}": ${path.relative(repoRoot, abs)} does not exist`);
		const rel = path.relative(docsRoot, abs);
		if (rel.startsWith('..') || path.isAbsolute(rel)) return github(abs, url);
		if (abs.endsWith('.md')) return route(rel) + suffix;
		if (statSync(abs).isDirectory()) {
			return existsSync(path.join(abs, 'index.md')) ? route(path.join(rel, 'index.md')) + suffix : github(abs, url);
		}
		return site('/' + rel.split(path.sep).map(encodeURIComponent).join('/')) + suffix;
	};

	return (tree, file) => {
		if (!file.path?.startsWith(docsRoot + path.sep)) return;
		visit(tree, ['link', 'definition'], (node) => {
			const local = node.url && !external.test(node.url);
			node.url = rewrite(node.url, file);
			if (node.type === 'link' && local && /\.pdf$/i.test(node.url) && node.url.startsWith(site('/'))) {
				const name = decodeURIComponent(node.url.split('/').pop());
				node.data = { ...node.data, hProperties: { ...node.data?.hProperties, download: name } };
			}
		});
	};
}
