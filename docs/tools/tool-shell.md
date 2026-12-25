# The shell of the developer tools

**Status:** ✅ in `2.0`, used by [edit mode](edit-mode.md); Studio's DAW is built on it next ([proposal](../proposals/studio-package.md#the-host-seam-what-replaces-editorworkspace), [ADR 0427](../../memory/decisions/0427-developer-tools-share-a-shell.md))

## Purpose

What a tool with a window of its own needs: documents, menus, tooltips, messages, a file picker, pictures that it draws itself, one look and one set of icons. It is in `MainframeEngine.DevTools/Shell/`, so only Debug
builds of games carry it, and internal: this page is for work on the engine's own tools. A game makes its screens with [`UiPage`](../ui/README.md).

## The parts

| Type | What it is |
|---|---|
| `ToolShell` | The tool: a `UiOverlay` whose `View` is its own document. It takes three layers from the one it is given: itself, dialogs, the tooltip |
| `ToolDocument` | A further document, given to `ToolShell.Add`: a panel at a `ToolRect`, or a dialog |
| `Popup`, `Message`, `Files` | The menu, the messages and the file picker of a shell, each made when it is first used |
| `Tips` | The tooltips |
| `ToolCanvas`, `ToolView` | A `CanvasDrawing` that is drawn anew every frame, in dp, and the picture it is drawn into |

```csharp
internal sealed class SongTool : ToolShell
{
    private readonly ToolView _view;

    public SongTool(SceneTree tree)
        : base("Songs", "mf-studio/song.rml", "mf-studio", layer: 100)
    {
        _view = AddView("song-arrange");
        Present(tree);
    }

    protected override void OnOpened() => Add(new SongPanel(this));     // the time for data models and documents

    public override void Execute(string command) { … }                  // data-command="…" and menu items
}
```

- **Documents are embedded** in the tool's assembly, with their path as the logical name: `<EmbeddedResource Include="Assets/*" LogicalName="mf-studio/%(Filename)%(Extension)" />`. The shell serves that folder to the
  UI, so documents link their style sheets and images as files do. No build has a file of them, and `ContentFiles` never sees them.
- **Listeners go through `ToolDocument.Listen`** in `OnLoaded`: they are taken away when the document is loaded anew.
- **Input:** a shell sees each event before its documents, for the modifier keys and the tooltips. A tool that overrides `HandleInput` calls the base first and leaves what it returns true for.
- **Positions are in dp** (`WindowSize`, `ToolRect`, `RectOf`, `MouseOf`). `ToDp` is for the mouse of an `InputEvent`, which is in window points.

## The look

`mf-tools/theme.rcss` has the colours, buttons, fields, panels and splitters, `mf-tools/dialogs.rcss` what dialogs and menus add. A document links what it needs:

```html
<link type="text/rcss" href="/mf-tools/icons.rcss"/>
<link type="text/rcss" href="/mf-tools/theme.rcss"/>
```

- **Tooltips:** `data-tooltip="Title (Ctrl+S) — what it does"`, on every control that shows only an icon. More lines follow after `\n`. macOS reads Cmd for Ctrl.
- **Splitters:** an element with the class `splitter`, and `ListenToSplitter` for where it is dragged.
- **Pictures:** `<img src="engine://name"/>` with a size of its own, since a picture has none before it is drawn.

## Icons

`<span class="icon icon-player-play"/>` is an icon of [Tabler](https://tabler.io/icons), white and tinted with `image-color`; `icon-sm` is 14 dp, `icon-lg` 24 dp. To add one, write its name into `build/tool-icons/icons.txt` and run
`just tool-icons --tabler <folder>` with an unpacked `@tabler/icons` package (`npm pack @tabler/icons`). It draws the atlas with Chrome or Chromium; commit the SVG, the images and `icons.rcss`.

## Tests

`ToolShellTests` and `FilePickerModelTests` run without a GPU, and one of them holds every icon class in the assembly against the atlas. `ToolShellRenderTests` draws a canvas in a document.
