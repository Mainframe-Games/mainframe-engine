using System.Numerics;
using MainframeEngine;

namespace UpgradeSample;

/// <summary>A filled rectangle centred on the node, drawn with the canvas draw API.</summary>
public sealed class Box : Node2D
{
    private Vector2 _size = new(32, 32);
    private Vector4 _color = Vector4.One;

    [Export] public Vector2 Size { get => _size; set { _size = value; QueueRedraw(); } }

    [Export] public Vector4 Color { get => _color; set { _color = value; QueueRedraw(); } }

    protected override void OnDraw() => DrawRect(new Rect2(-_size / 2, _size), _color);
}
