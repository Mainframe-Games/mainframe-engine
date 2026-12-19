using System.Globalization;
using System.Text.Json;
using MainframeEngine.Audio;
using MainframeEngine.Cli.Sfx;

namespace MainframeEngine.Cli;

/// <summary>
/// <c>mfe sfx …</c>: placeholder sound effects rendered offline with SoundFlow into <c>.wav</c> files a game commits and
/// replaces with recordings later (docs/design/audio.md#placeholder-sounds-mfe-sfx).
/// </summary>
internal static class SfxCommands
{
    public const string Usage = """
        mfe sfx — placeholder sound effects rendered with SoundFlow (docs/design/audio.md#placeholder-sounds-mfe-sfx)

          list
                The recipes.
          render <recipe> -o <file.wav> [--seed n]
          render --all -o <folder> [--seed n]
                Render one recipe, or every recipe as <folder>/<recipe>.wav: 44.1 kHz mono 16-bit WAV. The same recipe
                and seed (default 1) always give the same file; another seed gives another take.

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
            "render" => Render(command, json, output),
            _ => throw new UsageException($"unknown sfx command '{args[0]}'"),
        };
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
