using System.Numerics;
using System.Runtime.InteropServices;

namespace MainframeEngine;

public class LightEnvironment
{
    // From Assets/Shaders/limits.json (generated ShaderLimits / include/limits.slang): C# and the shaders cannot drift.
    public const int MaxDirectional = ShaderLimits.MaxDirectionalLights;
    public const int MaxPoint = ShaderLimits.MaxPointLights;
    public const int MaxSpot = ShaderLimits.MaxSpotLights;

    /// <summary>
    /// Size in bytes of the std140 lights UBO read by <c>Shapes.vk.frag</c> and <c>SpineLit.vk.frag</c>:
    /// header (ambient, camera position, counts) then fixed-size directional, point and spot arrays.
    /// </summary>
    internal const int UboSize =
        UboHeaderSize +
        MaxDirectional * DirectionalStride +
        MaxPoint       * PointStride +
        MaxSpot        * SpotStride; // 1200 bytes

    private const int UboHeaderSize     = 48; // vec4 ambient (w = energy), vec4 cameraPos (w = environment flags), ivec4 counts
    private const int DirectionalStride = 32; // vec4 direction+intensity, vec4 color+shadowOpacity
    private const int PointStride       = 32; // vec4 position+range, vec4 color+intensity
    private const int SpotStride        = 64; // vec4 position+range, vec4 direction+intensity, vec4 color+cosInner, vec4 cosOuter+shadowOpacity

    private Vector3 _ambientColor;
    private Vector3 _ambientLinear;

    /// <summary>Ambient light colour as authored (sRGB); the UBO carries it converted to linear.</summary>
    public Vector3 AmbientColor
    {
        get => _ambientColor;
        set
        {
            _ambientColor = value;
            _ambientLinear = ColorSpace.SrgbToLinear(value);
        }
    }

    /// <summary>
    /// Default ambient (sRGB). Linear ≈ (0.04, 0.04, 0.05): with the ACES tonemap, unlit surfaces read about as
    /// bright as the old gamma-space default of (0.08, 0.08, 0.10) did.
    /// </summary>
    public static readonly Vector3 DefaultAmbientColor = new(0.22f, 0.22f, 0.25f);

    public LightEnvironment()
    {
        AmbientColor = DefaultAmbientColor;
    }

    /// <summary>
    /// Scales the ambient light (<see cref="WorldEnvironment.AmbientEnergy"/>): the UBO carries the ambient colour × this,
    /// and this alone in <c>ambientColor.w</c> for the sky's irradiance. Set by the render server each frame.
    /// </summary>
    internal float AmbientEnergy { get; set; } = 1f;

    /// <summary>
    /// Image-based lighting flags (<c>kEnv*</c> in <c>include/lights_data.slang</c>, written to <c>cameraPosition.w</c>):
    /// <see cref="EnvironmentSkyDiffuse"/>, <see cref="EnvironmentSkySpecular"/>, <see cref="EnvironmentNoSpecular"/>. Set by
    /// the render server each frame from the world's <see cref="WorldEnvironment"/>.
    /// </summary>
    internal int EnvironmentFlags { get; set; }

    /// <summary>Ambient light from the sky's irradiance cube instead of the ambient colour.</summary>
    internal const int EnvironmentSkyDiffuse = 1;

    /// <summary>Reflections from the sky's prefiltered radiance cube instead of a uniform ambient-colour environment.</summary>
    internal const int EnvironmentSkySpecular = 2;

    /// <summary>No reflected light.</summary>
    internal const int EnvironmentNoSpecular = 4;
    internal List<DirectionalLight> DirectionalLights { get; } = [];
    internal List<PointLight> PointLights { get; } = [];
    internal List<SpotLight> SpotLights { get; } = [];

    /// <summary>
    /// Hysteresis of <see cref="SelectLights"/>: a light selected last frame keeps its slot unless a challenger's score
    /// is lower than the incumbent's by this fraction of it plus <see cref="SelectionMarginDistance"/>.
    /// </summary>
    internal const float SelectionMarginFraction = 0.1f;

    /// <summary>The fixed part of the <see cref="SelectLights"/> hysteresis margin (world units).</summary>
    internal const float SelectionMarginDistance = 0.25f;

    private long _registrations;
    private bool _pointsReordered;
    private bool _spotsReordered;

