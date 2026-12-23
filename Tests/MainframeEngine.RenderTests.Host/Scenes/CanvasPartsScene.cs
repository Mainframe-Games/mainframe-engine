using System.Numerics;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// Polygons, labels, lights, a <see cref="CanvasModulate"/> and a <see cref="CanvasEnvironment"/> on two layers, for comparing nodes with entities (ADR 0363): a textured polygon and one
/// with colours of its points, text with outline and shadow, in lines and under a light, and a light that another layer has for itself.
/// </summary>
public sealed class CanvasPartsScene(HostOptions host) : RenderTestGame(host)
{
    protected override void LoadScene()
    {
        Servers.Get<CanvasServer>()!.ClearColor = CanvasServer.GodotDefaultClearColor;
        var texture = CanvasScene.Checker();
        var round = Round();
        var font = Font.FromFile("Assets/UI/fonts/LatoLatin-Regular.ttf");
        var root = new Node2D { Name = "Canvas" };
        root.AddChild(new CanvasModulate { Name = "Night", Color = new Vector4(0.5f, 0.55f, 0.8f, 1f) });
        root.AddChild(new CanvasEnvironment { Name = "Look", GlowIntensity = 0.6f, GlowThreshold = 0.6f, Contrast = 1.15f, VignetteStrength = 0.5f });
        Vector2[] star = [new(0, -50), new(14, -14), new(50, -10), new(20, 12), new(30, 48), new(0, 26), new(-30, 48), new(-20, 12), new(-50, -10), new(-14, -14)];
        root.AddChild(new Polygon2D { Name = "Star", Polygon = star, Texture = texture, TextureScale = new Vector2(0.4f), TextureRotation = 0.3f, Position = new Vector2(80, 80), TextureRepeat = CanvasTextureRepeat.Enabled });
        root.AddChild(new Polygon2D
        {
            Name = "Slope",
            Polygon = [new(0, 0), new(180, 30), new(180, 90), new(0, 90)],
            VertexColors = [Colors.Red, Colors.Yellow, Colors.Green, Colors.Blue],
            Position = new Vector2(20, 170),
            ZIndex = -1,
        });
        root.AddChild(new Label2D
        {
            Name = "Sign",
            Text = "Two lines\nwith a shadow",
            Font = font,
            FontSize = 24,
            OutlineSize = 6,
            OutlineColor = Colors.DarkRed,
            ShadowColor = Colors.Black,
            ShadowOffset = new Vector2(3, 3),
            ShadowOutlineSize = 4,
            Position = new Vector2(160, 40),
            Modulate = new Vector4(1f, 1f, 1f, 0.8f),
        });
        root.AddChild(new Label2D
        {
            Name = "Wrapped",
            Text = "Wrapped to a width, on the right",
            Font = font,
            FontSize = 18,
            FontColor = Colors.Orange,
            Width = 120,
            Autowrap = AutowrapMode.WordSmart,
            Position = new Vector2(230, 150),
            Scale = new Vector2(1.5f),
            RotationDegrees = -8f,
        });
        root.AddChild(new PointLight2D { Name = "Lamp", Texture = round, Position = new Vector2(150, 110), TextureScale = 2f, Color = new Vector4(1f, 0.8f, 0.5f, 1f), Energy = 1.4f });
        root.AddChild(new PointLight2D { Name = "Low", Texture = round, Position = new Vector2(60, 220), RangeZMax = -1, Energy = 2f, BlendMode = Light2DBlendMode.Sub });

        var hud = new CanvasLayer { Name = "Hud", Layer = 1 };
        hud.AddChild(new Label2D { Name = "Score", Text = "Score 1250", Font = font, FontSize = 20, Position = new Vector2(360, 10) });
        hud.AddChild(new Sprite2D { Name = "Icon", Texture = texture, Position = new Vector2(440, 60), Scale = new Vector2(5) });
        hud.AddChild(new PointLight2D { Name = "Shine", Texture = round, Position = new Vector2(440, 50), TextureScale = 0.6f });
        root.AddChild(hud);
        Tree.ChangeScene(root);
    }

    private static Texture2D Round()
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var i = 0; i < size * size; i++)
        {
            var away = (new Vector2(i % size, i / size) - new Vector2(31.5f)).Length() / 32f;
            pixels.AsSpan(i * 4, 4).Fill((byte)(255f * MathF.Max(0f, 1f - away)));
        }

        return Texture2D.FromPixels(size, size, pixels);
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
    }

    protected override void DisposeScene()
    {
    }
}
