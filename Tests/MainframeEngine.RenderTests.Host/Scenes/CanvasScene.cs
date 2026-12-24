using System.Numerics;
using MainframeEngine.Ecs;
using static MainframeEngine.RenderTests.Host.Scenes.CanvasPostScene;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// The 2D canvas (ADR 0111): sprites (plain, flipped, modulated, a region), a y-sorted group whose tree order is the
/// reverse of its draw order, z-index, every draw primitive (rects filled and outlined, circles, thin and wide lines,
/// an antialiased line, a polyline, an arc, a triangulated polygon), additive blending, a <see cref="CanvasModulate"/>
/// tint on the root canvas, a <see cref="PointLight2D"/> showing through it (ADR 0117), outlined text (ADR 0118), clip children (ADR 0119) and a <see cref="CanvasLayer"/> neither touches. Cleared to Godot's default grey; drawn with
/// Godot's canvas_items stretch from a 480×270 base.
/// </summary>
public sealed class CanvasScene(HostOptions host) : RenderTestGame(host)
{
    private static readonly Vector4 Red = new(1f, 0.2f, 0.2f, 1f);
    private static readonly Vector4 Green = new(0.2f, 0.9f, 0.3f, 1f);
    private static readonly Vector4 Blue = new(0.25f, 0.45f, 1f, 1f);
    private static readonly Vector4 Yellow = new(1f, 0.9f, 0.2f, 1f);

    /// <summary>An 8×8 checker of opaque magenta and half-transparent cyan, so filtering and alpha show.</summary>
    public static Texture2D Checker()
    {
        var pixels = new byte[8 * 8 * 4];
        for (var y = 0; y < 8; y++)
            for (var x = 0; x < 8; x++)
            {
                var i = (y * 8 + x) * 4;
                var odd = ((x / 2) + (y / 2)) % 2 == 1;
                (pixels[i], pixels[i + 1], pixels[i + 2], pixels[i + 3]) = odd ? ((byte)230, (byte)40, (byte)200, (byte)255) : ((byte)40, (byte)220, (byte)230, (byte)128);
            }

        return Texture2D.FromPixels(8, 8, pixels);
    }

    /// <summary>A 32×32 radial falloff, white to transparent (a <see cref="GradientTexture2D"/>): the point light's texture.</summary>
    public static Texture2D Radial() => new GradientTexture2D
    {
        Width = 32,
        Height = 32,
        Fill = GradientTexture2D.FillEnum.Radial,
        FillFrom = new Vector2(0.5f, 0.5f),
        FillTo = new Vector2(0.5f, 0f),
        Gradient = new Gradient { Offsets = [0f, 1f], Colors = [Vector4.One, new Vector4(1, 1, 1, 0)] },
    };

