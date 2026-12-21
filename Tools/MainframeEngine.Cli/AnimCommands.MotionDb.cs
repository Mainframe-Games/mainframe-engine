namespace MainframeEngine.Cli;

/// <summary><c>mfe anim motiondb build|describe</c> (G1g.4): a <see cref="MotionDatabase"/> from a model's clips, and what one holds.</summary>
internal static partial class AnimCommands
{
    private static int MotionDb(MfeProject project, CommandLine command, bool json, TextWriter output) =>
        Positional(command, 0, "build or describe") switch
        {
            "build" => MotionDbBuild(project, command, json, output),
            "describe" => MotionDbDescribe(command, json, output),
            var other => throw new UsageException($"unknown motiondb command '{other}' (build, describe)"),
        };

    private static int MotionDbBuild(MfeProject project, CommandLine command, bool json, TextWriter output)
    {
        if (command.Positionals.Count < 2)
            throw new UsageException("at least one <library>[:clip,clip…] is required");
        var outputPath = MfeProject.ProjectPath(command.Option("--output") ?? throw new UsageException("-o <database.mfres> is required"));
        if (!outputPath.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase))
            throw new UsageException($"-o must name a {FileExtensions.Resource} file");
        var model = LoadModel(project, command.Option("--model") ?? throw new UsageException("--model <model> is required"));
        var tag = command.Option("--tag");
        var credit = command.Option("--credit") ?? string.Empty;
        var mirror = command.Flag("--mirror");
        var tolerances = Tolerances(command);
        command.EnsureAllUsed();

        var rig = model.Rig();
        var builder = new MotionDatabaseBuilder(rig, model.SkeletonPath);
        var options = new AnimationCheckOptions { Root = PoseRootMode.Motion, Tolerances = tolerances, Gravity = project.Gravity };
        var added = new List<MotionClip>();
        var skipped = new List<string>();
        foreach (var input in command.Positionals.Skip(1))
        {
            var colon = input.LastIndexOf(':');
            var library = MfeProject.ProjectPath(colon > 0 ? input[..colon] : input);
            if (!ResourceLoader.Exists(library))
                throw new InputException($"{library} does not exist.");
            var all = ResourceLoader.Load<AnimationLibrary>(library).Animations;
            IEnumerable<Animation> clips = all;
            if (colon > 0)
            {
                var names = input[(colon + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                clips = names.Select(n => all.Find(a => a.ResourceName == n) ?? throw new InputException($"{library} has no clip '{n}'."));
            }

            foreach (var clip in clips)
            {
                // A clip the checks find errors in (flips, spikes) would teach the search a pop: left out, and said so.
                var report = AnimationChecks.Run(clip, rig, model.SkeletonPath, options);
                if (report.HasErrors)
                {
                    skipped.Add($"{library}:{clip.ResourceName} ({report.Errors} check errors)");
                    continue;
                }

                added.Add(builder.Add(clip, tag));
                if (mirror)
                    added.Add(builder.Add(clip, tag, mirror: true));
            }
        }

        if (added.Count == 0)
            throw new InputException("No clip passed the checks; nothing was built.");
        var database = builder.Build(credit);
        database.Save(outputPath);
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("database", outputPath);
                w.WriteString("dataFile", database.DataFile);
                WriteDatabase(w, database);
                WriteStrings(w, "skipped", skipped);
            });
        }
        else
        {
            output.WriteLine($"Built {outputPath} (+ {database.DataFile}): {database.FrameCount} frames from {added.Count} clips.");
            foreach (var s in skipped)
                output.WriteLine($"Skipped: {s}");
        }

        return skipped.Count > 0 ? 1 : 0;
    }

    private static int MotionDbDescribe(CommandLine command, bool json, TextWriter output)
    {
        var path = MfeProject.ProjectPath(Positional(command, 1, "<database.mfres>"));
        NoMorePositionals(command, 2);
        command.EnsureAllUsed();
        if (!ResourceLoader.Exists(path))
            throw new InputException($"{path} does not exist.");
        var database = ResourceLoader.Load<MotionDatabase>(path);
        if (database.FrameCount == 0)
            throw new InputException($"{path}: its frames ({database.DataFile}) cannot be read.");
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("database", path);
                WriteDatabase(w, database);
            });
            return 0;
        }

        var seconds = database.FrameCount / database.FrameRate;
        output.WriteLine($"{path}: {database.FrameCount} frames ({F(seconds, "0.0")} s at {F(database.FrameRate)} fps), {database.Clips.Count} clips, " +
                         $"{F(DataBytes(database) / 1024f, "0.0")} KB of frames.");
        if (database.Credit.Length > 0)
            output.WriteLine($"Credit: {database.Credit}");
        var w = database.Weights;
        output.WriteLine($"Weights: trajectory {F(w.Trajectory)}, facing {F(w.Facing)}, foot position {F(w.FootPosition)}, " +
                         $"foot velocity {F(w.FootVelocity)}, hip velocity {F(w.HipVelocity)}.");
        foreach (var clip in database.Clips)
            output.WriteLine($"  {clip.Name}  [{clip.Tag}]  frames {clip.Start}–{clip.Start + clip.Count - 1} ({F(clip.Count / database.FrameRate, "0.00")} s)");
        return 0;
    }

    private static long DataBytes(MotionDatabase database) => database.ToBytes().LongLength;

    private static void WriteDatabase(System.Text.Json.Utf8JsonWriter w, MotionDatabase database)
    {
        w.WriteNumber("frames", database.FrameCount);
        w.WriteNumber("frameRate", database.FrameRate);
        w.WriteNumber("bytes", DataBytes(database));
        w.WriteString("credit", database.Credit);
        w.WriteStartArray("clips");
        foreach (var clip in database.Clips)
        {
            w.WriteStartObject();
            w.WriteString("name", clip.Name);
            w.WriteString("tag", clip.Tag);
            w.WriteNumber("start", clip.Start);
            w.WriteNumber("count", clip.Count);
            w.WriteBoolean("mirrored", clip.Mirrored);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }
}
