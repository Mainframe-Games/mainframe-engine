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
            throw new UsageException("at least one <library>[:clip,clip…], <file.bvh> or <folder> is required");
        var outputPath = MfeProject.ProjectPath(command.Option("--output") ?? throw new UsageException("-o <database.mfres> is required"));
        if (!outputPath.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase))
            throw new UsageException($"-o must name a {FileExtensions.Resource} file");
        var model = LoadModel(project, command.Option("--model") ?? throw new UsageException("--model <model> is required"));
        var tag = command.Option("--tag");
        var credit = command.Option("--credit"); // 100STYLE's by default when its BVH is read
        var mirror = command.Flag("--mirror");
        var stylesOption = command.Option("--styles");
        var styles = stylesOption is null ? null : stylesOption.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var tolerances = Tolerances(command);
        command.EnsureAllUsed();

        var rig = model.Rig();
        var builder = new MotionDatabaseBuilder(rig, model.SkeletonPath);
        var options = new AnimationCheckOptions { Root = PoseRootMode.Motion, Tolerances = tolerances, Gravity = project.Gravity };
        var added = new List<MotionClip>();
        var skipped = new List<string>();
        var cuts = new List<string>();
        var xsens = false;
        foreach (var input in command.Positionals.Skip(1))
        {
            if (IsBvhInput(input))
            {
                var any = false;
                foreach (var bvhInput in BvhInputs(input, styles))
                {
                    any = true;
                    var bvh = ReadBvh(bvhInput.Path);
                    xsens |= BvhImport.IsXsens(bvh);
                    AddBvh(bvh, bvhInput, tag ?? bvhInput.Style);
                }

                if (!any)
                    throw new InputException(styles is null ? $"{input} holds no .bvh file." : $"{input} holds no .bvh file of the styles {stylesOption}.");
                continue;
            }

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
                AddChecked(clip, $"{library}:{clip.ResourceName}", tag);
        }

        if (added.Count == 0)
            throw new InputException("No clip passed the checks; nothing was built.");
        var database = builder.Build(credit ?? (xsens ? BvhImport.Credit100Style : string.Empty));
        database.Save(outputPath);
        // A one-sided style (a limp) mirrored under its own tag: the search picks either side, so the walker limps on each leg in turn.
        var oneSided = !mirror ? [] : database.Clips.Where(c => !c.Mirrored && MathF.Abs(database.StepAsymmetry(c.Start)) >= 0.05f)
            .Select(c => $"{c.Name} ({F(database.StepAsymmetry(c.Start), "+0.000;-0.000")})").ToList();
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("database", outputPath);
                w.WriteString("dataFile", database.DataFile);
                WriteDatabase(w, database);
                WriteStrings(w, "skipped", skipped);
                WriteStrings(w, "cut", cuts);
                WriteStrings(w, "oneSidedMirrored", oneSided);
            });
        }
        else
        {
            output.WriteLine($"Built {outputPath} (+ {database.DataFile}): {database.FrameCount} frames from {added.Count} clips.");
            foreach (var s in skipped)
                output.WriteLine($"Skipped: {s}");
            foreach (var c in cuts)
                output.WriteLine($"Cut (check errors): {c}");
            if (oneSided.Count > 0)
                output.WriteLine($"Warning: --mirror on clips with one-sided steps ({string.Join(", ", oneSided)}): with MatchLegs the walker limps on each leg in turn. Build such a style without --mirror.");
        }

        return skipped.Count > 0 ? 1 : 0;

        // A take minutes long: its errors (a mocap glitch, a toe through an uneven floor) are cut out with a quarter second
        // either side, and the pieces of a second or more between them kept.
        void AddBvh(BvhFile bvh, BvhInput input, string clipTag)
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(input.Path);
            var whole = BvhImport.Retarget(bvh, rig, model.SkeletonPath, name);
            var report = AnimationChecks.Run(whole, rig, model.SkeletonPath, options);
            if (!report.HasErrors)
            {
                Add(whole, clipTag);
                return;
            }

            var bad = new bool[bvh.FrameCount];
            foreach (var finding in report.Findings.Where(f => f.Severity == CheckSeverity.Error))
            {
                var from = Math.Max(0, (int)MathF.Floor((finding.From - 0.25f) * bvh.FrameRate));
                var to = Math.Min(bvh.FrameCount - 1, (int)MathF.Ceiling((finding.To + 0.25f) * bvh.FrameRate));
                Array.Fill(bad, true, from, to - from + 1);
            }

            var minimum = (int)MathF.Ceiling(bvh.FrameRate);
            for (var start = 0; start < bvh.FrameCount;)
            {
                if (bad[start])
                {
                    var end = start;
                    while (end < bvh.FrameCount && bad[end])
                        end++;
                    cuts.Add($"{input.Path} {F(start / bvh.FrameRate, "0.00")}–{F(end / bvh.FrameRate, "0.00")} s");
                    start = end;
                    continue;
                }

                var stop = start;
                while (stop < bvh.FrameCount && !bad[stop])
                    stop++;
                if (stop - start >= minimum)
                    Add(Slice(whole, start, stop - start, $"{name} {F(start / bvh.FrameRate, "0.0")}s"), clipTag);
                start = stop;
            }
        }

        void Add(Animation clip, string? clipTag)
        {
            added.Add(builder.Add(clip, clipTag));
            if (mirror)
                added.Add(builder.Add(clip, clipTag, mirror: true));
        }

        void AddChecked(Animation clip, string what, string? clipTag)
        {
            // A clip the checks find errors in (flips, spikes) would teach the search a pop: left out, and said so.
            var report = AnimationChecks.Run(clip, rig, model.SkeletonPath, options);
            if (report.HasErrors)
            {
                skipped.Add($"{what} ({report.Errors} check errors)");
                return;
            }

            Add(clip, clipTag);
        }
    }

    // Keys [start, start + count) of a clip of key-per-frame tracks (a retargeted take), from 0 s.
    private static Animation Slice(Animation whole, int start, int count, string name)
    {
        var clip = new Animation { ResourceName = name };
        foreach (var track in whole.Tracks)
        {
            var times = track.Times.AsSpan(start, count).ToArray();
            var t0 = times[0];
            for (var i = 0; i < times.Length; i++)
                times[i] -= t0;
            clip.AddTrack(track switch
            {
                Rotation3DTrack r => new Rotation3DTrack { Path = r.Path, Bone = r.Bone, Times = times, Values = r.Values.AsSpan(start, count).ToArray() },
                Position3DTrack p => new Position3DTrack { Path = p.Path, Bone = p.Bone, Times = times, Values = p.Values.AsSpan(start, count).ToArray() },
                _ => throw new InvalidOperationException($"A retargeted clip has no {track.GetType().Name}."),
            });
            clip.Length = times[^1];
        }

        return clip;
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
            output.WriteLine($"  {clip.Name}  [{clip.Tag}]  frames {clip.Start}–{clip.Start + clip.Count - 1} ({F(clip.Count / database.FrameRate, "0.00")} s)" +
                             $"  step asymmetry {F(database.StepAsymmetry(clip.Start), "+0.000;-0.000;0.000")}, length {F(database.StepLengthAsymmetry(clip.Start), "+0.000;-0.000;0.000")}");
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
            w.WriteNumber("stepAsymmetry", MathF.Round(database.StepAsymmetry(clip.Start), 3));
            w.WriteNumber("stepLengthAsymmetry", MathF.Round(database.StepLengthAsymmetry(clip.Start), 3));
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }
}
