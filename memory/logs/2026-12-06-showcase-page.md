---
summary: >-
  Docs site: a `/showcase/` page for the Forest and Neon (every shot, what each shows, source and design doc links), a
  Showcase link in the header; the landing page drops their galleries for a "View the showcase" button; the header's
  search only on the docs.
---

# 2026-12-06: the showcase page

Branch `feature/showcase-page`. No plan (small: one page on the docs site).

## What changed

- `docs-site/src/pages/showcase.astro`: `/showcase/`, a splash `StarlightPage` with Starlight's hero ("Made with
  Mainframe", links to the showcase repository and its releases), one section per game (what it is, what it shows,
  Source and "How it was made" links into the showcase repository, its six README shots large-first, then every other
  shot) and a closing call to action pointing at the editor download.
- `docs-site/src/components/landing/games.ts`: the Forest's and Neon's text and shots, moved out of the landing page's
  `Showcase.astro`.
- The landing page's Showcase section keeps the editor, the viewport tools and the Demo; the Forest's and Neon's
  galleries are replaced by one line and a **View the showcase** button (owner's call: the games live on their own
  page). The header gets **Showcase** between Docs and Download (`SocialIcons.astro`).
- `docs-site/src/components/Search.astro` (a Starlight override): the search box only under `/docs/`, so the landing
  and showcase pages have none (owner's call).
- `docs/design/docs-site.md`: the page, its route, the search override and the files.

## Decisions

- A page on the engine's site, not the showcase repository's own docs site hosted at `/showcase/`: that needs a
  cross-repository build in `docs.yml`, and the page is for visitors, not the games' design docs (it links to those).
- Images stay in this repository's `docs/images` (already there); the page adds no new images.

## Verified

- `just docs` preview: `/showcase/` renders at 1440 px and in the narrow pane, every image loads, the header link and
  the landing page's button point at `/showcase/`; the landing page has no Forest or Neon images left; `site-search`
  elements: 0 on `/` and `/showcase/`, 1 on `/docs/`.
- `npm run build` (the Pages build): `/showcase/index.html` built; the warnings (an `editor.md` link, the `i18n`
  collection, the 404 entry) are also on `main`.
- `check.sh`: ok.

## Not verified

- The live site: it deploys with the next release (`docs.yml`).
- The showcase repository has no releases yet, so its Releases link shows an empty page.
- Captions for Neon's `readme-bedroom` and `readme-kitchen` shots are new (the docs had none).

## State changes

None.

## Next

- None.
