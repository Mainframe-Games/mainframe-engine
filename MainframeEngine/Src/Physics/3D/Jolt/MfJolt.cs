using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace MainframeEngine;

/// <summary>What moves a <see cref="JoltBodyDesc"/>.</summary>
internal enum JoltMotion : uint
{
    Static,
    Kinematic,
    Dynamic,
}

[Flags]
internal enum JoltBodyFlags : uint
{
    None = 0,
    CanSleep = 1,

    /// <summary>Continuous collision detection.</summary>
    Continuous = 2,
    Sensor = 4,

    /// <summary><see cref="MfJolt.BodySetMotion"/> may be called.</summary>
    ChangesMotion = 8,

    /// <summary><see cref="MfJolt.ReadTouching"/> may be called.</summary>
    ReportsTouch = 16,
}

[Flags]
internal enum JoltRayFlags : uint
{
    None = 0,

    /// <summary>A convex shape that the ray starts in is not hit; without it, it is hit at once, with no normal.</summary>
    SkipsInside = 1,
}

/// <summary>Buffers of a step that were too small, so that contacts were ignored.</summary>
[Flags]
internal enum JoltStepProblems : uint
{
    None = 0,
    ManifoldsFull = 1,
    PairsFull = 2,
    ContactsFull = 4,
}

/// <summary><c>mfjolt_world_desc</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltWorldDesc()
{
    public uint MaxBodies = 65536;
    public uint MaxBodyPairs = 65536;
    public uint MaxContacts = 16384;

    /// <summary>Scratch memory of a step; more is taken from the heap when it runs out.</summary>
    public uint TempBytes = 16u << 20;
    public uint VelocitySteps = 10;
    public uint PositionSteps = 2;
    public Vector3 Gravity = new(0f, -9.81f, 0f);
}

/// <summary><c>mfjolt_body_desc</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltBodyDesc()
{
    public nint Shape;
    public ulong UserData;
    public Vector3 Position;
    public Quaternion Rotation = Quaternion.Identity;
    public Vector3 LinearVelocity;
    public Vector3 AngularVelocity;

    /// <summary>What it is: two bodies collide when either one's <see cref="Mask"/> has a bit of the other's layer (ADR 0021).</summary>
    public uint Layer = 1;
    public uint Mask = 1;
    public JoltMotion Motion;
    public JoltBodyFlags Flags = JoltBodyFlags.CanSleep;

    /// <summary>In kg; 0: from the shape's volume.</summary>
    public float Mass;
    public float Friction = 0.5f;
    public float Restitution;
    public float LinearDamping;
    public float AngularDamping;
    public float GravityFactor = 1f;

    /// <summary>Bodies of the same group never collide; 0: none.</summary>
    public uint Group;

    /// <summary>Dynamic bodies only.</summary>
    public AxisLock LockedAxes;
}

/// <summary><c>mfjolt_body_settings</c>: what of a body can change beside its pose, shape and filter.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltBodySettings
{
    public JoltBodyFlags Flags;
    public AxisLock LockedAxes;

    /// <summary>In kg; 0: from the shape's volume.</summary>
    public float Mass;
    public float Friction;
    public float Restitution;
    public float LinearDamping;
    public float AngularDamping;
    public float GravityFactor;
}

/// <summary><c>mfjolt_touch</c>: what touches a body after a step, or bounced off it within the step.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltTouch
{
    public ulong UserData;
    public Vector3 Position;

    /// <summary>From the other body.</summary>
    public Vector3 Normal;

    /// <summary>Of the body there, past the other one, before they met.</summary>
    public Vector3 Velocity;
    public float Impulse;
}

/// <summary><c>mfjolt_place</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltPlace(Vector3 position, Quaternion rotation)
{
    public Vector3 Position = position;
    public Quaternion Rotation = rotation;
}

/// <summary><c>mfjolt_part</c>: a piece of a compound shape.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltPart
{
    public nint Shape;
    public Vector3 Position;
    public Quaternion Rotation;
}

[Flags]
internal enum JoltJointFlags : uint
{
    None = 0,

    /// <summary>The first linear axis is the distance between the anchors.</summary>
    Length = 1,

    /// <summary>The first angular axis is the twist about X, the second the angle between the two X axes.</summary>
    Cone = 2,
}

