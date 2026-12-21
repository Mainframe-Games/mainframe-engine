# Docs site

## Purpose

The engine's website is built with [Astro Starlight](https://starlight.astro.build/) and themed like the editor: the
same palette, fonts, icons and logo. It has two parts:

- **The landing page** at `/`: the engine at a glance, features, screenshots and an Editor section that links to the
  editor's repository and releases
  (see [Landing page](#landing-page)).
- **The showcase** at `/showcase/`: the Forest and Neon, the games in the
  [showcase repository](https://github.com/Mainframe-Games/mainframe-engine-showcase) (see [Showcase page](#showcase-page)).
- **The docs** under `/docs/`: the repository's Markdown in `docs/`, searchable.

`just docs` serves it locally with live reload. `.github/workflows/docs.yml` deploys it to GitHub Pages with each
release, at `https://engine.mainframe.games/` (a custom domain; `engine.mainframe.games` is a CNAME to
`mainframe-games.github.io`, set as the repository's Pages custom domain).

The Markdown stays the source of truth. The site is generated from it; standard Markdown links keep working on GitHub
and in an IDE. The docs can also be written as an Obsidian vault: the site reads Obsidian's own syntax (wikilinks,
embeds, callouts, properties, tags and the rest, see [Obsidian syntax](#obsidian-syntax)) and shows backlinks and a graph
of the pages.

## Running it

```bash
just docs
```

That serves `http://localhost:4321/mainframe-engine/` (the landing page; the docs are at `…/docs/`) and opens it in
the browser.

- **Requirements:** Node 22.12 or later.
- **First run:** it runs `npm ci` in `docs-site/`. It does the same again after `package-lock.json` changes, for
  example after a pull.
- **Live reload:** changes to `docs/**` re-sync the pages (only changed ones are rewritten) and the browser reloads.
- **Arguments:** `--no-open` skips opening the browser; anything else passes through to `astro dev`, for example
  `just docs --host`.

```bash
just docs-build
```

That builds `docs-site/dist` exactly as CI does, including the Pagefind search index, which `astro dev` does not build.
`npm --prefix docs-site run preview` serves the result.

## Layout

| Path | What |
|---|---|
| `docs-site/package.json`, `package-lock.json` | Astro, Starlight, `@astrojs/markdown-remark` (Starlight's peer; the unified processor), Mermaid, sharp, `starlight-site-graph` (backlinks and the graph), `remark-math` + `rehype-katex` + KaTeX (math), pinned exactly |
| `docs-site/astro.config.mjs` | Site, base path, sidebar, theme hooks, Expressive Code settings |
| `docs-site/scripts/sync-docs.mjs` | Turns the repository's Markdown into `src/content/docs` and copies images, logo and fonts |
| `docs-site/scripts/obsidian.mjs` | The Obsidian syntax the sync script reads (see [Obsidian syntax](#obsidian-syntax)); `obsidian.test.mjs` tests it (`npm test`) |
| `docs-site/redirects.json`, `src/pages/docs/design/[name].astro` | The old `/docs/design/<name>/` addresses, forwarded to the pages' areas (see [Pages and routes](#pages-and-routes)) |
| `docs-site/scripts/dev.mjs` | `just docs`: install if needed, sync, `astro dev`, watch and re-sync |
| `docs-site/src/styles/theme.css` | The editor theme (see [Theme](#theme)) |
| `docs-site/src/styles/landing.css` | The landing page's layout and animations |
| `docs-site/src/pages/index.astro` | The landing page (see [Landing page](#landing-page)) |
| `docs-site/src/components/landing/` | Its sections in page order (`LandingHero`, `Showcase`, `WhyMainframe`, `Features`, `Editor`), the showcase games' data (`games.ts`, for `pages/showcase.astro`), the grid canvas (`grid.ts`), the logo animation (`logo.ts`) and `TablerIcon` |
| `docs-site/src/icons/` | The Tabler icons (MIT, `LICENSE` beside them) the landing page uses, vendored from the editor's set; add one by copying its outline SVG here |
| `docs-site/src/components/Head.astro` | Starlight's `<head>` plus the Mermaid renderer and the lightbox |
| `docs-site/src/components/Lightbox.astro` | The lightbox: landing screenshots, docs images and Mermaid diagrams over the whole window (see [Lightbox](#lightbox)) |
| `docs-site/src/components/Hero.astro` | Starlight's hero, replaced on the landing page by `LandingHero` |
| `docs-site/src/components/SocialIcons.astro` | The header's **Docs**, **Showcase** and **Editor** links before Starlight's GitHub icon |
| `docs-site/src/components/Search.astro` | Starlight's search, rendered only under `/docs/` (the landing and showcase pages have none) |
| `docs-site/src/plugins/remark-mermaid.mjs` | Turns ` ```mermaid ` blocks into `<pre class="mermaid">` |
| `docs-site/src/content.config.ts` | The Starlight docs collection |

These paths are generated and ignored by git:
- `src/content/docs/`
- `src/assets/` (logo, fonts)
- `public/images/`
- `public/favicon.svg`
- `public/logo-512.png`
- `dist/`
- `node_modules/`

Never edit the generated pages: edit the Markdown in `docs/`.

### Pages and routes

| Source | Route | Sidebar |
|---|---|---|
| `docs-site/src/pages/index.astro` | `/` (the landing page, no sidebar, not in search) | — |
| `docs-site/src/pages/showcase.astro` | `/showcase/` (the showcase games, no sidebar) | — |
| `docs/README.md` | `/docs/` | Start › Overview |
| `docs/getting-started.md` | `/docs/getting-started/` | Start › Getting started |
| `docs/milestones.md` | `/docs/milestones/` | Start › Milestones |
| `docs/images/brand/README.md` | `/docs/brand/` | Start › Brand |
| `docs/<area>/README.md` | `/docs/<area>/` | The area's section › Overview (first) |
| `docs/<area>/<name>.md` | `/docs/<area>/<name>/` | The area's section |
| `docs/proposals/*.md` | `/docs/proposals/<name>/` | Proposals (collapsed, last; "Proposal:" dropped from labels) |

**Areas.** The docs are grouped by part of the engine, as a game developer looks for them: `docs/audio/`,
`docs/rendering/`, `docs/physics/` and so on. Every folder of `docs/` is an area with its own collapsed sidebar section
(the one holding the open page is expanded), except `docs/notes/`, `docs/superpowers/` and `docs/images/`, which are not
published. Sections are in alphabetical order by label.

- **Overview.** An area's `README.md` is its overview: its title is the section's label, and it says in a few
  sentences how the engine handles that area, then lists the area's pages and the proposals that belong to it.
- **A new page** goes in its area's folder and gets a row in that `README.md`. The sync warns about a page its
  overview does not link to, and about an area without a `README.md`.
- **A new area** is a new folder with a `README.md`; nothing in `docs-site/` changes.
- **Proposals** stay in one folder (the workflow's `proposals` path), so they have one section; each area's overview
  links to its own.

**Old addresses.** Before the areas, every page was at `/docs/design/<name>/`. Those addresses still work:
`docs-site/redirects.json` maps each old route to the source file the page is now, and
`src/pages/docs/design/[name].astro` builds a page per entry that forwards to the new address and keeps the anchor.
When a page listed there moves again, update its entry (the sync warns about an entry whose file is gone); a page
added since needs no entry.

Not published: the ADRs (`memory/decisions/`), the plans (`docs/superpowers/`) and the working notes
(`memory/context/`). Links to them go to GitHub.

The sync script does six things to each page:

1. **Title.** The page's first `# ` heading becomes its frontmatter title and is removed from the body.
2. **Edit link.** Every page gets an `editUrl` pointing at its source file on GitHub.
3. **Sidebar.** An area's overview is labelled "Overview" and sorted first in its section.
4. **Link rewriting.** Links are rewritten outside code:
   - to another published page → its route, anchors kept (Starlight's heading ids match GitHub's);
   - into `docs/images/` → the copied image;
   - to any other file in the repository (source, tests, workflows, `memory/context`) → `github.com/…/blob/main/…`, or
     `tree/main` for folders.

   Inline links, reference definitions and HTML `src`/`href` are all handled.
5. **Obsidian syntax.** Wikilinks, embeds, callouts, properties, tags, highlights, comments, block identifiers and math
   become what Starlight renders (see [Obsidian syntax](#obsidian-syntax)).
6. **Missing targets.** A link to a file that does not exist prints `warning: … link to missing …`, and so does a
   wikilink to a note, heading or block that does not exist. `just docs` and a deploy only warn; a pull request fails
   on them (`node scripts/sync-docs.mjs --strict` in `docs.yml`).

## Obsidian syntax

`docs/` works as an Obsidian vault (open the repository, or `docs/`, as a vault; `memory/` is already linked into one).
Everything below is optional: a page written in plain Markdown is unchanged. GitHub shows this syntax as written, so
a page that should read well there keeps standard Markdown links.

| In the note | On the site |
|---|---|
| `[[water]]`, `[[water\|the water doc]]` | A link to the page with that file name, whatever folder it is in (Obsidian's shortest path; case is ignored; of two with one name the proposal loses, and `[[proposals/water]]` picks it). A note outside the site (an ADR, a plan) links to GitHub |
| `[[water#Open ocean]]`, `[[#Theme]]` | A link to that heading, on another page or this one |
| `[[water#^fall-speed]]` and a paragraph ending ` ^fall-speed` | A link to that block |
| `![[mockup.svg]]`, `![[mockup.svg\|300]]`, `![[mockup.svg\|300x200]]` | The image, at that width (and height); video and audio files become players |
| `![[water]]`, `![[water#Open ocean]]`, `![[water#^fall-speed]]` alone on a line | That note, section or block, rendered in place in a panel that links to its source |
| `> [!note]`, `> [!warning] Title`, any of Obsidian's types, nested | Starlight's asides (note, tip, caution, danger; the other types map onto those four and keep their name as the title). GitHub's `> [!NOTE]` alerts are the same syntax |
| `> [!tip]- Title`, `> [!tip]+ Title` | A foldable callout, closed or open |
| Properties (frontmatter): `title`, `description`, `aliases`, `tags`, `publish` | `title` replaces the first heading as the page title; `description` is the page's description; a wikilink can name the page by an alias; the tags show under the title; `publish: false` keeps the page off the site |
| `#tag`, `#nested/tag` in the text | A chip linking to `/docs/tags/`, which lists every tag and its pages (the page exists once a tag does). `#242` and colours like `#ffd400` are not tags |
| `==highlight==` | Highlighted text |
| `%%comment%%`, on one line or several | Left out |
| `$x^2$`, `$$…$$` | Math (KaTeX). Obsidian's rule for a single dollar applies, so a price like `$99` stays text |
| Mermaid, footnotes, task lists, tables | As before (Markdown) |

Not supported: Canvas files, Dataview and other community plugins, embedded search results, and `cssclasses`.

In a table a wikilink's pipe is written `\|`, as in Obsidian. Nothing inside code is touched.

**Backlinks and graph.** [starlight-site-graph](https://github.com/Fevol/starlight-site-graph) adds Obsidian's graph
view and a Backlinks list to the right sidebar of every docs page, from the links in the built pages (so Markdown links
and wikilinks both count). The whole-vault [starlight-obsidian](https://github.com/HiDeoo/starlight-obsidian) plugin
was tried and not used: it names pages after their files instead of their headings, generates its own routes (no
`/docs/proposals/`, no edit links, no GitHub links for source files), renders Mermaid with a headless browser at build
time and does not regenerate while `just docs` runs.

### Version

The site title is "Mainframe Engine" plus the engine version the docs describe: the latest release tag (`vX.Y.Z`, see
[Release](../export/release.md)) reachable from the built commit, found with `git describe`. Without a tag it is `dev`;
`DOCS_VERSION` overrides it. The live site is built from the released commit, so it describes exactly that release;
docs merged to `main` since then go live with the next release.

`DOCS_BASE` (default `/`) and `DOCS_SITE` (default `https://engine.mainframe.games`) override the
base path and origin, for example `/mainframe-engine/` + `https://mainframe-games.github.io` to build for the
github.io project site instead of the custom domain.

## Theme

`theme.css` maps Starlight's colour variables onto the editor palette
(the [editor repo](https://github.com/Mainframe-Games/mainframe-editor)'s `MainframeEngine.Editor/Assets/Editor/theme.rcss`):

| Role | Dark (default) | Light |
|---|---|---|
| Page | panel `#1f2128` | `#ffffff` |
| Header | base `#15171c` | `#f4f5f8` |
| Sidebar | `#1a1c22` | `#f8f9fb` |
| Code and fields | field `#121418` | `#f4f5f8` |
| Lines | `#2f333d` | `#d7dbe4` |
| Text and headings | `#d7dbe4` / `#e8ebf2` | `#2f333d` / `#15171c` |
| Accent | `#3b82f6`; the selected page uses the editor's selection `#1d4ed8` | `#1d4ed8` |

The rest of the editor's look carries over too:

- **Fonts:** the editor's Lato and Roboto Mono (SIL OFL), copied from `MainframeEngine/Assets/UI/fonts`.
- **Logo and favicons:** the logo is `docs/images/brand/logo.svg`; the favicon is `logo-small.svg`, plus the 512 px PNG.
- **Code blocks:** Expressive Code with GitHub's dark and light themes on the field colour.
- **Mockups:** SVGs drawn on white get a framed white panel in the dark theme.
- **Icons:** the editor's Tabler icons (MIT): the ones the landing page uses are vendored in `src/icons`.
- **Theme picker:** Starlight's picker (auto, dark, light) stays.
- **Width:** the reading column fills the space between the two sidebars (Starlight's default is a centred 45rem
  column); the landing and showcase pages keep their own widths.

## Landing page

`src/pages/index.astro` is a `StarlightPage` with the splash template, so it keeps Starlight's header, theme picker and
fonts (not the search: `Search.astro` shows it only on the docs). Starlight's `Hero` component is overridden: on `/` it renders `LandingHero`, on any other page
Starlight's own hero. The sections are marked `not-content`, so Starlight's Markdown styles leave them alone. In page
order: the hero, the showcase, why Mainframe, the features, the Editor section and a closing call to action.

- **Hero.** A full-width canvas (`grid.ts`) draws the editor's scene grid in perspective: minor and major lines
  scrolling toward the viewer, data pulses running down them, stars above a glowing horizon. The vanishing point
  follows the pointer. Its colours are the `--mf-grid-*` properties in `landing.css`, read again when the theme
  changes. The inline logo (`src/assets/logo.svg`, from `docs/images/brand/logo.svg`) builds itself (`logo.ts` tags
  its parts for `landing.css`): the dots fade in from the core, the "M" draws, its joints pop, the core pulses, and a
  ripple runs out through the dots. The logo tilts toward the pointer.
- **Editor.** The editor lives in its own repository
  ([mainframe-editor](https://github.com/Mainframe-Games/mainframe-editor), ADR 0289), so the page has no downloads of
  its own: one card links to the editor's latest release, and the text links to its repository. The hero's **Get the
  editor** button and the header's **Editor** link scroll to it.
- **Features.** One card per subsystem in five groups (rendering, worlds, gameplay, audio, tools), each linking to its
  design doc. A new subsystem gets a card in `Features.astro`.
- **Why Mainframe**, after the showcase: the README's "Why Mainframe?" as two groups of `Features`-style cards, "The
  game is the engine" and "Why not Godot?", each card linking to the doc that backs it, and a closing note on the
  trade-offs. Keep it in step with the README section.
- **Every feature is on the page.** A user-facing engine feature gets its card in `Features` and its row in the
  README's Features tables (grouped like the cards). Editor features go on the editor's own site.
- **Showcase**, first after the hero (the eye-catching sections lead, the Editor section comes last): one shot per Demo
  scene, all from `docs/images`, then a **View the showcase** button to the [showcase page](#showcase-page) for the
  Forest and Neon. Clicking a shot opens it in the [lightbox](#lightbox).
- **Motion.** Sections fade and rise into view (`[data-reveal]`, an `IntersectionObserver`); cards light up under the
  pointer. Under `prefers-reduced-motion` nothing animates and the grid is one still frame. The canvas stops drawing
  while it is off screen or the tab is hidden.

## Showcase page

`src/pages/showcase.astro` (`/showcase/`, linked from the header as **Showcase**) is a `StarlightPage` in the splash
template with Starlight's own hero ("Made with Mainframe", links to the showcase repository and its releases). One
section per game, from `components/landing/games.ts`: what it is, what it shows, links to its source and its design doc
in the showcase repository, its six README shots in the large-first layout, then every other shot
(reference views, menus). A closing call to action points at the editor download: the Project Manager's Download
button fetches the Forest and Neon as projects. A new showcase game, or a new shot of one, goes in `games.ts`; its
images must be in this repository's `docs/images`.

## Lightbox

`components/Lightbox.astro`, on every page through `Head.astro`: a click (or Enter on a focused one) on a landing
screenshot (`.mf-shot[data-full]`), a docs image or a drawn Mermaid diagram opens it in a `<dialog>` over the whole
window, scaled to fit at its own aspect ratio (small images scaled up). A diagram is a copy of its SVG on the code-block
background; the white mockup SVGs keep their white. ‹ › and the arrow keys step through the page's other images and
diagrams; Esc or a click anywhere else closes it. Images inside links, and the landing's own `<img>`s
(`.not-content`, opened through their `.mf-shot`), are left alone. Styles in `theme.css`.

## Diagrams

The sync script leaves ` ```mermaid ` fences alone. Then:

1. `remark-mermaid` turns each fence into `<pre class="mermaid">` before Expressive Code highlights code blocks.
2. `Head.astro` loads Mermaid in the browser only on pages that have diagrams.
3. It renders them with the editor palette (`theme: 'base'` with theme variables), and redraws them when the theme
   picker changes.

In a `sequenceDiagram`, `;` ends a statement, so a message containing one fails to parse, on GitHub too. Write `#59;`
for a literal semicolon in message text.

## Deployment

The site deploys **only with a release**: merging to `main` does not publish docs.

- **After a successful release** (`publish.yml`, through `workflow_run`) it checks out the commit the release was
  built from (`workflow_run.head_sha`), builds the site, uploads the Pages artifact and deploys it with
  `actions/deploy-pages` to the `github-pages` environment. The new tag is the version in the title. A failed release
  run (any job, including the nuget.org push) deploys nothing.
- **`workflow_dispatch`** (`gh workflow run docs.yml`) rebuilds and redeploys from `main`'s tip by hand, for example
  after a failed post-release deploy. That publishes whatever docs `main` has.
- **On pull requests** that touch `docs/**`, `docs-site/**`, the engine's UI fonts or the workflow, it builds the site
  without deploying it. It is not part of `ci-success`, and a docs-only change does not wait on it.
- **History.** The checkout fetches full history and tags (`fetch-depth: 0`) for the version.
- **LFS.** Only `docs/images/**` is fetched from Git LFS (the PNG screenshots), cached by object ID like `ci.yml`.

**One-time setup:** in the repository's Settings › Pages, set the source to **GitHub Actions**. Until then the deploy job
fails with "Pages not enabled".

## Known issues

- **No search in `astro dev`.** Search (Pagefind) exists only in built output; `just docs` shows a notice in the search
  box.
- **Inline HTML-like text.** Text such as `List<T>` outside code spans is parsed as HTML by the Markdown processor, as
  on GitHub; it should be in backticks.
- **Deleted sources** (the dev watcher removes them) and renamed folders under `docs/images` need a restart of
  `just docs` if the browser keeps a stale page.
