# Localization

Player-facing text goes through `Tr`, which reads gettext catalogs (`.po` files compiled to `.mo`) and switches locale
at run time. The `mf-l10n` tool extracts strings from code, scenes and UI documents, updates the catalogs and builds a
pseudo-locale for testing. Each locale can name its own fonts.

## Pages

| Page | What it covers |
|---|---|
| [Localization](localization.md) | `Tr`, catalogs, plurals and contexts, translatable scene text, UI text, font fallback and the `mf-l10n` tool |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Accessibility](../proposals/accessibility.md): UI scale, captions and comfort options

## Related

- [Game UI](../ui/game-ui.md): the UI documents that show translated text
