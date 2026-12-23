using System.Numerics;

namespace MainframeEngine.Ecs;

/// <summary>What a light component gives the renderer: the settings of its <see cref="Light"/>.</summary>
internal interface ILightSource<in TLight>
    where TLight : Light
{
    int Slot { get; set; }

    void Write(TLight light, in Matrix4x4 place);
}

/// <summary>The shadow of a light component.</summary>
public struct LightShadow()
{
    /// <inheritdoc cref="Light.CastsShadows"/>
    public bool Casts;

    /// <summary>As <see cref="Light.ShadowResolution"/>, in texels; 0 takes the default of the kind of light.</summary>
    public int Resolution;

    /// <inheritdoc cref="Light.ShadowBias"/>
    public float Bias = Light.DefaultShadowBias;

    /// <inheritdoc cref="Light.ShadowNormalBias"/>
    public float NormalBias = Light.DefaultShadowNormalBias;

    /// <inheritdoc cref="Light.ShadowOpacity"/>
    public float Opacity = 1f;

    internal static LightShadow From(Light3D node) => new()
    {
        Casts = node.CastsShadows,
        Resolution = node.ShadowResolution,
        Bias = node.ShadowBias,
        NormalBias = node.ShadowNormalBias,
        Opacity = node.ShadowOpacity,
    };

    internal readonly void Write(Light light, int resolution)
    {
        light.CastsShadows = Casts;
        light.ShadowResolution = Resolution > 0 ? Resolution : resolution;
        light.ShadowBias = Bias;
        light.ShadowNormalBias = NormalBias;
        light.ShadowOpacity = Opacity;
    }
}

/// <summary>
/// A light that shines in all directions from where an entity is: what <see cref="OmniLight3D"/> is for a node
/// (docs/rendering/lights-of-entities.md). With a <see cref="LocalTransform"/> it lights the world of the tree's root.
/// </summary>
[Component]
public struct OmniLightSource() : ILightSource<PointLight>
{
    /// <inheritdoc cref="Light3D.Color"/>
    public Vector3 Color = Vector3.One;

    /// <summary>Intensity multiplier; 0 switches the light off.</summary>
    public float Energy = 1f;

    /// <summary>How far it reaches, in metres.</summary>
    public float Range = 10f;

    /// <summary>Its shadow; none unless <see cref="LightShadow.Casts"/> is set.</summary>
    public LightShadow Shadow = new();

    private int _slot;

    /// <summary>The settings of <paramref name="node"/>.</summary>
    /// <param name="node">The node.</param>
    public static OmniLightSource From(OmniLight3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new OmniLightSource { Color = node.Color, Energy = node.Energy, Range = node.Range, Shadow = LightShadow.From(node) };
    }

    int ILightSource<PointLight>.Slot
    {
        readonly get => _slot;
        set => _slot = value;
    }

    readonly void ILightSource<PointLight>.Write(PointLight light, in Matrix4x4 place)
    {
        LightWriting.Common(light, place, Color, Energy);
        light.Range = Range;
        Shadow.Write(light, PointLight.DefaultShadowResolution);
    }
}

/// <summary>
/// A cone of light along the <c>-Z</c> axis of an entity: what <see cref="SpotLight3D"/> is for a node (docs/rendering/lights-of-entities.md).
/// With a <see cref="LocalTransform"/> it lights the world of the tree's root.
/// </summary>
[Component]
public struct SpotLightSource() : ILightSource<SpotLight>
{
    /// <inheritdoc cref="Light3D.Color"/>
    public Vector3 Color = Vector3.One;

    /// <summary>Intensity multiplier; 0 switches the light off.</summary>
    public float Energy = 1f;

    /// <summary>How far it reaches, in metres.</summary>
    public float Range = 20f;

    /// <inheritdoc cref="SpotLight3D.InnerConeAngle"/>
    public float InnerConeAngle = 15f;

    /// <inheritdoc cref="SpotLight3D.OuterConeAngle"/>
    public float OuterConeAngle = 30f;

    /// <summary>Its shadow; none unless <see cref="LightShadow.Casts"/> is set.</summary>
    public LightShadow Shadow = new();

    private int _slot;

    /// <summary>The settings of <paramref name="node"/>.</summary>
    /// <param name="node">The node.</param>
    public static SpotLightSource From(SpotLight3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new SpotLightSource
        {
            Color = node.Color,
            Energy = node.Energy,
            Range = node.Range,
            InnerConeAngle = node.InnerConeAngle,
            OuterConeAngle = node.OuterConeAngle,
            Shadow = LightShadow.From(node),
        };
    }

    int ILightSource<SpotLight>.Slot
    {
        readonly get => _slot;
        set => _slot = value;
    }

    readonly void ILightSource<SpotLight>.Write(SpotLight light, in Matrix4x4 place)
    {
        LightWriting.Common(light, place, Color, Energy);
        light.Direction = LightWriting.Direction(place);
        light.Range = Range;
        light.InnerConeAngle = InnerConeAngle;
        light.OuterConeAngle = OuterConeAngle;
        Shadow.Write(light, SpotLight.DefaultShadowResolution);
    }
}

