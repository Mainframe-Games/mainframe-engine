using System.Runtime.CompilerServices;

namespace MainframeEngine.Tests.Rendering;

/// <summary>
/// The GPU particle target's CPU side without a GPU (ADR 0303, docs/design/particles-3d.md#gpu-simulation): the C# twins
/// keep the layouts the Slang kernels read (<c>include/particles.slang</c>), and an emitter's queued runs drop empty runs
/// and stop at <see cref="ParticleGpuEmitter.MaxRuns"/>. The kernels themselves are checked against the CPU target by the
/// render tests (<c>ParticleTests.GpuSimulationMatchesCpuReference</c>).
/// </summary>
public sealed class ParticleSimulatorTests
{
    [Fact]
    public void TheGpuTwinsKeepTheKernelLayouts()
    {
        Assert.Equal(GpuParticle.Size, Unsafe.SizeOf<GpuParticle>());
        Assert.Equal(8, Unsafe.SizeOf<GpuSchedule>());
        Assert.Equal(GpuParticleConstants.Size, Unsafe.SizeOf<GpuParticleConstants>());
        Assert.Equal(112, Unsafe.SizeOf<GpuParticlePush>()); // inside the 128-byte push-constant minimum
    }

    [Fact]
    public void RunsSkipEmptyOnesAndStopAtTheLimit()
    {
        var emitter = new ParticleGpuEmitter();
        emitter.AddRun(0, 1f / 30f, 0);
        emitter.AddRun(3, 0f, 0);
        Assert.Equal(0, emitter.RunCount);

        for (var i = 0; i < ParticleGpuEmitter.MaxRuns + 2; i++)
            emitter.AddRun(2, 1f / 30f, i);

        Assert.Equal(ParticleGpuEmitter.MaxRuns, emitter.RunCount);
        Assert.Equal(new ParticleRun(2, 1f / 30f, ParticleGpuEmitter.MaxRuns - 1), emitter.Runs[ParticleGpuEmitter.MaxRuns - 1]);
    }
}
