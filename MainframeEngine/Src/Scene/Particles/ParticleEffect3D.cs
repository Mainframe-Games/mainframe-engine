using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// The settings of a particle emitter, for the entities that share it through a <see cref="Ecs.ParticleEmitter3D"/> (docs/rendering/particles-3d.md#emitters-as-entities):
/// <see cref="Amount"/> particles, each restarting every <see cref="Lifetime"/> seconds at an even phase squeezed by <see cref="Explosiveness"/> and jittered by
/// <see cref="Randomness"/>, stepped at <see cref="FixedFps"/>. Each is a mesh with a <see cref="StandardMaterial3D"/>: lit or unshaded, opaque, cutout, mixed or additive
/// (<see cref="StandardMaterial3D.BlendMode"/>), the particle colour as albedo with <see cref="StandardMaterial3D.VertexColorUseAsAlbedo"/>, emission for HDR glow, and its
/// <see cref="StandardMaterial3D.BillboardMode"/>. Blended ones draw after the blended meshes. Particles cast no shadows and are not in the depth prepass (TAA treats them as reactive).
/// </summary>
[EditorIcon("sparkles")]
public sealed class ParticleEffect3D : Resource
{
    /// <summary>How the particles start and move; none emits nothing.</summary>
    [Export] public ParticleProcessMaterial? ProcessMaterial { get; set; }

    /// <summary>
    /// Where the particles simulate (ADR 0303): <see cref="ParticleSimulationTarget.Gpu"/> (the default), or
    /// <see cref="ParticleSimulationTarget.Cpu"/> for an emitter gameplay reads with <see cref="SceneTree.GetParticles"/>. Changing
    /// it on a running, emitting emitter restarts it.
    /// </summary>
    [Export] public ParticleSimulationTarget SimulationTarget { get; set; }

    /// <summary>The mesh drawn for every particle (Godot's <c>draw_pass_1</c>); null: a 1×1 <see cref="QuadMesh"/>.</summary>
    [ExportGroup("Draw passes")]
    [Export] public Mesh? DrawPass1 { get; set; }

    /// <summary>Replaces every draw-pass surface's material (Godot's <c>material_override</c>); a <see cref="StandardMaterial3D"/>.</summary>
    [Export] public Material? MaterialOverride { get; set; }

    /// <summary>The order the particles are drawn in.</summary>
    [Export] public ParticleDrawOrder DrawOrder { get; set; } = ParticleDrawOrder.ViewDepth;

    /// <summary>How many particles there are, each starting anew every <see cref="Lifetime"/>.</summary>
    [ExportGroup("Emission")]
    [Export(Range = "1,1000000,1")] public int Amount { get; set; } = 8;

    /// <summary>Seconds a particle lives.</summary>
    [ExportGroup("Time")]
    [Export(Range = "0.01,600,0.01")] public float Lifetime { get; set; } = 1f;

    /// <summary>Emit each particle once, then stop; <see cref="Ecs.ParticleEmitter3D.Restart"/> fires again.</summary>
    [Export] public bool OneShot { get; set; }

    /// <summary>Seconds simulated at once when emission starts (Godot's <c>preprocess</c>).</summary>
    [Export(Range = "0,600,0.01")] public float Preprocess { get; set; }

    /// <summary>0 spreads emission over the lifetime, 1 emits every particle at once (Godot's <c>explosiveness</c>).</summary>
    [Export(Range = "0,1,0.01")] public float Explosiveness { get; set; }

    /// <summary>Jitters each emission by up to one slot (Godot's <c>randomness</c>).</summary>
    [Export(Range = "0,1,0.01")] public float Randomness { get; set; }

    /// <summary>Simulation steps per second (Godot's <c>fixed_fps</c>, default 30); 0: one step per frame (at most 1/30 s each).</summary>
    [Export(Range = "0,1000,1")] public int FixedFps { get; set; } = 30;

    /// <summary>Draws particles between their last two <see cref="FixedFps"/> steps (Godot's <c>interpolate</c>).</summary>
    [Export] public bool Interpolate { get; set; } = true;

    /// <summary>Particles move with the emitter (Godot's <c>local_coords</c>); off, they stay where they were emitted in the world.</summary>
    [ExportGroup("Drawing")]
    [Export] public bool LocalCoords { get; set; }

    /// <summary>
    /// The box (emitter space) that holds every particle, for culling (Godot's <c>visibility_aabb</c>, default ±4); empty:
    /// never culled.
    /// </summary>
    [Export] public Aabb VisibilityAabb { get; set; } = new(new Vector3(-4f), new Vector3(4f));
}
