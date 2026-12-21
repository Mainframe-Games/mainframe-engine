// Obsidian syntax for the docs (docs/tools/docs-site.md#obsidian-syntax): the text-level half that sync-docs.mjs runs
// on every page, so a note written in Obsidian renders on the site. Pure functions over strings; the caller resolves
// link targets (it knows the routes). Covered here: properties (frontmatter), callouts, comments, highlights, inline
// tags, block identifiers, inline math and the parsing of wikilinks and embeds. Nothing here touches code: the caller
// passes lines outside fences with inline code masked.

// ── Properties ──────────────────────────────────────────────────────────────

const unquote = (s) => {
  s = s.trim();
  if (s.length >= 2 && ((s[0] === '"' && s.at(-1) === '"') || (s[0] === "'" && s.at(-1) === "'"))) return s.slice(1, -1);
  return s;
};

const list = (v) => (Array.isArray(v) ? v : v === undefined || v === '' ? [] : [v]);

/**
 * Splits a note into its properties and body. Reads the YAML Obsidian writes for properties: `key: value`,
 * `key: [a, b]` and `key:` followed by `- item` lines. Other YAML (nested maps, block scalars) is skipped.
 */
export function parseProperties(text) {
  const m = /^---\n([\s\S]*?)\n---[ \t]*(?:\n|$)/.exec(text);
  if (!m) return { properties: { aliases: [], tags: [], publish: true }, body: text };
  const raw = {};
  let key = null;
  for (const line of m[1].split('\n')) {
    let k;
    if ((k = /^([A-Za-z_][\w-]*):\s*(.*)$/.exec(line))) {
      key = k[1];
      const value = k[2].trim();
      if (value === '') raw[key] = [];
      else if (value.startsWith('[') && value.endsWith(']'))
        raw[key] = value.slice(1, -1).split(',').map(unquote).filter((x) => x !== '');
      else raw[key] = unquote(value);
    } else if (key !== null && (k = /^\s*-\s+(.*)$/.exec(line))) {
      if (!Array.isArray(raw[key])) raw[key] = [];
      raw[key].push(unquote(k[1]));
    }
  }
  const text1 = (v) => (typeof v === 'string' && v !== '' ? v : undefined);
  return {
    properties: {
      title: text1(raw.title),
      description: text1(raw.description),
      aliases: list(raw.aliases ?? raw.alias),
      tags: list(raw.tags ?? raw.tag).map((t) => t.replace(/^#/, '')),
      publish: !(raw.publish === 'false' || raw.publish === 'no'),
    },
    body: text.slice(m[0].length),
  };
}

// ── Headings and anchors ────────────────────────────────────────────────────

/** The id Starlight (github-slugger) and GitHub give a heading, before the -1, -2 suffixes of repeated headings. */
export function headingSlug(text) {
  return text
    .toLowerCase()
    .replace(/[^\p{L}\p{M}\p{N}\p{Pc}\- ]/gu, '')
    .replace(/ /g, '-');
}

/** Plain text of a heading: inline code, emphasis, links and wikilinks reduced to their text. */
export function plain(s) {
  return s
    .replace(/`([^`]*)`/g, '$1')
    .replace(/\[\[([^\]|]*\|)?([^\]]*)\]\]/g, '$2')
    .replace(/\[([^\]]*)\]\([^)]*\)/g, '$1')
    .replace(/[*_]{1,2}([^*_]+)[*_]{1,2}/g, '$1')
    .trim();
}

/** Runs `visit(line, index)` for every line outside fenced code. */
export function eachTextLine(lines, visit) {
  let fence = null;
  for (let i = 0; i < lines.length; i++) {
    const f = /^\s{0,3}(`{3,}|~{3,})/.exec(lines[i]);
    if (f) {
      if (fence === null) fence = f[1][0];
      else if (f[1][0] === fence) fence = null;
    } else if (fence === null) visit(lines[i], i);
  }
}

