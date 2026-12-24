using MainframeEngine.Ecs;

namespace MainframeEngine.RenderTests.Host.Scenes;

using MainframeEngine.Upgrade;

/// <summary>A drawing on the canvas of a scene described with nodes: the <c>OnDraw</c> of a node of 1.x is a <see cref="CanvasDrawing"/> for entities.</summary>
internal sealed class Drawn : Node2D
{
    static Drawn() => NodeSceneConverter.Add<Drawn>(
        static (to, node) => to.Drawn(new Drawing(ResourceHandle.Of(node.Picture)) { Color = to.Modulate, Visible = to.Visible }),
        nameof(Picture));

    /// <summary>What it shows.</summary>
    [Export] public CanvasDrawing Picture { get; set; } = new();

    /// <summary>A drawing made by <paramref name="draw"/>.</summary>
    public static Drawn Of(string name, Action<CanvasDrawing> draw)
    {
        var node = new Drawn { Name = name };
        draw(node.Picture);
        return node;
    }
}