/// <summary><c>mfjolt_joint_axis</c>: free by default.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltJointAxis
{
    private const uint Limited = 1, Locked = 3, HasMotor = 4, HasSpring = 8;

    private uint _flags;
    private float _lower, _upper;
    private float _motorVelocity, _motorMax;
    private float _springTarget, _springFrequency, _springDamping;

    /// <summary>Holds the axis at 0.</summary>
    public void Lock() => _flags |= Locked;

    public void Limit(float from, float to)
    {
        _flags = (_flags & ~Locked) | Limited;
        (_lower, _upper) = (MathF.Min(from, to), MathF.Max(from, to));
    }

    /// <summary>A motor of at most <paramref name="max"/> N or N·m.</summary>
    public void Drive(float velocity, float max)
    {
        _flags |= HasMotor;
        (_motorVelocity, _motorMax) = (velocity, max);
    }

    public void Spring(float target, float frequency, float dampingRatio)
    {
        _flags |= HasSpring;
        (_springTarget, _springFrequency, _springDamping) = (target, frequency, dampingRatio);
    }
}

[InlineArray(3)]
internal struct JoltJointAxes
{
    private JoltJointAxis _axis;

    /// <summary>Holds all three at 0.</summary>
    public void Lock()
    {
        for (var i = 0; i < 3; i++)
            this[i].Lock();
    }
}

/// <summary><c>mfjolt_joint_desc</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltJointDesc()
{
    /// <summary><see cref="MfJolt.NoBody"/>: the world.</summary>
    public uint Body1 = MfJolt.NoBody, Body2 = MfJolt.NoBody;

    /// <summary>In the bodies' spaces.</summary>
    public JoltPlace Frame1, Frame2;
    public JoltJointFlags Flags;

    /// <summary>Along frame 1's axes (m).</summary>
    public JoltJointAxes Linear;

    /// <summary>XYZ Euler angles of frame 2 in frame 1 (rad).</summary>
    public JoltJointAxes Angular;

    /// <summary>A ball joint whose X axes stay within <paramref name="swing"/> of each other, with a twist about them of up to <paramref name="twist"/> either way (rad).</summary>
    public void MakeCone(float swing, float twist)
    {
        const float free = MathF.PI - 1e-3f;
        Flags = JoltJointFlags.Cone;
        Linear.Lock();
        if (twist < free)
            Angular[0].Limit(-twist, twist);
        if (swing < free)
            Angular[1].Limit(0f, MathF.Max(swing, 1e-3f));
    }

    /// <summary>A hinge about the Z axes of the frames. Its angle is <c>Angular[0]</c>, still free.</summary>
    public void MakeHinge()
    {
        Linear.Lock();
        TurnFrames(Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI / 2)); // Jolt's hinge is about X
        Angular[1].Lock();
        Angular[2].Lock();
    }

    /// <summary>A slider along the X axis of the first frame. Its place is <c>Linear[0]</c>, still free.</summary>
    public void MakeSlider()
    {
        Linear[1].Lock();
        Linear[2].Lock();
        Angular.Lock();
    }

    /// <summary>Turns both frames, in their own space.</summary>
    public void TurnFrames(Quaternion turn)
    {
        Frame1.Rotation *= turn;
        Frame2.Rotation *= turn;
    }
}

/// <summary><c>mfjolt_pull</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltPull
{
    public JoltPlace Target;
    public float AngularFrequency, AngularDamping, MaxTorque;
    public float LinearFrequency, LinearDamping, MaxForce;
}

/// <summary><c>mfjolt_pose</c>: where a body is and how it moves.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltPose
{
    public ulong UserData;
    public Vector3 Position;
    public Quaternion Rotation;
    public Vector3 LinearVelocity;
    public Vector3 AngularVelocity;

    /// <summary><see cref="MfJolt.NoBody"/> when the body is not in the world.</summary>
    public uint Body;
}

/// <summary><c>mfjolt_ray</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltRay()
{
    public Vector3 From;

    /// <summary>To the end of the ray, in metres.</summary>
    public Vector3 Along;

    /// <summary>Bodies with a layer in it are hit.</summary>
    public uint Mask;

    /// <summary>A body that is not hit.</summary>
    public uint Exclude = MfJolt.NoBody;
    public JoltRayFlags Flags;
}

/// <summary><c>mfjolt_ray_hit</c>.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltRayHit
{
    public ulong UserData;
    public Vector3 Position;
    public Vector3 Normal;

    /// <summary>0 to 1 along the ray.</summary>
    public float Fraction;

    /// <summary><see cref="MfJolt.NoBody"/>: nothing was hit, and the rest is zero.</summary>
    public uint Body;

    /// <summary>Which part of a compound shape.</summary>
    public uint Part;
    private readonly uint _reserved;
}

/// <summary><c>mfjolt_shape_hit</c>: where another shape meets a body.</summary>
[StructLayout(LayoutKind.Sequential)]
internal struct JoltShapeHit
{
    public ulong UserData;

    /// <summary>On the body's surface.</summary>
    public Vector3 Position;