/** The headings of a note: `{ level, text, slug, line }`, slugs made unique the way the site does. */
export function headings(lines) {
  const out = [];
  const seen = new Map();
  eachTextLine(lines, (line, i) => {
    const h = /^(#{1,6})\s+(.*?)\s*#*\s*$/.exec(line);
    if (!h) return;
    const text = plain(h[2]);
    const slug = headingSlug(text);
    const n = seen.get(slug) ?? 0;
    seen.set(slug, n + 1);
    out.push({ level: h[1].length, text, slug: n === 0 ? slug : `${slug}-${n}`, line: i });
  });
  return out;
}

/** The lines of one section: from its heading to the next heading of the same or a higher level. */
export function sectionLines(lines, heading) {
  const all = headings(lines);
  const want = headingSlug(plain(heading));
  const at = all.findIndex((h) => h.slug === want || h.text.toLowerCase() === heading.trim().toLowerCase());
  if (at < 0) return null;
  const next = all.slice(at + 1).find((h) => h.level <= all[at].level);
  return lines.slice(all[at].line, next ? next.line : lines.length);
}

/** The paragraph or list item that ends with the block identifier `^id`, without the identifier. */
export function blockLines(lines, id) {
  const marker = new RegExp(`(^|\\s)\\^${id.replace(/[^\w-]/g, '')}\\s*$`);
  let found = -1;
  eachTextLine(lines, (line, i) => {
    if (found < 0 && marker.test(line)) found = i;
  });
  if (found < 0) return null;
  let start = found;
  while (start > 0 && lines[start - 1].trim() !== '' && !/^\s*([-*+]|\d+[.)])\s/.test(lines[start])) start--;
  return [...lines.slice(start, found), lines[found].replace(marker, '')];
}

// ── Callouts ────────────────────────────────────────────────────────────────

// Obsidian's callout types and aliases onto Starlight's four asides.
const calloutKinds = {
  note: 'note', info: 'note', abstract: 'note', summary: 'note', tldr: 'note', todo: 'note', example: 'note',
  question: 'note', help: 'note', faq: 'note', quote: 'note', cite: 'note',
  tip: 'tip', hint: 'tip', important: 'tip', success: 'tip', check: 'tip', done: 'tip',
  warning: 'caution', caution: 'caution', attention: 'caution',
  failure: 'danger', fail: 'danger', missing: 'danger', danger: 'danger', error: 'danger', bug: 'danger',
};

const escapeHtml = (s) => s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');

/**
 * Turns `> [!type] Title` callouts into Starlight asides (`:::note[Title]`), and foldable ones (`[!type]-`, `[!type]+`)
 * into `<details>`. Nested callouts work; a blockquote that is not a callout is left alone. Returns the new lines and
 * the nesting depth the caller needs for the directive fence.
 */
