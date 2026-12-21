// Builds the Starlight content from the repository's Markdown (docs/tools/docs-site.md):
//   docs/README.md               → /docs/         (the docs overview; / is the landing page, src/pages/index.astro)
//   docs/getting-started.md      → /docs/getting-started/
//   docs/milestones.md           → /docs/milestones/
//   docs/<area>/README.md        → /docs/<area>/  (the area's overview: audio, rendering, physics, …)
//   docs/<area>/<name>.md        → /docs/<area>/<name>/
//   docs/<area>/<sub>/README.md  → /docs/<area>/<sub>/         (one nested level: docs/upgrade/2.0 → /docs/upgrade/2-0/)
//   docs/<area>/<sub>/<name>.md  → /docs/<area>/<sub>/<name>/
//   docs/proposals/*.md          → /docs/proposals/<name>/
//   docs/images/brand/README.md  → /docs/brand/
// Every folder of docs/ is an engine area with its own sidebar section, except the unpublished ones (docs/notes,
// docs/superpowers, docs/images). The old /docs/design/<name>/ addresses redirect (redirects.json).
// Plans (docs/superpowers/) and ADRs (memory/decisions/) are not published; links to them go to GitHub.
// Each page gets frontmatter (title from its first "# " heading, sidebar label, edit link). Links are rewritten: to
// another synced page → its route; into docs/images → the copied image; to any other repository file → GitHub.
// The docs are also an Obsidian vault: wikilinks, embeds, callouts, properties, tags, highlights, comments, block
// identifiers and math are turned into what Starlight renders (obsidian.mjs; docs/tools/docs-site.md#obsidian-syntax).
// Generated output (src/content/docs, src/assets: logo, fonts, icons; public/images, public/favicon.svg,
// public/logo-512.png) is ignored by git. `node scripts/sync-docs.mjs` runs once (`--strict`: a link warning fails
// it, as CI does); dev.mjs imports `syncAll`/`syncPages` and re-runs them on changes.
import fs from 'node:fs';
import path from 'node:path';
import { execFileSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';
import * as obsidian from './obsidian.mjs';

export const siteRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
export const repoRoot = path.resolve(siteRoot, '..');
export const repoUrl = 'https://github.com/Mainframe-Games/mainframe-engine';
export const branch = 'main';
/** The site's base path; "/" for the custom domain engine.mainframe.games. DOCS_BASE overrides it, e.g. "/mainframe-engine/" for a github.io project site. */
export const base = normaliseBase(process.env.DOCS_BASE ?? '/');

/**
 * The engine version the docs describe: the latest release tag (vX.Y.Z, docs/export/release.md) reachable from the
 * checked-out commit, or 'dev' without one. DOCS_VERSION overrides it. Needs the tags and the history back to them.
 */
export const version = process.env.DOCS_VERSION ?? releaseVersion();

function releaseVersion() {
  try {
    return execFileSync('git', ['describe', '--tags', '--abbrev=0', '--match', 'v[0-9]*.[0-9]*.[0-9]*'], {
      cwd: repoRoot,
      encoding: 'utf8',
      stdio: ['ignore', 'pipe', 'ignore'],
    }).trim();
  } catch {
    return 'dev';
  }
}

const contentDir = path.join(siteRoot, 'src', 'content', 'docs');
const publicDir = path.join(siteRoot, 'public');

/** Source folders watched by dev.mjs (relative to the repository). */
export const watchRoots = ['docs'];

function normaliseBase(b) {
  if (!b.startsWith('/')) b = '/' + b;
  return b.endsWith('/') ? b : b + '/';
}

const toPosix = (p) => p.split(path.sep).join('/');

/** The page route (no leading or trailing slash) of a repository-relative Markdown file, or null. Every page is under docs/. */
export function routeOf(rel) {
  rel = toPosix(rel);
  if (rel === 'docs/README.md') return 'docs';
  if (rel === 'docs/getting-started.md') return 'docs/getting-started';
  if (rel === 'docs/milestones.md') return 'docs/milestones';
  if (rel === 'docs/images/brand/README.md') return 'docs/brand';
  const m = /^docs\/([^/]+)\/(?:([^/]+)\/)?([^/]+)\.md$/.exec(rel);
  if (!m || unpublishedFolders.has(m[1])) return null;
  // A nested folder's dots become dashes ("2.0" → "2-0"): Astro drops them from a folder's slug.
  const folder = m[2] === undefined ? 'docs/' + slug(m[1]) : `docs/${slug(m[1])}/${slug(m[2]).replaceAll('.', '-')}`;
  return m[3] === 'README' ? folder : `${folder}/${slug(m[3])}`;
}

/** Folders of docs/ that are not on the site: working notes, plans, and the images (copied, not pages). */
const unpublishedFolders = new Set(['notes', 'superpowers', 'images']);
/** The folder of proposals: a section of its own, after the areas. */
export const proposalsFolder = 'proposals';

/** The engine area (the folder under docs/) a source file belongs to, or null: `docs/audio/audio.md` → `audio`. */
export function areaOf(rel) {
  const m = /^docs\/([^/]+)\/[^/]+\.md$/.exec(toPosix(rel));
  return m && !unpublishedFolders.has(m[1]) && m[1] !== proposalsFolder ? m[1] : null;
}

const isAreaOverview = (rel) => areaOf(rel) !== null && rel.endsWith('/README.md');
/** The README.md of a folder inside an area (`docs/upgrade/2.0/README.md`): that folder's overview page. */
const isNestedOverview = (rel) => /^docs\/[^/]+\/[^/]+\/README\.md$/.test(rel) && rel !== 'docs/images/brand/README.md' && routeOf(rel) !== null;

/**
 * The areas for the sidebar, by label: every folder of docs/ with a published page. The label is the title of the
 * area's README.md, or the folder's name without one.
 */
export function listAreas() {
  const areas = new Map();
  for (const rel of listSources()) {
    const area = areaOf(rel);
    if (area === null) continue;
    if (!areas.has(area)) areas.set(area, { folder: area, route: 'docs/' + slug(area), label: area[0].toUpperCase() + area.slice(1) });
    if (isAreaOverview(rel)) areas.get(area).label = titleOf(rel);
  }
  return [...areas.values()].sort((a, b) => a.label.localeCompare(b.label));
}

/** A note's title: its `title` property, else its first `# ` heading, else its file name. */
function titleOf(rel) {
  const note = readNote(rel);
  return note.properties.title ?? obsidian.headings(note.lines).find((h) => h.level === 1)?.text ?? path.basename(rel, '.md');
}

/**
 * The old addresses that still work (redirects.json: old route → the source file that page is now), as
 * `{ from, to }` routes. A redirect to a file that is gone or unpublished is left out, with a warning.
 */
export function listRedirects(warnings = []) {
  const map = JSON.parse(fs.readFileSync(path.join(siteRoot, 'redirects.json'), 'utf8'));
  const out = [];
  for (const [from, rel] of Object.entries(map)) {
    const to = pageRoute(rel);
    if (to === null || !fs.existsSync(path.join(repoRoot, rel))) warnings.push(`docs-site/redirects.json: ${from} points at ${rel}, which is not a published page`);
    else out.push({ from, to });
  }
  return out;
}

const slug = (name) => name.toLowerCase().replace(/[^a-z0-9._-]+/g, '-');

/** Every file under `dir`, repository-relative (dot files and folders skipped). */
function walk(dir, out = []) {
  const abs = path.join(repoRoot, dir);
  if (!fs.existsSync(abs)) return out;
  for (const entry of fs.readdirSync(abs, { withFileTypes: true })) {
    if (entry.name.startsWith('.')) continue;
    const rel = dir + '/' + entry.name;
    if (entry.isDirectory()) walk(rel, out);
    else out.push(rel);
  }
  return out;
}

/** Every synced source file, repository-relative: the pages with a route, minus the notes with `publish: false`. */
export function listSources() {
  const out = [];
  for (const root of watchRoots)
    for (const rel of walk(root)) if (rel.endsWith('.md') && routeOf(rel) !== null && readNote(rel).properties.publish) out.push(rel);
  return out.sort();
}

// ── The vault ───────────────────────────────────────────────────────────────

/** Folders whose files a wikilink can name: the published docs and the notes that link to GitHub (ADRs, plans). */
const vaultRoots = ['docs', 'memory'];

const noteCache = new Map();
let vault = null;

/** A note's properties and body lines (frontmatter removed), read once per sync. */
function readNote(rel) {
  let note = noteCache.get(rel);
  if (!note) {
    const { properties, body } = obsidian.parseProperties(fs.readFileSync(path.join(repoRoot, rel), 'utf8').replace(/\r\n/g, '\n'));
    note = { properties, lines: body.split('\n') };
    noteCache.set(rel, note);
  }
  return note;
}

/** Forgets what the last sync read, so the next one sees the files as they are now. */
function resetVault() {
  noteCache.clear();
  vault = null;
}

function getVault() {
  if (vault) return vault;
  const files = vaultRoots.flatMap((root) => walk(root));
  const aliases = new Map();
  for (const rel of files)
    if (rel.endsWith('.md') && routeOf(rel) !== null) for (const alias of readNote(rel).properties.aliases) aliases.set(alias, rel);
  return (vault = obsidian.createVault(files, aliases, (rel) => rel.startsWith(`docs/${proposalsFolder}/`)));
}

/** The route of a published page, or null (no route, or `publish: false`). */
function pageRoute(rel) {
  const route = routeOf(rel);
  return route !== null && fs.existsSync(path.join(repoRoot, rel)) && !readNote(rel).properties.publish ? null : route;
}

// ── Markdown transforms ─────────────────────────────────────────────────────

const yaml = (s) => JSON.stringify(s); // JSON strings are valid YAML double-quoted scalars
const plain = obsidian.plain;
const escapeHtml = (s) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;');

function sidebarLabel(route, title) {
  if (route.startsWith('docs/proposals/')) return title.replace(/^Proposal:\s*/i, '');
  return title;
}

/** Where a repository file lives on the site: a page's route, a copied image, or the file on GitHub. */
function urlOf(rel, hash, fromRel, warnings) {
  const route = pageRoute(rel);
  if (route !== null) return base + route + '/' + hash;
  if (rel.startsWith('docs/images/')) return base + 'images/' + rel.slice('docs/images/'.length) + hash;

  const abs = path.join(repoRoot, rel);
  const exists = fs.existsSync(abs);
  if (!exists) warnings.push(`${fromRel}: link to missing ${rel}`);
  const kind = exists && fs.statSync(abs).isDirectory() ? 'tree' : 'blob';
  return `${repoUrl}/${kind}/${branch}/${rel.split('/').map(encodeURIComponent).join('/')}${hash}`;
}

/** Rewrites one link target found in `fromRel`; returns the new target. */
function rewriteTarget(target, fromRel, warnings) {
  if (/^([a-z][a-z0-9+.-]*:|#|\/\/)/i.test(target)) return target; // absolute URL, mailto:, in-page anchor
  const hashAt = target.indexOf('#');
  const rawPath = hashAt >= 0 ? target.slice(0, hashAt) : target;
  const hash = hashAt >= 0 ? target.slice(hashAt) : '';
  if (rawPath === '') return target;
  let decoded;
  try { decoded = decodeURIComponent(rawPath); } catch { decoded = rawPath; }
  const abs = path.resolve(repoRoot, path.dirname(fromRel), decoded);
  const rel = toPosix(path.relative(repoRoot, abs));
  if (rel.startsWith('..')) return target; // outside the repository: leave it
  return urlOf(rel, hash, fromRel, warnings);
}

const tagUrl = (tag) => `${base}docs/tags/#${obsidian.headingSlug(tag)}`;
const tagLink = (tag) => `<a class="mf-tag" href="${tagUrl(tag)}">#${escapeHtml(tag)}</a>`;

const imageFile = /\.(png|jpe?g|gif|svg|webp|avif|bmp)$/i;
const videoFile = /\.(mp4|webm|mov|ogv)$/i;
const audioFile = /\.(mp3|wav|ogg|m4a|flac)$/i;

/** The URL a browser can load a repository file from: the copied image, or GitHub's raw file. */
function mediaUrl(rel, fromRel, warnings) {
  const url = urlOf(rel, '', fromRel, warnings);
  return url.startsWith(repoUrl) ? url + '?raw=true' : url;
}

/** The anchor of a wikilink (`#heading`, `#^block`) on its target note, with a warning when the note has no such heading. */
function anchorOf(link, targetRel, fromRel, warnings) {
  if (link.block !== null) {
    if (targetRel.endsWith('.md') && obsidian.blockLines(readNote(targetRel).lines, link.block) === null)
      warnings.push(`${fromRel}: [[${link.target}#^${link.block}]] names a block ${targetRel} does not have`);
    return '#^' + link.block;
  }
  if (link.heading === null) return '';
  const slug = obsidian.headingSlug(plain(link.heading));
  if (targetRel.endsWith('.md') && !obsidian.headings(readNote(targetRel).lines).some((h) => h.slug === slug))
    warnings.push(`${fromRel}: [[${link.target}#${link.heading}]] names a heading ${targetRel} does not have`);
  return '#' + slug;
}

/** One wikilink as a Markdown link (or, when nothing has that name, marked text and a warning). */
function renderWikilink(link, fromRel, warnings) {
  const text = obsidian.linkText(link).replace(/[[\]]/g, '\\$&');
  const targetRel = link.target === '' ? fromRel : getVault().resolve(link.target, fromRel);
  if (targetRel === null) {
    warnings.push(`${fromRel}: ${link.whole} names no note or file`);
    return `<span class="mf-unresolved" title="No note with this name">${escapeHtml(obsidian.linkText(link))}</span>`;
  }
  const anchor = anchorOf(link, targetRel, fromRel, warnings);
  return `[${text}](${link.target === '' ? anchor : urlOf(targetRel, anchor, fromRel, warnings)})`;
}

/** An embedded file inside a line: an image, video or audio element; anything else is a link. */
function renderInlineEmbed(link, fromRel, warnings) {
  const targetRel = link.target === '' ? null : getVault().resolve(link.target, fromRel);
  if (targetRel === null || targetRel.endsWith('.md')) return renderWikilink(link, fromRel, warnings);
  const src = escapeHtml(mediaUrl(targetRel, fromRel, warnings));
  if (imageFile.test(targetRel)) {
    // ![[image.png|300]], ![[image.png|300x200]], ![[image.png|alt text]]
    const size = /^(\d+)(?:x(\d+))?$/.exec(link.alias ?? '');
    const alt = escapeHtml(size || !link.alias ? targetRel.split('/').at(-1) : link.alias);
    return `<img src="${src}" alt="${alt}"${size ? ` width="${size[1]}"` : ''}${size?.[2] ? ` height="${size[2]}"` : ''}>`;
  }
  if (videoFile.test(targetRel)) return `<video controls src="${src}"></video>`;
  if (audioFile.test(targetRel)) return `<audio controls src="${src}"></audio>`;
  return renderWikilink(link, fromRel, warnings);
}

const maxEmbedDepth = 4;

/** `![[note]]`, `![[note#Section]]` or `![[note#^block]]` alone on a line: that content, rendered in place. */
function renderNoteEmbed(link, fromRel, warnings, state) {
  const targetRel = link.target === '' ? fromRel : getVault().resolve(link.target, fromRel);
  if (targetRel === null || !targetRel.endsWith('.md') || state.depth >= maxEmbedDepth) return null;
  const note = readNote(targetRel);
  let lines;
  if (link.heading !== null) lines = obsidian.sectionLines(note.lines, link.heading);
  else if (link.block !== null) lines = obsidian.blockLines(note.lines, link.block);
  else {
    const first = note.lines.findIndex((l) => /^# /.test(l));
    lines = first >= 0 ? [...note.lines.slice(0, first), ...note.lines.slice(first + 1)] : note.lines;
  }
  if (lines === null) {
    warnings.push(`${fromRel}: ${link.whole} embeds a part ${targetRel} does not have`);
    return null;
  }
  const url = urlOf(targetRel, anchorOf(link, targetRel, fromRel, []), fromRel, warnings);
  const body = renderLines(obsidian.convertCallouts(lines).lines, targetRel, warnings, { ...state, depth: state.depth + 1, comment: { open: false } });
  return [
    '<div class="mf-embed">',
    '',
    `<a class="mf-embed-source" href="${escapeHtml(url)}">${escapeHtml(obsidian.linkText(link))}</a>`,
    '',
    ...body,
    '',
    '</div>',
  ];
}

/**
 * Rewrites one line outside code: Markdown links, reference definitions and HTML src/href, then the Obsidian syntax
 * (comments, wikilinks and embeds, highlights, math, tags, block identifiers). Returns null for a line that held only
 * a comment.
 */
function rewriteLine(line, fromRel, warnings, state) {
  // Mask inline code spans so nothing inside them changes.
  const spans = [];
  const masked = line.replace(/(`+)[\s\S]*?\1/g, (m) => {
    spans.push(m);
    return `\u0000${spans.length - 1}\u0000`;
  });
  let out = obsidian.stripComments(masked, state.comment);
  if (out.trim() === '' && masked.trim() !== '') return null;
  out = out
    .replace(/(\]\()(<[^>]*>|[^)\s]+)((?:\s+"[^"]*")?\))/g, (_, open, target, close) => {
      const angle = target.startsWith('<');
      const inner = angle ? target.slice(1, -1) : target;
      const next = rewriteTarget(inner, fromRel, warnings);
      return open + (angle ? `<${next}>` : next) + close;
    })
    .replace(/^(\s{0,3}\[[^\]]+\]:\s*)(\S+)/, (_, head, target) => head + rewriteTarget(target, fromRel, warnings))
    .replace(/\b(src|href)="([^"]+)"/g, (_, attr, target) => `${attr}="${rewriteTarget(target, fromRel, warnings)}"`);
  out = obsidian.wikilinks(out, (link) =>
    link.embed ? renderInlineEmbed(link, fromRel, warnings) : renderWikilink(link, fromRel, warnings));
  out = obsidian.inlineMath(obsidian.highlights(out));
  out = obsidian.inlineTags(out, (tag) => {
    if (state.depth === 0) state.tags.add(tag);
    return tagLink(tag);
  });
  const block = obsidian.blockId(out);
  if (block) out = `${block.line} <span class="mf-block" id="^${block.id}"></span>`;
  return out.replace(/\u0000(\d+)\u0000/g, (_, i) => spans[Number(i)]);
}

/** Rewrites the lines of a note (or of a part embedded from one); code fences pass through untouched. */
function renderLines(lines, fromRel, warnings, state) {
  const out = [];
  let fence = null;
  for (const line of lines) {
    const f = /^\s{0,3}(`{3,}|~{3,})/.exec(line);
    if (f && !state.comment.open) {
      if (fence === null) fence = f[1][0];
      else if (f[1][0] === fence) fence = null;
      out.push(line);
      continue;
    }
    if (fence !== null) {
      out.push(line);
      continue;
    }
    // An embed alone on its line brings the note's content in; anywhere else it is an image or a link.
    const alone = state.comment.open ? null : /^\s*!\[\[([^\[\]\n]+?)\]\]\s*$/.exec(line);
    if (alone) {
      let embedded = null;
      obsidian.wikilinks(line.trim(), (link) => {
        embedded = renderNoteEmbed(link, fromRel, warnings, state);
        return '';
      });
      if (embedded) {
        out.push(...embedded);
        continue;
      }
    }
    const next = rewriteLine(line, fromRel, warnings, state);
    if (next !== null) out.push(next);
  }
  return out;
}

/** Converts one source file into the page Starlight reads. `tags` collects the page's tags when given. */
export function transform(rel, text, warnings = [], tags = new Set()) {
  const route = routeOf(rel);
  const { properties, body: source } = obsidian.parseProperties(text.replace(/\r\n/g, '\n'));
  noteCache.set(rel, { properties, lines: source.split('\n') }); // links to this page check against this text
  const lines = obsidian.convertCallouts(source.split('\n')).lines;
  let title = properties.title ?? null;
  const heading = obsidian.headings(lines).find((h) => h.level === 1);
  if (heading) {
    title ??= heading.text;
    lines.splice(heading.line, 1);
  }
  title ??= path.basename(rel, '.md');

  const state = { depth: 0, tags: new Set(), comment: { open: false } };
  const body = renderLines(lines, rel, warnings, state);
  const pageTags = [...new Set([...properties.tags, ...state.tags])];
  for (const tag of pageTags) tags.add(tag);
  if (properties.tags.length > 0) body.unshift(`<p class="mf-tags">${properties.tags.map(tagLink).join(' ')}</p>`, '');

  const fm = ['---', `title: ${yaml(title)}`];
  if (properties.description) fm.push(`description: ${yaml(properties.description)}`);
  const label = sidebarLabel(route, title);
  // An area's overview is the first entry of its section.
  if (isAreaOverview(rel) || isNestedOverview(rel)) fm.push('sidebar:', '  label: "Overview"', '  order: 0');
  else if (label !== title) fm.push('sidebar:', `  label: ${yaml(label)}`);
  fm.push(`editUrl: ${yaml(`${repoUrl}/edit/${branch}/${rel}`)}`, '---', '');
  return fm.join('\n') + body.join('\n').replace(/^\n+/, '');
}

/** The page that lists every tag and the pages carrying it (`/docs/tags/`), or null when no page has a tag. */
function tagsPage(pagesByTag) {
  if (pagesByTag.size === 0) return null;
  const out = ['---', 'title: "Tags"', 'editUrl: false', 'tableOfContents: false', '---', ''];
  for (const tag of [...pagesByTag.keys()].sort((a, b) => a.localeCompare(b))) {
    out.push(`## ${tag}`, '');
    for (const page of pagesByTag.get(tag).sort((a, b) => a.title.localeCompare(b.title)))
      out.push(`- [${page.title.replace(/[[\]]/g, '\\$&')}](${base}${page.route}/)`);
    out.push('');
  }
  return out.join('\n');
}

/** Warns about an area without an overview, and about a page its area's overview does not link to. */
function checkOverviews(sources, warnings) {
  for (const { folder } of listAreas()) {
    const overview = `docs/${folder}/README.md`;
    if (!sources.includes(overview)) {
      warnings.push(`docs/${folder}/: no README.md (the area's overview page)`);
      continue;
    }
    const text = readNote(overview).lines.join('\n').toLowerCase();
    for (const rel of sources) {
      if (areaOf(rel) !== folder || rel === overview) continue;
      const name = path.basename(rel, '.md').toLowerCase();
      if (!text.includes(`(${name}.md`) && !text.includes(`[[${name}`)) warnings.push(`${overview}: does not link to ${path.basename(rel)}`);
    }
  }
}

// ── Output ──────────────────────────────────────────────────────────────────

function outPath(rel) {
  const route = routeOf(rel);
  return path.join(contentDir, (route === 'docs' || isAreaOverview(toPosix(rel)) || isNestedOverview(toPosix(rel)) ? route + '/index' : route) + '.md');
}

function writeIfChanged(file, content) {
  if (fs.existsSync(file) && fs.readFileSync(file, 'utf8') === content) return false;
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, content);
  return true;
}

/**
 * Writes every page (and removes the pages whose source is gone or unpublished). All of them, because one note's text
 * reaches other pages: embeds, aliases and the tags page. Unchanged pages are not rewritten, so the dev server reloads
 * only what changed. Returns how many pages there are and which files changed.
 */
export function syncPages(warnings = []) {
  resetVault();
  const sources = listSources();
  const pagesByTag = new Map();
  const wanted = new Set();
  const changed = [];
  const write = (file, content, name) => {
    wanted.add(file);
    if (writeIfChanged(file, content)) changed.push(name);
  };
  for (const rel of sources) {
    const tags = new Set();
    const page = transform(rel, fs.readFileSync(path.join(repoRoot, rel), 'utf8'), warnings, tags);
    write(outPath(rel), page, rel);
    const title = JSON.parse(/^title: (.*)$/m.exec(page)[1]);
    for (const tag of tags) {
      if (!pagesByTag.has(tag)) pagesByTag.set(tag, []);
      pagesByTag.get(tag).push({ title, route: routeOf(rel) });
    }
  }
  checkOverviews(sources, warnings);
  listRedirects(warnings);
  const tags = tagsPage(pagesByTag);
  if (tags !== null) write(path.join(contentDir, 'docs', 'tags.md'), tags, 'tags');

  const prune = (dir) => {
    if (!fs.existsSync(dir)) return;
    for (const entry of fs.readdirSync(dir, { withFileTypes: true })) {
      const file = path.join(dir, entry.name);
      if (entry.isDirectory()) prune(file);
      else if (!wanted.has(file)) fs.rmSync(file);
    }
  };
  prune(contentDir);
  return { count: sources.length, changed };
}

function copyFile(from, to) {
  fs.mkdirSync(path.dirname(to), { recursive: true });
  fs.copyFileSync(from, to);
}

/** Copies the images, brand logo, editor fonts and editor icons the site uses. */
export function syncAssets() {
  const images = path.join(repoRoot, 'docs', 'images');
  fs.rmSync(path.join(publicDir, 'images'), { recursive: true, force: true });
  fs.cpSync(images, path.join(publicDir, 'images'), {
    recursive: true,
    filter: (src) => !src.endsWith('.md'),
  });
  const brand = path.join(images, 'brand');
  copyFile(path.join(brand, 'logo.svg'), path.join(siteRoot, 'src', 'assets', 'logo.svg'));
  copyFile(path.join(brand, 'logo-small.svg'), path.join(publicDir, 'favicon.svg'));
  copyFile(path.join(brand, 'png', 'logo-512.png'), path.join(publicDir, 'logo-512.png'));
  // The editor's UI fonts (MainframeEngine/Assets/UI/fonts, SIL OFL): Lato for text, Roboto Mono for code.
  const fonts = path.join(repoRoot, 'MainframeEngine', 'Assets', 'UI', 'fonts');
  for (const f of ['LatoLatin-Regular.ttf', 'LatoLatin-Bold.ttf', 'LatoLatin-Italic.ttf', 'RobotoMono-Regular.ttf',
    'OFL-Lato.txt', 'OFL-RobotoMono.txt'])
    copyFile(path.join(fonts, f), path.join(siteRoot, 'src', 'assets', 'fonts', f));
}

/** Full sync: clears the generated pages, writes every page and copies the assets. */
export function syncAll() {
  const warnings = [];
  fs.rmSync(contentDir, { recursive: true, force: true });
  const { count } = syncPages(warnings);
  syncAssets();
  return { count, warnings };
}

if (process.argv[1] && path.resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const { count, warnings } = syncAll();
  for (const w of warnings) console.warn('warning: ' + w);
  console.log(`docs-site: synced ${count} pages (base ${base})` + (warnings.length ? `, ${warnings.length} warnings` : ''));
  if (warnings.length > 0 && process.argv.includes('--strict')) {
    console.error('docs-site: --strict: fix the links above');
    process.exit(1);
  }
}
