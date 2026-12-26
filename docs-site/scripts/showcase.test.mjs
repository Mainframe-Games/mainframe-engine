// `npm test` (node --test): /showcase/ is a page, the header links to it, and its pictures exist.
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import { repoRoot, siteRoot } from './sync-docs.mjs';

const read = (file) => fs.readFileSync(path.join(siteRoot, 'src', file), 'utf8');

test('the header links to the showcase page', () => {
  assert.match(read('components/SocialIcons.astro'), /base \+ 'showcase\/'/);
});

test('the showcase page shows the Forest and says games are coming soon', () => {
  const page = read('pages/showcase.astro');
  assert.match(page, /mainframe-engine-showcase#forest/);
  assert.match(page, /Coming soon/);
  const images = [...page.matchAll(/images\/([\w./-]+\.(?:jpg|png))/g)].map((m) => m[1]);
  assert.ok(images.length > 0);
  for (const image of images) assert.ok(fs.existsSync(path.join(repoRoot, 'docs/images', image)), `no docs/images/${image}`);
});
