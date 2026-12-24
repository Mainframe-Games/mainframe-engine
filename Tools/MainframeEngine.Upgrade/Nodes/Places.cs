using System.Numerics;

namespace MainframeEngine.Upgrade;

/// <summary>A node with a place in space.</summary>
public partial class Node3D : Node
{
    private Quaternion _rotation = Quaternion.Identity;
    private Vector3? _degrees = Vector3.Zero; // as they were set, which a quaternion does not tell

    /// <summary>Where it is, from the node above it.</summary>
    [Export] public Vector3 Position { get; set; }

    /// <summary>How it is turned, in degrees about each axis.</summary>
    [Export]
    public Vector3 RotationDegrees
    {
        get => _degrees ??= EulerAngles.FromQuaternion(_rotation);
        set => (_degrees, _rotation) = (value, EulerAngles.ToQuaternion(value));
    }

    /// <summary>How large it is.</summary>
    [Export] public Vector3 Scale { get; set; } = Vector3.One;

    /// <summary>Whether it is seen, with all that is under it.</summary>
    [Export] public bool Visible { get; set; } = true;

    /// <summary>How it is turned.</summary>
    public Quaternion Rotation
    {
        get => _rotation;
        set => (_degrees, _rotation) = (null, value == default ? Quaternion.Identity : Quaternion.Normalize(value));
    }

    /// <summary>Its place in the space of the node above it.</summary>
    public Transform3D Transform
    {
        get => Transform3D.FromTrs(Position, Rotation, Scale);
        set
        {
            value.Decompose(out var position, out var rotation, out var scale);
            (Position, Rotation, Scale) = (position, rotation, scale);
        }
    }

    /// <summary>Its place in the scene.</summary>
    public Transform3D GlobalTransform => Parent is Node3D above ? above.GlobalTransform * Transform : Transform;
}

/// <summary>A node with a place on a canvas.</summary>
public partial class Node2D : CanvasItem
{
    /// <summary>Where it is, from the node above it.</summary>
    [Export] public Vector2 Position { get; set; }

    /// <summary>How it is turned, in degrees.</summary>
    [Export]
    public float RotationDegrees
    {
        get => float.RadiansToDegrees(Rotation);
        set => Rotation = float.DegreesToRadians(value);
    }

    /// <summary>How large it is.</summary>
    [Export] public Vector2 Scale { get; set; } = Vector2.One;

    /// <summary>How slanted it is, in degrees.</summary>
    [Export]
    public float SkewDegrees
    {
        get => float.RadiansToDegrees(Skew);
        set => Skew = float.DegreesToRadians(value);
    }

    /// <summary>How it is turned, in radians.</summary>
    public float Rotation { get; set; }

    /// <summary>How slanted it is, in radians.</summary>
    public float Skew { get; set; }

    /// <summary>Its place in the space of the node above it.</summary>
    public Transform2D Transform
    {
        get => Transform2D.FromTrs(Position, Rotation, Scale, Skew);
        set => (Position, Rotation, Scale, Skew) = (value.Origin, value.Rotation, value.Scale, value.Skew);
    }
}
