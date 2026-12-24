using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The settings of a 2D particle emitter as a resource: for the entities that share it through a
/// <see cref="Ecs.ParticleEmitter2D"/> (docs/2d/sprites-of-entities.md#particles).
/// </summary>
[EditorIcon("sparkles")]
public sealed class ParticleEffect2D : Resource
{
    /// <summary>What a particle looks like.</summary>
    [Export] public Texture2D? Texture { get; set; }

    /// <summary>How particles start and move, in pixels with Y down.</summary>
    [Export] public ParticleProcessMaterial? ProcessMaterial { get; set; }

    /// <summary>
    /// Where the particles simulate (ADR 0303): <see cref="ParticleSimulationTarget.Gpu"/> (the default), or
    /// <see cref="ParticleSimulationTarget.Cpu"/> for an emitter gameplay reads with <see cref="SceneTree.GetParticles"/>. Changing
    /// it on a running, emitting emitter restarts it.
    /// </summary>
    [Export] public ParticleSimulationTarget SimulationTarget { get; set; }

    /// <summary>Particles at most.</summary>
    [ExportGroup("Emission")]
    [Export(Range = "1,1000000,1")] public int Amount { get; set; } = 8;

    /// <summary>How long a particle lives, in seconds.</summary>
    [ExportGroup("Time")]
    [Export(Range = "0.01,600,0.01")] public float Lifetime { get; set; } = 1f;

    /// <summary>Emit each particle once, then stop; <see cref="Ecs.ParticleEmitter2D.Restart"/> fires again.</summary>
    [Export] public bool OneShot { get; set; }

    /// <summary>Seconds simulated at once when emission starts.</summary>
    [Export(Range = "0,600,0.01")] public float Preprocess { get; set; }

    /// <summary>0 spreads emission over the lifetime, 1 emits every particle at once (Godot's <c>explosiveness</c>).</summary>
    [Export(Range = "0,1,0.01")] public float Explosiveness { get; set; }

    /// <summary>Particles move with the entity. Otherwise they stay where they were emitted.</summary>
    [ExportGroup("Drawing")]
    [Export] public bool LocalCoords { get; set; }

    /// <summary>Particles on the GPU are drawn while this, around the entity, is on the screen.</summary>
    [Export] public Rect2 VisibilityRect { get; set; } = new(new Vector2(-100, -100), new Vector2(200, 200));

    /// <summary>The seed of an emitter with <paramref name="amount"/> particles.</summary>
    internal static uint SeedOf(int amount) => (uint)(Math.Max(amount, 0) * 7919 + 1);
}
