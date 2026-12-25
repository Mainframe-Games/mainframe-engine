using System.Globalization;
using MainframeEngine.RenderTests.Host;

namespace MainframeEngine.RenderTests;

/// <summary>#443 (ADR 0437): a frame recorded beside the next update is the frame that is recorded after its own.</summary>
public class PipelinedFrameTests
{
    /// <summary>
    /// Things that move, are simulated and are lit: after many frames the picture is the same to the byte, and so is the world.
    /// </summary>
    [Theory]
    [InlineData("physics", 600)]
    [InlineData("procedural-walk", 240)]
    [InlineData("particles-campfire", 120)]
    public void PipelinedFrameMatchesSerialFrame(string scene, int frames)
    {
        var serial = Render(scene, frames, pipelined: false, workers: 1);
        Assert.Equal(0, serial.OverlappedFrames);

        foreach (var workers in (int[])[0, 1, 9])
        {
            var pipelined = Render(scene, frames, pipelined: true, workers);
            Assert.True(pipelined.OverlappedFrames > frames * 9 / 10, $"only {pipelined.OverlappedFrames} of {frames} frames overlapped the next one with {workers} workers");
            Assert.True(serial.WorldHash == pipelined.WorldHash, $"another world with {workers} workers");
            var picture = ImageComparison.Compare(Png.ReadRgba8(serial.Captures.Single().Path), Png.ReadRgba8(pipelined.Captures.Single().Path));
            Assert.True(picture.MaxChannelDelta == 0, $"{picture.DifferingPercent:F3} % of the pixels differ with {workers} workers, by up to {picture.MaxChannelDelta}");
        }
    }

    /// <summary>The lane's own allocations are counted with the main thread's and the workers'.</summary>
    [Fact]
    public void PipelinedFramesAllocateNothing()
    {
        const int warmup = 120, measured = 240;
        var result = HostRunner.RunWithEnvironment(Pipelined(true, 2), "physics", Output("pipelined-alloc"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.OverlappedFrames > result.MeasuredFrames, $"only {result.OverlappedFrames} frames overlapped the next one");
        Gates.AssertAllocationWindow(result, measured);
        Assert.True(result.AllocatedBytes == 0, $"{result.AllocatedBytes} bytes over {result.MeasuredFrames} frames:\n{string.Join("\n", result.AllocatingFrames)}");
        Gates.AssertValidationClean(result);
    }

    /// <summary>A game's host, with the servers and the HUD that every game has: nothing of the engine's own may wait before the game's systems have run.</summary>
    [Fact]
    public void TheEngineLeavesTheUpdateToTheGame()
    {
        const int warmup = 120, measured = 120;
        var result = HostRunner.RunWithEnvironment(Pipelined(true, 2), "gamehost", Output("pipelined-gamehost"), "--alloc", $"{warmup}:{measured}", "--hidden");

        Assert.True(result.OverlappedFrames > result.MeasuredFrames, $"only {result.OverlappedFrames} frames overlapped the next one");
        Assert.True(result.EarlyJoins < 10, $"{result.EarlyJoins} of {result.OverlappedFrames} updates waited for the recording before their end"); // some while it starts
        Gates.AssertValidationClean(result);
    }

    private static HostResult Render(string scene, int frame, bool pipelined, int workers)
    {
        var result = HostRunner.RunWithEnvironment(Pipelined(pipelined, workers), scene, Output($"pipelined-{scene}-{(pipelined ? workers.ToString(CultureInfo.InvariantCulture) : "serial")}"),
            ["--capture", frame.ToString(CultureInfo.InvariantCulture), "--hidden"]);
        Assert.True(result.SceneCheckFailures.Count == 0, string.Join("\n", result.SceneCheckFailures));
        Gates.AssertValidationClean(result);
        return result;
    }

    private static Dictionary<string, string> Pipelined(bool on, int workers) => new()
    {
        ["RENDER_PIPELINED"] = on ? "1" : "0", // both read by RenderTestGame
        ["RENDER_JOB_WORKERS"] = workers.ToString(CultureInfo.InvariantCulture),
    };

    private static string Output(string name) => Path.Combine(RenderTestEnvironment.ArtifactsDirectory, name);
}
