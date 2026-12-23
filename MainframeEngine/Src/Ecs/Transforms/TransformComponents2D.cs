using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// An entity's place in 2D relative to its <see cref="Parent"/>, or to the canvas when it has none, in pixels: the 2D counterpart of
/// <see cref="LocalTransform"/>. Scale is applied first, then skew, rotation and translation. <c>default</c> has a scale of zero:
/// start from <see cref="Identity"/> or a constructor. See docs/engine/transforms.md#2d.
/// </summary>
/// <param name="translation">The position.</param>
/// <param name="rotation">The rotation in radians.</param>
/// <param name="scale">The scale along the entity's own axes.</param>
/// <param name="skew">How far the Y axis leans off perpendicular to X, in radians.</param>
[Component]
public struct LocalTransform2D(Vector2 translation, float rotation, Vector2 scale, float skew = 0f)
{
    /// <summary>The position.</summary>
    public Vector2 Translation = translation;

    /// <summary>The scale along the entity's own axes.</summary>
    public Vector2 Scale = scale;

    /// <summary>The rotation in radians.</summary>
    public float Rotation = rotation;

    /// <summary>How far the Y axis leans off perpendicular to X, in radians.</summary>
    public float Skew = skew;

    /// <summary>At the origin, not turned and not scaled.</summary>
    public LocalTransform2D()
        : this(Vector2.Zero)
    {
    }

    /// <summary>At <paramref name="translation"/>, rotated by <paramref name="rotation"/> radians, not scaled.</summary>
    public LocalTransform2D(Vector2 translation, float rotation = 0f)
        : this(translation, rotation, Vector2.One)
    {
    }

    /// <summary>At the origin, not rotated or scaled.</summary>
    public static LocalTransform2D Identity => new(Vector2.Zero);
}

/// <summary>
/// An entity's place on the canvas, worked out from the <see cref="LocalTransform2D"/>s of it and its ancestors at the end of
/// <see cref="Schedule.PostUpdate"/>.
/// </summary>
/// <param name="value">The transform.</param>
[Component(Computed = true)]
public struct GlobalTransform2D(Transform2D value)
{
    /// <summary>The transform.</summary>
    public Transform2D Value = value;

    /// <summary>The place a <see cref="LocalTransform2D"/> gives an entity without a parent.</summary>
    public static GlobalTransform2D From(in LocalTransform2D local) =>
        new(Transform2D.FromTrs(local.Translation, local.Rotation, local.Scale, local.Skew));
}
