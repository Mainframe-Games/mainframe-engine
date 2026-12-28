using System.Numerics;
using MainframeEngine.Upgrade;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// <c>canvas-many-materials</c>: a grid of sprites with a canvas material each, more than one descriptor pool holds. Every material is green but the
/// first, which is red. From <see cref="ChangesAt"/> on they are other materials, all blue. The first ones lose their descriptor sets when they have not been drawn
/// for 600 frames, and are drawn again from <see cref="ComesBackAt"/> on.
/// </summary>
public sealed class CanvasManyMaterialsScene(HostOptions host) : RenderTestGame(host)
{
    public const int Columns = 20, Rows = 15, Cell = 16;
    public const uint ChangesAt = 5, ComesBackAt = 760;

    private Texture2D _texture = null!;
    private Shader _shader = null!;
    private readonly List<Sprite2D> _sprites = [];
    private ShaderMaterial[] _first = [];

    protected override void LoadScene()
    {
        Root.ContentScaleMode = ContentScaleMode.CanvasItems;
        Root.ContentScaleSize = new Vector2(Columns * Cell, Rows * Cell);
        _texture = Texture2D.FromPixels(1, 1, [255, 255, 255, 255]);
        _shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/wave.slang"));
        _first = [.. Enumerable.Range(0, Columns * Rows).Select(i => Of(i == 0 ? new Vector4(1f, 0f, 0f, 1f) : new Vector4(0f, 1f, 0f, 1f)))];
        Show(Grid(_first));
    }

    private Node2D Grid(ShaderMaterial[] materials)
    {
        _sprites.Clear();
        var root = new Node2D { Name = "Canvas" };
        for (var i = 0; i < Columns * Rows; i++)
        {
            var sprite = new Sprite2D
            {
                Name = $"Sprite{i}",
                Texture = _texture,
                Position = new Vector2(((i % Columns) + 0.5f) * Cell, ((i / Columns) + 0.5f) * Cell),
                Scale = new Vector2(Cell),
                Material = materials[i],
            };
            _sprites.Add(sprite);
            root.AddChild(sprite);
        }

        return root;
    }

    private ShaderMaterial Of(Vector4 color)
    {
        var material = new ShaderMaterial { Shader = _shader };
        material.SetShaderParameter("tints", new[] { color, color });
        material.SetShaderParameter("mask", _texture);
        return material;
    }

    protected override void UpdateScene(in GameTime gameTime)
    {
        if (gameTime.FrameCount is not (ChangesAt or ComesBackAt))
            return;
        var isBack = gameTime.FrameCount == ComesBackAt;
        if (isBack && Tree.Servers.Get<CanvasServer>()!.Renderer!.MaterialCount is var count and not (Columns * Rows))
            Fail($"{count} materials have a descriptor set; only the {Columns * Rows} that are drawn should");
        foreach (var sprite in _sprites)
            Tree.World.Despawn(Shown[sprite]);
        Show(Grid(isBack ? _first : [.. _first.Select(_ => Of(new Vector4(0f, 0f, 1f, 1f)))]));
    }

    protected override void DisposeScene()
    {
    }
}
