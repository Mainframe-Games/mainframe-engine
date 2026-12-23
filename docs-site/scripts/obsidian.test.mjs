// `npm test` (node --test): the Obsidian syntax the docs site reads (obsidian.mjs) and how sync-docs.mjs renders it
// against the real docs.
import test from 'node:test';
import assert from 'node:assert/strict';
import * as obsidian from './obsidian.mjs';
import { transform } from './sync-docs.mjs';

const page = (body, rel = 'docs/worlds/water.md') => {
  const warnings = [];
  const tags = new Set();
  const out = transform(rel, body, warnings, tags);
  return { out, body: out.slice(out.indexOf('\n---\n', 4) + 5), warnings, tags: [...tags] };
};

test('properties: title, description, aliases, tags, publish', () => {
  const { properties, body } = obsidian.parseProperties(
    '---\ntitle: "A: b"\naliases:\n  - one\n  - "two words"\ntags: [x, y/z]\npublish: false\n---\nText\n');
  assert.deepEqual(properties, { title: 'A: b', description: undefined, aliases: ['one', 'two words'], tags: ['x', 'y/z'], publish: false });
  assert.equal(body, 'Text\n');
  assert.equal(obsidian.parseProperties('No frontmatter').properties.publish, true);
});

test('wikilinks resolve by name to pages, headings and GitHub', () => {
  const { body, warnings } = page('[[shaders]] [[shaders#Writing shaders|rules]] [[proposals/mobile]] [[#Here]] [[milestones]]\n\n## Here\n');
  assert.match(body, /\[shaders\]\(\/docs\/shaders\/shaders\/\)/);
  assert.match(body, /\[rules\]\(\/docs\/shaders\/shaders\/#writing-shaders\)/);
  assert.match(body, /\[mobile\]\(\/docs\/proposals\/mobile\/\)/);
  assert.match(body, /\[Here\]\(#here\)/);
  assert.match(body, /\[milestones\]\(\/docs\/milestones\/\)/);
  assert.deepEqual(warnings, []);
});

test('a wikilink to an unpublished note goes to GitHub', () => {
  const { body } = page('[[memory/README]]');
  assert.match(body, /\(https:\/\/github\.com\/Mainframe-Games\/mainframe-engine\/blob\/main\/memory\/README\.md\)/);
});

test('missing notes, headings and blocks warn', () => {
  const { body, warnings } = page('[[no-such-note]] [[shaders#No such heading]] [[shaders#^nope]]');
  assert.match(body, /<span class="mf-unresolved"[^>]*>no-such-note<\/span>/);
  assert.equal(warnings.length, 3);
});

test('code is left alone', () => {
  const { body } = page('`[[shaders]]` and ==x== #tag\n\n```\n[[shaders]] %%c%% ==y==\n```\n');
  assert.match(body, /`\[\[shaders\]\]`/);
  assert.match(body, /\n\[\[shaders\]\] %%c%% ==y==\n/);
});

test('embeds: images, sections and blocks', () => {
  const { body, warnings } = page('![[logo.svg|120]]\n\n![[shaders#Writing shaders]]\n\nA block. ^b1\n');
  assert.match(body, /<img src="\/images\/brand\/logo\.svg" alt="logo\.svg" width="120">/);
  assert.match(body, /<div class="mf-embed">[\s\S]*## Writing shaders[\s\S]*<\/div>/);
  assert.match(body, /A block\. <span class="mf-block" id="\^b1"><\/span>/);
  assert.deepEqual(obsidian.blockLines(['Intro', '', 'A block', 'of two lines. ^b1', '', 'After'], 'b1'), ['A block', 'of two lines.']);
  assert.deepEqual(warnings, []);
});

test('callouts become asides; foldable ones become details; quotes stay', () => {
  const { lines } = obsidian.convertCallouts(
    ['> [!warning] Careful', '> Body', '> > [!tip]', '> > Inner', '', '> [!bug]- Folded', '> Hidden', '', '> A quote']);
  const text = lines.join('\n');
  assert.match(text, /::::caution\[Careful\]\nBody\n\n:::tip\[Tip\]\nInner\n:::\n\n::::/);
  assert.match(text, /<details class="mf-callout mf-callout-danger">\n<summary>Folded<\/summary>\n\nHidden\n\n<\/details>/);
  assert.match(text, /\n> A quote$/);
});

test('highlights, comments, tags and math', () => {
  const { body, tags } = page('A ==mark== and %%gone%% a #tag/nested, colour #ffd400, issue #242.\n\n%%\nhidden\n%%\n\nMath $x^2$ but $99 or $25.\n');
  assert.match(body, /<mark>mark<\/mark> and {2}a <a class="mf-tag" href="\/docs\/tags\/#tagnested">#tag\/nested<\/a>, colour #ffd400, issue #242\./);
  assert.doesNotMatch(body, /gone|hidden/);
  assert.match(body, /Math \$\$x\^2\$\$ but \$99 or \$25\./);
  assert.deepEqual(tags, ['tag/nested']);
});

test('a page takes its title and tags from its properties', () => {
  const { out, tags } = page('---\ntitle: Named\ntags: [meta]\ndescription: About it.\n---\n# Heading\n\nText\n');
  assert.match(out, /^---\ntitle: "Named"\ndescription: "About it\."\n/);
  assert.match(out, /<p class="mf-tags"><a class="mf-tag" href="\/docs\/tags\/#meta">#meta<\/a><\/p>/);
  assert.doesNotMatch(out, /# Heading/);
  assert.deepEqual(tags, ['meta']);
});

test('vault: the note beside the linking one wins, then the shortest path; aliases and case', () => {
  const vault = obsidian.createVault(
    ['docs/README.md', 'docs/images/brand/README.md', 'docs/worlds/water.md', 'docs/proposals/water.md',
      'docs/rendering/probes.md', 'docs/proposals/probes.md'],
    new Map([['The Ocean', 'docs/worlds/water.md']]), (rel) => rel.startsWith('docs/proposals/'));
  assert.equal(vault.resolve('readme', 'docs/worlds/water.md'), 'docs/README.md');
  assert.equal(vault.resolve('README', 'docs/images/brand/logo.md'), 'docs/images/brand/README.md');
  assert.equal(vault.resolve('water', 'docs/proposals/mobile.md'), 'docs/proposals/water.md');
  assert.equal(vault.resolve('proposals/water', 'docs/README.md'), 'docs/proposals/water.md');
  assert.equal(vault.resolve('probes', 'docs/README.md'), 'docs/rendering/probes.md');
  assert.equal(vault.resolve('the ocean', 'docs/README.md'), 'docs/worlds/water.md');
  assert.equal(vault.resolve('nothing', 'docs/README.md'), null);
});
