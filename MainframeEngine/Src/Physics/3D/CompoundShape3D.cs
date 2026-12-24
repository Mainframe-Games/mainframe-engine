using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Several shapes as one, for a body with one <see cref="Ecs.Collider3D"/>: a table of a top and four legs, or the trunks of a grove. Under a body node each part can have a
/// <see cref="CollisionShape3D"/> of its own instead. Only static and kinematic bodies may have one with a concave part.
/// </summary>
[EditorIcon("shape")]
public sealed class CompoundShape3D : Shape3D
{
    private readonly Action _onPartChanged;

    /// <summary>No parts yet.</summary>
    public CompoundShape3D() => _onPartChanged = OnShapeChanged;

    /// <summary>Of <paramref name="shapes"/>, each at its place.</summary>
    /// <param name="shapes">The parts. They may be shared.</param>
    /// <param name="places">Where each is, and how large.</param>
    public CompoundShape3D(Shape3D[] shapes, Transform3D[] places)
        : this()
    {
        Shapes = shapes;
        Places = places;
    }

    /// <summary>The parts.</summary>
    [Export]
    public Shape3D[] Shapes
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
    public Transform3D[] Places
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
    internal Transform3D PlaceOf(int index) => index < Places.Length ? Places[index] : Transform3D.Identity;

    internal override void DrawDebug(DebugLines lines, in Transform3D transform, Vector4 color)
    {
        for (var i = 0; i < Shapes.Length; i++)
            Shapes[i]?.DrawDebug(lines, transform * PlaceOf(i), color);
    }
}
