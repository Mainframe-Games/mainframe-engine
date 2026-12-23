using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The settings of a particle emitter as a resource: what a <see cref="GpuParticles3D"/> has in its own properties, for the entities that share it through a
/// <see cref="Ecs.ParticleEmitter3D"/> (docs/rendering/particles-3d.md#emitters-as-entities). <see cref="From"/> takes them from a node.
/// </summary>
[EditorIcon("sparkles")]
public sealed class ParticleEffect3D : Resource
{
    /// <inheritdoc cref="GpuParticles3D.ProcessMaterial"/>
    [Export] public ParticleProcessMaterial? ProcessMaterial { get; set; }

    /// <inheritdoc cref="GpuParticles3D.SimulationTarget"/>
    [Export] public ParticleSimulationTarget SimulationTarget { get; set; }

    /// <inheritdoc cref="GpuParticles3D.DrawPass1"/>
    [ExportGroup("Draw passes")]
    [Export] public Mesh? DrawPass1 { get; set; }

    /// <inheritdoc cref="GpuParticles3D.MaterialOverride"/>
    [Export] public Material? MaterialOverride { get; set; }

    /// <inheritdoc cref="GpuParticles3D.DrawOrder"/>
    [Export] public GpuParticles3D.DrawOrderEnum DrawOrder { get; set; } = GpuParticles3D.DrawOrderEnum.ViewDepth;

    /// <inheritdoc cref="GpuParticles3D.Amount"/>
    [ExportGroup("Emission")]
    [Export(Range = "1,1000000,1")] public int Amount { get; set; } = 8;

    /// <inheritdoc cref="GpuParticles3D.Lifetime"/>
    [ExportGroup("Time")]
    [Export(Range = "0.01,600,0.01")] public float Lifetime { get; set; } = 1f;

    /// <summary>Emit each particle once, then stop; <see cref="Ecs.ParticleEmitter3D.Restart"/> fires again.</summary>
    [Export] public bool OneShot { get; set; }

    /// <inheritdoc cref="GpuParticles3D.Preprocess"/>
    [Export(Range = "0,600,0.01")] public float Preprocess { get; set; }

    /// <inheritdoc cref="GpuParticles3D.Explosiveness"/>
    [Export(Range = "0,1,0.01")] public float Explosiveness { get; set; }

    /// <inheritdoc cref="GpuParticles3D.Randomness"/>
    [Export(Range = "0,1,0.01")] public float Randomness { get; set; }

    /// <inheritdoc cref="GpuParticles3D.FixedFps"/>
    [Export(Range = "0,1000,1")] public int FixedFps { get; set; } = 30;

    /// <inheritdoc cref="GpuParticles3D.Interpolate"/>
    [Export] public bool Interpolate { get; set; } = true;

    /// <inheritdoc cref="GpuParticles3D.LocalCoords"/>
    [ExportGroup("Drawing")]
    [Export] public bool LocalCoords { get; set; }

    /// <inheritdoc cref="GpuParticles3D.VisibilityAabb"/>
    [Export] public Aabb VisibilityAabb { get; set; } = new(new Vector3(-4f), new Vector3(4f));

    /// <summary>
    /// The settings of <paramref name="node"/>, with the same materials and mesh. Its speed, its amount ratio and its seed belong to the entity
    /// (<see cref="Ecs.ParticleEmitter3D"/>).
    /// </summary>
    /// <param name="node">The node.</param>
    public static ParticleEffect3D From(GpuParticles3D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new ParticleEffect3D
        {
            ProcessMaterial = node.ProcessMaterial,
            SimulationTarget = node.SimulationTarget,
            DrawPass1 = node.DrawPass1,
            MaterialOverride = node.MaterialOverride,
            DrawOrder = node.DrawOrder,
            Amount = node.Amount,
            Lifetime = node.Lifetime,
            OneShot = node.OneShot,
            Preprocess = node.Preprocess,
            Explosiveness = node.Explosiveness,
            Randomness = node.Randomness,
            FixedFps = node.FixedFps,
            Interpolate = node.Interpolate,
            LocalCoords = node.LocalCoords,
            VisibilityAabb = node.VisibilityAabb,
        };
    }
}
