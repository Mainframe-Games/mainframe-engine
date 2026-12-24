using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Makes an entity a river (docs/worlds/water.md#water-of-entities): a ribbon of water along a <see cref="Curve3D"/>, with falls and spray where it drops steeply. Move it and turn it
/// about Y, but do not tilt or scale it. What <see cref="River3D"/> is for a node. Systems ask <see cref="WaterQueries"/> how deep the water is and where it flows, and
/// <see cref="Rivers"/> about one river.
/// </summary>
/// <param name="curve">The centreline: the height of a point is the water's surface, and it has a width and a depth.</param>
/// <param name="material">What the ribbon is drawn with; <c>default</c> for a <see cref="WaterMaterial3D"/>.</param>
[Component]
public struct River(ResourceHandle<Curve3D> curve, ResourceHandle<Material> material = default)
{
    /// <summary>The centreline. A change to it shows in the same frame.</summary>
    public ResourceHandle<Curve3D> Curve = curve;

    /// <summary>What the ribbon is drawn with; <c>default</c> for a <see cref="WaterMaterial3D"/>.</summary>
    public ResourceHandle<Material> Material = material;

    /// <summary>What the falls are drawn with; <c>default</c> for a <see cref="WaterfallMaterial3D"/>.</summary>
    public ResourceHandle<Material> FallMaterial;

    /// <summary>What the spray is drawn with; <c>default</c> for a <see cref="SprayMaterial3D"/>.</summary>
    public ResourceHandle<SprayMaterial3D> SprayMaterial;

    /// <summary>The id of its carve (<see cref="Rivers.Carve"/>), under which the terrain keeps the ground as it was. Empty before the first.</summary>
    public StringName CarveId;

    /// <inheritdoc cref="River3D.SectionLength"/>
    public float SectionLength = RiverSettings.Default.SectionLength;

    /// <inheritdoc cref="River3D.CrossSegments"/>
    public int CrossSegments = RiverSettings.Default.CrossSegments;

    /// <inheritdoc cref="River3D.UvLength"/>
    public float UvLength = RiverSettings.Default.UvLength;

    /// <inheritdoc cref="River3D.MinSpeed"/>
    public float MinSpeed = RiverSettings.Default.MinSpeed;

    /// <inheritdoc cref="River3D.MaxSpeed"/>
    public float MaxSpeed = RiverSettings.Default.MaxSpeed;

    /// <inheritdoc cref="River3D.SpeedPerSqrtSlope"/>
    public float SpeedPerSqrtSlope = RiverSettings.Default.SpeedPerSqrtSlope;

    /// <inheritdoc cref="River3D.SlopeWindow"/>
    public float SlopeWindow = RiverSettings.Default.SlopeWindow;

    /// <inheritdoc cref="River3D.FallSlope"/>
    public float FallSlope = RiverSettings.Default.FallSlope;

    /// <inheritdoc cref="River3D.FallMinHeight"/>
    public float FallMinHeight = RiverSettings.Default.FallMinHeight;

    /// <inheritdoc cref="River3D.BankWidth"/>
    public float BankWidth = 2f;

    /// <inheritdoc cref="River3D.ShoreLift"/>
    public float ShoreLift = 0.05f;

    /// <inheritdoc cref="River3D.EnforceDownhill"/>
    public bool EnforceDownhill = RiverSettings.Default.EnforceDownhill;

    /// <summary>Whether falls have spray at their feet.</summary>
    public bool Spray = true;

    /// <summary>False hides it. Its water is still there for queries.</summary>
    public bool Visible = true;

    internal int Slot; // in Rivers, from 1

    /// <summary>No curve yet.</summary>
    public River()
        : this(default(ResourceHandle<Curve3D>))
    {
    }

    internal readonly RiverSettings Settings => new()
    {
        SectionLength = MathF.Max(SectionLength, 0.05f),
        CrossSegments = Math.Clamp(CrossSegments, 1, 64),
        UvLength = MathF.Max(UvLength, 0.01f),
        EnforceDownhill = EnforceDownhill,
        MinSpeed = MathF.Max(MinSpeed, 0f),
        MaxSpeed = MathF.Max(MaxSpeed, 0f),
        SpeedPerSqrtSlope = MathF.Max(SpeedPerSqrtSlope, 0f),
        SlopeWindow = MathF.Max(SlopeWindow, 0.01f),
        FallSlope = MathF.Max(FallSlope, 0f),
        FallMinHeight = MathF.Max(FallMinHeight, 0f),
    };

    /// <summary>What <paramref name="node"/> is. Its <see cref="River3D.TerrainPath"/> is left out: <see cref="Rivers.Carve"/> finds the terrain, or is told.</summary>
    /// <param name="node">The node.</param>
    /// <exception cref="ArgumentException">It has no curve.</exception>
    public static River From(River3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new River(ResourceHandle.Of(node.Curve ?? throw new ArgumentException("The node has no curve.", nameof(node))), Handle(node.Material))
        {
            FallMaterial = Handle(node.FallMaterial),
            SprayMaterial = Handle(node.SprayMaterial),
            CarveId = StringName.Of(node.CarveId),
            SectionLength = node.SectionLength,
            CrossSegments = node.CrossSegments,
            UvLength = node.UvLength,
            MinSpeed = node.MinSpeed,
            MaxSpeed = node.MaxSpeed,
            SpeedPerSqrtSlope = node.SpeedPerSqrtSlope,
            SlopeWindow = node.SlopeWindow,
            FallSlope = node.FallSlope,
            FallMinHeight = node.FallMinHeight,
            BankWidth = node.BankWidth,
            ShoreLift = node.ShoreLift,
            EnforceDownhill = node.EnforceDownhill,
            Spray = node.Spray,
            Visible = node.Visible,
        };
    }

    internal static ResourceHandle<T> Handle<T>(T? resource)
        where T : Resource => resource is null ? default : ResourceHandle.Of(resource);
}

/// <summary>
/// Makes an entity the open sea (docs/worlds/water.md#water-of-entities): a grid around the camera that the waves of its material move. The Y of the entity is the sea level.
/// What <see cref="Ocean3D"/> is for a node. Systems ask <see cref="WaterQueries"/> how high the waves are.
/// </summary>
/// <param name="material">The sea's look and waves; <c>default</c> for <see cref="Ocean3D.DefaultMaterial"/>.</param>
[Component]
public struct Ocean(ResourceHandle<WaterMaterial3D> material)
{
    /// <summary>The sea's look and waves; <c>default</c> for <see cref="Ocean3D.DefaultMaterial"/>.</summary>
    public ResourceHandle<WaterMaterial3D> Material = material;

    /// <inheritdoc cref="Ocean3D.BaseSpacing"/>
    public float BaseSpacing = 0.25f;

    /// <inheritdoc cref="Ocean3D.PatchQuads"/>
    public int PatchQuads = 32;

    /// <inheritdoc cref="Ocean3D.Extent"/>
    public float Extent = 20_000f;

    /// <inheritdoc cref="Ocean3D.FallbackDepth"/>
    public float FallbackDepth = 50f;

    /// <inheritdoc cref="Ocean3D.LodBias"/>
    public float LodBias = 1f;

    /// <summary>False hides it. Its water is still there for queries.</summary>
    public bool Visible = true;

    internal int Slot; // in Oceans, from 1

    /// <summary>With the default material.</summary>
    public Ocean()
        : this(default)
    {
    }

    /// <summary>What <paramref name="node"/> is.</summary>
    /// <param name="node">The node.</param>
    public static Ocean From(Ocean3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new Ocean(River.Handle(node.Material))
        {
            BaseSpacing = node.BaseSpacing,
            PatchQuads = node.PatchQuads,
            Extent = node.Extent,
            FallbackDepth = node.FallbackDepth,
            LodBias = node.LodBias,
            Visible = node.Visible,
        };
    }
}

/// <summary>
/// Mist and spray around an entity, as a few soft cards that face the camera (docs/worlds/water.md#water-of-entities). A <see cref="River"/> has its own at every fall. What
/// <see cref="SprayCards3D"/> is for a node.
/// </summary>
/// <param name="material">What the cards are drawn with; <c>default</c> for a <see cref="SprayMaterial3D"/>.</param>
[Component]
public struct SprayCards(ResourceHandle<SprayMaterial3D> material)
{
    /// <summary>What the cards are drawn with; <c>default</c> for a <see cref="SprayMaterial3D"/>.</summary>
    public ResourceHandle<SprayMaterial3D> Material = material;

    /// <inheritdoc cref="SprayCards3D.Extents"/>
    public Vector3 Extents = SprayShape.Default.Extents;

    /// <summary>Cards, from 1 to 64.</summary>
    public int Count = SprayShape.Default.Count;

    /// <inheritdoc cref="SprayCards3D.CardSize"/>
    public float CardSize = SprayShape.Default.CardSize;

    /// <inheritdoc cref="SprayCards3D.Drift"/>
    public float Drift = SprayShape.Default.Drift;

    /// <inheritdoc cref="SprayCards3D.Seed"/>
    public int Seed = SprayShape.Default.Seed;

    /// <summary>False hides them.</summary>
    public bool Visible = true;

    internal int Slot; // in Sprays, from 1

    /// <summary>With the default material.</summary>
    public SprayCards()
        : this(default)
    {
    }

    internal readonly SprayShape Shape => new(Count, Extents, CardSize, Drift, Seed);

    /// <summary>What <paramref name="node"/> is.</summary>
    /// <param name="node">The node.</param>
    public static SprayCards From(SprayCards3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new SprayCards(River.Handle(node.Material))
        {
            Extents = node.Extents,
            Count = node.Count,
            CardSize = node.CardSize,
            Drift = node.Drift,
            Seed = node.Seed,
            Visible = node.Visible,
        };
    }
}
