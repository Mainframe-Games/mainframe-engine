using System.Numerics;
using MainframeEngine.Upgrade;

namespace MainframeEngine.RenderTests.Host.Scenes;

/// <summary>
/// <c>canvas-many-materials</c>: a grid of sprites with a canvas material each, more than one descriptor pool holds. Every material is green but the
/// first, which is red. From <see cref="ChangesAt"/> on they are other materials, all blue: the old ones go when they have not been drawn for a while.
/// </summary>
public sealed class CanvasManyMaterialsScene(HostOptions host) : RenderTestGame(host)
{
    public const int Columns = 20, Rows = 15, Cell = 16;
    public const uint ChangesAt = 5;

    private Texture2D _texture = null!;
    private Shader _shader = null!;
    private readonly List<Sprite2D> _sprites = [];

    protected override void LoadScene()
    {
        Root.ContentScaleMode = ContentScaleMode.CanvasItems;
        Root.ContentScaleSize = new Vector2(Columns * Cell, Rows * Cell);
        _texture = Texture2D.FromPixels(1, 1, [255, 255, 255, 255]);
        _shader = Shader.Load(ContentPaths.Resolve("Assets/Shaders/wave.slang"));
        Show(Grid(new Vector4(1f, 0f, 0f, 1f), new Vector4(0f, 1f, 0f, 1f)));
    }

    private Node2D Grid(Vector4 first, Vector4 others)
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
                Material = Of(i == 0 ? first : others),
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
        if (gameTime.FrameCount != ChangesAt)
            return;
        foreach (var sprite in _sprites)
            Tree.World.Despawn(Shown[sprite]);
        var blue = new Vector4(0f, 0f, 1f, 1f);
        Show(Grid(blue, blue));
    }

    protected override void DisposeScene()
    {
    }
}
