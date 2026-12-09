// Turns Obsidian-style links into ordinary Markdown links and images, so remark-docs-links.mjs then routes them like any
// other link:
//   - `[[page]]`, `[[page|text]]`, `[[page#Heading]]` -> a link to the page (a `.md` file)
//   - `![[picture.png]]`                               -> an image
// A bare name matches a file of that name anywhere in docs/ (the vault), and `a/name` one whose path ends so, without
// case, as Obsidian's "shortest path" links do. Two files of one name need more of the path. Links in code are code,
// not text nodes, so they are left alone.
import { readdirSync } from 'node:fs';
import path from 'node:path';
import { slug } from 'github-slugger';
import { visit } from 'unist-util-visit';

const wikilink = /(!?)\[\[([^\]|#]*)(#[^\]|]*)?(?:\|([^\]]*))?\]\]/g;
const skipped = new Set(['node_modules']);

// Every file in the vault folders, as paths from the repo root.
function index(repoRoot, folders) {
	const all = [];
	const walk = (dir) => {
		let entries;
		try {
			entries = readdirSync(dir, { withFileTypes: true });
		} catch {
			return;
		}
		for (const e of entries) {
			if (e.name.startsWith('.') || skipped.has(e.name)) continue;
			const abs = path.join(dir, e.name);
			if (e.isDirectory()) walk(abs);
			else all.push(path.relative(repoRoot, abs).split(path.sep).join('/'));
		}
	};
	for (const f of folders) walk(path.join(repoRoot, f));
	return all;
}

export default function remarkWikilinks({ docsRoot, repoRoot, folders = ['docs'] }) {
	const files = index(repoRoot, folders);

	// `name` matches a file of that name anywhere; `a/name` a file whose path ends so, as in Obsidian.
	const resolve = (target, file) => {
		const name = target.trim().toLowerCase();
		const candidates = /\.[a-z0-9]+$/.test(name) ? [name] : [`${name}.md`, name];
		for (const c of candidates) {
			const found = files.filter((f) => f.toLowerCase() === c || f.toLowerCase().endsWith('/' + c));
			if (found.length === 1) return path.join(repoRoot, found[0]);
			if (found.length > 1) file.fail(`Ambiguous link "[[${target}]]": ${found.join(', ')}; give more of the path`);
		}
		file.fail(`Broken link "[[${target}]]": no such file in ${folders.join(', ')}`);
	};

	return (tree, file) => {
		if (!file.path?.startsWith(docsRoot + path.sep)) return;
		visit(tree, 'text', (node, at, parent) => {
			if (!parent || at === undefined || !node.value.includes('[[')) return;
			const parts = [];
			let last = 0;
			for (const m of node.value.matchAll(wikilink)) {
				const [whole, embed, target, heading = '', text] = m;
				if (m.index > last) parts.push({ type: 'text', value: node.value.slice(last, m.index) });
				const abs = target ? resolve(target, file) : file.path;
				let url = path.relative(path.dirname(file.path), abs).split(path.sep).join('/') || path.basename(abs);
				if (heading) url += '#' + slug(heading.slice(1));
				const label = text ?? [target.split('/').pop(), heading.slice(1)].filter(Boolean).join(' > ');
				parts.push(
					embed
						? { type: 'image', url, alt: text ?? path.basename(abs) }
						: { type: 'link', url, children: [{ type: 'text', value: label }] },
				);
				last = m.index + whole.length;
			}
			if (!parts.length) return;
			if (last < node.value.length) parts.push({ type: 'text', value: node.value.slice(last) });
			parent.children.splice(at, 1, ...parts);
			return at + parts.length;
		});
	};
}
