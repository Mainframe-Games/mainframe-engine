using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Many copies of one <see cref="MainframeEngine.Mesh"/>, each with its own transform and, with <see cref="UseCustomData"/>,
/// a custom <see cref="System.Numerics.Vector4"/> that spatial shaders read as <c>INSTANCE_CUSTOM</c> (Godot's <c>MultiMesh</c>;
/// no per-instance colour yet), drawn by a <see cref="Ecs.MultiMeshInstance"/> as one render item: one instanced draw per surface
/// from a persistent GPU instance buffer that is rewritten only when the transforms change (foliage, scatter).
/// </summary>
/// <remarks>
/// Transforms are in the entity's space. <see cref="InstanceCount"/> sizes the buffer (resizing resets every
/// transform to identity); <see cref="VisibleInstanceCount"/> draws only the first instances. Set many transforms with
/// <see cref="SetTransforms"/>: each setter bumps <see cref="Version"/>, which the renderer checks once per frame.
/// Changing only <see cref="VisibleInstanceCount"/> (or <see cref="CustomAabb"/>) re-uploads nothing: the instance
/// buffer holds every instance and the draw takes the first ones, so per-frame thinning (terrain foliage) costs 0 B.
/// </remarks>
[EditorIcon("stack-2")]
public sealed class MultiMesh : Resource
{
    private Transform3D[] _transforms = [];
    private Vector4[] _customData = [];
    private int _version = 1;
    private int _contentVersion = 1;
    private int _boundsVersion;
    private int _boundsMeshVersion;
    private Mesh? _boundsMesh;
    private Aabb _bounds = Aabb.Empty;