export function convertCallouts(lines) {
  const out = [];
  let depth = 0;
  let fence = null;
  for (let i = 0; i < lines.length; i++) {
    const line = lines[i];
    const f = /^\s{0,3}(`{3,}|~{3,})/.exec(line);
    if (f) {
      if (fence === null) fence = f[1][0];
      else if (f[1][0] === fence) fence = null;
      out.push(line);
      continue;
    }
    const head = fence === null ? /^ {0,3}>\s?\[!([\w-]+)\]([+-]?)[ \t]*(.*)$/.exec(line) : null;
    if (!head) {
      out.push(line);
      continue;
    }
    const quoted = [];
    let j = i + 1;
    for (; j < lines.length && /^ {0,3}>/.test(lines[j]); j++) quoted.push(lines[j].replace(/^ {0,3}>\s?/, ''));
    i = j - 1;

    const inner = convertCallouts(quoted);
    const type = head[1].toLowerCase();
    const kind = calloutKinds[type] ?? 'note';
    const title = head[3].trim() || type[0].toUpperCase() + type.slice(1);
    if (head[2] === '') {
      const colons = ':'.repeat(3 + inner.depth);
      out.push('', `${colons}${kind}[${title.replace(/[[\]]/g, '\\$&')}]`, ...inner.lines, colons, '');
      depth = Math.max(depth, inner.depth + 1);
    } else {
      out.push(
        `<details class="mf-callout mf-callout-${kind}"${head[2] === '+' ? ' open' : ''}>`,
        `<summary>${escapeHtml(plain(title))}</summary>`,
        '',
        ...inner.lines,
        '',
        '</details>',
      );
      depth = Math.max(depth, inner.depth);
    }
  }
  return { lines: out, depth };
}

// ── Inline syntax ───────────────────────────────────────────────────────────

/** Removes `%%comments%%`, on one line or across lines. `state.open` carries an unclosed comment to the next line. */
export function stripComments(line, state) {
  let out = '';
  let rest = line;
  for (;;) {
    const at = rest.indexOf('%%');
    if (at < 0) {
      if (!state.open) out += rest;
      break;
    }
    if (!state.open) out += rest.slice(0, at);
    state.open = !state.open;
    rest = rest.slice(at + 2);
  }
  return out;
}

/** `==text==` → `<mark>text</mark>`. */
export const highlights = (line) => line.replace(/==(?!\s)([^=\n]+?)(?<!\s)==/g, '<mark>$1</mark>');

/**
 * Obsidian's inline math (`$x$`: no space inside the dollars, no digit after the closing one, so prices stay text) as
 * `$$x$$`, the only inline form the site's remark-math is set to read.
 */
export const inlineMath = (line) =>
  line.replace(/(?<![\\$\w])\$(?![\s$])([^$\n]+?)(?<![\s\\])\$(?![\d$])/g, (_, body) => `$$${body}$$`);

const hexColour = /^(?:[0-9a-f]{3,4}|[0-9a-f]{6}|[0-9a-f]{8})$/i;

/** Finds inline `#tags` (a letter or underscore somewhere, never a colour like #ffd400) and replaces each with `render(tag)`. */
export function inlineTags(line, render) {
  if (/^\s{0,3}#{1,6}(\s|$)/.test(line)) return line; // a heading
  return line.replace(/(^|\s)#([\p{L}\p{N}_][\p{L}\p{N}_/-]*)/gu, (m, before, tag) => {
    if (!/[\p{L}_]/u.test(tag) || hexColour.test(tag)) return m;
    return before + render(tag);
  });
}

/** A trailing block identifier (`text ^id`): the line without it, and the id. */
export function blockId(line) {
  const m = /^(.*?)(?:^|\s)\^([A-Za-z0-9-]+)\s*$/.exec(line);
  return m ? { line: m[1], id: m[2] } : null;
}

/**
 * Replaces every `[[wikilink]]` and `![[embed]]` in a line with `render(link)`, where `link` is
 * `{ embed, target, heading, block, alias }`: `[[target#heading|alias]]`, `[[target#^block]]`. In a table the pipe is
 * written `\|`.
 */
export function wikilinks(line, render) {
  return line.replace(/(!?)\[\[([^\[\]\n]+?)\]\]/g, (whole, bang, inside) => {
    const bar = /\\?\|/.exec(inside);
    const ref = (bar ? inside.slice(0, bar.index) : inside).trim();
    const alias = bar ? inside.slice(bar.index + bar[0].length).trim() : null;
    const hashAt = ref.indexOf('#');
    const target = (hashAt >= 0 ? ref.slice(0, hashAt) : ref).trim();
    const anchor = hashAt >= 0 ? ref.slice(hashAt + 1).trim() : null;
    const block = anchor?.startsWith('^') ? anchor.slice(1) : null;
    const heading = anchor !== null && block === null ? anchor.split('#').at(-1).trim() : null;
    return render({ embed: bang === '!', target, heading, block, alias, whole });
  });
}

/** The text Obsidian shows for a link without an alias: `note`, `note > Heading`, or the heading alone on the same page. */
export function linkText({ target, heading, block, alias }) {
  if (alias) return alias;
  const anchor = heading ?? (block !== null ? '^' + block : null);
  if (target === '') return anchor ?? '';
  const name = target.split('/').at(-1).replace(/\.md$/i, '');
  return anchor ? `${name} > ${anchor}` : name;
}

// ── The vault ───────────────────────────────────────────────────────────────

/**
 * Resolves wikilink targets the way Obsidian's "shortest path" setting does: by file name, or by the end of a path,
 * ignoring case; a note also answers to its aliases. `files` are repository-relative paths; `aliases` maps an alias to
 * one. Of several matches the one beside the linking note wins, then the shortest path, then a note `isSecondary`
 * does not name (the docs pass their proposals, so `[[water]]` is the page about water as it is, not its proposal).
 */
export function createVault(files, aliases = new Map(), isSecondary = () => false) {
  const byName = new Map();
  const add = (key, rel) => {
    key = key.toLowerCase();
    if (!byName.has(key)) byName.set(key, []);
    byName.get(key).push(rel);
  };
  for (const rel of files) {
    const name = rel.split('/').at(-1);
    add(name, rel);
    if (name.toLowerCase().endsWith('.md')) add(name.slice(0, -3), rel);
  }
  const aliasMap = new Map([...aliases].map(([k, v]) => [k.toLowerCase(), v]));

  return {
    resolve(target, fromRel) {
      const wanted = target.replace(/^\.?\//, '').toLowerCase();
      const name = wanted.split('/').at(-1);
      let found = byName.get(name) ?? [];
      if (wanted.includes('/')) {
        const end = (rel) => rel.toLowerCase().replace(/\.md$/, '');
        const tail = wanted.replace(/\.md$/, '');
        found = found.filter((rel) => end(rel) === tail || end(rel).endsWith('/' + tail));
      }
      if (found.length === 0) return aliasMap.get(wanted) ?? null;
      const dir = fromRel.slice(0, fromRel.lastIndexOf('/') + 1);
      return [...found].sort(
        (a, b) =>
          Number(b.startsWith(dir) && !b.slice(dir.length).includes('/')) -
            Number(a.startsWith(dir) && !a.slice(dir.length).includes('/')) ||
          a.split('/').length - b.split('/').length ||
          Number(isSecondary(a)) - Number(isSecondary(b)) ||
          a.length - b.length ||
          (a < b ? -1 : 1),
      )[0];
    },
  };
}
