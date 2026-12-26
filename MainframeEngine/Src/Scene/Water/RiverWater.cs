using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The water of an <see cref="Ecs.River"/> (docs/worlds/water.md): the meshes of its ribbon and falls, made from a <see cref="Curve3D"/>, and the answers to water
/// queries. A system finds it with <see cref="Ecs.Rivers.Of"/>.
/// </summary>
public sealed class RiverWater : IWaterBody3D
{
    private readonly RiverBuilder _builder = new();
    private readonly Generated _ribbon = new();
    private readonly Generated _falls = new();
    private readonly Action _onCurveChanged;
    private bool _dirty = true;

    internal RiverWater() => _onCurveChanged = Invalidate;

    /// <summary>What rivers and lakes without a material of their own are drawn with. Seen from a hill it must not show that its ripples repeat.</summary>
    internal static WaterMaterial3D DefaultMaterial => field ??= new WaterMaterial3D
    {
        ResourceName = "Inland water (default)",
        AntiTiling = true,
        MacroVariation = 0.5f,
        NormalStrength = 0.35f,
        WaveHeight = 0.06f, // in the normals only: it lies level at its banks
        WaveLength = 5f,
        WaveSpread = 110f,
        RefractionEnabled = true,
        ReflectionRipple = 0.35f,
        GlintStrength = 0.1f, // so calm a river is white all over towards the sun
        ScatterColor = System.Drawing.Color.FromArgb(255, 14, 46, 44),
        ScatterStrength = 0.4f,
        Absorption = new Vector3(0.5f, 0.16f, 0.17f),
    };

    internal static WaterfallMaterial3D DefaultFallMaterial => field ??= new WaterfallMaterial3D { ResourceName = "Fall (default)" };

    /// <summary>The centreline; anchor Y is the water surface height.</summary>
    public Curve3D? Curve
    {
        get;
        internal set
        {
            if (ReferenceEquals(field, value))
                return;
            if (field is not null)
                field.Changed -= _onCurveChanged;
            field = value;
            if (value is not null)
                value.Changed += _onCurveChanged;
            Invalidate();
        }
    }

    internal RiverSettings Settings
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Invalidate();
        }
    } = RiverSettings.Default;

    /// <summary>Where the river is; its shape is in this space. Turned about Y at most.</summary>
    public Transform3D Place { get; internal set; } = Transform3D.Identity;

    /// <summary>Counts how often it was made.</summary>
    internal int Version { get; private set; }

    /// <summary>The curve or a setting has changed since it was made.</summary>
    internal event Action? Invalidated;

    /// <summary>The ribbon; null without a curve of two points.</summary>
    internal ArrayMesh? Ribbon => _ribbon.Shown;

    /// <summary>The jets of every fall; null without one.</summary>
    internal ArrayMesh? FallSheet => _falls.Shown;

    /// <summary>The sections, in the river's space.</summary>
    internal RiverBuilder Sections => _builder;

    /// <summary>The vertices of the ribbon; valid until the river changes.</summary>
    public RiverMeshData MeshData => _builder.Mesh;

    /// <summary>Its length in metres.</summary>
    public float Length => _builder.Length;

    /// <summary>Its falls, in the river's space (ADR 0173).</summary>
    public IReadOnlyList<RiverFall> Falls => _builder.Falls;

    /// <inheritdoc />
    public Aabb WaterBounds
    {
        get
        {
            var bounds = _builder.Bounds;
            return bounds.IsEmpty ? bounds : bounds.Transform(Place.ToMatrix4x4());
        }
    }

    /// <summary>The flow speed in m/s <paramref name="offset"/> metres along the river.</summary>
    /// <param name="offset">Metres from its start.</param>
    public float FlowSpeedAt(float offset) => _builder.SectionCount > 0 ? _builder.SpeedAt(offset, Settings) : 0f;

    /// <summary>The height of the surface, in the river's space, <paramref name="offset"/> metres along it. It never rises downstream, unless the river is told not to mind.</summary>
    /// <param name="offset">Metres from its start.</param>
    public float SurfaceHeightAtOffset(float offset) => _builder.SurfaceHeightAt(offset);

    /// <inheritdoc />
    public bool TrySample(Vector3 position, out WaterSample sample)
    {
        var local = Place.AffineInverse().TransformPoint(position);
        if (!_builder.TrySample(local, out var s, out _))
        {
            sample = default;
            return false;
        }

        var surface = Place.TransformPoint(new Vector3(local.X, s.SurfaceHeight, local.Z)).Y;
        sample = new WaterSample(surface, s.ColumnDepth, Place.TransformDirection(s.Flow));
        return true;
    }

    /// <summary>Makes it again if the curve or a setting has changed; whether it did.</summary>
    internal bool EnsureBuilt()
    {
        if (!_dirty)
            return false;
        Build();
        return true;
    }

    internal void Build()
    {
        _dirty = false;
        _builder.Build(Curve, Settings);
        _ribbon.Take(_builder.Mesh); // Custom0: column depth, flow, foam, which WaterMaterial3D reads
        _falls.Take(_builder.FallMesh); // Custom0: how far down, speed, aeration, which WaterfallMaterial3D reads
        Version++;
    }

    /// <summary>The spray at the foot of a fall, turned to the flow and sized by the river's width and the drop, and where it is.</summary>
    internal static SprayShape SprayAt(in RiverFall fall, out Vector3 position, out Quaternion rotation)
    {
        rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(-fall.Downstream.X, -fall.Downstream.Y)); // −Z (forward) along the flow
        position = fall.Foot + new Vector3(fall.Downstream.X, 0f, fall.Downstream.Y) * (fall.Width * 0.25f) + new Vector3(0f, 0.35f, 0f);
        return SprayShape.Default with
        {
            Extents = new Vector3(fall.Width * 0.45f, 0.35f, MathF.Max(fall.Width * 0.4f, 0.6f)),
            CardSize = Math.Clamp(0.6f + fall.Drop * 0.35f, 0.8f, 3f),
            Count = Math.Clamp((int)MathF.Round(3f * fall.Drop * fall.Width / 2f) + 4, 6, 16),
        };
    }

    private void Invalidate()
    {
        _dirty = true;
        Invalidated?.Invoke();
    }

    // One mesh that keeps its buffers while the builder keeps its arrays.
    private sealed class Generated
    {
        private readonly ArrayMesh _mesh = new();
        private MeshSurface? _surface;

        public ArrayMesh? Shown { get; private set; }

        public void Take(in RiverMeshData data)
        {
            Shown = null;
            if (data.VertexCount == 0 || data.IndexCount == 0)
                return;
            Shown = _mesh;
            if (_surface is null)
                _mesh.AddSurface(_surface = new MeshSurface());
            if (ReferenceEquals(_surface.Positions, data.Positions) && ReferenceEquals(_surface.Indices, data.Indices))
            {
                _surface.NotifyChanged();
                return;
            }

            _surface.Positions = data.Positions;
            _surface.Normals = data.Normals;
            _surface.UVs = data.UVs;
            _surface.Indices = data.Indices;
            _surface.Custom0 = data.Custom0;
        }
    }
}
