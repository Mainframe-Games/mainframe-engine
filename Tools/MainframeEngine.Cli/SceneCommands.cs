using MainframeEngine.Serialization;

namespace MainframeEngine.Cli;

/// <summary><c>mfe scene</c>: scenes of nodes turned into scenes of entities (docs/assets/entity-scenes.md#from-nodes).</summary>
internal static class SceneCommands
{
    public const string Usage = """
        mfe scene upgrade — turn scenes of nodes into scenes of entities (.mfscene format 3)

          mfe scene upgrade [file...]           Convert these files of the project; without any, every scene of nodes in Assets/.
          mfe scene upgrade --check [file...]   Only say what would not convert. Exit code 1 when something would not.

        A node type or a property that no component can hold is listed with its node, and then no file is written.
        Files keep their UID. Scenes within a scene are written out as entities.
        Options: --project <dir>.
        """;

    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h")
        {
            output.WriteLine(Usage);
            return args.Length == 0 ? 2 : 0;
        }

        if (args[0] != "upgrade")
            throw new UsageException($"unknown command 'scene {args[0]}'");
        var command = new CommandLine(args[1..], MfeCli.Flags);
        var check = command.Flag("--check");
        var directory = command.Option("--project");
        command.EnsureAllUsed();
        using var project = MfeProject.Open(directory);

        var assets = AssetDatabase.Current;
        var all = NodeScenes(project.Root);
        var files = command.Positionals.Count == 0 ? all : command.Positionals.Select(file => File.Exists(file) ? Path.GetFullPath(file) : assets.ToAbsolutePath(file)).Distinct().ToList();
        foreach (var file in files)
        {
            if (!File.Exists(file))
                throw new InputException($"{file} does not exist.");
            if (!all.Contains(file))
                throw new InputException($"{file} is not a scene of nodes in the project's {AssetDatabase.ContentFolder}/.");
        }

        // All are converted before one is written: they may be parts of each other.
        var converted = new List<(string Path, PackedScene Nodes, EntityScene Entities)>();
        var failed = 0;
        foreach (var file in files)
        {
            var path = assets.ToProjectPath(file);
            var nodes = ResourceLoader.Load<PackedScene>(path);
            using var root = nodes.Instantiate();
            var scene = NodeSceneConverter.Convert(root, out var problems);
            problems = [.. problems, .. UsesOf(path, nodes.Uid, all.Except(files), project)];
            if (scene is null || problems.Count > 0)
            {
                failed++;
                error.WriteLine($"{path}: {problems.Count} {(problems.Count == 1 ? "problem" : "problems")}");
                foreach (var problem in problems)
                    error.WriteLine($"  {problem}");
                continue;
            }

            converted.Add((path, nodes, scene));
        }

        if (failed > 0)
        {
            error.WriteLine($"mfe: {failed} of {files.Count} scenes cannot be converted yet.{(check ? "" : " Nothing was written.")}");
            return 1;
        }

        foreach (var (path, nodes, scene) in converted)
        {
            if (!check)
            {
                scene.Uid = nodes.Uid;
                scene.Save(path);
            }

            output.WriteLine($"{path}: {(check ? "converts" : "converted")}, {scene.Prefab.Count} entities");
        }

        if (files.Count == 0)
            output.WriteLine("No scenes of nodes.");
        return 0;
    }

    private static List<string> NodeScenes(string root)
    {
        var folder = Path.Combine(root, AssetDatabase.ContentFolder);
        if (!Directory.Exists(folder))
            return [];
        return
        [
            .. Directory.EnumerateFiles(folder, "*" + SceneFormat.SceneExtension, SearchOption.AllDirectories)
                .Where(static file => !EntityScene.IsEntityScene(File.ReadAllBytes(file)))
                .Order(StringComparer.Ordinal),
        ];
    }

    /// <summary>What still needs the scene as nodes.</summary>
    private static IEnumerable<string> UsesOf(string path, string? uid, IEnumerable<string> remaining, MfeProject project)
    {
        foreach (var other in remaining)
        {
            var text = File.ReadAllText(other);
            if (text.Contains($"\"{path}\"", StringComparison.Ordinal) || (uid is not null && text.Contains($"\"{uid}\"", StringComparison.Ordinal)))
                yield return $"is part of {AssetDatabase.Current.ToProjectPath(other)}, which holds nodes; convert both";
        }

        foreach (var autoload in project.Settings.Autoloads)
        {
            if (autoload.Scene is { } scene && (scene == path || scene == uid))
                yield return $"is the autoload '{autoload.Name}', and autoloads are nodes";
        }
    }
}
