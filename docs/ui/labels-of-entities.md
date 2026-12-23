# Labels of entities

## Purpose

Text without a node, in the 3D world and on the [2D canvas](../2d/sprites-of-entities.md#text): a sign, a name over a head, the damage of a hit. An entity with a `TextLabel` and a place shows it, thousands of them in a few draws.
([ADR 0361](../../memory/decisions/0361-labels-markers-and-panels-of-entities.md); the settings are those of [`Label3D`](world-space-ui.md))

```csharp
var sign = ResourceHandle.Of(new LabelStyle { FontSize = 48, OutlineSize = 8, Billboard = BillboardMode.Enabled });
world.Spawn(place, new TextLabel("The Rusty Anchor", sign) { Color = new Color(1f, 0.9f, 0.7f) });
```

- `Text` is shown translated, and `mf-l10n` finds it in scene files.
- `LabelStyle` is what labels share: font, size, outline, wrapping, alignment, billboard, depth. Change it, and every label with it changes.
- `Color` is the entity's own. Its alpha fades the outline too, and at 0 nothing is drawn. `Visible` hides it.
- A `VisibilityRange` on the entity hides it from afar.

## Text from systems

`TextLabel.Text` is for text the game knows beforehand, because such names stay in memory. `LabelTexts` has the rest, by entity:

```csharp
[System]
private static void ShowDamage(EventReader<Hit> hits, Commands commands, ResMut<LabelTexts> texts, Res<DamageStyle> style)
{
    foreach (ref readonly var hit in hits)
    {
        var number = commands.Spawn(new LocalTransform(hit.Place), new TextLabel(default, style.Value.Style), new Rising());
        texts.Value[number] = hit.Damage.ToString();
    }
}
```

It is shown as it is, goes with the entity, and `null` brings the component's own text back. It works for a [`UiMarker`](ui-of-entities.md#markers) too.

## How it is drawn

Labels of entities and of nodes are drawn together by `Text3DRenderer` ([ADR 0258](../../memory/decisions/0258-batched-label3d-renderer.md)), so they sort among each other. `LabelRun` has the glyphs of a
label. It lays them out again only when the text, the style or the locale is another one, so moving labels costs no allocation. Picking gives the entity.

## Tests

`TextLabelTests.cs`: the same glyphs and look as the node, texts from systems, the locale, copies, 0 B a frame for 1,000 labels. `EntityLightingTests` compares the picture with the nodes', pixel by pixel.

## Known limits

- No light falls on them and they cast no shadow, which a `Label3D` with `Shaded` or `AlphaCut` can have.
- `ShadowColor` is for the canvas only.
