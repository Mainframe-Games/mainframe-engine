# User interface

Game UI is written as documents in [RmlUi](https://github.com/mikke89/RmlUi)'s HTML and CSS dialect, with data
bindings to game code and a widget library to start from. `UiLayer` nodes stack documents on screen, and the UI gets
input before the rest of the game. The same documents can be shown on panels in the 3D world, next to markers and
text labels that track world positions.

## Pages

| Page | What it covers |
|---|---|
| [Game UI](game-ui.md) | `UiLayer`, `UiDocument`, data models, events, widgets, fonts and hot reload |
| [UI of entities](ui-of-entities.md) | `UiPage`, values that systems set, `UiAction` events, pausing: menus and HUDs without nodes |
| [Labels of entities](labels-of-entities.md) | `TextLabel`, `LabelStyle`, `LabelTexts`: text in the world without nodes |
| [World-space UI and 3D text](world-space-ui.md) | `TextLabel`, markers and UI panels in the 3D scene |

## Planned

Proposals for work that is not built yet, or that records how a shipped feature was designed.

- [Accessibility](../proposals/accessibility.md): UI scale, colour vision, captions and comfort options

## Related

- [Localization](../localization/localization.md): translated UI text and font fallback
- [2D canvas](../2d/canvas.md): canvas text and `Label2D`
