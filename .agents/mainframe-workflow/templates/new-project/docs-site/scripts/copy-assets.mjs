// Copies the non-markdown, non-image files in docs/ (PDFs and the like) into public/ at the same relative path, so
// the links remark-docs-links.mjs points at them resolve. Also copies docs/images/favicon.{ico,svg,png} if there is
// one. public/ is gitignored.
import { cpSync, existsSync, mkdirSync, readdirSync, rmSync } from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const site = path.resolve(fileURLToPath(import.meta.url), '../..');
const docs = path.resolve(site, '../docs');
const pub = path.join(site, 'public');

rmSync(pub, { recursive: true, force: true });
mkdirSync(pub, { recursive: true });
for (const ext of ['ico', 'svg', 'png']) {
	const icon = path.join(docs, `images/favicon.${ext}`);
	if (existsSync(icon)) cpSync(icon, path.join(pub, `favicon.${ext}`));
}

let copied = 0;
for (const entry of readdirSync(docs, { recursive: true, withFileTypes: true })) {
	if (!entry.isFile()) continue;
	const abs = path.join(entry.parentPath, entry.name);
	const rel = path.relative(docs, abs);
	// Markdown becomes pages; images are imported (and optimised) by Astro from the markdown itself.
	if (rel.endsWith('.md') || rel.startsWith('images' + path.sep) || entry.name.startsWith('.')) continue;
	mkdirSync(path.join(pub, path.dirname(rel)), { recursive: true });
	cpSync(abs, path.join(pub, rel));
	copied++;
}
console.log(`copy-assets: ${copied} file(s) from docs/ into public/`);
