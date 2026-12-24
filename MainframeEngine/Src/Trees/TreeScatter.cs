using System.Globalization;
using System.Numerics;

namespace MainframeEngine;

/// <summary>How a <see cref="TreeScatter"/> chooses its trees' levels of detail (ADR 0172).</summary>
public enum TreeLodSelection : byte
{
    /// <summary>A chunk draws one level, chosen by its bounds centre's distance.</summary>
    PerChunk,

    /// <summary>Each tree chooses its level by its own distance (in the vertex shader), cross-fading between levels.</summary>
    PerInstance,
}

/// <summary>Where one tree of a <see cref="TreeScatter"/> stands (scatter-local).</summary>
/// <param name="Position">The trunk base.</param>
/// <param name="Yaw">Rotation about +Y, radians.</param>
/// <param name="Scale">Uniform scale (1 = the generated size).</param>
/// <param name="Species">Index into <see cref="TreeScatter.Species"/>.</param>
public readonly record struct TreePlacement(Vector3 Position, float Yaw, float Scale, int Species);

/// <summary>
/// Many trees (G8b scatter, ADR 0158): placements of several <see cref="TreeSpecies"/> drawn as
/// <see cref="MultiMesh"/> batches. The placements are bucketed into square chunks of <see cref="ChunkSize"/> (scatter-local
/// XZ); each chunk gets, per species variant and per level of detail, one internal <see cref="TreeScatterBatch3D"/> whose
/// visibility range is the level's, so a chunk draws one level, chosen by the camera's distance to the chunk's bounds
/// centre (the shadow passes use the same choice). Each placement's variant is a hash of its position.
/// </summary>
/// <remarks>
/// <para>Trunk collision (<see cref="Collision"/>): one internal <see cref="StaticBody3D"/> per chunk holding a capsule per
/// tree (each variant's <see cref="TreeMesh.Trunk"/>, scaled). Static shapes cost the physics step nothing while
/// nothing moves near them, so every tree gets one.</para>
/// <para>Building (on ready, after a change, or <see cref="Rebuild"/>) generates each variant once (a few ms each) and
/// uploads the batches; nothing runs per frame afterwards. The placements are saved with the scene.</para>
/// </remarks>
[Tool]
[EditorIcon("stack-2")]
public sealed class TreeScatter : Node3D
{
    /// <summary>Floats per placement in <see cref="PlacementData"/>: x, y, z, yaw, scale, species.</summary>
    public const int PlacementStride = 6;

    private readonly TreeStand _stand = new();
    private readonly List<TreeScatterBatch3D> _batches = [];
    private readonly List<StaticBody3D> _bodies = [];
    private bool _dirty = true;

    /// <summary>The kinds of trees placements refer to by index.</summary>
    [Export]
    public TreeSpecies[] Species
    {
        get;
        set
        {
            field = value ?? [];
            MarkDirty();
        }
    } = [];

    /// <summary>The placements, <see cref="PlacementStride"/> floats each (see <see cref="SetPlacements"/>).</summary>
    [Export]
    internal float[] PlacementData
    {
        get;
        set
        {
            field = value ?? [];
            MarkDirty();
        }
    } = [];

    /// <summary>Side of the square chunks (m) the placements are bucketed into: smaller chunks switch levels closer to each tree, larger ones draw less often.</summary>
    [Export(Range = "4,1024,1")]
    public float ChunkSize
    {
        get;
        set
        {
            field = value;
            MarkDirty();
        }
    } = 32f;

    /// <summary>Distance (m, camera to a chunk's bounds centre) from which level 1 replaces level 0.</summary>
    [ExportGroup("Levels of detail")]
    [Export(Range = "0,1000,0.5")]
    public float Lod1Distance
    {
        get;
        set
        {
            field = value;
            Apply();
        }
    } = 30f;

    /// <summary>Distance from which level 2 replaces level 1.</summary>
    [Export(Range = "0,1000,0.5")]
    public float Lod2Distance
    {
        get;
        set
        {
            field = value;
            Apply();
        }
    } = 75f;

    /// <summary>Distance from which a chunk is not drawn; 0 = always drawn.</summary>
    [Export(Range = "0,10000,1")]
    public float MaxDistance
    {
        get;
        set
        {
            field = value;
            Apply();
        }
    }

