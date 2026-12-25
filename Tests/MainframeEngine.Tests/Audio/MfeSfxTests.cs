using MainframeEngine.Audio;
using MainframeEngine.Cli;
using MainframeEngine.Cli.Sfx;

namespace MainframeEngine.Tests.Audio;

/// <summary><c>mfe sfx</c>: placeholder sounds rendered with SoundFlow into WAV files (docs/audio/audio.md#placeholder-sounds-mfe-sfx).</summary>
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
    public void ARecordedHitBecomesAnImpactSoundThatPlaysAtAnySize()
    {
        var recording = Path.Combine(_scratch, "hit.wav");
        var rate = 48000;
        var samples = new float[rate];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = 0.4f * MathF.Exp(-6.9f * i / rate / 0.6f) * MathF.Sin(MathF.Tau * 500f * i / rate) + 0.2f * MathF.Exp(-6.9f * i / rate / 0.3f) * MathF.Sin(MathF.Tau * 1320f * i / rate);
        WavWriter.Write(recording, samples, 1, rate);
        var sound = Path.Combine(_scratch, "sounds", "pan.mfres");

        Assert.Equal(0, Run("sfx", "fit", recording, "-o", sound, "--size", "0.3", "--impulse", "2", "--modes", "2"));
        var fitted = ResourceLoader.Load<ImpactSound>(sound);
        Assert.Equal((0.3f, 0.3f, 2f), (fitted.Size, fitted.ModesSize, fitted.FullImpulse));
        Assert.Collection(fitted.Modes, m => Assert.InRange(m.Frequency, 499f, 501f), m => Assert.InRange(m.Frequency, 1318f, 1322f));

        var played = Path.Combine(_scratch, "small.wav");
        Assert.Equal(0, Run("sfx", "render", sound, "-o", played, "--size", "0.15", "--impulse", "1"));
        var (_, channels, seconds) = ReadHeader(File.ReadAllBytes(played));
        Assert.Equal(2, channels);
        Assert.InRange(seconds, 0.05, 0.6); // half as large rings half as long
        var first = File.ReadAllBytes(played);
        Assert.Equal(0, Run("sfx", "render", sound, "-o", played, "--size", "0.15", "--impulse", "1"));
        Assert.Equal(first, File.ReadAllBytes(played));
    }

    [Fact]
    public void AGranularSoundIsRenderedWhileAParameterMoves()
    {
        var recording = Path.Combine(_scratch, "noise.wav");
        var random = new Random(3);
        WavWriter.Write(recording, [.. Enumerable.Range(0, 48000).Select(_ => random.NextSingle() * 0.5f - 0.25f)], 1, 48000);
        var path = Path.Combine(_scratch, "wind.mfres");
        var sound = new GranularSound
        {
            Parameters = [new GranularParameter { Name = "speed" }],
            Layers = [new GranularLayer { Clips = [ResourceLoader.Load<AudioStream>(recording)], Density = 40, Curves = [new GranularCurve { Parameter = "speed", Points = [new(0f, -60f), new(1f, 0f)] }] }],
        };
        ResourceSaver.Save(sound, path);

        var output = Path.Combine(_scratch, "wind.wav");
        Assert.Equal(0, Run("sfx", "render", path, "-o", output, "--seconds", "2", "--set", "speed=0..1"));
        var bytes = File.ReadAllBytes(output);
        Assert.Equal(2.0, ReadHeader(bytes).Seconds, 2);
        var half = (bytes.Length - 44) / 2;
        Assert.True(Loudness(bytes.AsSpan(44 + half)) > 10 * Loudness(bytes.AsSpan(44, half)));

        Assert.Equal(2, Run("sfx", "render", path, "-o", output, "--set", "gusts=1"));
        Assert.Contains("it has speed", _error.ToString(), StringComparison.Ordinal);
    }

    private static double Loudness(ReadOnlySpan<byte> pcm)
    {
        var sum = 0.0;
        foreach (var sample in System.Runtime.InteropServices.MemoryMarshal.Cast<byte, short>(pcm))
            sum += (double)sample * sample;
        return sum / pcm.Length;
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
