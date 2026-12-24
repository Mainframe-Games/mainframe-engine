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
/// A light that shines in all directions from where an entity is
/// (docs/rendering/lights-of-entities.md). With a <see cref="LocalTransform"/> it lights the world of the tree's root.
/// </summary>
[Component]
public struct OmniLightSource() : ILightSource<PointLight>
{
    /// <summary>Light colour, sRGB like a colour picker (the light converts it to linear when set).</summary>
    public Vector3 Color = Vector3.One;

    /// <summary>Intensity multiplier; 0 switches the light off.</summary>
    public float Energy = 1f;

    /// <summary>How far it reaches, in metres.</summary>
    public float Range = 10f;

    /// <summary>Its shadow; none unless <see cref="LightShadow.Casts"/> is set.</summary>
    public LightShadow Shadow = new();

    private int _slot;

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
/// A cone of light along the <c>-Z</c> axis of an entity (docs/rendering/lights-of-entities.md).
/// With a <see cref="LocalTransform"/> it lights the world of the tree's root.
/// </summary>
[Component]
public struct SpotLightSource() : ILightSource<SpotLight>
{
    /// <summary>Light colour, sRGB like a colour picker (the light converts it to linear when set).</summary>
    public Vector3 Color = Vector3.One;

    /// <summary>Intensity multiplier; 0 switches the light off.</summary>
    public float Energy = 1f;

    /// <summary>How far it reaches, in metres.</summary>
    public float Range = 20f;

    /// <summary>Half-angle of the fully lit inner cone, in degrees.</summary>
    public float InnerConeAngle = 15f;

    /// <summary>Half-angle of the outer falloff cone, in degrees.</summary>
    public float OuterConeAngle = 30f;

    /// <summary>Its shadow; none unless <see cref="LightShadow.Casts"/> is set.</summary>
    public LightShadow Shadow = new();

    private int _slot;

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
/// A sun along the <c>-Z</c> axis of an entity (docs/rendering/lights-of-entities.md).
/// With a <see cref="LocalTransform"/> it lights the world of the tree's root. Casts shadows unless told not to.
/// </summary>
[Component]
public struct DirectionalLightSource() : ILightSource<DirectionalLight>
{
    /// <summary>Light colour, sRGB like a colour picker (the light converts it to linear when set).</summary>
    public Vector3 Color = Vector3.One;

    /// <summary>Intensity multiplier.</summary>
    public float Energy = 1f;

    /// <summary>
    /// Replaces <see cref="Ecs.DirectionalLightSource.Color"/> and <see cref="Ecs.DirectionalLightSource.Energy"/> as the physical sky's sun illuminance
    /// (xyz = sRGB colour, w = energy); null (default) uses them. Set it to the sun's unattenuated light when the node's
    /// own colour already carries the atmosphere's transmittance. Not exported.
    /// </summary>
    public Vector4? SkyIlluminance;

    /// <summary>Its shadow.</summary>
    public LightShadow Shadow = new() { Casts = true };

    /// <summary>Shadow cascades when this is the primary shadowed directional light, 1–4.</summary>
    public int ShadowCascades = DirectionalLight.DefaultCascadeCount;

    /// <summary>Practical split blend: 0 uniform, 1 logarithmic (default 0.75).</summary>
    public float ShadowSplitLambda = DirectionalLight.DefaultCascadeSplitLambda;

    /// <summary>View distance the shadows reach (Godot's <c>directional_shadow_max_distance</c>).</summary>
    public float ShadowMaxDistance = DirectionalLight.DefaultMaxShadowDistance;

    /// <summary>Fraction of each cascade blended into the next.</summary>
    public float ShadowCascadeBlend = DirectionalLight.DefaultCascadeBlend;

    /// <summary>Staggered cascade updates (see <see cref="DirectionalLight.CacheMode"/>; default off).</summary>
    public ShadowCacheMode ShadowCacheMode;

    /// <summary>The last cascades that draw coarse casters (see <see cref="DirectionalLight.CoarseCascades"/>; default 0).</summary>
    public int ShadowCoarseCascades;

    /// <summary>
    /// Angular diameter of the light in degrees (Godot's <c>light_angular_distance</c>; the sun is about 0.5): soft shadows
    /// whose penumbra grows with the distance to the caster (see <see cref="DirectionalLight.AngularDistance"/>).
    /// </summary>
    public float LightAngularDistance;

    /// <summary>Screen-space contact shadows (see <see cref="DirectionalLight.ContactShadows"/>; default false).</summary>
    public bool ContactShadows;

    /// <summary>How far contact shadows reach towards the light, in metres (default 0.5).</summary>
    public float ContactShadowLength = DirectionalLight.DefaultContactShadowLength;

    /// <summary>A static shadow map past the cascades (see <see cref="DirectionalLight.FarShadowEnabled"/>; default false).</summary>
    public bool FarShadowEnabled;

    /// <summary>Half-size of the box the far shadow covers around the camera; 0 = every caster's bounds (the default).</summary>
    public float FarShadowDistance;

    private int _slot;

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