    /// <summary>The render server's frame stamp of the last <see cref="SelectLights"/> (once per world per frame).</summary>
    internal long SelectionStamp { get; set; }

    /// <summary>
    /// When there are more point or spot lights than the lights UBO holds (<see cref="MaxPoint"/>, <see cref="MaxSpot"/>),
    /// moves the ones nearest <paramref name="cameraPosition"/> to the front of their list, where <see cref="WriteUbo(Span{byte}, in Vector3)"/>
    /// and the shadow planner take them from (ADR 0217). The render server calls it once per frame per world, before
    /// either reads the lists; tree-less code calls it itself (or keeps the first lights added).
    /// </summary>
    /// <remarks>
    /// A light scores its distance beyond its range (0 when the camera is inside it); ties go to the light added first. Last
    /// frame's selection keeps its slots unless a challenger scores better by a margin (<see cref="SelectionMarginFraction"/>,
    /// <see cref="SelectionMarginDistance"/>), so lights at the cutoff do not flicker. The selected lights stay in the order
    /// they were added, as an under-limit list does: their UBO slots and which of them cast shadows do not change as the
    /// camera moves. A list within its limit is left alone (in the order added). Lights at zero intensity go after the lit
    /// ones and are not shaded (<see cref="ShadedPointCount"/>): a switched-off lamp costs nothing. Lights that cast no
    /// shadows go after the casters too, and are not ranked: the light clusters shade them (ADR 0306). Directional lights are
    /// never reordered.
    /// Allocation-free.
    /// </remarks>
    public void SelectLights(Vector3 cameraPosition)
    {
        SelectNearest(PointLights, MaxPoint, cameraPosition, ref _pointsReordered);
        SelectNearest(SpotLights, MaxSpot, cameraPosition, ref _spotsReordered);
    }

    private static void SelectNearest<T>(List<T> list, int max, Vector3 cameraPosition, ref bool reordered) where T : Light
    {
        var lights = CollectionsMarshal.AsSpan(list);
        var lit = 0; // lit shadow casters: the lights the UBO can hold (the unshadowed ones are clustered, ADR 0306)
        foreach (var light in lights)
        {
            if (InUbo(light))
                lit++;
        }

        if (lights.Length <= max && lit == lights.Length)
        {
            if (reordered)
                SortByRegistration(lights); // back under the limit: the order added, as if never selected
            reordered = false;
            return;
        }

        for (var n = 0; n < lights.Length; n++)
        {
            var light = lights[n];
            if (!InUbo(light))
            {
                light.SelectionKey = float.PositiveInfinity; // dark or unshadowed: after every lit caster, never in the UBO
                continue;
            }

            if (lit <= max)
            {
                light.SelectionKey = 0f; // every lit light fits: they keep the order added
                continue;
            }

            var score = MathF.Max(0f, Vector3.Distance(cameraPosition, light.Position) - light.SelectionRange);
            // The first max are last frame's selection (or the first added): they win unless clearly beaten.
            light.SelectionKey = n < max ? score - (SelectionMarginDistance + SelectionMarginFraction * score) : score;
        }

        // Insertion sort: frame to frame the order barely changes, so this is close to linear.
        for (var n = 1; n < lights.Length; n++)
        {
            var light = lights[n];
            var m = n - 1;
            for (; m >= 0 && Precedes(light, lights[m]); m--)
                lights[m + 1] = lights[m];
            lights[m + 1] = light;
        }

        SortByRegistration(lights[..Math.Min(max, lit)]);
        reordered = true;
    }

    /// <summary>
    /// How many point lights the UBO holds and the shadow planner takes: the leading lit ones, at most
    /// <see cref="MaxPoint"/>. <see cref="SelectLights"/> puts lights at zero intensity after the lit ones.
    /// </summary>
    internal int ShadedPointCount => ShadedCount(PointLights, MaxPoint);

    /// <summary><see cref="ShadedPointCount"/> for spot lights (at most <see cref="MaxSpot"/>).</summary>
    internal int ShadedSpotCount => ShadedCount(SpotLights, MaxSpot);

    private static int ShadedCount<T>(List<T> list, int max) where T : Light
    {
        Partition(CollectionsMarshal.AsSpan(list));
        var count = Math.Min(list.Count, max);
        var n = 0;
        while (n < count && InUbo(list[n]))
            n++;
        return n;
    }

