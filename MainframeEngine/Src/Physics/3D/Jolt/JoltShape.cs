using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>A shape for bodies of a <see cref="JoltWorld"/>. Bodies hold it themselves: it may be disposed once they are added. Any thread may build one.</summary>
internal sealed unsafe class JoltShape : SafeHandle
{
    private JoltShape(nint shape) : base(0, ownsHandle: true)
    {
        if (shape == 0)
            throw new ArgumentException($"Jolt refused the shape: {MfJolt.LastError}");
        SetHandle(shape);
    }

    /// <summary>How far Jolt rounds the edges of boxes, cylinders and convex shapes by default, in metres.</summary>
    public const float DefaultConvexRadius = 0.05f;

    public override bool IsInvalid => handle == 0;

    /// <summary>For <see cref="JoltBodyDesc.Shape"/>; keep this object alive until the bodies are added.</summary>
    public nint Pointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(IsClosed, this);
            return handle;
        }
    }

    public static JoltShape Box(Vector3 size, float convexRadius = DefaultConvexRadius)
    {
        MfJolt.Require();
        var half = size * 0.5f;
        return new JoltShape(MfJolt.ShapeBox(&half, convexRadius));
    }

    public static JoltShape Sphere(float radius)
    {
        MfJolt.Require();
        return new JoltShape(MfJolt.ShapeSphere(radius));
    }

    /// <summary><paramref name="height"/> with both caps, as in <see cref="CapsuleShape3D"/>.</summary>
    public static JoltShape Capsule(float height, float radius)
    {
        MfJolt.Require();
        return new JoltShape(MfJolt.ShapeCapsule(height * 0.5f - radius, radius));
    }

    public static JoltShape Cylinder(float height, float radius, float convexRadius = DefaultConvexRadius)
    {
        MfJolt.Require();
        return new JoltShape(MfJolt.ShapeCylinder(height * 0.5f, radius, convexRadius));
    }

    public static JoltShape Convex(ReadOnlySpan<Vector3> points, float convexRadius = DefaultConvexRadius)
    {
        MfJolt.Require();
        fixed (Vector3* p = points)
            return new JoltShape(MfJolt.ShapeConvex(p, (uint)points.Length, convexRadius));
    }

    /// <summary>Triangles, for static and kinematic bodies.</summary>
    public static JoltShape Mesh(ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> indices)
    {
        MfJolt.Require();
        fixed (Vector3* v = vertices)
        fixed (int* i = indices)
            return new JoltShape(MfJolt.ShapeMesh(v, (uint)vertices.Length, i, (uint)indices.Length));
    }

    /// <summary>A square of <paramref name="size"/>² heights, row by row along z, the first at <paramref name="offset"/>.</summary>
    public static JoltShape HeightField(ReadOnlySpan<float> samples, int size, Vector3 offset, Vector3 scale)
    {
        MfJolt.Require();
        ArgumentOutOfRangeException.ThrowIfNotEqual(samples.Length, size * size);
        fixed (float* s = samples)
            return new JoltShape(MfJolt.ShapeHeightField(s, (uint)size, &offset, &scale));
    }

    /// <summary>Several shapes as one, which turns about its origin; a hit names the part by its number. Keeps the shapes of the parts.</summary>
    public static JoltShape Compound(ReadOnlySpan<JoltPart> parts)
    {
        MfJolt.Require();
        nint joined;
        fixed (JoltPart* p = parts)
            joined = MfJolt.ShapeCompound(p, (uint)parts.Length);
        if (joined == 0)
            return new JoltShape(0);
        var centred = MfJolt.ShapeCentred(joined);
        MfJolt.ShapeRelease(joined);
        return new JoltShape(centred);
    }

    /// <summary>The shape with its centre of mass at its origin: a body turns about its position, as in Godot.</summary>
    public static JoltShape Centred(JoltShape shape)
    {
        var centred = MfJolt.ShapeCentred(shape.Pointer);
        GC.KeepAlive(shape);
        return new JoltShape(centred);
    }

    /// <summary>For a body that has no shape yet.</summary>
    public static JoltShape Empty()
    {
        MfJolt.Require();
        return new JoltShape(MfJolt.ShapeEmpty());
    }

    protected override bool ReleaseHandle()
    {
        MfJolt.ShapeRelease(handle);
        return true;
    }
}