    /// <summary>
    /// Distance from which each Realistic variant's octahedral impostor (ADR 0172, <see cref="TreeImpostor"/>, baked on the
    /// first build) replaces its last mesh level: one camera-facing quad per tree, lit live. 0 (default): no impostors.
    /// The impostor is the level after the meshes (<see cref="TreeScatterBatch3D.Lod"/> = the mesh level count), so
    /// <see cref="ShadowCoarseLod"/> can name it: the far cascades and the far shadow then draw every tree as one quad
    /// facing the sun.
    /// </summary>
    [Export(Range = "0,10000,1")]
    public float ImpostorDistance
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Apply();
        }
    }

    /// <summary>
    /// The share of each impostor's silhouette that casts into the sun's shadow maps (<see cref="ImpostorMaterial3D.ShadowDensity"/>,
    /// ADR 0172): 1 (default) casts the whole baked view; less lets light through the far trees' canopies, as the sparse mesh
    /// levels do.
    /// </summary>
    [Export(Range = "0,1,0.01")]
    public float ImpostorShadowDensity
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Apply();
        }
    } = 1f;

    /// <summary>Views per side of the impostors' octahedral grid (8: 64 views).</summary>
    [Export(Range = "2,16,1")]
    public int ImpostorFrames
    {
        get;
        set
        {
            field = value;
            MarkDirty();
        }
    } = 8;

    /// <summary>Pixels per impostor view (128: a 1024² atlas at 8 frames).</summary>
    [Export(Range = "16,512,1")]
    public int ImpostorResolution
    {
        get;
        set
        {
            field = value;
            MarkDirty();
        }
    } = 128;

    /// <summary>
    /// How levels are chosen (ADR 0172): per chunk (default: a chunk draws one level, by its centre's distance), or per
    /// instance: every tree picks its own level by its distance in the vertex shader and cross-fades over
    /// ±<see cref="LodFadeMargin"/> around each switch (a dither TAA smooths), so nothing pops. Per instance, a chunk
    /// draws every level some of its trees use (the vertex shader drops the others' trees). Realistic trees only.
    /// </summary>
    [Export]
    public TreeLodSelection LodSelection
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            MarkDirty();
        }
    }

    /// <summary>Half-width (m) of the cross-fade around each switch with <see cref="TreeLodSelection.PerInstance"/>; 0 = a hard switch.</summary>
    [Export(Range = "0,50,0.1")]
    public float LodFadeMargin
    {
        get;
        set
        {
            field = value;
            Apply();
        }
    } = 3f;

    /// <summary>
    /// Per-tree brightness variation (ADR 0175, <see cref="InstanceVariation"/>): every tree's bark, leaves and impostor
    /// scale by 1 ± this, from a hash of its position; 0 (default): off.
    /// </summary>
    [ExportGroup("Variation")]
    [Export(Range = "0,0.5,0.01")]
    public float InstanceValueJitter
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Apply();
        }
    }

    /// <summary>Per-tree hue variation (ADR 0175): warmer or cooler by up to this; 0 (default): off.</summary>
    [Export(Range = "0,0.5,0.01")]
    public float InstanceHueJitter
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            Apply();
        }
    }

    [ExportGroup("Shadows and collision")]
    [Export]
    public bool CastShadows
    {
        get;
        set
        {
            field = value;
            Apply();
        }
    } = true;

    /// <summary>
    /// The coarsest level that casts shadows (default 1): batches above it do not. Far chunks (level 2, from
    /// <see cref="Lod2Distance"/>) lie at the end of the sun's shadow range, where their leaf cards would fill the last
    /// cascade for shadows hidden by distance and fog; 2 casts from every level, 0 only from level 0.
    /// </summary>
    [Export(Range = "0,8,1")]
    public int ShadowMaxLod
    {
        get;
        set
        {
            field = value;
            Apply();
        }
    } = 1;

    /// <summary>
    /// The level that casts into the sun's coarse shadow passes (ADR 0167; default −1: none, every level up to
    /// <see cref="ShadowMaxLod"/> casts everywhere). From 0 up, that level casts into the coarse passes (the light's last
    /// <see cref="DirectionalLight.CoarseCascades"/> cascades and its far shadow) from any distance whatever its visibility
    /// range, and into the fine passes from where the finer casting levels end (<see cref="ShadowHandOff"/>, ADR 0179: not
    /// from where it is drawn, so no tree loses its shadow between its last casting mesh level and the impostor); the finer
    /// levels up to <see cref="ShadowMaxLod"/> cast only into the fine passes. Far cascades draw every tree at that cheap
    /// level, near cascades still get the far trees' long shadows. With <see cref="ImpostorDistance"/>, the impostor level
    /// (the mesh level count, 3) casts as one quad per tree facing the sun (ADR 0172): the cheapest coarse caster. A light
    /// with no coarse cascades (<see cref="DirectionalLight.CoarseCascades"/> 0) then draws the same casters in every
    /// cascade, and only its far shadow draws every tree at the coarse level.
    /// </summary>
    [Export(Range = "-1,8,1")]
    public int ShadowCoarseLod
    {
        get;
        set
        {
            field = value;
            Apply();
        }
    } = -1;

    /// <summary>
    /// Where the coarse shadow level (<see cref="ShadowCoarseLod"/>) takes over in the fine shadow passes for a variant of
    /// <paramref name="levels"/> levels (the last an impostor or not): the end of the coarsest finer level that casts (up
    /// to <see cref="ShadowMaxLod"/>), so each tree casts one level at every distance (ADR 0179); 0 when no finer level
    /// casts. With the default levels the impostor takes over at <see cref="Lod2Distance"/>, not at <see cref="ImpostorDistance"/>.
    /// </summary>
    public float ShadowHandOff(int levels, bool impostor) => Settings.ShadowHandOff(levels, impostor);

    /// <summary>Static trunk capsules for every tree.</summary>
    [Export]
    public bool Collision
    {
        get;
        set
        {
            if (field == value)
                return;
            field = value;
            MarkDirty();
        }
    } = true;

    [Export]
    public uint CollisionLayer
    {
        get;
        set
        {
            field = value;
            foreach (var body in _bodies)
                body.CollisionLayer = value;
        }
    } = CollisionLayers.Default;

    [Export]
    public uint CollisionMask
    {
        get;
        set
        {
            field = value;
            foreach (var body in _bodies)
                body.CollisionMask = value;
        }
    } = CollisionLayers.Default;

    /// <summary>Placements stored.</summary>
    public int PlacementCount => PlacementData.Length / PlacementStride;

    /// <summary>Chunks holding at least one tree (after a build).</summary>
    public int ChunkCount => _stand.ChunkCount;

    /// <summary>The batches (one per chunk, species variant and level), in chunk, species, variant, level order.</summary>
    public IReadOnlyList<TreeScatterBatch3D> Batches => _batches;

    /// <summary>The collision bodies (one per chunk) while <see cref="Collision"/> is on.</summary>
    public IReadOnlyList<StaticBody3D> CollisionBodies => _bodies;

    /// <summary>Replaces the placements (rebuilt on the next frame, or call <see cref="Rebuild"/>).</summary>
    public void SetPlacements(ReadOnlySpan<TreePlacement> placements) => PlacementData = Pack(placements);

    public TreePlacement GetPlacement(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, PlacementCount);
        return PlacementAt(PlacementData, index);
    }

    internal static TreePlacement PlacementAt(float[] data, int index)
    {
        var p = data.AsSpan(index * PlacementStride, PlacementStride);
        return new TreePlacement(new Vector3(p[0], p[1], p[2]), p[3], p[4], (int)p[5]);
    }

    /// <summary><see cref="PlacementStride"/> numbers for each of <paramref name="placements"/>.</summary>
    internal static float[] Pack(ReadOnlySpan<TreePlacement> placements)
    {
        var data = new float[placements.Length * PlacementStride];
        for (var i = 0; i < placements.Length; i++)
        {
            var p = placements[i];
            ReadOnlySpan<float> row = [p.Position.X, p.Position.Y, p.Position.Z, p.Yaw, p.Scale, p.Species];
            row.CopyTo(data.AsSpan(i * PlacementStride));
        }

        return data;
    }

    /// <summary>The chunk of a scatter-local position: its XZ ÷ <paramref name="chunkSize"/>, floored.</summary>
    public static Vector2I ChunkOf(Vector3 position, float chunkSize) =>
        new((int)MathF.Floor(position.X / chunkSize), (int)MathF.Floor(position.Z / chunkSize));

    /// <summary>The variant a tree at <paramref name="position"/> uses among <paramref name="count"/>: a hash of its XZ bits.</summary>
    public static int VariantOf(Vector3 position, int count)
    {
        if (count <= 1)
            return 0;
        var h = unchecked((uint)BitConverter.SingleToInt32Bits(position.X) * 0x9E3779B1u ^ (uint)BitConverter.SingleToInt32Bits(position.Z) * 0x85EBCA77u);
        h ^= h >> 15;
        h = unchecked(h * 0x2C1B3C6Du);
        h ^= h >> 12;
        return (int)(h % (uint)count);
    }

    /// <summary>
    /// Generates the variants and rebuilds every batch and collision body now. Also callable before the scatter enters the
    /// tree — on a loading thread (<see cref="ISceneLoadable.LoadInBackground"/>, ADR 0183) — and then ready does not
    /// build again.
    /// </summary>
    public void Rebuild() => Rebuild(null);

    /// <summary>
    /// <see cref="Rebuild()"/> reporting its progress, 0–1, to <paramref name="progress"/> (a loading screen: generating
    /// the variants and baking their impostors is most of a forest's load).
    /// </summary>
    public void Rebuild(Action<float>? progress)
    {
        _dirty = false;
        Clear();
        _stand.Build(Species, PlacementData, Settings, progress);
        foreach (var it in _stand.Batches)
        {
            var batch = new TreeScatterBatch3D
            {
                Name = string.Create(CultureInfo.InvariantCulture, $"Chunk{it.Chunk.X}_{it.Chunk.Y}_S{it.Species}V{it.Variant}_{(it.IsImpostor ? "Impostor" : "Lod")}{it.Lod}"),
                Batch = it,
                Multimesh = it.Trees,
                CustomAabb = it.Bounds,
            };
            batch.Apply();
            _batches.Add(batch);
            AddChild(batch);
        }

        foreach (var trunks in _stand.Trunks)
        {
            var body = new StaticBody3D
            {
                Name = string.Create(CultureInfo.InvariantCulture, $"Trunks{trunks.Chunk.X}_{trunks.Chunk.Y}"),
                CollisionLayer = CollisionLayer,
                CollisionMask = CollisionMask,
            };
            for (var i = 0; i < trunks.Shapes.Length; i++)
                body.AddChild(new CollisionShape3D { Shape = trunks.Shapes[i], Transform = trunks.Places[i] });
            _bodies.Add(body);
            AddChild(body);
        }
    }

    // ── Lifecycle ──────────────────────────────────────────────────────────────

    protected override void OnReady()
    {
        base.OnReady();
        if (_dirty) // not already built (before entering the tree, ADR 0183)
            Rebuild();
        SetProcess(false);
    }

    /// <summary>Rebuilds after changes (at most once per frame); idle otherwise.</summary>
    protected override void OnProcess(in GameTime gameTime)
    {
        if (_dirty)
            Rebuild();
        SetProcess(false);
    }

    private void MarkDirty()
    {
        _dirty = true;
        if (IsInsideTree && IsNodeReady)
            SetProcess(true);
    }

    /// <summary>
    /// The distance range of level <paramref name="lod"/> of <paramref name="count"/> (<see cref="TreeMesh.LodRange"/>; with
    /// an impostor, the last mesh level ends and the impostor begins at <see cref="ImpostorDistance"/>).
    /// </summary>
    public (float Begin, float End) LevelRange(int lod, int count, bool impostor) => Settings.LevelRange(lod, count, impostor);

    internal TreeStandSettings Settings => new()
    {
        ChunkSize = ChunkSize,
        Lod1Distance = Lod1Distance,
        Lod2Distance = Lod2Distance,
        MaxDistance = MaxDistance,
        ImpostorDistance = ImpostorDistance,
        ImpostorShadowDensity = ImpostorShadowDensity,
        ImpostorFrames = ImpostorFrames,
        ImpostorResolution = ImpostorResolution,
        LodSelection = LodSelection,
        LodFadeMargin = LodFadeMargin,
        InstanceValueJitter = InstanceValueJitter,
        InstanceHueJitter = InstanceHueJitter,
        CastShadows = CastShadows,
        ShadowMaxLod = ShadowMaxLod,
        ShadowCoarseLod = ShadowCoarseLod,
        Collision = Collision,
    };

    // A setting changed: at once where the batches stay, and with a rebuild where they do not.
    private void Apply()
    {
        if (_dirty)
            return;
        if (!_stand.Apply(Settings))
        {
            MarkDirty();
            return;
        }

        foreach (var batch in _batches)
            batch.Apply();
    }

    private void Clear()
    {
        foreach (var batch in _batches)
            batch.Free();
        foreach (var body in _bodies)
            body.Free();
        _batches.Clear();
        _bodies.Clear();
    }
}
