using System.Numerics;
using MainframeEngine;
using MainframeEngine.Ecs;

namespace Beach;

/// <summary>Drops tree trunks into the surf in front of a <see cref="CoastWalk"/>. The water of the engine carries them (<see cref="Floating3D"/>) and gives way to them.</summary>
[Component]
public struct Driftwood()
{
    /// <summary>How many.</summary>
    [Export] public int Count = 5;

    /// <summary>The first one lies this far out from the waterline, in metres.</summary>
    [Export] public float Out = 7f;

    /// <summary>The first one falls from this high, in metres.</summary>
    [Export] public float Height = 6f;

    /// <summary>Seconds until they fall, so that the terrain is there.</summary>
    [Export] public float Wait = 0.1f;

    /// <summary>Checks that they float and splash. For the scenarios.</summary>
    [Export] public bool Trial;

    /// <summary>Seconds so far.</summary>
    public float Seconds;

    /// <summary>They are there.</summary>
    public bool Fallen;
}

/// <summary>What the trunks and their splashes are drawn with, and how many there were.</summary>
public sealed class DriftwoodStore
{
    private const float Density = 740f; // kg/m³, of wet wood

    private readonly ShaderMaterial _bark = new() { Shader = ResourceLoader.Load<Shader>("Assets/Shaders/flotsam.slang") };
    private readonly ParticleEffect3D _drops = Drops();
    private readonly ParticleEffect3D _mist = Mist();

    public DriftwoodStore() => _bark.SetShaderParameter("bark", new Vector3(0.55f, 0.47f, 0.38f));

    public int Splashes { get; private set; }

    public float Hardest { get; private set; }

    public void Drop(World world, in Driftwood wood, in CoastWalk walk, Terrains terrains)
    {
        for (var i = 0; i < wood.Count; i++)
        {
            var (radius, length) = (0.34f - 0.04f * i, 8f - 1.1f * i);
            var at = CoastSystems.Waterline(walk, terrains, -0.05f - i * 0.06f, out var outwards) + outwards * (wood.Out + i * 3.5f);
            var along = Vector3.Normalize(Vector3.Cross(outwards, Vector3.UnitY) + outwards * (0.3f * i - 0.4f));
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(along.X, along.Z)) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2f + (i == 0 ? 0.35f : 0.1f));
            var mass = Density * MathF.PI * radius * radius * length;
            var body = new Body3D(mass) { Friction = 0.7f, AngularDamping = 0.3f };
            var trunk = world.Spawn(new LocalTransform(at + Vector3.UnitY * (i == 0 ? wood.Height : 1f + i), turn), default(GlobalTransform), body,
                new Collider3D(new CylinderShape3D { Radius = radius * 0.92f, Height = length }), default(BodyVelocity3D));
            world.Add(trunk, new Floating3D(Vector3.UnitY * (-length / 2f), Vector3.UnitY * (length / 2f), radius));
            world.Add(trunk, new MeshInstance(ResourceHandle.Of<Mesh>(Flotsam.Log(radius, length, i)), ResourceHandle.Of<Material>(_bark)));
            if (i == 0)
                Warm(world, at);
        }
    }

    public void Splash(World world, in WaterEntered entered)
    {
        Splashes++;
        Hardest = MathF.Max(Hardest, entered.Impulse);
        // Along the trunk, for it falls in with all of its length.
        var trunk = world.Read<LocalTransform>(entered.Body);
        var along = Vector3.Transform(Vector3.UnitY, trunk.Rotation);
        var place = new LocalTransform(trunk.Translation with { Y = entered.Position.Y }, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Atan2(along.X, along.Z)));
        var size = Math.Clamp(entered.Impulse / 6000f, 0.1f, 1f);
        Spray(world, place, size);
    }

    // Emitters build what they need when they are first drawn. A few drops do it while the scene comes up, and the first splash does not wait for it.
    private void Warm(World world, Vector3 place) => Spray(world, new LocalTransform(place), 0.005f);

    private void Spray(World world, in LocalTransform place, float size)
    {
        world.Add(world.Spawn(place), new ParticleEmitter3D(ResourceHandle.Of(_drops)) { AmountRatio = size });
        world.Add(world.Spawn(place), new ParticleEmitter3D(ResourceHandle.Of(_mist)) { AmountRatio = size });
    }

    private static ParticleEffect3D Drops() => new()
    {
        Amount = 1800,
        Lifetime = 1.3f,
        OneShot = true,
        Explosiveness = 0.75f,
        FixedFps = 0,
        VisibilityAabb = new Aabb(new Vector3(-8f), new Vector3(8f)),
        DrawPass1 = new QuadMesh { Size = new Vector2(0.045f, 0.2f) },
        MaterialOverride = Water(0.6f),
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.55f, 0.05f, 3.6f),
            Direction = Vector3.UnitY,
            Spread = 32f,
            InitialVelocityMin = 1.5f,
            InitialVelocityMax = 7.5f,
            Gravity = new Vector3(0f, -9.81f, 0f),
            DampingMin = 0.2f,
            DampingMax = 0.8f,
            ScaleMin = 0.3f,
            ScaleMax = 1f,
            LifetimeRandomness = 0.4f,
            ParticleFlagAlignY = true,
        },
    };

    private static ParticleEffect3D Mist() => new()
    {
        Amount = 220,
        Lifetime = 1.1f,
        OneShot = true,
        Explosiveness = 0.7f,
        FixedFps = 0,
        VisibilityAabb = new Aabb(new Vector3(-8f), new Vector3(8f)),
        DrawPass1 = new QuadMesh { Size = new Vector2(1.5f, 1.5f) },
        MaterialOverride = Water(0.05f),
        ProcessMaterial = new ParticleProcessMaterial
        {
            EmissionShape = ParticleProcessMaterial.EmissionShapeEnum.Box,
            EmissionBoxExtents = new Vector3(0.7f, 0.1f, 3.6f),
            Direction = Vector3.UnitY,
            Spread = 28f,
            InitialVelocityMin = 1f,
            InitialVelocityMax = 4.5f,
            Gravity = new Vector3(0f, -6f, 0f),
            DampingMin = 0.5f,
            DampingMax = 1.5f,
            AngleMin = 0f,
            AngleMax = 360f,
            ScaleMin = 0.25f,
            ScaleMax = 1.3f,
            LifetimeRandomness = 0.4f,
        },
    };

    private static StandardMaterial3D Water(float opacity) => new()
    {
        ShadingMode = ShadingMode.Unshaded, // drops let the sun through: lit as a surface they are black against it
        AlbedoColor = System.Drawing.Color.FromArgb((int)(opacity * 255f), 235, 243, 247),
        AlbedoTexture = Dot(),
        Transparency = AlphaMode.Blend,
        BillboardMode = BillboardMode.Particles,
    };

    // A round spot with a soft edge.
    private static GradientTexture2D Dot() => new()
    {
        Width = 64,
        Height = 64,
        Fill = GradientTexture2D.FillEnum.Radial,
        FillFrom = new Vector2(0.5f, 0.5f),
        FillTo = new Vector2(1f, 0.5f),
        Gradient = new Gradient { Offsets = [0f, 0.45f, 1f], Colors = [Vector4.One, new Vector4(1f, 1f, 1f, 0.6f), new Vector4(1f, 1f, 1f, 0f)] },
    };
}

