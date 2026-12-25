using System.Globalization;
using System.Text.Json;
using MainframeEngine.Audio;
using MainframeEngine.Cli.Sfx;
using MainframeEngine.Studio;

namespace MainframeEngine.Cli;

/// <summary>
/// <c>mfe sfx …</c>: placeholder sound effects rendered offline with SoundFlow into <c>.wav</c> files a game commits and
/// replaces with recordings later (docs/audio/audio.md#placeholder-sounds-mfe-sfx).
/// </summary>
internal static class SfxCommands
{
    public const string Usage = """
        mfe sfx — placeholder sound effects (docs/audio/audio.md#placeholder-sounds-mfe-sfx), and sounds that the engine makes while it plays

          list
                The recipes.
          render <recipe> -o <file.wav> [--seed n]
          render --all -o <folder> [--seed n]
                Render one recipe, or every recipe as <folder>/<recipe>.wav: 44.1 kHz mono 16-bit WAV. The same recipe
                and seed (default 1) always give the same file; another seed gives another take.

          fit <recording> -o <sound.mfres> [--size <m>] [--impulse <kg m/s>] [--modes <n>]
                Finds the tones of an object in the recording of a hit (.wav, .ogg, .mp3, .flac) and writes an ImpactSound that plays it at any
                force and size. --size is the largest side of what was hit (default 1), --impulse how hard it was (default 10), --modes the most
                tones (default 32). Record one hit, close, in a dead room, at an edge of an object that hangs free.
          render <sound.mfres> -o <file.wav> [--impulse <n>] [--size <m>] [--edge <0..1>] [--seed <n>]
                A hit on an ImpactSound as a file, to listen to. With --edge 1 it is the one that `fit` was given.
          render <sound.mfres> -o <file.wav> [--seconds <n>] [--set <parameter>=<value>|<from>..<to>] [--seed <n>]
                A GranularSound as a file (default 10 s), with parameters that stay or go from one value to another.

        Placeholders are stand-ins: replace them with recordings (CC0 packs, the Sonniss GDC bundle) before release.
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        var command = new CommandLine(args[1..], MfeCli.Flags);
        var json = command.Flag("--json");
        return args[0] switch
        {
            "list" => List(command, json, output),
            "fit" => Fit(command, json, output),
            "render" when command.Positionals is [var sound] && sound.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase) => RenderSound(command, json, output),
            "render" => Render(command, json, output),
            _ => throw new UsageException($"unknown sfx command '{args[0]}'"),
        };
    }

    private static int Fit(CommandLine command, bool json, TextWriter output)
    {
        var target = command.Required("--output");
        var options = new ModeFitOptions(Number(command, "--size", 1f, 0.01f, 20f), Number(command, "--impulse", 10f, 0.001f, 100000f),
            (int)Number(command, "--modes", ImpactSound.MaxModes, 1, ImpactSound.MaxModes));
        command.EnsureAllUsed();
        var recording = One(command, "fit needs a recording");
        if (!target.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase))
            throw new UsageException($"-o names a {FileExtensions.Resource} file");
        target = Path.GetFullPath(target);

        var clip = AudioClipData.Decode(recording);
        var mono = new float[clip.Frames];
        for (var i = 0; i < clip.Samples.Length; i++)
            mono[i / clip.Channels] += clip.Samples[i] / clip.Channels;
        var fit = ModeFit.Of(mono, clip.SampleRate, options);
        fit.Sound.ResourceName = Path.GetFileNameWithoutExtension(target);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        ResourceSaver.Save(fit.Sound, target);
        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["path"] = target,
                ["start"] = fit.StartSeconds,
                ["explained"] = fit.Explained,
                ["click"] = fit.Sound.Click,
                ["brightnessHz"] = fit.Sound.BrightnessHz,
                ["modes"] = fit.Sound.Modes.Select(static m => new[] { m.Frequency, m.Decay, m.Gain }),
            }));
            return 0;
        }

        var culture = CultureInfo.InvariantCulture;
        output.WriteLine(string.Create(culture, $"Wrote {target}: {fit.Sound.Modes.Count} tones have {fit.Explained * 100:0} % of the hit at {fit.StartSeconds:0.000} s; click {fit.Sound.Click:0.00}"));
        foreach (var mode in fit.Sound.Modes)
            output.WriteLine(string.Create(culture, $"  {mode.Frequency,8:0.0} Hz  {mode.Decay,6:0.000} s  {mode.Gain:0.000}"));
        if (fit.Explained < 0.7f)
            output.WriteLine("Much of the recording is no tone: listen to it with `mfe sfx render`. Noise, a room or a second hit in it, or an object that does not ring, do that.");
        return 0;
    }

    private static int RenderSound(CommandLine command, bool json, TextWriter output)
    {
        var target = Path.GetFullPath(command.Required("--output"));
        var path = One(command, "render needs one sound");
        var seed = (int)Number(command, "--seed", 1, 1, 1_000_000);
        var project = Path.GetDirectoryName(path);
        while (project is not null && !File.Exists(Path.Combine(project, ProjectSettings.FileName)))
            project = Path.GetDirectoryName(project);
        using var opened = project is null ? null : MfeProject.Open(project); // whose recordings the sound names
        float[] samples;
        switch (ResourceLoader.Load<AudioStream>(path))
        {
            case ImpactSound impact:
                var hit = new ImpactHit(Number(command, "--impulse", impact.FullImpulse, 0f, 1e6f))
                {
                    Size = Number(command, "--size", 0f, 0f, 20f),
                    Edge = Number(command, "--edge", 0.7f, 0f, 1f),
                };
                command.EnsureAllUsed();
                samples = SoundRenderer.Render(impact, hit, (uint)seed);
                break;
            case GranularSound granular:
                var seconds = Number(command, "--seconds", granular.Duration > 0f ? granular.Duration + 2f : 10f, 0.01f, 600f);
                var sweeps = command.Many("--set").ConvertAll(text => Sweep(granular, text));
                command.EnsureAllUsed();
                samples = SoundRenderer.Render(granular, seconds, sweeps, (uint)seed);
                break;
            default:
                throw new InputException($"{path} is neither an ImpactSound nor a GranularSound; other sounds are files to listen to.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        WavWriter.Write(target, samples, channels: 2, SoundRenderer.SampleRate);
        var peak = 0f;
        foreach (var sample in samples)
            peak = Math.Max(peak, Math.Abs(sample));
        var (length, peakDb) = (samples.Length / 2f / SoundRenderer.SampleRate, 20f * MathF.Log10(Math.Max(peak, 1e-6f)));
        if (json)
            output.WriteLine(JsonSerializer.Serialize(new Dictionary<string, object> { ["path"] = target, ["seconds"] = length, ["peakDb"] = peakDb }));
        else
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Wrote {target}: {length:0.00} s, peak {peakDb:0.0} dB"));
        return 0;
    }

    private static string One(CommandLine command, string otherwise)
    {
        if (command.Positionals.Count != 1)
            throw new UsageException(otherwise);
        var path = Path.GetFullPath(command.Positionals[0]);
        return File.Exists(path) ? path : throw new InputException($"there is no file {path}.");
    }

    private static float Number(CommandLine command, string name, float otherwise, float min, float max) =>
        command.Option(name) is not { } text ? otherwise
        : float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max ? value
        : throw new UsageException(string.Create(CultureInfo.InvariantCulture, $"{name} is a number from {min} to {max}, not '{text}'"));

    // speed=0.5, or speed=0..1
    private static SoundSweep Sweep(GranularSound sound, string text)
    {
        var split = text.IndexOf('=', StringComparison.Ordinal);
        var name = split < 0 ? text : text[..split];
        var ends = split < 0 ? [] : text[(split + 1)..].Split("..");
        if (sound.Parameters.TrueForAll(p => p.Name != name))
            throw new UsageException($"the sound has no parameter '{name}'; it has {(sound.Parameters.Count == 0 ? "none" : string.Join(", ", sound.Parameters.Select(static p => p.Name)))}");
        if (ends.Length is not (1 or 2) || !float.TryParse(ends[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var from)
            || !float.TryParse(ends[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var to))
            throw new UsageException($"--set is {name}=<value> or {name}=<from>..<to>, not '{text}'");
        return new SoundSweep(name, from, to);
    }

    private static int List(CommandLine command, bool json, TextWriter output)
    {
        command.EnsureAllUsed();
        if (json)
        {
            output.WriteLine(JsonSerializer.Serialize(SfxRecipes.All.Select(r => new Dictionary<string, object>
            {
                ["name"] = r.Name,
                ["description"] = r.Description,
                ["seconds"] = r.Seconds,
            })));
            return 0;
        }

        foreach (var recipe in SfxRecipes.All)
            output.WriteLine($"{recipe.Name,-10} {recipe.Seconds.ToString("0.00", CultureInfo.InvariantCulture)} s  {recipe.Description}");
        return 0;
    }

    private static int Render(CommandLine command, bool json, TextWriter output)
    {
        var all = command.Flag("--all");
        var target = Path.GetFullPath(command.Required("--output"));
        var seedText = command.Option("--seed");
        var seed = 1;
        if (seedText is not null && !int.TryParse(seedText, NumberStyles.Integer, CultureInfo.InvariantCulture, out seed))
            throw new UsageException($"--seed must be a whole number, not '{seedText}'");
        command.EnsureAllUsed();

        List<(SfxRecipe Recipe, string Path)> jobs;
        if (all)
        {
            if (command.Positionals.Count != 0)
                throw new UsageException("render --all takes no recipe name");
            jobs = [.. SfxRecipes.All.Select(r => (r, Path.Combine(target, r.Name + ".wav")))];
        }
        else
        {
            if (command.Positionals.Count != 1)
                throw new UsageException("render needs one recipe name, or --all");
            var name = command.Positionals[0];
            var recipe = SfxRecipes.Find(name)
                         ?? throw new UsageException($"unknown recipe '{name}'; 'mfe sfx list' shows them");
            jobs = [(recipe, target)];
        }

        foreach (var (recipe, path) in jobs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            WavWriter.Write(path, SfxRenderer.Render(recipe, seed), channels: 1, SfxRenderer.SampleRate);
        }

        if (json)
            output.WriteLine(JsonSerializer.Serialize(jobs.Select(j => new Dictionary<string, object> { ["recipe"] = j.Recipe.Name, ["path"] = j.Path })));
        else
        {
            foreach (var (recipe, path) in jobs)
                output.WriteLine($"Wrote {path} ({recipe.Name}, seed {seed})");
        }

        return 0;
    }
}
