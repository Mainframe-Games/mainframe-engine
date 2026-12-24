using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Several shapes as one, for a body with one <see cref="Ecs.Collider2D"/>: a hammer of a handle and a head. Under a body node each part can have a
/// <see cref="CollisionShape2D"/> of its own instead. Only static and kinematic bodies may have one with a concave part. Queries take the shapes one by one.
/// </summary>
[EditorIcon("shape")]
public sealed class CompoundShape2D : Shape2D
{
    private readonly Action _onPartChanged;

    /// <summary>No parts yet.</summary>
    public CompoundShape2D() => _onPartChanged = OnShapeChanged;

    /// <summary>Of <paramref name="shapes"/>, each at its place.</summary>
    /// <param name="shapes">The parts. They may be shared.</param>
    /// <param name="places">Where each is, and how large.</param>
    public CompoundShape2D(Shape2D[] shapes, Transform2D[] places)
        : this()
    {
        Shapes = shapes;
        Places = places;
    }

    /// <summary>The parts.</summary>
    [Export]
    public Shape2D[] Shapes
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Array.IndexOf(value, this) >= 0)
                throw new ArgumentException("A compound cannot be a part of itself.", nameof(value));
            foreach (var part in field)
                part?.Changed -= _onPartChanged;
            field = value;
            foreach (var part in value)
                part?.Changed += _onPartChanged;
            OnShapeChanged();
        }
    } = [];

    /// <summary>Where the parts are, turned and scaled, in their order. One without a place is in the middle.</summary>
    [Export]
    public Transform2D[] Places
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            OnShapeChanged();
        }
    } = [];

    /// <inheritdoc/>
    public override bool IsConcave => Array.Exists(Shapes, static part => part is { IsConcave: true });

    /// <summary>Where part <paramref name="index"/> is.</summary>
    internal Transform2D PlaceOf(int index) => index < Places.Length ? Places[index] : Transform2D.Identity;

    internal override void CreateGeometry(List<ShapeGeometry2D> output, in Transform2D transform, float pixelsPerMeter)
    {
        for (var i = 0; i < Shapes.Length; i++)
            Shapes[i]?.CreateGeometry(output, transform * PlaceOf(i), pixelsPerMeter);
    }

    internal override void DrawDebug(DebugLines lines, in Transform2D transform, Vector4 color)
    {
        for (var i = 0; i < Shapes.Length; i++)
            Shapes[i]?.DrawDebug(lines, transform * PlaceOf(i), color);
    }
}
