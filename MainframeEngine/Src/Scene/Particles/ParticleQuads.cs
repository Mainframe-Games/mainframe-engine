using System.Numerics;

namespace MainframeEngine;

/// <summary>What 2D emitters are drawn with, <see cref="GpuParticles2D"/> and those of entities: one textured quad for each particle.</summary>
internal static class ParticleQuads
{
    // VkDrawIndirectCommand: one quad per instance (the count is the GPU's). A static array: the span literal allocated.
    private static readonly uint[] s_args = [6, 0, 0, 0, 0];

    /// <summary>The state on the GPU of an emitter with <paramref name="amount"/> particles, made when there is none of that size.</summary>
    public static ParticleGpuEmitter Prepare(ParticleSimulator simulator, ParticleGpuEmitter? emitter, int amount, bool localCoords, ParticleProcessMaterial? material)
    {
        // Unsorted: slot i is instance i (a dead slot a zero-scale one), so every blend draws in slot order (#325).
        var gpu = simulator.Ensure(emitter, amount, surfaces: 1, sorted: false);
        ParticleSimulator.SetArgs(gpu, s_args);
        gpu.Canvas = true;
        gpu.CanvasFlags = (localCoords ? ParticleGpuEmitter.CanvasLocal : 0) |
            (material is { ParticleFlagDisableZ: true } m ? ParticleGpuEmitter.CanvasDisableZ | (m.ParticleFlagAlignY ? ParticleGpuEmitter.CanvasAlignY : 0) : 0);
        return gpu;
    }

    /// <summary>A place on the canvas as a row-vector 4×4 (<see cref="ParticleEmitterSettings.Emitter"/>).</summary>
    public static Matrix4x4 MatrixOf(in Transform2D t) => new(t.X.X, t.X.Y, 0f, 0f, t.Y.X, t.Y.Y, 0f, 0f, 0f, 0f, 1f, 0f, t.Origin.X, t.Origin.Y, 0f, 1f);

    /// <summary>Adds a quad for each live particle of the CPU's simulation, in slot order. Allocates only when the list grows.</summary>
    /// <param name="list">Where to.</param>
    /// <param name="texture">What a particle looks like.</param>
    /// <param name="simulation">The particles.</param>
    /// <param name="material">What they were emitted with.</param>
    /// <param name="lifetime">Of those that have none of their own.</param>
    /// <param name="toList">From the space of the particles to that of the list.</param>
    public static void Add(CanvasDrawList list, Texture2D texture, ParticleSimulation3D simulation, ParticleProcessMaterial material, float lifetime, in Transform2D toList)
    {
        if (simulation.LiveCount == 0)
            return;
        var size = new Vector2(texture.Width, texture.Height);
        var tables = simulation.Tables;
        foreach (ref readonly var p in simulation.Particles)
        {
            if (!p.Alive)
                continue;
            // Godot's process-material transform (particle_process_material.cpp): TRANSFORM[0] is the X basis.
            var velocity = new Vector2(p.Velocity.X, p.Velocity.Y);
            Vector2 x, y;
            if (material.ParticleFlagDisableZ && material.ParticleFlagAlignY && velocity.LengthSquared() > 0f)
            {
                y = Vector2.Normalize(velocity);
                x = new Vector2(y.Y, -y.X);
            }
            else if (material.ParticleFlagDisableZ)
            {
                var (sin, cos) = MathF.SinCos(p.Angle);
                (x, y) = (new Vector2(cos, -sin), new Vector2(sin, cos));
            }
            else
            {
                (x, y) = (new Vector2(MathF.Cos(p.Angle), 0f), Vector2.UnitY);   // about the Y axis, seen from the front
            }

            // The instance kernel's colour and scale: start colour × ramp at age / life, in linear light.
            var life = Math.Clamp(p.Age / (p.Life > 0f ? p.Life : lifetime), 0f, 1f);
            var scale = p.Scale * tables.SampleScale(life);
            var tint = Linear(p.Color);
            if (tables.ColorRamp is not null)
                tint *= Linear(tables.SampleColorRamp(life));
            list.DrawTransform = toList * new Transform2D(x * scale, y * scale, new Vector2(p.Position.X, p.Position.Y));
            CanvasPrimitives.TextureRect(list, texture, new Rect2(-size / 2f, size), tint, false);
        }

        list.DrawTransform = Transform2D.Identity;
    }

    private static Vector4 Linear(Vector4 c) =>
        new(ColorSpace.SrgbToLinear(c.X), ColorSpace.SrgbToLinear(c.Y), ColorSpace.SrgbToLinear(c.Z), c.W);
}
