using System.Numerics;

namespace MainframeEngine;

/// <summary>
/// Where a <see cref="GpuParticles3D"/> simulates (Niagara's sim target; ADR 0303). Both follow one specification: the same
/// seed gives the same particles on either.
/// </summary>
public enum ParticleSimulationTarget
{
    /// <summary>On the GPU (the default): nothing per particle runs on the CPU, and the CPU cannot read the particles.</summary>
    Gpu,

    /// <summary>
    /// On the CPU, for emitters whose particles gameplay reads (<see cref="GpuParticles3D.GetParticles"/>); also simulated
    /// under <see cref="HeadlessHost"/>. Costs CPU time per particle: keep these emitters small.
    /// </summary>
    Cpu,
}

/// <summary>One live particle as <see cref="GpuParticles3D.GetParticles"/> reports it.</summary>
/// <param name="Position">World space.</param>
/// <param name="Velocity">World space, units per second.</param>
/// <param name="Age">Seconds since it started.</param>
/// <param name="Life">Seconds it lives in all (its own with lifetime randomness or a manual emission, else the emitter's lifetime).</param>
/// <param name="Color">Straight sRGB as authored: the start colour × the colour ramp at age / life.</param>
public readonly record struct ParticleState(Vector3 Position, Vector3 Velocity, float Age, float Life, Vector4 Color);
