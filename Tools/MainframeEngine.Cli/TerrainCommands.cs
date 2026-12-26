using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using MainframeEngine.Cli.ContactSheet;
using MainframeEngine.Cli.TerrainPreview;

namespace MainframeEngine.Cli;

/// <summary><c>mfe terrain …</c>: landscapes from a <see cref="TerrainRecipe"/> (docs/worlds/terrain-generation.md).</summary>
internal static class TerrainCommands
{
    public const string Usage = """
        mfe terrain — landscapes from a recipe (docs/worlds/terrain-generation.md)

          new <recipe.mfres> --preset <name> [--seed <n>] [--size <m>] [--spacing <m>] [--force]
                Writes a recipe to start from: alps, hills, canyon, dunes or island. --size is a side in metres (default 2048), --spacing
                the metres between two heights (default 1). More than 2048 m, in multiples of 256, is a land of many tiles
                (docs/worlds/terrain-worlds.md): the file has the recipe in it. A recipe that is there already stays, unless --force is given.
          generate <recipe.mfres> [-o <folder>] [--seed <n>] [--force]
                Makes the terrain: <folder>/terrain.mfres and its heightmap (default: a folder named like the recipe, with .terrain).
                For a land of many tiles it makes only the coarse map, <recipe>.map: the game makes the tiles. Heights and
                paint that somebody changed since are only replaced with --force. Foliage stays, and so do paint and water when the recipe makes none.
          render <recipe.mfres|terrain.mfres|preset> -o <picture.png> [--views air,foot,water,above,ridges] [--width <px>] [--seed <n>]
                One picture of the views: from the air, on foot, beside a lake or river, the map from above, and the map of ridges and gullies (recipes only).
                air, foot and water need a GPU and a display. The colours are the PreviewColor of the recipe's surfaces.

        The same recipe gives the same terrain on every machine.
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
        var project = command.Option("--project");
        return args[0] switch
        {
            "new" => New(command, project, json, output),
            "generate" => Generate(command, project, json, output),
            "render" => Render(command, project, json, output, error),
            _ => throw new UsageException($"unknown terrain command '{args[0]}'"),
        };
    }

    private static int New(CommandLine command, string? project, bool json, TextWriter output)
    {
        var preset = command.Required("--preset");
        var (seed, size, spacing) = (Seed(command), Number(command, "--size", 2048f, 16f, 16384f), Number(command, "--spacing", 1f, 0.25f, 16f));
        var force = command.Flag("--force");
        command.EnsureAllUsed();
        var path = FullPath(One(command, "new needs the path of the recipe"), project);
        if (!path.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase))
            throw new UsageException($"a recipe is a {FileExtensions.Resource} file");
        if (File.Exists(path) && !force)
            throw new InputException($"{path} is there already; --force replaces it.");
        if (size > 2048f)
            return NewWorld(path, preset, seed, (int)size, spacing, json, output);
        var recipe = Preset(preset);
        recipe.ResourceName = Path.GetFileNameWithoutExtension(path);
        recipe.Seed = seed ?? recipe.Seed;
        recipe.SizeMeters = (int)size;
        recipe.VertexSpacing = spacing;
        CheckSize(recipe);

        using var opened = OpenAround(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ResourceSaver.Save(recipe, path);
        if (json)
            WriteJson(output, w =>
            {
                w.WriteString("path", path);
                w.WriteString("preset", preset);
                w.WriteNumber("seed", recipe.Seed);
            });
        else
            output.WriteLine($"Wrote {path}: {preset}, seed {recipe.Seed}, {recipe.SizeMeters} m. `mfe terrain render` shows it, `mfe terrain generate` makes the terrain.");
        return 0;
    }

    private static int NewWorld(string path, string preset, int? seed, int size, float spacing, bool json, TextWriter output)
    {
        _ = Preset(preset); // says which there are
        var land = TerrainPresets.CreateWorld(preset, size);
        land.ResourceName = Path.GetFileNameWithoutExtension(path);
        land.Recipe!.Seed = seed ?? land.Recipe.Seed;
        land.Recipe.VertexSpacing = spacing;
        Check(land);
        using var opened = OpenAround(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ResourceSaver.Save(land, path);
        if (json)
            WriteJson(output, w =>
            {
                w.WriteString("path", path);
                w.WriteString("preset", preset);
                w.WriteNumber("seed", land.Recipe.Seed);
                w.WriteNumber("tilesPerSide", land.TilesPerSide);
            });
        else
            output.WriteLine($"Wrote {path}: {preset}, seed {land.Recipe.Seed}, {land.TilesPerSide} × {land.TilesPerSide} tiles of {land.TileMeters} m. `mfe terrain generate` makes its map, `mfe terrain render` shows it.");
        return 0;
    }

    private static int GenerateWorld(TerrainWorld land, string path, int? seed, bool json, TextWriter output)
    {
        if (seed is { } other && land.Recipe is { } recipe)
            recipe.Seed = other;
        Check(land);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        land.MakeMap();
        ResourceSaver.Save(land, path);
        land.SaveMap();
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("path", land.MapFolder);
                w.WriteString("madeFrom", land.MadeFrom);
                w.WriteNumber("seconds", clock.Elapsed.TotalSeconds);
                w.WriteNumber("rivers", land.Rivers.Count);
                w.WriteNumber("tilesPerSide", land.TilesPerSide);
            });
            return 0;
        }

        output.WriteLine($"Wrote {land.MapFolder} and the rivers in {path}.");
        output.WriteLine(Text(land, clock.Elapsed.TotalSeconds));
        return 0;
    }

    private static string Text(TerrainWorld land, double seconds) => string.Create(CultureInfo.InvariantCulture,
        $"{seconds:0.0} s · {land.SizeMeters} m, {land.TilesPerSide} × {land.TilesPerSide} tiles · {land.HeightMin:0} to {land.HeightMax:0} m · {land.Rivers.Count} rivers");

    private static void Check(TerrainWorld land)
    {
        try
        {
            land.Validate();
        }
        catch (InvalidDataException e)
        {
            throw new InputException(e.Message);
        }
    }

    private static int Generate(CommandLine command, string? project, bool json, TextWriter output)
    {
        var seed = Seed(command);
        var force = command.Flag("--force");
        var folder = command.Option("--output");
        command.EnsureAllUsed();
        var path = FullPath(One(command, "generate needs a recipe"), project);
        using var opened = OpenAround(path);
        var given = Load(path);
        if (given is TerrainWorld world)
        {
            if (folder is not null)
                throw new UsageException("the map of a land of many tiles has its place beside the file: leave out -o");
            return GenerateWorld(world, path, seed, json, output);
        }

        var recipe = given as TerrainRecipe ?? throw new InputException($"{path} is no terrain recipe.");
        recipe.Seed = seed ?? recipe.Seed;
        CheckSize(recipe);
        folder = folder is null ? Path.ChangeExtension(path, ".terrain") : FullPath(folder, project);
        var target = Path.Combine(folder, TerrainData.ResourceFileName);

        TerrainData data;
        TerrainGenerationReport report;
        if (File.Exists(target) && Load(target) is TerrainData old)
        {
            if (!force && !TerrainGenerator.IsUntouched(old))
                throw new InputException($"the heights of {target} were changed after they were generated, or never generated. Nothing was written; --force replaces them.");
            if (!force && recipe.Surfaces.Count > 0 && !TerrainGenerator.IsSurfaceUntouched(old))
                throw new InputException($"somebody painted on {target}, and the recipe has surfaces of its own. Nothing was written; --force replaces the paint, and a recipe without Surfaces keeps it.");
            if (old.SizeMeters == recipe.SizeMeters && old.VertexSpacing == recipe.VertexSpacing && old.Profile == TerrainProfile.Realistic)
            {
                data = (TerrainData)old.Duplicate();
                data.LayerFolder = folder; // its paint and foliage
                report = TerrainGenerator.Fill(recipe, data);
            }
            else if (!force && HasPaint(folder))
            {
                throw new InputException($"{target} has another size, so what is painted on it would be lost. Nothing was written; --force replaces it all.");
            }
            else
            {
                data = TerrainGenerator.Create(recipe, out report);
            }
        }
        else
        {
            data = TerrainGenerator.Create(recipe, out report);
        }

        data.ResourceName = recipe.ResourceName;
        data.SaveLayers(folder);
        ResourceSaver.Save(data, target);
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("path", target);
                w.WriteString("hash", data.GeneratedHash);
                WriteReport(w, report);
            });
            return 0;
        }

        output.WriteLine($"Wrote {target}.");
        output.WriteLine(Text(report));
        if (report.CutOff > 0)
            output.WriteLine($"{report.CutOff} points are outside the terrain's range and were cut off.");
        return 0;
    }

    private static int Render(CommandLine command, string? project, bool json, TextWriter output, TextWriter error)
    {
        var target = command.Required("--output");
        var seed = Seed(command);
        var width = (int)Number(command, "--width", 1280, 160, 3840);
        var views = command.Many("--views");
        command.EnsureAllUsed();
        var source = One(command, "render needs a recipe, a terrain or the name of a preset");
        foreach (var view in views)
            if (!TerrainPreviewSheet.Views.Contains(view))
                throw new UsageException($"unknown view '{view}'; there are {string.Join(", ", TerrainPreviewSheet.Views)}");

        var preset = TerrainPresets.Names.Contains(source);
        var path = preset ? null : FullPath(source, project);
        using var opened = path is null ? null : OpenAround(path);
        TerrainWorld? world = null;
        TerrainData? data = null;
        string? size = null;
        TerrainRecipe? recipe = null;
        TerrainGenerationReport? report = null;
        float[]? ridges = null;
        switch (path is null ? TerrainPresets.Create(source) : Load(path))
        {
            case TerrainRecipe loaded:
                recipe = loaded;
                recipe.Seed = seed ?? recipe.Seed;
                CheckSize(recipe);
                data = TerrainGenerator.Create(recipe, out var made);
                report = made;
                if (views.Count == 0 || views.Contains("ridges"))
                {
                    ridges = new float[data.VerticesPerSide * data.VerticesPerSide];
                    TerrainGenerator.Heights(recipe, data.VerticesPerSide, data.VertexSpacing, Vector2.Zero, ridges, default);
                }

                break;
            case TerrainWorld many:
                world = many;
                Check(world);
                if (views.Contains("ridges"))
                    throw new UsageException("a land of many tiles has no view 'ridges'");
                if (seed is { } other)
                    world.Recipe!.Seed = other;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                if (!world.HasMap || world.IsMapOutdated)
                    world.MakeMap(); // for the picture only: generate keeps it
                recipe = world.Recipe;
                size = Text(world, clock.Elapsed.TotalSeconds);
                break;
            case TerrainData terrain when seed is null:
                terrain.EnsureLoaded();
                data = terrain;
                if (views.Contains("ridges"))
                    throw new UsageException("only a recipe has the view 'ridges'");
                break;
            case TerrainData:
                throw new UsageException("--seed is for a recipe, not for a terrain that is made already");
            default:
                throw new InputException($"{path} is neither a terrain recipe, a terrain nor a land of many tiles.");
        }

        PreviewLand land = data is null ? new PreviewWorld(world!, new PreviewGround(world!)) : new PreviewTerrain(data, new PreviewGround(data, recipe));
        if (views.Count == 0)
            views = [.. TerrainPreviewSheet.Views.Where(v => v switch { "ridges" => ridges is not null, "water" => land.Rivers.Count > 0, _ => true })];
        target = Path.GetFullPath(target);
        var name = Path.GetFileNameWithoutExtension(path) ?? source;
        var title = recipe is null ? name : $"{name} · seed {recipe.Seed}";
        var canvas = TerrainPreviewSheet.Render(land, ridges, views, width, title, report is { } r ? Text(r) : size ?? $"{land.Size:0} m", error);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        Png.WriteRgba8(target, canvas.Width, canvas.Height, canvas.Pixels);
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("path", target);
                w.WriteNumber("width", canvas.Width);
                w.WriteNumber("height", canvas.Height);
                w.WriteStartArray("views");
                foreach (var view in views)
                    w.WriteStringValue(view);
                w.WriteEndArray();
                if (report is { } value)
                    WriteReport(w, value);
            });
            return 0;
        }

        output.WriteLine($"Wrote {target} ({canvas.Width} × {canvas.Height}): {string.Join(", ", views)}.");
        if (report is { } numbers)
            output.WriteLine(Text(numbers));
        return 0;
    }

    private static string Text(in TerrainGenerationReport r) => string.Create(CultureInfo.InvariantCulture,
        $"{r.Elapsed.TotalSeconds:0.00} s · {r.Lowest:0} to {r.Highest:0} m · {r.Flat * 100:0} % flat, {r.Steep * 100:0} % steep · {r.Pits} pits");

    private static void WriteReport(Utf8JsonWriter w, in TerrainGenerationReport report)
    {
        w.WriteNumber("seconds", report.Elapsed.TotalSeconds);
        w.WriteNumber("lowest", report.Lowest);
        w.WriteNumber("highest", report.Highest);
        w.WriteNumber("cutOff", report.CutOff);
        w.WriteNumber("pits", report.Pits);
        w.WriteNumber("flat", report.Flat);
        w.WriteNumber("steep", report.Steep);
    }

    private static TerrainRecipe Preset(string name) => TerrainPresets.Names.Contains(name)
        ? TerrainPresets.Create(name)
        : throw new UsageException($"unknown preset '{name}'; there are {string.Join(", ", TerrainPresets.Names)}");

    private static bool HasPaint(string folder) =>
        Directory.EnumerateFiles(folder, "*.png").Any(static f => Path.GetFileName(f) != TerrainData.HeightmapFile);

    // A size that the terrain cannot have is the recipe's mistake, not a crash.
    private static void CheckSize(TerrainRecipe recipe)
    {
        try
        {
            new TerrainData { SizeMeters = recipe.SizeMeters, VertexSpacing = recipe.VertexSpacing, ChunkMeters = (int)MathF.Round(64 * recipe.VertexSpacing) }.Validate();
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or InvalidDataException)
        {
            throw new InputException($"{recipe.SizeMeters} m at {recipe.VertexSpacing.ToString(CultureInfo.InvariantCulture)} m cannot be a terrain: {e.Message}");
        }
    }

    private static Resource Load(string path) =>
        File.Exists(path) ? ResourceLoader.Load(path) : throw new InputException($"there is no {path}.");

    private static string FullPath(string path, string? project) =>
        project is null ? Path.GetFullPath(path) : Path.GetFullPath(path, Path.GetFullPath(project));

    // The project the file is in, when it is in one: a recipe may name a heightmap of its assets.
    private static MfeProject? OpenAround(string path)
    {
        var folder = Path.GetDirectoryName(path);
        while (folder is not null && !File.Exists(Path.Combine(folder, ProjectSettings.FileName)))
            folder = Path.GetDirectoryName(folder);
        return folder is null ? null : MfeProject.Open(folder);
    }

    private static string One(CommandLine command, string message) =>
        command.Positionals is [var one] ? one : throw new UsageException(message);

    private static int? Seed(CommandLine command) => command.Option("--seed") is not { } text ? null
        : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seed) ? seed
        : throw new UsageException($"--seed: '{text}' is no whole number");

    private static float Number(CommandLine command, string name, float standard, float min, float max)
    {
        if (command.Option(name) is not { } text)
            return standard;
        return float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value >= min && value <= max
            ? value
            : throw new UsageException(string.Create(CultureInfo.InvariantCulture, $"{name}: '{text}' is no number from {min} to {max}"));
    }

    private static void WriteJson(TextWriter output, Action<Utf8JsonWriter> body)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            body(writer);
            writer.WriteEndObject();
        }

        output.WriteLine(Encoding.UTF8.GetString(stream.ToArray()));
    }
}
