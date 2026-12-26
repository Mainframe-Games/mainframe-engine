using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>
/// Makes an entity a river (docs/worlds/water.md#water-of-entities): a ribbon of water along a <see cref="Curve3D"/>, with falls and spray where it drops steeply. Move it and turn it
/// about Y, but do not tilt or scale it. Systems ask <see cref="WaterQueries"/> how deep the water is and where it flows, and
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

    /// <summary>Distance between cross-sections in metres.</summary>
    public float SectionLength = RiverSettings.Default.SectionLength;

    /// <summary>Quads across the ribbon.</summary>
    public int CrossSegments = RiverSettings.Default.CrossSegments;

    /// <summary>Metres of river per UV.v repeat.</summary>
    public float UvLength = RiverSettings.Default.UvLength;

    /// <summary>Slowest flow in m/s: still stretches still drift.</summary>
    public float MinSpeed = RiverSettings.Default.MinSpeed;

    /// <summary>Fastest flow in m/s.</summary>
    public float MaxSpeed = RiverSettings.Default.MaxSpeed;

    /// <summary>Speed gained per √slope: speed = MinSpeed + this × √slope, clamped (1 % ≈ 0.9 m/s, 10 % ≈ 2.2 m/s).</summary>
    public float SpeedPerSqrtSlope = RiverSettings.Default.SpeedPerSqrtSlope;

    /// <summary>Arc length in metres over which the slope is measured.</summary>
    public float SlopeWindow = RiverSettings.Default.SlopeWindow;

    /// <summary>
    /// Drop per horizontal metre from which the profile is a fall (ADR 0173): the ribbon stops at the lip and a jet
    /// falls to the foot. 0 turns falls off.
    /// </summary>
    public float FallSlope = RiverSettings.Default.FallSlope;

    /// <summary>The smallest drop in metres a steep run needs to be a fall.</summary>
    public float FallMinHeight = RiverSettings.Default.FallMinHeight;

    /// <summary>Width in metres of the bank that blends from the channel's lip back to the original ground.</summary>
    public float BankWidth = 2f;

    /// <summary>
    /// How far the carved banks stand above the water surface, in metres: the ribbon's freeboard, so the
    /// shoreline is a clean cut with no z-fighting.
    /// </summary>
    public float ShoreLift = 0.05f;

    /// <summary>Clamp the surface heights so they never rise downstream (the curve itself is unchanged).</summary>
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

    internal static ResourceHandle<T> Handle<T>(T? resource)
        where T : Resource => resource is null ? default : ResourceHandle.Of(resource);
}

/// <summary>
/// Makes an entity the open sea (docs/worlds/water.md#water-of-entities): a grid around the camera that the waves of its material move. The Y of the entity is the sea level.
/// Systems ask <see cref="WaterQueries"/> how high the waves are.
/// </summary>
/// <param name="material">The sea's look and waves; <c>default</c> for <see cref="OceanSurface.DefaultMaterial"/>.</param>
[Component]
public struct Ocean(ResourceHandle<WaterMaterial3D> material)
{
    /// <summary>The sea's look and waves; <c>default</c> for <see cref="OceanSurface.DefaultMaterial"/>.</summary>
    public ResourceHandle<WaterMaterial3D> Material = material;

    /// <summary>Vertex spacing of the finest level, metres.</summary>
    public float BaseSpacing = 0.25f;

    /// <summary>Quads per patch side: a level's ring is 4 × this cells a side.</summary>
    public int PatchQuads = 32;

    /// <summary>Half size of the grid, metres: levels are added until a ring reaches it.</summary>
    public float Extent = 20_000f;

    /// <summary>The water column of every vertex (<c>Custom0.x</c>): what the non-refracting look and the queries use.</summary>
    public float FallbackDepth = 50f;

    /// <summary>Scales which levels are skipped below the camera (0: none; 2: twice as many pixels per finest cell).</summary>
    public float LodBias = 1f;

    /// <summary>False hides it. Its water is still there for queries.</summary>
    public bool Visible = true;

    internal int Slot; // in Oceans, from 1

    /// <summary>With the default material.</summary>
    public Ocean()
        : this(default)
    {
    }
}

/// <summary>
/// Makes an entity a square of simulated water where a sea meets a <see cref="Terrain"/> (docs/worlds/surf.md): waves come in, break, run up the ground and drain back. The entity is its
/// middle, its Y is the sea level, and its -X points out to sea; turn it about Y, but do not tilt or scale it. Ask <see cref="Surfs"/> for its <see cref="SurfWater"/>. A change
/// of the size, the cells or the waves starts the water anew.
/// </summary>
[Component]
public struct Surf()
{
    /// <summary>Metres along each side.</summary>
    public float Size = 64f;

    /// <summary>Cells along each side.</summary>
    public int Cells = 512;

    /// <summary>Steps in a 60th of a second. The smaller the cells, the more it takes: 4 for 12.5 cm, 2 for 25 cm.</summary>
    public int StepsPerTick = 4;

    /// <summary>Metres the highest waves from the sea stand above it when still.</summary>
    public float WaveHeight = 0.6f;

    /// <summary>Manning's roughness of the ground, s/m^(1/3): 0.02 for sand.</summary>
    public float Roughness = 0.02f;

    /// <summary>Seconds until ground that a wave has reached is dry again.</summary>
    public float DryTime = 45f;

    /// <summary>
    /// In an <see cref="Ocean"/>, has the square go with the camera, so that one of them does for a whole coast. The entity gives the sea level and the directions of the sides then,
    /// not the place. Without an ocean it does nothing.
    /// </summary>
    public bool FollowCamera;

    /// <summary>False hides it. It runs on.</summary>
    public bool Visible = true;

    internal int Slot; // in Surfs, from 1

    internal readonly SurfSettings Settings => new()
    {
        Size = MathF.Max(Size, 1f),
        Cells = Math.Clamp(Cells, 8, 2048),
        StepsPerTick = Math.Clamp(StepsPerTick, 1, 16),
        WaveHeight = MathF.Max(WaveHeight, 0f),
        Roughness = MathF.Max(Roughness, 0f),
        DryTime = MathF.Max(DryTime, 0.1f),
    };
}

/// <summary>
/// Mist and spray around an entity, as a few soft cards that face the camera (docs/worlds/water.md#water-of-entities). A <see cref="River"/> has its own at every fall.
/// </summary>
/// <param name="material">What the cards are drawn with; <c>default</c> for a <see cref="SprayMaterial3D"/>.</param>
[Component]
public struct SprayCards(ResourceHandle<SprayMaterial3D> material)
{
    /// <summary>What the cards are drawn with; <c>default</c> for a <see cref="SprayMaterial3D"/>.</summary>
    public ResourceHandle<SprayMaterial3D> Material = material;

    /// <summary>Half-size in metres of the box around the entity that the centres of the cards are scattered in.</summary>
    public Vector3 Extents = SprayShape.Default.Extents;

    /// <summary>Cards, from 1 to 64.</summary>
    public int Count = SprayShape.Default.Count;

    /// <summary>A card's size in metres at the start of its cycle.</summary>
    public float CardSize = SprayShape.Default.CardSize;

    /// <summary>The farthest a card drifts sideways over its cycle, metres.</summary>
    public float Drift = SprayShape.Default.Drift;

    /// <summary>Seed of the cards' placement, phases and drift.</summary>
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
}