/// <summary>
/// A sun along the <c>-Z</c> axis of an entity: what <see cref="DirectionalLight3D"/> is for a node (docs/rendering/lights-of-entities.md).
/// With a <see cref="LocalTransform"/> it lights the world of the tree's root. Casts shadows unless told not to.
/// </summary>
[Component]
public struct DirectionalLightSource() : ILightSource<DirectionalLight>
{
    /// <inheritdoc cref="Light3D.Color"/>
    public Vector3 Color = Vector3.One;

    /// <summary>Intensity multiplier.</summary>
    public float Energy = 1f;

    /// <inheritdoc cref="DirectionalLight3D.SkyIlluminance"/>
    public Vector4? SkyIlluminance;

    /// <summary>Its shadow.</summary>
    public LightShadow Shadow = new() { Casts = true };

    /// <inheritdoc cref="DirectionalLight3D.ShadowCascades"/>
    public int ShadowCascades = DirectionalLight.DefaultCascadeCount;

    /// <inheritdoc cref="DirectionalLight3D.ShadowSplitLambda"/>
    public float ShadowSplitLambda = DirectionalLight.DefaultCascadeSplitLambda;

    /// <inheritdoc cref="DirectionalLight3D.ShadowMaxDistance"/>
    public float ShadowMaxDistance = DirectionalLight.DefaultMaxShadowDistance;

    /// <inheritdoc cref="DirectionalLight3D.ShadowCascadeBlend"/>
    public float ShadowCascadeBlend = DirectionalLight.DefaultCascadeBlend;

    /// <inheritdoc cref="DirectionalLight3D.ShadowCacheMode"/>
    public ShadowCacheMode ShadowCacheMode;

    /// <inheritdoc cref="DirectionalLight3D.ShadowCoarseCascades"/>
    public int ShadowCoarseCascades;

    /// <inheritdoc cref="DirectionalLight3D.LightAngularDistance"/>
    public float LightAngularDistance;

    /// <inheritdoc cref="DirectionalLight3D.ContactShadows"/>
    public bool ContactShadows;

    /// <inheritdoc cref="DirectionalLight3D.ContactShadowLength"/>
    public float ContactShadowLength = DirectionalLight.DefaultContactShadowLength;

    /// <inheritdoc cref="DirectionalLight3D.FarShadowEnabled"/>
    public bool FarShadowEnabled;

    /// <inheritdoc cref="DirectionalLight3D.FarShadowDistance"/>
    public float FarShadowDistance;

    private int _slot;

    /// <summary>The settings of <paramref name="node"/>.</summary>
    /// <param name="node">The node.</param>
    public static DirectionalLightSource From(DirectionalLight3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new DirectionalLightSource
        {
            Color = node.Color,
            Energy = node.Energy,
            SkyIlluminance = node.SkyIlluminance,
            Shadow = LightShadow.From(node),
            ShadowCascades = node.ShadowCascades,
            ShadowSplitLambda = node.ShadowSplitLambda,
            ShadowMaxDistance = node.ShadowMaxDistance,
            ShadowCascadeBlend = node.ShadowCascadeBlend,
            ShadowCacheMode = node.ShadowCacheMode,
            ShadowCoarseCascades = node.ShadowCoarseCascades,
            LightAngularDistance = node.LightAngularDistance,
            ContactShadows = node.ContactShadows,
            ContactShadowLength = node.ContactShadowLength,
            FarShadowEnabled = node.FarShadowEnabled,
            FarShadowDistance = node.FarShadowDistance,
        };
    }

    int ILightSource<DirectionalLight>.Slot
    {
        readonly get => _slot;
        set => _slot = value;
    }

    readonly void ILightSource<DirectionalLight>.Write(DirectionalLight light, in Matrix4x4 place)
    {
        LightWriting.Common(light, place, Color, Energy);
        light.Direction = LightWriting.Direction(place);
        light.SkyIlluminance = SkyIlluminance;
        Shadow.Write(light, DirectionalLight.DefaultShadowResolution);
        light.CascadeCount = ShadowCascades;
        light.CascadeSplitLambda = ShadowSplitLambda;
        light.MaxShadowDistance = ShadowMaxDistance;
        light.CascadeBlend = ShadowCascadeBlend;
        light.CacheMode = ShadowCacheMode;
        light.CoarseCascades = ShadowCoarseCascades;
        light.AngularDistance = LightAngularDistance;
        light.ContactShadows = ContactShadows;
        light.ContactShadowLength = ContactShadowLength;
        light.FarShadowEnabled = FarShadowEnabled;
        light.FarShadowDistance = FarShadowDistance;
    }
}

internal static class LightWriting
{
    public static void Common(Light light, in Matrix4x4 place, Vector3 color, float energy)
    {
        light.Position = place.Translation;
        if (light.Color != color)
            light.Color = color; // converted to linear when set
        light.Intensity = energy;
    }

    /// <summary>The <c>-Z</c> axis, as <see cref="Node3D.GlobalForward"/>.</summary>
    public static Vector3 Direction(in Matrix4x4 place) => Vector3.Normalize(new Vector3(-place.M31, -place.M32, -place.M33));
}
