using System.Runtime.CompilerServices;

namespace MainframeEngine.Tests.Rendering;

/// <summary>
/// The GPU particle target's CPU side without a GPU (ADR 0303, docs/rendering/particles-3d.md#gpu-simulation): the C# twins
/// keep the layouts the Slang kernels read (<c>include/particles.slang</c>), and an emitter's queued runs drop empty runs
/// and stop at <see cref="ParticleGpuEmitter.MaxRuns"/>, and the bitonic sort's passes (<see cref="ParticleSimulator.SortPass"/>),
/// run here through a CPU copy of <c>ParticleSort.vk.comp</c>'s three modes, sort. The kernels themselves are checked
/// against the CPU target by the render tests (<c>ParticleTests</c>).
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
        Assert.Equal(GpuEmitRequest.Size, Unsafe.SizeOf<GpuEmitRequest>());
        Assert.Equal(GpuParticleView.Size, Unsafe.SizeOf<GpuParticleView>());
        Assert.Equal(16, Unsafe.SizeOf<ParticleSortPass>());
    }

    [Theory]
    [InlineData(1, 1024)]
    [InlineData(1024, 1024)]
    [InlineData(1025, 2048)]
    [InlineData(3000, 4096)]
    [InlineData(1_000_000, 1 << 20)]
    public void SortKeysArePaddedToAPowerOfTwoBlock(int amount, int count) => Assert.Equal(count, ParticleSimulator.SortCountFor(amount));

    [Theory]
    [InlineData(1024, 1)]
    [InlineData(2048, 3)]
    [InlineData(65536, 28)]
    [InlineData(1 << 20, 66)]
    public void TheSortTakesTheProposedNumberOfPasses(int count, int passes)
    {
        // docs/rendering/particles-3d.md#gpu-simulation (Sorting): L(L + 3) / 2 + 1 dispatches for L = log2(count / 1024).
        Assert.Equal(passes, ParticleSimulator.SortPassCount(count));
        Assert.Equal(ParticleSortPass.LocalSort, ParticleSimulator.SortPass(count, 0).Mode);
        if (passes > 1)
            Assert.Equal(ParticleSortPass.LocalMerge, ParticleSimulator.SortPass(count, passes - 1).Mode);
        Assert.Throws<ArgumentOutOfRangeException>(() => ParticleSimulator.SortPass(count, passes));
    }

    [Theory]
    [InlineData(1024)]
    [InlineData(2048)]
    [InlineData(8192)]
    public void TheSortPassesSortAscending(int count)
    {
        var random = new Random(count);
        var keys = new (uint Key, uint Slot)[count];
        for (var i = 0; i < count; i++)
            keys[i] = (random.Next(4) == 0 ? uint.MaxValue : (uint)random.Next(5000), (uint)i); // ties and dead keys too
        var expected = keys.Select(k => k.Key).Order().ToArray();

        for (var p = 0; p < ParticleSimulator.SortPassCount(count); p++)
            Run(keys, ParticleSimulator.SortPass(count, p));

        Assert.Equal(expected, keys.Select(k => k.Key).ToArray());
        Assert.Equal(Enumerable.Range(0, count).Select(i => (uint)i), keys.Select(k => k.Slot).Order());
    }

    // ParticleSort.vk.comp, one pass, its groups and threads one after another (a block's threads only meet at barriers).
    private static void Run((uint Key, uint Slot)[] keys, ParticleSortPass pass)
    {
        const uint block = 1024;
        if (pass.Mode == ParticleSortPass.Global)
        {
            for (var t = 0u; t < pass.Count / 2; t++)
            {
                var a = PairLow(t, pass.J);
                Order(ref keys[a], ref keys[a + pass.J], (a & pass.K) == 0);
            }

            return;
        }

        for (var b = 0u; b < pass.Count / block; b++)
        {
            var base_ = b * block;
            if (pass.Mode == ParticleSortPass.LocalSort)
            {
                for (var k = 2u; k <= block; k <<= 1)
                    SortBlock(keys, base_, k, k >> 1);
            }
            else
                SortBlock(keys, base_, pass.K, block / 2);
        }

        void SortBlock((uint Key, uint Slot)[] keys, uint base_, uint k, uint from)
        {
            for (var j = from; j > 0; j >>= 1)
                for (var t = 0u; t < block / 2; t++)
                {
                    var a = PairLow(t, j);
                    Order(ref keys[base_ + a], ref keys[base_ + a + j], ((base_ + a) & k) == 0);
                }
        }
    }

    private static uint PairLow(uint t, uint j)
    {
        var low = t & (j - 1);
        return ((t - low) << 1) + low;
    }

    private static void Order(ref (uint Key, uint Slot) a, ref (uint Key, uint Slot) b, bool ascending)
    {
        if (ascending ? a.Key > b.Key : a.Key < b.Key)
            (a, b) = (b, a);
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
