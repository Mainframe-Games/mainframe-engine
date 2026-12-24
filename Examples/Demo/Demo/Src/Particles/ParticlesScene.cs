using Color = System.Drawing.Color;
using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;
using static Demo.EntityBuild;

namespace Demo;

/// <summary>
/// <see cref="ParticleEmitter3D"/>s (ADR 0339) at night: a campfire's additive HDR flames and velocity-aligned embers that
/// glow, its lit smoke drifting in the breeze (blended, sorted back to front), and a rain box of streaks over the clearing,
/// with distance fog. <see cref="ParticlesSystems"/> toggles the rain and the glow and fires a one-shot burst of sparks.
/// <see cref="CampfireSound"/> is what it sounds like.
/// </summary>
public static class ParticlesScene
{
    /// <summary>The soft round sprite of the flames and the smoke.</summary>
    public const string SpritePath = "Assets/Particles/soft.png";

    public static EntityScene Build()
    {
        using var world = new World();
        var bark = new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = Color.FromArgb(72, 46, 30), Specular = 0.05f };
        var log = new BoxMesh { Size = new Vector3(0.9f, 0.14f, 0.16f) };
        var sprite = ResourceLoader.Load<Texture2D>(SpritePath);
        var fire = new LocalTransform(new(0, 0.2f, 0));
        var ids = new Dictionary<string, Entity>
        {
            ["camera"] = world.Spawn(new LocalTransform(new(0, 1.4f, 4.2f), Turn(-6.788975f, 0)), new CameraView()), // looks at (0, 0.9, 0)
            ["ground"] = world.Spawn(
                new LocalTransform(),
                Shown(new PlaneMesh { Size = new Vector2(40, 40) }, new StandardMaterial3D { ShadingMode = ShadingMode.BlinnPhong, AlbedoColor = Color.FromArgb(70, 58, 48), Specular = 0.05f })),
            ["logA"] = world.Spawn(new LocalTransform(new(0, 0.08f, 0), Turn(0, 35)), Shown(log, bark)),
            ["logB"] = world.Spawn(new LocalTransform(new(0, 0.16f, 0), Turn(0, -40)), Shown(log, bark)),
            ["firelight"] = world.Spawn(new LocalTransform(new(0, 0.6f, 0.1f)), new OmniLightSource { Color = new(1f, 0.55f, 0.25f), Energy = 3f, Range = 7f, Shadow = new() { Casts = true } }),
            ["flames"] = world.Spawn(fire, Emitter(Flames(sprite))),
            ["embers"] = world.Spawn(fire, Emitter(Embers())),
            ["sparks"] = world.Spawn(fire, Emitter(Sparks()) with { Emitting = false }, new Bursting()),
            ["smoke"] = world.Spawn(new LocalTransform(new(0, 0.85f, 0)), Emitter(Smoke(sprite))),
            ["rain"] = world.Spawn(new LocalTransform(new(0, 6.5f, -3)), Emitter(Rain()), new Raining()),
            ["fire"] = world.Spawn(
                fire,
                new AudioEmitter3D(ResourceHandle.Of<AudioStream>(CampfireSound.FireSound())) { Bus = "SFX", VolumeDb = -4f, UnitSize = 4f },
                new GranularParams(CampfireSound.Fire, 0.5f),
                new SetBySlider(CampfireSound.Fire, 0.5f)),
            ["wind"] = world.Spawn(
                new AudioEmitter(ResourceHandle.Of<AudioStream>(CampfireSound.WindSound())) { Bus = "SFX", VolumeDb = -6f },
                new GranularParams(CampfireSound.Wind, 0.4f),
                new SetBySlider(CampfireSound.Wind, 0.4f)),
            ["panel"] = world.Spawn(Panel("Assets/Particles/panel.rml"), new ParticlesPanel()),
        };
        return EntityScene.FromWorld(world, ids, new SceneEnvironment
        {
            Sky = new Sky
            {
                Mode = SkyEnvironmentType.Procedural,
                SkyColor = new Vector3(0.01f, 0.015f, 0.04f),
                HorizonColor = new Vector3(0.05f, 0.06f, 0.1f),
                GroundColor = new Vector3(0.02f, 0.02f, 0.02f),
                SunDirection = Vector3.Normalize(new Vector3(0.3f, -1f, 0.5f)), // below the horizon: night
            },
            AmbientColor = new Vector3(0.06f, 0.07f, 0.12f),
            FogEnabled = true,
            FogLightColor = new Vector3(0.04f, 0.05f, 0.08f),
            FogDensity = 0.05f,
            PostProcess = new PostProcessProfile
            {
                Tonemapper = Tonemapper.GodotAces,
                GlowEnabled = true,
                GlowNormalized = true,
                GlowStrength = 0.9f,
            },
        });
    }

    private static ParticleEmitter3D Emitter(ParticleEffect3D effect) => new(ResourceHandle.Of(effect));

    private static Gradient Ramp(float[] offsets, params Vector4[] colors) => new() { Offsets = offsets, Colors = colors };

    private static StandardMaterial3D Additive(Texture2D? sprite) => new()
    {
        ShadingMode = ShadingMode.Unshaded,
        BlendMode = StandardMaterial3D.BlendModeEnum.Add,
        VertexColorUseAsAlbedo = true,
        BillboardMode = BillboardMode.Particles,
        AlbedoTexture = sprite,
    };

    private static ParticleEffect3D Flames(Texture2D sprite) => new()
    {
        Amount = 48,
        Lifetime = 0.9f,
        Preprocess = 2f,
        DrawPass1 = new QuadMesh { Size = new Vector2(1f, 1.3f) },
        MaterialOverride = Additive(sprite),
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.18f, 0.04f, 0.18f),
            Direction = Vector3.UnitY,
            Spread = 12f,
            InitialVelocityMin = 0.5f,
            InitialVelocityMax = 0.9f,
            Gravity = new Vector3(0, 0.9f, 0), // hot air rises
            AngleMin = -30f,
            AngleMax = 30f,
            AngularVelocityMin = -60f,
            AngularVelocityMax = 60f,
            ScaleMin = 0.3f,
            ScaleMax = 0.45f,
            ScaleCurve = new Curve { Offsets = [0f, 0.25f, 1f], Values = [0.6f, 1f, 0.15f] },
            Color = new Vector4(1.6f, 1.35f, 1.2f, 1f), // above 1: HDR, for the glow
            ColorRamp = Ramp([0f, 0.45f, 1f], new Vector4(1f, 0.9f, 0.55f, 0.9f), new Vector4(1f, 0.5f, 0.12f, 0.7f), new Vector4(0.6f, 0.1f, 0.02f, 0f)),
            HueVariationMin = -0.02f,
            HueVariationMax = 0.02f,
        },
    };

    private static ParticleProcessMaterial Spark(float speed, float spread) => new()
    {
        EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Sphere,
        EmissionSphereRadius = 0.15f,
        Direction = Vector3.UnitY,
        Spread = spread,
        InitialVelocityMin = speed,
        InitialVelocityMax = speed * 1.8f,
        Gravity = new Vector3(0, 0.2f, 0),
        DampingMin = 0.3f,
        DampingMax = 0.6f,
        TurbulenceEnabled = true,
        TurbulenceNoiseScale = 0.6f,
        TurbulenceInfluenceMin = 0.03f,
        TurbulenceInfluenceMax = 0.08f,
        Color = new Vector4(3f, 1.4f, 0.5f, 1f),
        ColorRamp = Ramp([0f, 0.7f, 1f], Vector4.One, new Vector4(1f, 0.6f, 0.4f, 1f), new Vector4(1f, 0.3f, 0.2f, 0f)),
        ParticleFlagAlignY = true, // streaks along their velocity
    };

    private static ParticleEffect3D Embers() => new()
    {
        Amount = 24,
        Lifetime = 1.6f,
        Preprocess = 2f,
        DrawPass1 = new QuadMesh { Size = new Vector2(0.025f, 0.09f) },
        MaterialOverride = Additive(null),
        ProcessMaterial = Spark(1f, 25f),
    };

    /// <summary>A one-shot burst (<see cref="Bursting"/>): every spark at once, flung wide.</summary>
    private static ParticleEffect3D Sparks() => new()
    {
        Amount = 80,
        Lifetime = 1.4f,
        OneShot = true,
        Explosiveness = 1f,
        DrawPass1 = new QuadMesh { Size = new Vector2(0.03f, 0.12f) },
        MaterialOverride = Additive(null),
        ProcessMaterial = Spark(2.5f, 70f),
    };

    private static ParticleEffect3D Smoke(Texture2D sprite) => new()
    {
        Amount = 24,
        Lifetime = 3f,
        Preprocess = 4f,
        DrawOrder = GpuParticles3D.DrawOrderEnum.ViewDepth,
        MaterialOverride = new StandardMaterial3D
        {
            ShadingMode = ShadingMode.BlinnPhong,
            Transparency = AlphaMode.Blend,
            VertexColorUseAsAlbedo = true,
            BillboardMode = BillboardMode.Particles,
            AlbedoTexture = sprite,
        },
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.12f, 0.05f, 0.12f),
            Direction = Vector3.UnitY,
            Spread = 15f,
            InitialVelocityMin = 0.35f,
            InitialVelocityMax = 0.5f,
            Gravity = new Vector3(0.18f, 0.08f, 0), // a light breeze to +X
            DampingMin = 0.02f,
            DampingMax = 0.05f,
            AngleMax = 360f,
            AngularVelocityMin = -25f,
            AngularVelocityMax = 25f,
            ScaleMin = 0.45f,
            ScaleMax = 0.6f,
            ScaleCurve = new Curve { Offsets = [0f, 1f], Values = [0.6f, 2.2f] },
            Color = new Vector4(0.8f, 0.78f, 0.76f, 1f),
            ColorRamp = Ramp([0f, 0.15f, 1f], new Vector4(1f, 1f, 1f, 0f), new Vector4(1f, 1f, 1f, 0.7f), new Vector4(1f, 1f, 1.05f, 0f)),
        },
    };

    private static ParticleEffect3D Rain() => new()
    {
        Amount = 3000,
        Lifetime = 0.8f,
        Preprocess = 1f,
        DrawOrder = GpuParticles3D.DrawOrderEnum.ViewDepth,
        VisibilityAabb = new Aabb(new Vector3(-7, -10, -7), new Vector3(7, 2, 7)),
        DrawPass1 = new QuadMesh { Size = new Vector2(0.012f, 0.35f) },
        MaterialOverride = new StandardMaterial3D
        {
            ShadingMode = ShadingMode.Unshaded,
            Transparency = AlphaMode.Blend,
            VertexColorUseAsAlbedo = true,
            BillboardMode = BillboardMode.Particles,
        },
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(6, 0.5f, 6),
            Direction = new Vector3(0.1f, -1, 0),
            Spread = 2f,
            InitialVelocityMin = 8f,
            InitialVelocityMax = 10f,
            Gravity = ParticleProcessMaterial.DefaultGravity3D,
            Color = new Vector4(0.6f, 0.65f, 0.8f, 0.35f),
            ParticleFlagAlignY = true,
        },
    };
}