    // Moves the lights the UBO cannot hold (dark, unshadowed) after the ones it can, each group in its order, so the UBO
    // prefix is right without a SelectLights (tree-less code, a light switched since). SelectLights leaves the list
    // partitioned, so this only scans. Allocation-free.
    private static void Partition<T>(Span<T> lights) where T : Light
    {
        for (var n = 1; n < lights.Length; n++)
        {
            var light = lights[n];
            if (!InUbo(light) || InUbo(lights[n - 1]))
                continue;
            var m = n - 1;
            for (; m >= 0 && !InUbo(lights[m]); m--)
                lights[m + 1] = lights[m];
            lights[m + 1] = light;
        }
    }

    /// <summary>
    /// A light the lights UBO holds: lit and casting shadows. Lit lights that cast none are clustered instead
    /// (<see cref="IsClustered"/>, ADR 0306).
    /// </summary>
    private static bool InUbo(Light light) => light.Intensity != 0f && light.CastsShadows;

    /// <summary>
    /// A point or spot light shaded through the light clusters (<see cref="LightClusters"/>, ADR 0306) rather than the
    /// UBO: lit, with a range, and casting no shadows.
    /// </summary>
    internal static bool IsClustered(Light light) => light.Intensity != 0f && !light.CastsShadows && light.SelectionRange > 0f;

    /// <summary>
    /// The views' light clusters (ADR 0306) were last built with this many lights: the clustered lights in view, at most
    /// <see cref="ShaderLimits.MaxClusteredLights"/>. Written by <see cref="LightClusters.Build"/>; for tests and stats.
    /// </summary>
    internal int ClusteredLightCount { get; set; }

    private static bool Precedes(Light a, Light b) =>
        a.SelectionKey < b.SelectionKey || (a.SelectionKey == b.SelectionKey && a.RegistrationOrder < b.RegistrationOrder);

    private static void SortByRegistration<T>(Span<T> lights) where T : Light
    {
        for (var n = 1; n < lights.Length; n++)
        {
            var light = lights[n];
            var m = n - 1;
            for (; m >= 0 && light.RegistrationOrder < lights[m].RegistrationOrder; m--)
                lights[m + 1] = lights[m];
            lights[m + 1] = light;
        }
    }

    /// <summary>
    /// Packs the lights into <paramref name="destination"/> using the std140 layout described by
    /// <see cref="UboSize"/>. Lights beyond the per-type maximum are ignored (<see cref="SelectLights"/> puts the nearest
    /// first); unused slots are zeroed. Colours are
    /// written linear (<see cref="Light.LinearColor"/>): the shaders light in linear space.
    /// </summary>
    internal void WriteUbo(Span<byte> destination, in Vector3 cameraPosition) => WriteUbo(destination, cameraPosition, shadows: true);

    /// <summary>
    /// <see cref="WriteUbo(Span{byte}, in Vector3)"/>; <paramref name="shadows"/> false sets <c>counts.w</c> = 1, which
    /// tells the lit shaders to skip shadow maps (views of a world the shadow system did not render).
    /// </summary>
    internal void WriteUbo(Span<byte> destination, in Vector3 cameraPosition, bool shadows) =>
        WriteUbo(destination, cameraPosition, shadows, directLights: true);

