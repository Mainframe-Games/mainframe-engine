# UI of entities

## Purpose

A HUD or a menu of a game without nodes is an entity with a `UiPage`: an RmlUi document that is on the screen while the entity lives. Systems give it values and read what the player presses.
([ADR 0360](../../memory/decisions/0360-ui-pages-values-and-actions.md); documents, styles, widgets and scaling are those of [Game UI](game-ui.md))

```csharp
var hud = world.Spawn(new UiPage("Assets/UI/hud.rml") { AutoFocus = false });
world.SetResource(new Hud(hud)); // so that systems find it

[System]
private static void ShowHealth(Res<Hud> hud, ResMut<UiPages> pages, Res<PlayerHealth> health) =>
    pages.Value[hud.Value.Page].Set("health", health.Value.Now);
```

```html
<body class="hud" data-model="page">
  <progress class="health" data-attr-value="health / 100"/>
  <div>{{ health }}</div>
</body>
```

## The page

| `UiPage` | |
|---|---|
| `Source` | The document. Another one takes its place and keeps the values |
| `Layer` | Higher ones draw on top and get input first. Typical are 0 for a HUD, 10 for menus, 100 for what covers all. Pages that overlap need different ones: of the same layer, those that appear together have no promised order |
| `Visible` | A hidden page is loaded, so it opens at once, and costs nothing |
| `Modal` | While it shows, nothing below it gets input, nor does the game |
| `AutoFocus` | The keyboard and the gamepad go to it when it shows |
| `ScaleMode`, `ReferenceResolution` | How large a `dp` is ([Scaling](game-ui.md#scaling)) |

Each page is on its own: names, ids and focus of two pages do not meet. A page of which nobody has set a value waits one frame before it opens, so that systems can.

## Values

`ResMut<UiPages>` has the values of each page, by its entity. The document names their model `page`.

- `Set(name, value)` for `bool`, whole and decimal numbers, `string` and enums. Set them every frame: the same value as before costs a comparison. A name keeps its type.
- `Get<T>(name)` reads one, also what a control wrote with `data-value="volume"`. `Get("volume", 0.7f)` is the same for a control that starts at 0.7.
- `List(name, type)` is the list behind a `data-for`. Change it, then call `Changed(name)`:

```csharp
private static readonly RmlStructType<Good> s_good = new RmlStructType<Good>().Member("name", static g => g.Name).Member("price", static g => g.Price);

var goods = pages.Value[shop].List("goods", s_good);     // data-for="good : goods", {{ good.name }}
goods.Add(rope);
pages.Value[shop].Changed("goods");
```

Give all values their first `Set` or `List` early. One that is new to a document that is already open has it loaded again.

## Actions

An element with an `action` attribute sends a `UiAction` event when the player uses it:

```html
<button action="buy" value="rope">Buy a rope</button>
<input type="range" min="0" max="10" action="volume" data-value="volume"/>
<form action="login"> … <button type="submit">Ok</button></form>
```

```csharp
[System]
private static void Shop(EventReader<UiAction> actions, ResMut<Purse> purse)
{
    foreach (ref readonly var it in actions)
        if (it.Action == s_buy)
            purse.Value.Buy(it.Value); // "rope"
}
```

| Element | When | `Value` |
|---|---|---|
| `form` | It is submitted | The value of its button |
| `input`, `select`, `textarea` | It changes | What it is now |
| Any other, and buttons | It is clicked, or something in it | Its `value` attribute |

The nearest element with an action from the one that was used up to the body counts. In a `data-for`, `data-attr-value="good.name"` tells the rows apart.

## A pause menu

A system pauses the game with `ResMut<GamePause>`. `Schedule.FixedUpdate` and `Schedule.Update` stand still from then on. `Schedule.PostUpdate` does not, so the menu's systems belong there:

```csharp
[System(Schedule.PostUpdate)]
private static void Resume(EventReader<UiAction> actions, ResMut<GamePause> pause)
{
    foreach (ref readonly var it in actions)
        if (it.Action == s_resume)
            pause.Value.Paused = false;
}
```

## The settings menu

The engine's [settings menu](game-ui.md#settings-menu-g4) opens and closes with the resource `SettingsScreen`:

```csharp
[System(Schedule.PostUpdate)]
private static void Settings(EventReader<UiAction> actions, ResMut<SettingsScreen> settings)
{
    foreach (ref readonly var it in actions)
        if (it.Action == s_settings)
            settings.Value.Open = true;
}
```

`Open` is false again once the player has closed it. The game stands still in between, and goes on if it did before. For fewer tabs, other names or a restyled document, the setup sets the options:
`game.World.Resource<SettingsScreen>().Options = new SettingsMenuOptions { PauseTree = true, Tabs = SettingsTabs.Audio | SettingsTabs.Controls };`

## Markers

A `UiMarker` is a nameplate, a health bar, a prompt or a waypoint on the screen where its entity is. One page of the world shows them all, the one with a `MarkerBoard`:

```csharp
world.Spawn(new UiPage(UiMarkerHost.DefaultSource) { AutoFocus = false }, new MarkerBoard()); // once

var plate = ResourceHandle.Of(new MarkerStyle { MaxDistance = 30, Occlusion = MarkerOcclusion.Physics });
world.Add(guard, new UiMarker("Guard", plate) { Subtext = "Captain" });

[System]
private static void ShowHealth(ref UiMarker marker, in Health health) => marker.Value = health.Now / health.Most;
```

`MarkerStyle` is what markers share: the kind, the distances, the edge of the screen, what hides them. It has the settings of a [`UiMarker3D`](world-space-ui.md#markers), and the document of the engine or
one of the game's has a row for each marker as described there. Text that a game makes up as it runs comes from [`LabelTexts`](labels-of-entities.md#text-from-systems). Moving a marker costs no
allocation and does not lay the page out again.

## Panels

With a `UiPanel` and a place, a page is on a screen in the world, such as a terminal:

```csharp
var terminal = world.Spawn(place, new UiPage("Assets/UI/terminal.rml"), new UiPanel(new Vector2I(640, 400)) { PixelSize = 0.002f, InputMode = PanelInputMode.Crosshair, ClickAction = "use" });
```

- The entity gets a `MeshInstance` with a quad that shows the panel. Give it one with a mesh of your own for a curved screen.
- Values and actions work as on any page. `UiPages.PointedAt` and `UiPages.Focused` are the entities with the panel that is pointed at and the one that gets the keys.
- The settings are those of a [`UiPanel3D`](world-space-ui.md#panels). At most eight panels are drawn in a frame, the nearest first.
- Without the `UiPanel` the same page is over the game.

## More

- `UiPages.ViewOf(page)` is the document itself, a [`UiView`](game-ui.md): elements, their C# events, more data models. RmlUi is for the main thread only, and systems may run on others, so this is for the setup, tools and tests.
- Without a UI server (a headless server) pages do nothing, and their values can still be set and read.
- `mfe scene upgrade` turns a `UiDocument` into a `UiPage` on the layer of its `UiLayer`, and markers, their host and panels into the components above. A type of the game's own is reported: its bindings become a system.

## Tests

`UiPageTests.cs`: values, rows, actions, layers, input, modal pages, pausing, and 0 B a frame. `EntityMarkerTests.cs`, `EntityPanelTests.cs`: markers and panels. The documents are drawn by the same code as those of nodes, which the UI render tests cover; `AConvertedSceneLooksTheSame` compares markers and panels with those of nodes, pixel by pixel.

## Known limits

- Capturing a key for a rebinding menu of a game's own needs an `InputRebinder` node.
- A panel has one document, and no code can move its pointer (`PanelInputMode.Manual`). A marker has a row and does not move an element of another page.
- There are no events for a marker that comes into view or a panel that is pointed at.
- A page covers the window; `Region` exists on a `UiLayer` only.
