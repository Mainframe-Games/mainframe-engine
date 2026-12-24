using System.Numerics;
using MainframeEngine;

namespace UpgradeSample;

/// <summary>A filled rectangle centred on its entity. A <see cref="MainframeEngine.Ecs.Drawing"/> shows it.</summary>
public sealed class Box : CanvasDrawing
{
    [Export] public Vector2 Size { get; set; } = new(32, 32);

    [Export] public Vector4 Color { get; set; } = Vector4.One;

    protected override void OnDraw() => DrawRect(new Rect2(-Size / 2, Size), Color);
}