    /// <summary>
    /// <see cref="WriteUbo(Span{byte}, in Vector3, bool)"/>; <paramref name="directLights"/> false writes no lights at all
    /// (counts 0, every slot zeroed), only the ambient header: <see cref="RenderDebugView.IndirectLight"/> (ADR 0275).
    /// Positions are written relative to <paramref name="origin"/>.
    /// </summary>
    internal void WriteUbo(Span<byte> destination, in Vector3 cameraPosition, bool shadows, bool directLights, Vector3 origin = default)
    {
        if (destination.Length < UboSize)
            throw new ArgumentException($"Lights UBO needs {UboSize} bytes.", nameof(destination));

        var ubo = destination[..UboSize];
        ubo.Clear();
        var f = MemoryMarshal.Cast<byte, float>(ubo);
        var i = MemoryMarshal.Cast<byte, int>(ubo);

        int numDir   = directLights ? Math.Min(DirectionalLights.Count, MaxDirectional) : 0;
        int numPoint = directLights ? ShadedPointCount : 0;
        int numSpot  = directLights ? ShadedSpotCount : 0;

        // Header
        var ambient = _ambientLinear * AmbientEnergy;
        f[0] = ambient.X; f[1] = ambient.Y; f[2] = ambient.Z; f[3] = AmbientEnergy;
        var camera = cameraPosition - origin;
        f[4] = camera.X; f[5] = camera.Y; f[6] = camera.Z; f[7] = EnvironmentFlags;
        i[8] = numDir; i[9] = numPoint; i[10] = numSpot; i[11] = shadows ? 0 : 1;

        var o = UboHeaderSize / sizeof(float);
        for (int n = 0; n < numDir; n++, o += DirectionalStride / sizeof(float))
        {
            var l = DirectionalLights[n];
            f[o + 0] = l.Direction.X; f[o + 1] = l.Direction.Y; f[o + 2] = l.Direction.Z;
            f[o + 3] = l.Intensity;
            f[o + 4] = l.LinearColor.X; f[o + 5] = l.LinearColor.Y; f[o + 6] = l.LinearColor.Z;
            f[o + 7] = l.ShadowOpacity;
        }

        o = (UboHeaderSize + MaxDirectional * DirectionalStride) / sizeof(float);
        for (int n = 0; n < numPoint; n++, o += PointStride / sizeof(float))
        {
            var l = PointLights[n];
            var position = l.Position - origin;
            f[o + 0] = position.X; f[o + 1] = position.Y; f[o + 2] = position.Z;
            f[o + 3] = l.Range;
            f[o + 4] = l.LinearColor.X; f[o + 5] = l.LinearColor.Y; f[o + 6] = l.LinearColor.Z;
            f[o + 7] = l.Intensity;
        }

        o = (UboHeaderSize + MaxDirectional * DirectionalStride + MaxPoint * PointStride) / sizeof(float);
        for (int n = 0; n < numSpot; n++, o += SpotStride / sizeof(float))
        {
            var l = SpotLights[n];
            var position = l.Position - origin;
            f[o + 0] = position.X; f[o + 1] = position.Y; f[o + 2] = position.Z;
            f[o + 3] = l.Range;
            f[o + 4] = l.Direction.X; f[o + 5] = l.Direction.Y; f[o + 6] = l.Direction.Z;
            f[o + 7] = l.Intensity;
            f[o + 8] = l.LinearColor.X; f[o + 9] = l.LinearColor.Y; f[o + 10] = l.LinearColor.Z;
            f[o + 11] = float.Cos(float.DegreesToRadians(l.InnerConeAngle));
            f[o + 12] = float.Cos(float.DegreesToRadians(l.OuterConeAngle));
            f[o + 13] = l.ShadowOpacity;
        }
    }

    /// <summary>
    /// Adds a light to the corresponding collection based on its type.
    /// </summary>
    /// <param name="light">The light to add. Can be of type DirectionalLight, PointLight, or SpotLight.</param>
    public void AddLight(Light light)
    {
        ArgumentNullException.ThrowIfNull(light);
        light.RegistrationOrder = ++_registrations;
        switch (light)
        {
            case DirectionalLight dl:
                DirectionalLights.Add(dl);
                break;
            case PointLight pl:
                PointLights.Add(pl);
                break;
            case SpotLight sl:
                SpotLights.Add(sl);
                break;
        }
    }

    /// <summary>Makes a light that was added the first of its kind, which is the one of a physical sky's sun.</summary>
    internal void PutFirst(DirectionalLight light)
    {
        if (ReferenceEquals(DirectionalLights[0], light) || !DirectionalLights.Remove(light))
            return;
        DirectionalLights.Insert(0, light);
    }

    /// <summary>Removes a light added with <see cref="AddLight"/>; returns false if it was not present.</summary>
    public bool RemoveLight(Light light) => light switch
    {
        DirectionalLight dl => DirectionalLights.Remove(dl),
        PointLight pl => PointLights.Remove(pl),
        SpotLight sl => SpotLights.Remove(sl),
        _ => false,
    };

    /// <summary>Number of lights of every type (including ones beyond the per-type UBO limits).</summary>
    public int Count => DirectionalLights.Count + PointLights.Count + SpotLights.Count;
}
