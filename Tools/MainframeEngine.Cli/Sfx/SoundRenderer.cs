using MainframeEngine.Audio;

namespace MainframeEngine.Cli.Sfx;

/// <summary>A parameter that goes from one value to another over the length of a sound.</summary>
internal readonly record struct SoundSweep(string Parameter, float From, float To);

/// <summary>Renders the sounds that the engine makes while it plays, with the sources of its voices: stereo at 48 kHz, the same for the same seed.</summary>
internal static class SoundRenderer
{
    public const int SampleRate = 48000;
    private const int Block = 480;
    private const int MaxHitSeconds = 60;

    public static float[] Render(ImpactSound sound, in ImpactHit hit, uint seed)
    {
        var program = sound.GetSource() as ImpactProgram ?? throw new InputException("the sound has no tone that can be heard.");
        var source = new ModalSource(SampleRate);
        source.Start(program, hit, seed, pitch: 1f);
        var samples = new List<float>();
        var block = new float[Block * 2];
        while (!source.Ended && samples.Count < MaxHitSeconds * SampleRate * 2)
        {
            var frames = source.Render(block, Block, 1f, 1f);
            samples.AddRange(block.AsSpan(0, frames * 2));
        }

        return [.. samples];
    }

    public static float[] Render(GranularSound sound, float seconds, List<SoundSweep> sweeps, uint seed)
    {
        var program = sound.GetSource() as GranularProgram ?? throw new InputException("the sound has no recording to play.");
        var source = new GranularSource(SampleRate);
        source.Start(program, seed, endless: false);
        var output = new float[(int)(seconds * SampleRate) * 2];
        var done = 0;
        while (done < output.Length / 2 && !source.Ended)
        {
            foreach (var (parameter, from, to) in sweeps)
                source.SetParameter(program.Parameters.IndexOf(parameter), from + (to - from) * (2f * done / output.Length));
            var frames = source.Render(output.AsSpan(done * 2, Math.Min(Block * 2, output.Length - done * 2)), Math.Min(Block, output.Length / 2 - done), 1f, 1f);
            if (frames == 0)
                break;
            done += frames;
        }

        return output[..(done * 2)];
    }
}
