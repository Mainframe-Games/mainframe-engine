using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Mist and spray as a few camera-facing soft cards (G8e.6, ADR 0173): the cheap stand-in for G6.3's
/// <c>GpuParticles3D</c> at the foot of a fall. <see cref="Count"/> cards with centres scattered (deterministically, from
/// <see cref="Seed"/>) in a box of half-size <see cref="Extents"/> around the node; each rises, grows and fades over its
/// own phase of <see cref="SprayMaterial3D.Cycle"/>, drifting by up to <see cref="Drift"/> metres. Drawn with a
/// <see cref="SprayMaterial3D"/>, soft against the scene where the view has a scene copy (refracting water). Casts no
/// shadows. <see cref="River3D"/> places one at every fall's foot.
/// </summary>
/// <remarks>
/// The generated mesh holds four vertices per card at the card's centre (the vertex shader billboards them): the normal
/// stream is the corner (±1, ±1) and the card size, <see cref="MeshSurface.Custom0"/> the phase, rise scale and drift.
/// Its bounds (<see cref="GeometryInstance3D.CustomAabb"/>) cover the cards at full size and height. Not saved: it is
/// rebuilt from the exports.
/// </remarks>
[EditorIcon("ripple", Family = EditorIconFamily.Space3D)]
public class SprayCards3D : GeometryInstance3D
{
    private readonly SprayMesh _cards = new();
    private bool _dirty = true;

    /// <summary>Cards.</summary>
    [Export(Range = "1,64,1")]
    public int Count
    {
        get;
        set
        {
            value = Math.Clamp(value, 1, 64);
            if (field == value) return;
            field = value;
            _dirty = true;
        }
    } = 8;

    /// <summary>Half-size in metres of the box (node space) the cards' centres are scattered in.</summary>
    [Export]
    public Vector3 Extents
    {
        get;
        set
        {
            value = Vector3.Max(value, Vector3.Zero);
            if (field == value) return;
            field = value;
            _dirty = true;
        }
    } = new(1.5f, 0.4f, 1f);

    /// <summary>A card's size in metres at the start of its cycle.</summary>
    [Export(Range = "0.05,20,0.05")]
    public float CardSize
    {
        get;
        set
        {
            value = MathF.Max(value, 0.05f);
            if (field == value) return;
            field = value;
            _dirty = true;
        }
    } = 1.6f;

    /// <summary>The farthest a card drifts sideways over its cycle, metres.</summary>
    [Export(Range = "0,10,0.05")]
    public float Drift
    {
        get;
        set
        {
            value = MathF.Max(value, 0f);
            if (field == value) return;
            field = value;
            _dirty = true;
        }
    } = 0.6f;

    /// <summary>Seed of the cards' placement, phases and drift.</summary>
    [Export]
    public int Seed
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            _dirty = true;
        }
    } = 1;

    /// <summary>The cards' material (null: a default <see cref="SprayMaterial3D"/>).</summary>
    [Export]
    public SprayMaterial3D? Material
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            RenderStamp++;
            _dirty = true; // the bounds follow the material's rise and growth
        }
    }

    /// <summary>The generated card mesh (rebuilt when an export changed).</summary>
    public ArrayMesh? CardMesh
    {
        get
        {
            Build();
            return _cards.Mesh;
        }
    }

    internal override Mesh? GetRenderMesh()
    {
        Build();
        return _cards.Mesh;
    }

    internal override Material GetRenderMaterial(Mesh mesh, int surface) => MaterialOverride ?? Material ?? SprayMesh.DefaultMaterial;

    private void Build()
    {
        if (!_dirty)
            return;
        _dirty = false;
        _cards.Build(new SprayShape(Count, Extents, CardSize, Drift, Seed), Material ?? SprayMesh.DefaultMaterial);
        CustomAabb = _cards.Mesh.Bounds;
    }
}
