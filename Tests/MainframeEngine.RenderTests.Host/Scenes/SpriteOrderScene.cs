using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>
/// Sprites whose colour, filter, material and order come from the nodes above them, seen by a turned and zoomed <see cref="Camera2D"/>: a y-sorted group of figures with a shadow
/// behind and a hat in front of each, z indices, a shader that moves the vertices, additive blending, and a <see cref="CanvasLayer"/> of its own scale. For comparing nodes with
/// entities (ADR 0362).
/// </summary>
public sealed class SpriteOrderScene(HostOptions host) : RenderTestGame(host)
{
    protected override void LoadScene()
    {
        Servers.Get<CanvasServer>()!.ClearColor = CanvasServer.GodotDefaultClearColor;
        Root.ContentScaleMode = ContentScaleMode.CanvasItems;
        Root.ContentScaleAspect = ContentScaleAspect.Expand;
        Root.ContentScaleSize = new Vector2(480, 270);
        var texture = CanvasScene.Checker();
        var root = new Node2D { Name = "Canvas" };
        root.AddChild(new Camera2D { Name = "Camera", Position = new Vector2(230, 130), Zoom = new Vector2(1.1f), RotationDegrees = 5, IgnoreRotation = false, LimitLeft = -20 });

        var crowd = new Node2D { Name = "Crowd", YSortEnabled = true, TextureFilter = CanvasTextureFilter.Nearest, Position = new Vector2(20, 20) };
        for (var i = 0; i < 12; i++)
        {
            var figure = new Node2D { Name = $"Figure{i}", Position = new Vector2(20 + i * 7 % 12 * 14, 20 + i * 5 % 12 * 9), Modulate = new Vector4(1f - i * 0.05f, 0.5f + i * 0.04f, 1f, 1f) };
            var body = new Sprite2D { Name = $"Body{i}", Texture = texture, Scale = new Vector2(4) };
            body.AddChild(new Sprite2D { Name = $"Shadow{i}", Texture = texture, Position = new Vector2(1.5f, 1.5f), Modulate = new Vector4(0f, 0f, 0f, 0.6f), ShowBehindParent = true });
            figure.AddChild(body);
            figure.AddChild(new Sprite2D { Name = $"Hat{i}", Texture = texture, Position = new Vector2(0, -18), Scale = new Vector2(3, 1), SelfModulate = new Vector4(1f, 1f, 0f, 1f), FlipH = i % 2 == 0 });
            crowd.AddChild(figure);
        }

        root.AddChild(crowd);
        var glow = new Node2D { Name = "Glow", Material = new CanvasItemMaterial { BlendMode = CanvasBlendMode.Add }, ZIndex = 2 };
        glow.AddChild(new Sprite2D { Name = "Glows", Texture = texture, UseParentMaterial = true, Position = new Vector2(120, 90), Scale = new Vector2(9), ZIndex = -1 });
        root.AddChild(glow);
        root.AddChild(new Sprite2D { Name = "Under", Texture = texture, Position = new Vector2(150, 90), Scale = new Vector2(12), ZIndex = -3, Hframes = 2, Vframes = 2, Frame = 3 });

        var wave = new ShaderMaterial { Shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/wave.slang")) };
        wave.SetShaderParameter("tints", new[] { new Vector4(1f, 0.4f, 0.1f, 1f), new Vector4(0.1f, 0.6f, 1f, 1f) });
        wave.SetShaderParameter("mask", texture);
        root.AddChild(new Sprite2D { Name = "Shaded", Texture = texture, Position = new Vector2(330, 70), Scale = new Vector2(12, 6), Material = wave });
        root.AddChild(new Sprite2D
        {
            Name = "Tiled",
            Texture = texture,
            Position = new Vector2(330, 160),
            Scale = new Vector2(3),
            RegionEnabled = true,
            RegionRect = new Rect2(-4, -4, 36, 20),
            TextureRepeat = CanvasTextureRepeat.Enabled,
            Centered = false,
            Offset = new Vector2(-10, 0),
        });

        var hud = new CanvasLayer { Name = "Hud", Layer = 2, Offset = new Vector2(400, 20), Scale = new Vector2(2) };
        hud.AddChild(new Sprite2D { Name = "Icon", Texture = texture, Scale = new Vector2(3), Centered = false });
        root.AddChild(hud);
        var behind = new CanvasLayer { Name = "Behind", Layer = -1 };
        behind.AddChild(new Sprite2D { Name = "Backdrop", Texture = texture, Scale = new Vector2(30), Position = new Vector2(300, 130), Modulate = new Vector4(0.4f, 0.4f, 0.5f, 1f) });
        root.AddChild(behind);
        Show(root);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }
}
