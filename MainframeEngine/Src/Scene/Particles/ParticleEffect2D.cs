using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The settings of a 2D particle emitter as a resource: what a <see cref="GpuParticles2D"/> has in its own properties, for the entities that share it through a
/// <see cref="Ecs.ParticleEmitter2D"/> (docs/2d/sprites-of-entities.md#particles). <see cref="From"/> takes them from a node.
/// </summary>
[EditorIcon("sparkles")]
public sealed class ParticleEffect2D : Resource
{
    /// <summary>What a particle looks like.</summary>
    [Export] public Texture2D? Texture { get; set; }

    /// <summary>How particles start and move, in pixels with Y down.</summary>
    [Export] public ParticleProcessMaterial? ProcessMaterial { get; set; }

    /// <inheritdoc cref="GpuParticles2D.SimulationTarget"/>
    [Export] public ParticleSimulationTarget SimulationTarget { get; set; }

    /// <summary>Particles at most.</summary>
    [ExportGroup("Emission")]
    [Export(Range = "1,1000000,1")] public int Amount { get; set; } = 8;

    /// <summary>How long a particle lives, in seconds.</summary>
    [ExportGroup("Time")]
    [Export(Range = "0.01,600,0.01")] public float Lifetime { get; set; } = 1f;

    /// <summary>Emit each particle once, then stop; <see cref="Ecs.ParticleEmitter2D.Restart"/> fires again.</summary>
    [Export] public bool OneShot { get; set; }

    /// <inheritdoc cref="GpuParticles2D.Preprocess"/>
    [Export(Range = "0,600,0.01")] public float Preprocess { get; set; }

    /// <inheritdoc cref="GpuParticles2D.Explosiveness"/>
    [Export(Range = "0,1,0.01")] public float Explosiveness { get; set; }

    /// <summary>Particles move with the entity. Otherwise they stay where they were emitted.</summary>
    [ExportGroup("Drawing")]
    [Export] public bool LocalCoords { get; set; }

    /// <summary>Particles on the GPU are drawn while this, around the entity, is on the screen.</summary>
    [Export] public Rect2 VisibilityRect { get; set; } = new(new Vector2(-100, -100), new Vector2(200, 200));

    /// <summary>
    /// The settings of <paramref name="node"/>, with the same texture and material. Its amount ratio belongs to the entity (<see cref="Ecs.ParticleEmitter2D"/>).
    /// </summary>
    /// <param name="node">The node.</param>
    public static ParticleEffect2D From(GpuParticles2D node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return new ParticleEffect2D
        {
            Texture = node.Texture,
            ProcessMaterial = node.ProcessMaterial,
            SimulationTarget = node.SimulationTarget,
            Amount = node.Amount,
            Lifetime = node.Lifetime,
            OneShot = node.OneShot,
            Preprocess = node.Preprocess,
            Explosiveness = node.Explosiveness,
            LocalCoords = node.LocalCoords,
            VisibilityRect = node.VisibilityRect,
        };
    }

    /// <summary>The seed that a node with <paramref name="amount"/> particles always has.</summary>
    internal static uint SeedOf(int amount) => (uint)(Math.Max(amount, 0) * 7919 + 1);
}
