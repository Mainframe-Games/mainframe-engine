using MainframeEngine.Cli;
using MainframeEngine.Cli.Sfx;

namespace MainframeEngine.Tests.Audio;

/// <summary><c>mfe sfx</c>: placeholder sounds rendered with SoundFlow into WAV files (docs/design/audio.md#placeholder-sounds-mfe-sfx).</summary>
public sealed class MfeSfxTests : IDisposable
{
    private readonly string _scratch = Directory.CreateTempSubdirectory("mf-mfe-sfx").FullName;
    private readonly StringWriter _output = new();
    private readonly StringWriter _error = new();

    public void Dispose() => Directory.Delete(_scratch, recursive: true);

    private int Run(params string[] args) => MfeCli.Run(args, _output, _error);

    [Fact]
    public void RenderIsDeterministicForASeed()
    {
        var first = Path.Combine(_scratch, "a", "coin.wav");
        var second = Path.Combine(_scratch, "b", "coin.wav");
        Assert.Equal(0, Run("sfx", "render", "coin", "-o", first, "--seed", "7"));
        Assert.Equal(0, Run("sfx", "render", "coin", "-o", second, "--seed", "7"));

        var bytes = File.ReadAllBytes(first);
        Assert.Equal(bytes, File.ReadAllBytes(second));
        var (rate, channels, seconds) = ReadHeader(bytes);
        Assert.Equal(44100, rate);
        Assert.Equal(1, channels);
        Assert.InRange(seconds, 0.05, 2.0);

        Assert.Equal(0, Run("sfx", "render", "coin", "-o", second, "--seed", "8"));
        Assert.NotEqual(bytes, File.ReadAllBytes(second)); // another seed, another take
    }

    [Fact]
    public void RenderAllWritesEveryRecipe()
    {
        Assert.Equal(0, Run("sfx", "render", "--all", "-o", _scratch));
        foreach (var recipe in SfxRecipes.All)
        {
            var path = Path.Combine(_scratch, recipe.Name + ".wav");
            Assert.True(File.Exists(path), path);
            var samples = SfxRenderer.Render(recipe, seed: 1);
            var peak = samples.Max(MathF.Abs);
            Assert.InRange(peak, 0.2f, 1.5f); // audible, and a placeholder is not a clipping mess
            Assert.True(MathF.Abs(samples[^1]) < 0.01f, $"{recipe.Name} ends with a click");
        }

        var listed = new StringWriter();
        Assert.Equal(0, MfeCli.Run(["sfx", "list"], listed, _error));
        Assert.All(SfxRecipes.All, recipe => Assert.Contains(recipe.Name, listed.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public void UnknownRecipeFails()
    {
        Assert.Equal(2, Run("sfx", "render", "nope", "-o", Path.Combine(_scratch, "nope.wav")));
        Assert.Contains("unknown recipe 'nope'", _error.ToString(), StringComparison.Ordinal);
        Assert.Contains("mfe sfx list", _error.ToString(), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_scratch, "nope.wav")));
    }

    private static (int Rate, int Channels, double Seconds) ReadHeader(byte[] wav)
    {
        Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", System.Text.Encoding.ASCII.GetString(wav, 8, 4));
        int channels = BitConverter.ToInt16(wav, 22), rate = BitConverter.ToInt32(wav, 24), bits = BitConverter.ToInt16(wav, 34);
        var dataBytes = BitConverter.ToInt32(wav, 40);
        return (rate, channels, dataBytes / (double)(rate * channels * bits / 8));
    }
}
