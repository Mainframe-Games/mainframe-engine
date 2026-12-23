using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace MainframeEngine.Ecs;

/// <summary>
/// An entity's place relative to its <see cref="Parent"/>, or to the world when it has none: what game code writes. Scale is
/// applied first, then rotation, then translation. <c>default</c> has a scale of zero: start from <see cref="Identity"/> or a
/// constructor. See docs/engine/transforms.md.
/// </summary>
/// <param name="translation">The position.</param>
/// <param name="rotation">The rotation, normalised.</param>
/// <param name="scale">The scale along the entity's own axes.</param>
[Component]
public struct LocalTransform(Vector3 translation, Quaternion rotation, Vector3 scale)
{
    /// <summary>The position.</summary>
    public Vector3 Translation = translation;

    /// <summary>The rotation, normalised.</summary>
    public Quaternion Rotation = rotation;

    /// <summary>The scale along the entity's own axes.</summary>
    public Vector3 Scale = scale;

    /// <summary>At the origin, not turned and not scaled.</summary>
    public LocalTransform()
        : this(Vector3.Zero)
    {
    }

    /// <summary>At <paramref name="translation"/>, not rotated or scaled.</summary>
    public LocalTransform(Vector3 translation)
        : this(translation, Quaternion.Identity, Vector3.One)
    {
    }

    /// <summary>At <paramref name="translation"/> with a rotation, not scaled.</summary>
    public LocalTransform(Vector3 translation, Quaternion rotation)
        : this(translation, rotation, Vector3.One)
    {
    }

    /// <summary>At the origin, not rotated or scaled.</summary>
    public static LocalTransform Identity => new(Vector3.Zero);
}

/// <summary>
/// An entity's place in the world, worked out from the <see cref="LocalTransform"/>s of it and its ancestors at the end of
/// <see cref="Schedule.PostUpdate"/>: what rendering, audio and gameplay read. A 3×4 matrix for column vectors, stored by
/// rows, so that a row is one SIMD register; the fourth column is the position.
/// </summary>
[Component(Computed = true)]
public struct GlobalTransform : IEquatable<GlobalTransform>
{
    /// <summary>What the X coordinate is made of: the X of the three axes, and of the position.</summary>
    public Vector4 Row0;

    /// <summary>What the Y coordinate is made of.</summary>
    public Vector4 Row1;

    /// <summary>What the Z coordinate is made of.</summary>
    public Vector4 Row2;

    /// <summary>At the origin, not rotated or scaled.</summary>
    public static GlobalTransform Identity => new() { Row0 = Vector4.UnitX, Row1 = Vector4.UnitY, Row2 = Vector4.UnitZ };

    /// <summary>The position.</summary>
    public readonly Vector3 Translation => new(Row0.W, Row1.W, Row2.W);

    /// <summary>The matrix of a <see cref="Transform3D"/>.</summary>
    public static GlobalTransform From(in Transform3D transform)
    {
        var basis = transform.Basis;
        var origin = transform.Origin;
        return new GlobalTransform
        {
            Row0 = new Vector4(basis.X.X, basis.Y.X, basis.Z.X, origin.X),
            Row1 = new Vector4(basis.X.Y, basis.Y.Y, basis.Z.Y, origin.Y),
            Row2 = new Vector4(basis.X.Z, basis.Y.Z, basis.Z.Z, origin.Z),
        };
    }

    /// <summary>As a <see cref="Transform3D"/>, which has the maths.</summary>
    public readonly Transform3D ToTransform3D() => new(
        new Basis(new Vector3(Row0.X, Row1.X, Row2.X), new Vector3(Row0.Y, Row1.Y, Row2.Y), new Vector3(Row0.Z, Row1.Z, Row2.Z)),
        Translation);

    /// <summary>The place a <see cref="LocalTransform"/> gives an entity without a parent.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GlobalTransform From(in LocalTransform local)
    {
        // The formula of Matrix4x4.CreateFromQuaternion, with the scale on the columns.
        var q = local.Rotation;
        float xx = q.X * q.X, yy = q.Y * q.Y, zz = q.Z * q.Z;
        float xy = q.X * q.Y, zw = q.Z * q.W, xz = q.Z * q.X, yw = q.Y * q.W, yz = q.Y * q.Z, xw = q.X * q.W;
        var scale = Vector128.Create(local.Scale.X, local.Scale.Y, local.Scale.Z, 1f);
        var row0 = Vector128.Create(1f - 2f * (yy + zz), 2f * (xy - zw), 2f * (xz + yw), local.Translation.X) * scale;
        var row1 = Vector128.Create(2f * (xy + zw), 1f - 2f * (zz + xx), 2f * (yz - xw), local.Translation.Y) * scale;
        var row2 = Vector128.Create(2f * (xz - yw), 2f * (yz + xw), 1f - 2f * (yy + xx), local.Translation.Z) * scale;
        return new GlobalTransform { Row0 = row0.AsVector4(), Row1 = row1.AsVector4(), Row2 = row2.AsVector4() };
    }

