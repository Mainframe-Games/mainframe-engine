using System.Numerics;
using Color = System.Drawing.Color;
using Tint = MainframeEngine.Color;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// World UI (G11): a street at dusk. Shop signs are <see cref="TextLabel"/>s (a fixed three-line menu, a billboarded market sign, an autowrapped notice, a debug tag of
/// fixed size under each walker); six walkers (<see cref="Figure"/>) carry nameplates (<see cref="UiMarker"/>) whose health bars drain and refill; a crate has a "press E" prompt and the gate a
/// waypoint that clamps to the screen edge. Buildings have colliders, so markers behind them fade out. A terminal (<see cref="UiPanel"/>) near the camera opens the gate
/// across the far street. <see cref="WorldUiSystems"/> has what moves and what the controls do.
/// </summary>
public static class WorldUiScene
{
    private static readonly Color Street = Color.FromArgb(70, 74, 84);
    private static readonly Color Brick = Color.FromArgb(150, 92, 72);
    private static readonly Color Plaster = Color.FromArgb(196, 186, 160);

    public static EntityScene Build()
    {
        using var world = new World();
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(-4.5f, 4.5f, 15), Turn(-12, -8)), new CameraView(), new StreetCamera { Aim = new(-3.012f, 1.7f, 9.049f) }), // the terminal's screen
            ["sun"] = world.Spawn(new LocalTransform(default, Turn(-40, -35)), new DirectionalLightSource { Energy = 1.1f }),
            ["street"] = world.Spawn(new LocalTransform(new(0, -0.5f, 0)), Plain(new BoxMesh { Size = new Vector3(40, 1, 40) }, Street)),
        };
        Box("noodleBar", new Vector3(-7, 2.5f, -4), new Vector3(5, 5, 4), Brick);
        Box("market", new Vector3(7, 2f, -5), new Vector3(5, 4, 4), Plaster);
        Box("kiosk", new Vector3(2.5f, 1.25f, 3), new Vector3(2, 2.5f, 1.2f), Brick);

        Sign("menuSign", new Vector3(-7, 3.6f, -1.95f), "NOODLES\nRamen  9\nUdon  7", new Tint(1, 214 / 255f, 120 / 255f), new LabelStyle { FontSize = 64, OutlineSize = 0, LineSpacing = 4 });
        Sign("marketSign", new Vector3(7, 4.8f, -5), "Market", new Tint(40 / 255f, 60 / 255f, 90 / 255f), new LabelStyle
        {
            FontSize = 96,
            OutlineSize = 16,
            Billboard = BillboardMode.FixedY,
            OutlineColor = new Tint(1, 250 / 255f, 235 / 255f, 230 / 255f),
        });
        Sign("notice", new Vector3(2.5f, 1.6f, 3.62f), "Please keep the gate closed after dark", new Tint(245 / 255f, 240 / 255f, 225 / 255f), new LabelStyle
        {
            FontSize = 32,
            Width = 340,
            Autowrap = AutowrapMode.Word,
            OutlineSize = 0,
        });

        var plate = ResourceHandle.Of(new MarkerStyle { ScaleWithDistance = true, ReferenceDistance = 18, Occlusion = MarkerOcclusion.Physics });
        var tag = ResourceHandle.Of(new LabelStyle { FontSize = 18, OutlineSize = 6, FixedSize = true, NoDepthTest = true, Billboard = BillboardMode.Enabled });
        var models = new List<SceneEntities>();
        string[] names = ["Nell", "Whitlock", "Ada", "Brann", "Corin", "Maeve"];
        for (var i = 0; i < names.Length; i++)
        {
            var id = names[i].ToLowerInvariant();
            ids[id] = world.Spawn(
                new LocalTransform(new(-9 + i * 3.6f, 0.9f, -1 + (i % 3) * 2.5f)),
                new Stroll { Range = 2.5f + i % 3, Speed = 0.8f + 0.25f * i },
                new UiMarker(names[i], plate) { Subtext = i == 0 ? "Trader" : default(StringName), Offset = new Vector3(0, 1.3f, 0) });
            Figures.Add(world, models, ids, id, feet: 0.9f, female: i % 2 == 0);
            ids[id + "Tag"] = world.Spawn(new LocalTransform(new(0, -1.1f, 0)), new Parent(ids[id]), new TextLabel($"#{i + 1} walk", tag) { Color = DebugTag.Hidden }, new DebugTag());
        }

        var crate = Box("crate", new Vector3(-2.5f, 0.45f, 6), new Vector3(0.9f, 0.9f, 0.9f), Color.FromArgb(170, 128, 70));
        world.Add(crate, new UiMarker("Open", ResourceHandle.Of(new MarkerStyle { Kind = "prompt", MaxDistance = 25 })) { Subtext = "E", Offset = new Vector3(0, 0.8f, 0) });
        ids["waypoint"] = world.Spawn(
            new LocalTransform(new(14, 1, -14)),
            new UiMarker("Gate", ResourceHandle.Of(new MarkerStyle { Kind = "waypoint", MaxDistance = 0, Offscreen = MarkerOffscreen.ClampToEdge })) { Offset = Vector3.Zero });

        world.Add(Box("gate", new Vector3(14, 1.5f, -14), new Vector3(4, 3, 0.4f), Color.FromArgb(90, 96, 110)), new SlidingGate { Lift = 3.2f });
        var terminal = Box("terminal", new Vector3(-3, 0.6f, 9), new Vector3(1.5f, 1.2f, 0.5f), Color.FromArgb(52, 58, 66));
        world.Get<LocalTransform>(terminal).Rotation = Turn(0, -14);
        ids["screen"] = world.Spawn(
            new LocalTransform(new(0, 1.1f, 0.05f), Turn(-12, 0)),
            new Parent(terminal),
            new UiPage("Assets/WorldUi/terminal.rml") { AutoFocus = false },
            new UiPanel(new Vector2I(640, 400)) { PixelSize = 0.0022f, Brightness = 1.4f, MaxInteractDistance = 14, ClickAction = "use", Background = new Tint(12 / 255f, 22 / 255f, 18 / 255f) },
            new GateScreen());

        ids["markers"] = world.Spawn(new UiPage(MarkerBoard.DefaultSource) { Layer = 9, AutoFocus = false }, new MarkerBoard());
        ids["panel"] = world.Spawn(new UiPage("Assets/WorldUi/panel.rml") { Layer = 10, AutoFocus = false }, new StreetPanel());
        return EntityScene.FromWorld(world, ids, PlainSky(), models);

        Entity Box(string id, Vector3 place, Vector3 size, Color color) => ids[id] = world.Spawn(
            new LocalTransform(place), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }, Vector3.Zero, Quaternion.Identity), Plain(new BoxMesh { Size = size }, color));

        void Sign(string id, Vector3 place, string text, Tint color, LabelStyle style) =>
            ids[id] = world.Spawn(new LocalTransform(place), new TextLabel(text, ResourceHandle.Of(style)) { Color = color });
    }
}