    /// <summary>The mesh every instance draws.</summary>
    [Export]
    public Mesh? Mesh
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            Touch();
        }
    }

    /// <summary>Number of instances. Changing it resets every transform to identity (Godot clears the buffer too).</summary>
    [Export(Range = "0,10000000,1")]
    public int InstanceCount
    {
        get => _transforms.Length;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            if (value == _transforms.Length) return;
            _transforms = new Transform3D[value];
            _transforms.AsSpan().Fill(Transform3D.Identity);
            _customData = UseCustomData ? new Vector4[value] : [];
            Touch();
        }
    }

    /// <summary>How many instances are drawn, from the first (-1 = all; clamped to <see cref="InstanceCount"/>).</summary>
    [Export(Range = "-1,10000000,1")]
    public int VisibleInstanceCount
    {
        get;
        set
        {
            value = Math.Max(-1, value);
            if (field == value) return;
            field = value;
            TouchDrawn();
        }
    } = -1;

    /// <summary>
    /// Whether the renderer keeps last frame's instances, so instances moved every frame (<see cref="SetTransforms"/>)
    /// write their own motion vectors and stay sharp under TAA (Unreal's per-instance previous transforms). Costs a
    /// second instance buffer once the multimesh moves. Off (the default), instances are drawn as still: they write
    /// only the camera's motion. Moving an instance to an unrelated place (reusing its index for another object) draws
    /// one frame of wrong motion; a multimesh not updated in the frame before moves without any (a teleport).
    /// </summary>
    [Export]
    public bool KeepPreviousTransforms { get; set; }

    /// <summary>
    /// Instances a compute pass writes on the GPU, drawn instead of <see cref="Transforms"/> (and <see cref="InstanceCount"/>,
    /// <see cref="VisibleInstanceCount"/>, <see cref="CustomAabb"/>): the source's own count, bounds and level
    /// (docs/shaders/compute.md#gpu-instance-sources). Null (the default) draws the transforms. Runtime only: not saved.
    /// </summary>
    public GpuInstanceSource? GpuInstances { get; set; }

    /// <summary>
    /// Bounds to use instead of computing them from the instances (<see cref="GetAabb"/>), in the space of the entity;
    /// <see cref="Aabb.Empty"/> (the default) computes them. Set it when <see cref="VisibleInstanceCount"/> changes often
    /// (each change otherwise walks the drawn instances once). Runtime only: not saved.
    /// </summary>
    public Aabb CustomAabb
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            TouchDrawn();
        }
    } = Aabb.Empty;

    /// <summary>From where it is seen, for an entity's <see cref="Ecs.MultiMeshInstance"/>, besides its <see cref="Ecs.VisibilityRange"/>. Not saved.</summary>
    internal IMultiMeshRange? Range { get; set; }

    /// <summary>What the first entity that shows it needs, made by the thread that loaded it (<see cref="EntityMultiMeshes.Prepare"/>).</summary>
    internal EntityMultiMeshes.Item? Prepared { get; set; }

    /// <summary>
    /// Every instance's transform (Godot's <c>buffer</c>, as transforms). Assigning sets <see cref="InstanceCount"/> to
    /// the array's length; after editing the array in place call <see cref="NotifyChanged"/>.
    /// </summary>
    [Export]
    public Transform3D[] Transforms
    {
        get => _transforms;
        set
        {
            _transforms = value ?? [];
            if (UseCustomData && _customData.Length != _transforms.Length)
                Array.Resize(ref _customData, _transforms.Length);
            Touch();
        }
    }

    /// <summary>
    /// Whether instances carry custom data (Godot's <c>use_custom_data</c>): a <see cref="System.Numerics.Vector4"/> per
    /// instance, <c>INSTANCE_CUSTOM</c> in a spatial shader's <c>vertex()</c> (ADR 0205; uploaded as half floats). Turning it
    /// on clears the data to zero.
    /// </summary>
    [Export]
    public bool UseCustomData
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _customData = value ? new Vector4[_transforms.Length] : [];
            Touch();
        }
    }

    /// <summary>
    /// Every instance's custom data (with <see cref="UseCustomData"/>; empty otherwise). Assigning copies as many values as
    /// there are instances (the rest stay zero) and turns <see cref="UseCustomData"/> on when the array is not empty; after
    /// editing the array in place call <see cref="NotifyChanged"/>.
    /// </summary>
    [Export]
    public Vector4[] CustomData
    {
        get => _customData;
        set
        {
            if (!UseCustomData)
            {
                if (value is not { Length: > 0 })
                    return;
                UseCustomData = true; // data implies the flag (whatever order a file sets them in)
            }

            _customData = new Vector4[_transforms.Length];
            var source = value ?? [];
            source.AsSpan(0, Math.Min(source.Length, _customData.Length)).CopyTo(_customData);
            Touch();
        }
    }

    /// <summary>Sets one instance's custom data (Godot's <c>set_instance_custom_data</c>; needs <see cref="UseCustomData"/>).</summary>
    public void SetInstanceCustomData(int index, Vector4 data)
    {
        if (!UseCustomData)
            throw new InvalidOperationException("Set UseCustomData before setting custom data.");
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_customData.Length, nameof(index));
        _customData[index] = data;
        Touch();
    }

    /// <summary>One instance's custom data (zero without <see cref="UseCustomData"/>).</summary>
    public Vector4 GetInstanceCustomData(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_transforms.Length, nameof(index));
        return UseCustomData ? _customData[index] : Vector4.Zero;
    }

    /// <summary>The instances drawn: <see cref="VisibleInstanceCount"/>, or all.</summary>
    public int DrawnInstanceCount => VisibleInstanceCount < 0 ? _transforms.Length : Math.Min(VisibleInstanceCount, _transforms.Length);

    /// <summary>Changes whenever the mesh reference, the count, a transform, <see cref="VisibleInstanceCount"/> or <see cref="CustomAabb"/> changes.</summary>
    public int Version => _version;

    /// <summary>Changes with the mesh reference, the count or a transform: what the instance buffer holds.</summary>
    internal int ContentVersion => _contentVersion;

    public void SetInstanceTransform(int index, in Transform3D transform)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_transforms.Length, nameof(index));
        _transforms[index] = transform;
        Touch();
    }

    public Transform3D GetInstanceTransform(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_transforms.Length, nameof(index));
        return _transforms[index];
    }

    /// <summary>Copies <paramref name="transforms"/> into instances <paramref name="start"/> onwards (one version bump).</summary>
    public void SetTransforms(ReadOnlySpan<Transform3D> transforms, int start = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(start);
        if (start > _transforms.Length || transforms.Length > _transforms.Length - start)
            throw new ArgumentOutOfRangeException(nameof(transforms),
                $"{transforms.Length} transforms from {start} do not fit {_transforms.Length} instances.");
        transforms.CopyTo(_transforms.AsSpan(start));
        Touch();
    }

    /// <summary>Call after modifying <see cref="Transforms"/> in place.</summary>
    public void NotifyChanged() => Touch();

    /// <summary>
    /// The bounds of the drawn instances in the space of the entity: the mesh's bounds under each transform
    /// (<see cref="Aabb.Empty"/> without a mesh or instances), or <see cref="CustomAabb"/> when set. Cached until the
    /// transforms or the mesh change.
    /// </summary>
    public Aabb GetAabb()
    {
        if (!CustomAabb.IsEmpty)
            return CustomAabb;
        var mesh = Mesh;
        var meshVersion = mesh?.Version ?? 0;
        if (_boundsVersion == _version && ReferenceEquals(_boundsMesh, mesh) && _boundsMeshVersion == meshVersion)
            return _bounds;

        var bounds = Aabb.Empty;
        if (mesh is not null)
        {
            var local = mesh.Bounds;
            var count = DrawnInstanceCount;
            for (var i = 0; i < count; i++)
                bounds = bounds.Merge(local.Transform(_transforms[i].ToMatrix4x4()));
        }

        _bounds = bounds;
        _boundsVersion = _version;
        _boundsMesh = mesh;
        _boundsMeshVersion = meshVersion;
        return bounds;
    }

    private void Touch()
    {
        _contentVersion++;
        TouchDrawn();
    }

    private void TouchDrawn()
    {
        _version++;
        EmitChanged();
    }
}