    /// <summary>A child's place in the world, from its parent's and its own relative to it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GlobalTransform operator *(in GlobalTransform parent, in GlobalTransform child)
    {
        var c0 = child.Row0.AsVector128();
        var c1 = child.Row1.AsVector128();
        var c2 = child.Row2.AsVector128();
        return new GlobalTransform
        {
            Row0 = Combine(parent.Row0.AsVector128(), c0, c1, c2).AsVector4(),
            Row1 = Combine(parent.Row1.AsVector128(), c0, c1, c2).AsVector4(),
            Row2 = Combine(parent.Row2.AsVector128(), c0, c1, c2).AsVector4(),
        };
    }

    /// <summary>The same product, for a language without operators.</summary>
    public static GlobalTransform Multiply(in GlobalTransform parent, in GlobalTransform child) => parent * child;

    // Multiplies and adds apart, never fused, in the order of Transform3D: every processor then gives the same bits, and so does a node.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<float> Combine(Vector128<float> parent, Vector128<float> c0, Vector128<float> c1, Vector128<float> c2)
    {
        var position = parent & Vector128.Create(0, 0, 0, -1).AsSingle();
        return (Vector128.Shuffle(parent, Vector128.Create(0, 0, 0, 0)) * c0)
            + (Vector128.Shuffle(parent, Vector128.Create(1, 1, 1, 1)) * c1)
            + (Vector128.Shuffle(parent, Vector128.Create(2, 2, 2, 2)) * c2)
            + position;
    }

    /// <inheritdoc/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public readonly bool Equals(GlobalTransform other) => Row0 == other.Row0 && Row1 == other.Row1 && Row2 == other.Row2;

    /// <inheritdoc/>
    public override readonly bool Equals(object? obj) => obj is GlobalTransform other && Equals(other);

    /// <inheritdoc/>
    public override readonly int GetHashCode() => HashCode.Combine(Row0, Row1, Row2);

    /// <summary>Every number is the same.</summary>
    public static bool operator ==(GlobalTransform left, GlobalTransform right) => left.Equals(right);

    /// <summary>Some number differs.</summary>
    public static bool operator !=(GlobalTransform left, GlobalTransform right) => !left.Equals(right);
}

/// <summary>
/// The entity this one is attached to. Adding, changing or removing it is all it takes to attach, move or detach an entity:
/// the world's <see cref="Hierarchy"/> finds out by itself. A parent that is not alive counts as none.
/// </summary>
/// <param name="value">The parent.</param>
public struct Parent(Entity value) : IEntityReferences
{
    /// <summary>The parent.</summary>
    public Entity Value = value;

    void IEntityReferences.VisitEntities(EntityVisitor visitor) => visitor.Visit(ref Value);
}

/// <summary>The maths of one kind of transform, for the propagation.</summary>
/// <typeparam name="TLocal">The local component.</typeparam>
/// <typeparam name="TGlobal">The global one.</typeparam>
internal interface ITransformMath<TLocal, TGlobal>
    where TLocal : unmanaged
    where TGlobal : unmanaged
{
    static abstract TGlobal Identity { get; }

    static abstract TGlobal From(in TLocal local);

    static abstract TGlobal Combine(in TGlobal parent, in TGlobal child);

    static abstract bool Same(in TGlobal a, in TGlobal b);
}

internal readonly struct Math3D : ITransformMath<LocalTransform, GlobalTransform>
{
    public static GlobalTransform Identity => GlobalTransform.Identity;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GlobalTransform From(in LocalTransform local) => GlobalTransform.From(local);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static GlobalTransform Combine(in GlobalTransform parent, in GlobalTransform child) => parent * child;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool Same(in GlobalTransform a, in GlobalTransform b) => a == b;
}

internal readonly struct Math2D : ITransformMath<LocalTransform2D, GlobalTransform2D>
{
    public static GlobalTransform2D Identity => new(Transform2D.Identity);

    public static GlobalTransform2D From(in LocalTransform2D local) => GlobalTransform2D.From(local);

    public static GlobalTransform2D Combine(in GlobalTransform2D parent, in GlobalTransform2D child) => new(parent.Value * child.Value);

    public static bool Same(in GlobalTransform2D a, in GlobalTransform2D b) => a.Value == b.Value;
}