    /// <summary>Of the body's surface, towards the other shape; a unit vector or zero.</summary>
    public Vector3 Normal;

    /// <summary>Of a cast: how far the shape moved, 0 to 1.</summary>
    public float Fraction;

    /// <summary>How deep the shapes overlap; negative: how far they are apart.</summary>
    public float Depth;
    public uint Body;
    public uint Part;
}

/// <summary>
/// The <c>mfjolt</c> native library (ADR 0341, <c>Native/Jolt/include/mfjolt.h</c>): Jolt Physics 5.7 behind a C ABI of arrays.
/// Only <see cref="JoltWorld"/> and <see cref="JoltShape"/> call it.
/// </summary>
internal static unsafe partial class MfJolt
{
    public const uint NoBody = 0xffffffff;

    private const string Library = "mfjolt";
    private const uint AbiVersion = (0 << 16) | 4;

    private static readonly Lock Gate = new();
    private static int _state; // 0 unknown, 1 available, -1 missing or incompatible
    private static string? _problem;

    /// <summary>Whether <c>mfjolt</c> loads on this platform and matches the engine's ABI.</summary>
    public static bool IsAvailable => EnsureLibrary();

    /// <summary>Why <see cref="IsAvailable"/> is false (null when it is true).</summary>
    public static string? Problem => EnsureLibrary() ? null : _problem;

    /// <exception cref="InvalidOperationException">The native library is missing or incompatible.</exception>
    public static void Require()
    {
        if (!EnsureLibrary())
            throw new InvalidOperationException($"3D physics on Jolt needs the mfjolt native library: {_problem}");
    }

    /// <summary>Why the last call on this thread failed.</summary>
    public static string LastError => Marshal.PtrToStringUTF8((nint)NativeLastError()) ?? "";

    private static bool EnsureLibrary()
    {
        if (Volatile.Read(ref _state) is var known and not 0)
            return known > 0;
        lock (Gate)
        {
            if (_state != 0)
                return _state > 0;
            if (!NativeLibrary.TryLoad(Library, typeof(MfJolt).Assembly, null, out _))
            {
                _problem = $"{Library} is not shipped for {RuntimeInformation.RuntimeIdentifier}";
                Volatile.Write(ref _state, -1);
                return false;
            }

            var version = NativeAbiVersion();
            if (version != AbiVersion) // exact while the major version is 0
            {
                _problem = $"{Library} ABI {version >> 16}.{version & 0xFFFF} does not match the engine's {AbiVersion >> 16}.{AbiVersion & 0xFFFF}";
                Volatile.Write(ref _state, -1);
                return false;
            }

            Volatile.Write(ref _state, 1);
            return true;
        }
    }