public static partial class DriftwoodSystems
{
    [System]
    private static void Drop(World world, Res<ScheduleTime> time)
    {
        var entities = world.Resource<SceneEntities>();
        var (camera, entity) = (entities.Find("camera"), entities.Find("driftwood"));
        ref var wood = ref world.Get<Driftwood>(entity);
        wood.Seconds += (float)time.Value.Delta;
        if (!wood.Fallen && wood.Seconds >= wood.Wait)
        {
            wood.Fallen = true;
            var (settings, walk) = (wood, world.Get<CoastWalk>(camera));
            world.Resource<DriftwoodStore>().Drop(world, settings, walk, world.Resource<Terrains>());
        }
    }

    [System]
    private static void Splash(World world, EventReader<WaterEntered> entered)
    {
        foreach (ref readonly var one in entered.Span)
            world.Resource<DriftwoodStore>().Splash(world, one);
    }

    // A splash that is over goes.
    [System]
    private static void Clear(Entity entity, in ParticleEmitter3D emitter, Commands commands)
    {
        if (emitter.Finished)
            commands.Despawn(entity);
    }

    // For the scenario, once the waves have had them for a while.
    [System]
    private static void Watch(World world)
    {
        var wood = world.Get<Driftwood>(world.Resource<SceneEntities>().Find("driftwood"));
        if (!wood.Trial || !wood.Fallen)
            return;
        var store = world.Resource<DriftwoodStore>();
        var (afloat, lost) = (0, 0);
        foreach (var chunk in world.Query<Floating3D, LocalTransform>())
        {
            var floating = chunk.ReadColumn<Floating3D>();
            var places = chunk.ReadColumn<LocalTransform>();
            for (var i = 0; i < places.Length; i++)
            {
                afloat += floating[i].Submerged > 0.2f ? 1 : 0;
                lost += float.IsFinite(places[i].Translation.Y) && places[i].Translation.Y > -2f ? 0 : 1;
            }
        }

        RunReport.Value("trunks in the water", afloat);
        RunReport.Value("splashes", store.Splashes);
        RunReport.Value("hardest splash, in kg m/s", store.Hardest);
        if (wood.Seconds < wood.Wait + 4f)
            return;
        RunReport.Check("the trunks float", afloat > 0 && lost == 0);
        RunReport.Check("they splash as they fall in", store.Splashes >= wood.Count && store.Hardest > 5000f);
    }
}
