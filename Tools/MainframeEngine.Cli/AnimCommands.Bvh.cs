namespace MainframeEngine.Cli;

/// <summary>
/// <c>mfe anim bvh</c> (G1g.4d): a BVH file retargeted onto the model into a library clip, and the BVH inputs
/// <c>motiondb build</c> takes (files or folders, filtered by style).
/// </summary>
internal static partial class AnimCommands
{
    private static int Bvh(MfeProject project, CommandLine command, bool json, TextWriter output)
    {
        var path = Path.GetFullPath(Positional(command, 0, "<file.bvh>"));
        NoMorePositionals(command, 1);
        var library = MfeProject.ProjectPath(command.Option("--output") ?? throw new UsageException("-o <library> is required"));
        var model = LoadModel(project, command.Option("--model") ?? throw new UsageException("--model <model> is required"));
        var from = Number(command.Option("--from"), "--from", 0f);
        var seconds = Number(command.Option("--seconds"), "--seconds", 0f);
        var name = command.Option("--name") ?? Path.GetFileNameWithoutExtension(path);
        var replace = command.Flag("--replace");
        var noLink = command.Flag("--no-link");
        var tolerances = Tolerances(command);
        command.EnsureAllUsed();

        var bvh = ReadBvh(path);
        var first = Math.Clamp((int)MathF.Round(from * bvh.FrameRate), 0, bvh.FrameCount - 2);
        var count = seconds > 0f ? Math.Min((int)MathF.Round(seconds * bvh.FrameRate) + 1, bvh.FrameCount - first) : bvh.FrameCount - first;
        var rig = model.Rig();
        var clip = BvhImport.Retarget(bvh, rig, model.SkeletonPath, name, first, count);
        var written = PoseLibrary.Write(clip, library, model.Path, replace, link: !noLink, importedClips: model.ImportedClips);
        var options = new AnimationCheckOptions { Root = PoseRootMode.Motion, Tolerances = tolerances, Gravity = project.Gravity };
        var report = AnimationChecks.Run(clip, rig, model.SkeletonPath, options);
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("library", library);
                w.WriteString("clip", clip.ResourceName);
                w.WriteString("model", model.Path);
                w.WriteBoolean("xsens", BvhImport.IsXsens(bvh));
                w.WriteBoolean("createdLibrary", written.CreatedLibrary);
                w.WriteBoolean("replacedClip", written.ReplacedClip);
                w.WriteBoolean("linked", written.Linked);
                WriteTracks(w, clip);
                WriteStrings(w, "notes", written.Notes);
                w.WritePropertyName("checks");
                WriteReport(w, report);
            });
        }
        else
        {
            output.WriteLine($"Retargeted {Path.GetFileName(path)} ({F(clip.Length)} s of {F(bvh.FrameCount / bvh.FrameRate)} s, " +
                             $"{(BvhImport.IsXsens(bvh) ? "100STYLE's XSens skeleton" : "bones mapped by name")}) into {library} as '{clip.ResourceName}'.");
            foreach (var note in written.Notes)
                output.WriteLine($"Note: {note}");
            output.Write(report.ToText());
        }

        return report.HasErrors ? 1 : 0;
    }

    /// <summary>A BVH input of <c>motiondb build</c>: the file and its style (100STYLE's <c>Style_FW.bvh</c>: <c>Style</c>).</summary>
    private readonly record struct BvhInput(string Path, string Style);

    private static bool IsBvhInput(string input) =>
        input.EndsWith(".bvh", StringComparison.OrdinalIgnoreCase) || Directory.Exists(input); // disk-io: BVH inputs are files outside the project

    // The .bvh files an input names (a file, or every .bvh under a folder), keeping the styles asked for.
    private static IEnumerable<BvhInput> BvhInputs(string input, HashSet<string>? styles)
    {
        var full = Path.GetFullPath(input);
        IEnumerable<string> files = Directory.Exists(full) // disk-io: BVH inputs are files outside the project
            ? Directory.EnumerateFiles(full, "*.bvh", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
            : File.Exists(full) ? [full] : throw new InputException($"{full} does not exist."); // disk-io: as above
        foreach (var file in files)
        {
            var stem = System.IO.Path.GetFileNameWithoutExtension(file);
            var underscore = stem.IndexOf('_');
            var style = underscore > 0 ? stem[..underscore] : System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(file)) ?? stem;
            if (styles is null || styles.Contains(style))
                yield return new BvhInput(file, style);
        }
    }

    private static BvhFile ReadBvh(string path)
    {
        try
        {
            return BvhFile.Read(path);
        }
        catch (InvalidDataException e)
        {
            throw new InputException(e.Message);
        }
    }
}