    [LibraryImport(Library, EntryPoint = "mfjolt_abi_version")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial uint NativeAbiVersion();

    [LibraryImport(Library, EntryPoint = "mfjolt_last_error")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial byte* NativeLastError();

    /// <summary>Bytes that Jolt has allocated now, for all worlds and shapes.</summary>
    [LibraryImport(Library, EntryPoint = "mfjolt_allocated_bytes")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong AllocatedBytes();

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_box")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeBox(Vector3* halfExtents, float convexRadius);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_sphere")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeSphere(float radius);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_capsule")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeCapsule(float halfHeight, float radius);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_cylinder")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeCylinder(float halfHeight, float radius, float convexRadius);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_convex")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeConvex(Vector3* points, uint count, float convexRadius);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_mesh")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeMesh(Vector3* vertices, uint vertexCount, int* indices, uint indexCount);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_height_field")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeHeightField(float* samples, uint size, Vector3* offset, Vector3* scale);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_release")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ShapeRelease(nint shape);

    [LibraryImport(Library, EntryPoint = "mfjolt_world_create")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint WorldCreate(JoltWorldDesc* desc);

    [LibraryImport(Library, EntryPoint = "mfjolt_world_destroy")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void WorldDestroy(nint world);

    [LibraryImport(Library, EntryPoint = "mfjolt_bodies_add")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int BodiesAdd(nint world, JoltBodyDesc* descs, uint count, uint* ids);

    [LibraryImport(Library, EntryPoint = "mfjolt_bodies_remove")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodiesRemove(nint world, uint* ids, uint count);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_count")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint BodyCount(nint world);

    [LibraryImport(Library, EntryPoint = "mfjolt_optimize")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void Optimize(nint world);

    [LibraryImport(Library, EntryPoint = "mfjolt_move_kinematic")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void MoveKinematic(nint world, JoltPose* targets, uint count, float delta);

    [LibraryImport(Library, EntryPoint = "mfjolt_step_begin")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void StepBegin(nint world, uint workers);

    [LibraryImport(Library, EntryPoint = "mfjolt_work")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void Work(nint world);

    [LibraryImport(Library, EntryPoint = "mfjolt_step")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial JoltStepProblems Step(nint world, float delta, uint substeps);

    [LibraryImport(Library, EntryPoint = "mfjolt_active_count")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint ActiveCount(nint world);

    [LibraryImport(Library, EntryPoint = "mfjolt_read_active")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint ReadActive(nint world, JoltPose* poses, uint capacity);

    [LibraryImport(Library, EntryPoint = "mfjolt_read_poses")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void ReadPoses(nint world, uint* ids, JoltPose* poses, uint count);

    [LibraryImport(Library, EntryPoint = "mfjolt_cast_rays")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void CastRays(nint world, JoltRay* rays, JoltRayHit* hits, uint count);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_compound")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeCompound(JoltPart* parts, uint count);

    [LibraryImport(Library, EntryPoint = "mfjolt_joint_add")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint JointAdd(nint world, JoltJointDesc* desc);

    [LibraryImport(Library, EntryPoint = "mfjolt_pull_add")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint PullAdd(nint world, uint body1, uint body2);

    [LibraryImport(Library, EntryPoint = "mfjolt_joint_set")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void JointSet(nint joint, JoltJointAxes* linear, JoltJointAxes* angular);

    [LibraryImport(Library, EntryPoint = "mfjolt_pulls_set")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void PullsSet(nint* pulls, JoltPull* settings, uint count);

    [LibraryImport(Library, EntryPoint = "mfjolt_joint_set_enabled")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void JointSetEnabled(nint joint, int enabled);

    [LibraryImport(Library, EntryPoint = "mfjolt_joint_remove")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void JointRemove(nint world, nint joint);

    [LibraryImport(Library, EntryPoint = "mfjolt_joints_read")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void JointsRead(nint* joints, JointLoad3D* loads, uint count);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_centred")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeCentred(nint shape);

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_empty")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial nint ShapeEmpty();

    [LibraryImport(Library, EntryPoint = "mfjolt_shape_is_concave")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ShapeIsConcave(nint shape);

    [LibraryImport(Library, EntryPoint = "mfjolt_world_set_gravity")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void WorldSetGravity(nint world, Vector3* gravity);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_set")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodySet(nint world, uint body, JoltBodySettings* settings);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_set_motion")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodySetMotion(nint world, uint body, JoltMotion motion);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_set_shape")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int BodySetShape(nint world, uint body, nint shape);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_set_filter")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodySetFilter(nint world, uint body, uint layer, uint mask, uint group);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_set_excluded")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodySetExcluded(nint world, uint body, uint* others, uint count);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_set_place")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodySetPlace(nint world, uint body, JoltPlace* place);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_set_velocity")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodySetVelocity(nint world, uint body, Vector3* linear, Vector3* angular);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_add_force")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodyAddForce(nint world, uint body, Vector3* force, Vector3* at);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_add_torque")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodyAddTorque(nint world, uint body, Vector3* torque);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_add_impulse")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodyAddImpulse(nint world, uint body, Vector3* impulse, Vector3* at);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_wake")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodyWake(nint world, uint body);

    [LibraryImport(Library, EntryPoint = "mfjolt_body_wake_neighbours")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial void BodyWakeNeighbours(nint world, uint body);

    [LibraryImport(Library, EntryPoint = "mfjolt_read_touching")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint ReadTouching(nint world, uint body, JoltTouch* touches, uint capacity);

    [LibraryImport(Library, EntryPoint = "mfjolt_cast_shape")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int CastShape(nint world, nint shape, JoltPlace* place, Vector3* motion, uint mask, uint exclude, JoltShapeHit* hit);

    [LibraryImport(Library, EntryPoint = "mfjolt_collide_shape")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint CollideShape(nint world, nint shape, JoltPlace* place, float distance, uint mask, uint exclude, JoltShapeHit* hits, uint capacity);

    [LibraryImport(Library, EntryPoint = "mfjolt_overlap_shape")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint OverlapShape(nint world, nint shape, JoltPlace* place, uint mask, uint exclude, ulong* userData, uint capacity);

    [LibraryImport(Library, EntryPoint = "mfjolt_overlap_point")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial uint OverlapPoint(nint world, Vector3* point, uint mask, uint exclude, ulong* userData, uint capacity);

    [LibraryImport(Library, EntryPoint = "mfjolt_shapes_overlap")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial int ShapesOverlap(nint first, JoltPlace* firstPlace, nint second, JoltPlace* secondPlace);

    [LibraryImport(Library, EntryPoint = "mfjolt_state_hash")]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    public static partial ulong StateHash(nint world);
}