    protected override void LoadScene()
    {
        Servers.Get<CanvasServer>()!.ClearColor = CanvasServer.GodotDefaultClearColor;
        // Godot's canvas_items stretch from a 480×270 base: the capture (480×270 × the display scale) shows it whole.
        Root.ContentScaleMode = ContentScaleMode.CanvasItems;
        Root.ContentScaleAspect = ContentScaleAspect.Expand;
        Root.ContentScaleSize = new Vector2(480, 270);
        var texture = Checker();
        var root = new Node2D { Name = "Canvas" };

        root.AddChild(new Sprite2D { Name = "Plain", Texture = texture, Position = new Vector2(40, 40), Scale = new Vector2(6) });
        root.AddChild(new Sprite2D { Name = "Flipped", Texture = texture, Position = new Vector2(110, 40), Scale = new Vector2(6), FlipH = true, RotationDegrees = 15 });
        root.AddChild(new Sprite2D { Name = "Tinted", Texture = texture, Position = new Vector2(180, 40), Scale = new Vector2(6), Modulate = new Vector4(1f, 0.6f, 0.2f, 1f) });
        root.AddChild(new Sprite2D
        {
            Name = "Region",
            Texture = texture,
            Position = new Vector2(240, 20),
            Scale = new Vector2(10),
            Centered = false,
            RegionEnabled = true,
            RegionRect = new Rect2(2, 2, 4, 4),
            TextureFilter = CanvasTextureFilter.Nearest,
        });

        // Y-sort: added bottom-to-top, drawn top-to-bottom (the lower one in front).
        var ysort = new Node2D { Name = "YSort", YSortEnabled = true, Position = new Vector2(330, 30) };
        for (var i = 0; i < 3; i++)
            ysort.AddChild(Swatch($"Y{i}", new Vector2(i * 22, 40 - i * 18), new Vector2(40, 40), i switch { 0 => Red, 1 => Green, _ => Blue }));
        root.AddChild(ysort);

        // Z: the first child draws last.
        var top = Swatch("ZTop", new Vector2(420, 20), new Vector2(40, 40), Yellow);
        top.ZIndex = 1;
        root.AddChild(top);
        root.AddChild(Swatch("ZBottom", new Vector2(435, 35), new Vector2(40, 40), Blue));

        var primitives = Drawn.Of("Primitives", Primitives);
        primitives.Position = new Vector2(0, 110);
        root.AddChild(primitives);
        root.AddChild(new Sprite2D
        {
            Name = "Additive",
            Texture = texture,
            Position = new Vector2(420, 170),
            Scale = new Vector2(8),
            Material = new CanvasItemMaterial { BlendMode = CanvasBlendMode.Add },
        });

        // A canvas shader (Godot shading language): vertex wobble, a uniform array, a sampler uniform, varyings.
        var wave = new ShaderMaterial { Shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/wave.slang")) };
        wave.SetShaderParameter("tints", new[] { new Vector4(1f, 0.4f, 0.1f, 1f), new Vector4(0.1f, 0.6f, 1f, 1f) });
        wave.SetShaderParameter("mask", texture);
        root.AddChild(new Sprite2D { Name = "Shaded", Texture = texture, Position = new Vector2(60, 230), Scale = new Vector2(10, 4), Material = wave });

        // A view of 96 pixels (transparent, 2D only) with SpineBoy on its canvas, shown through its texture.
        var rig = new OffscreenView(96, 96) { TransparentBackground = true };
        World.Spawn(new RendersTo(ResourceHandle.Of(rig)));
        rig.World.Spawn(new LocalTransform2D(new Vector2(48, 48)), new CameraView2D());
        var spineBoy = new SpineModel
        {
            Data = new SpineSkeletonDataResource
            {
                AtlasRes = ContentPaths.Resolve("Assets/Models/Spine/SpineBoy/spineboy-pro.atlas"),
                SkeletonFileRes = ContentPaths.Resolve("Assets/Models/Spine/SpineBoy/spineboy-pro.json"),
            },
            Scale = 1f,
            Physics = Spine.Physics.Update,
        };
        var figure = new SpineFigure(ResourceHandle.Of(spineBoy), "walk") { Paused = true };
        figure.Seek(0.25f);
        rig.World.Spawn(new LocalTransform2D(new Vector2(48, 92)) { Scale = new Vector2(0.12f) }, figure, new DrawOrder());
        root.AddChild(new Sprite2D { Name = "RigView", Texture = rig.Texture, Centered = false, Position = new Vector2(380, 170) });

        // Canvas text (ADR 0118): an outlined line in the engine's Lato, centred in 160 px.
        var font = Font.FromFile("Assets/UI/fonts/LatoLatin-Regular.ttf");
        var caption = Drawn.Of("Caption", d =>
        {
            d.DrawStringOutline(font, Vector2.Zero, "Canvas text: AVTo", HorizontalAlignment.Center, 160, 16, 6, new Vector4(0.05f, 0.05f, 0.1f, 1));
            d.DrawString(font, Vector2.Zero, "Canvas text: AVTo", HorizontalAlignment.Center, 160, 16);
        });
        caption.Position = new Vector2(160, 100);
        root.AddChild(caption);

        // Clip children (ADR 0119): a red bar drawn through a blue disc only where the disc is.
        var disc = Drawn.Of("ClipOwner", static d => d.DrawCircle(Vector2.Zero, 15, Blue));
        (disc.Position, disc.ClipChildren) = (new Vector2(170, 250), ClipChildrenMode.AndDraw);
        disc.AddChild(Swatch("Clipped", new Vector2(-6, -25), new Vector2(12, 50), Red));
        root.AddChild(disc);
        root.AddChild(new CanvasModulate { Name = "Tint", Color = new Vector4(0.85f, 0.9f, 1f, 1f) });
        // An orange light over the flipped sprite: added after the tint, outside its texture nothing changes.
        root.AddChild(new PointLight2D { Name = "Light", Texture = Radial(), TextureScale = 3, Position = new Vector2(110, 40), Color = new Vector4(1f, 0.6f, 0.2f, 1f), Energy = 1.5f });

        var layer = new CanvasLayer { Name = "Hud", Layer = 1 };
        layer.AddChild(Swatch("HudSwatch", new Vector2(440, 230), new Vector2(30, 30), Vector4.One));
        root.AddChild(layer);

        Show(root);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }

    // Every draw primitive.
    private static void Primitives(CanvasDrawing d)
    {
        d.DrawRect(new Rect2(10, 10, 60, 40), Red);
        d.DrawRect(new Rect2(80, 10, 60, 40), Green, filled: false, width: 4);
        d.DrawRect(new Rect2(150, 10, 60, 40), Yellow, filled: false);
        d.DrawCircle(new Vector2(250, 30), 22, Blue);
        d.DrawCircle(new Vector2(310, 30), 22, Red, filled: false, width: 3);
        d.DrawLine(new Vector2(350, 10), new Vector2(400, 50), Yellow);
        d.DrawLine(new Vector2(360, 10), new Vector2(410, 50), Green, 6);
        d.DrawLine(new Vector2(370, 10), new Vector2(420, 50), Blue, 3, antialiased: true);
        d.DrawPolyline([new Vector2(10, 80), new Vector2(50, 120), new Vector2(90, 80), new Vector2(130, 120)], Yellow, 5);
        d.DrawArc(new Vector2(190, 100), 25, 0, MathF.PI * 1.5f, 24, Green, 4);
        d.DrawColoredPolygon([new Vector2(240, 70), new Vector2(300, 80), new Vector2(280, 100), new Vector2(310, 130), new Vector2(250, 120)], Blue);
        d.DrawSetTransform(new Vector2(350, 100), MathF.PI / 6, new Vector2(1.5f));
        d.DrawRect(new Rect2(-15, -15, 30, 30), Red);
    }
}
