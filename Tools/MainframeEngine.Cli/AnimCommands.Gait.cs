using System.Globalization;
using System.Numerics;
using MainframeEngine.Ecs;

namespace MainframeEngine.Cli;

/// <summary><c>mfe anim gait</c> (G1g.1): the walk of a <see cref="Walker"/> on the model, recorded into a library clip.</summary>
internal static partial class AnimCommands
{
    private const float GaitStep = 1f / 60f;

    private static int Gait(MfeProject project, CommandLine command, bool json, TextWriter output)
    {
        var modelPath = Positional(command, 0, "<model>");
        NoMorePositionals(command, 1);
        var library = MfeProject.ProjectPath(command.Option("--output") ?? throw new UsageException("-o <library> is required"));
        var styleName = command.Option("--style") ?? "walk";
        var speed = Number(command.Option("--speed"), "--speed", 0f);
        var seconds = Number(command.Option("--seconds"), "--seconds", 4f);
        if (seconds is < 0.5f or > 120f)
            throw new UsageException("--seconds must be between 0.5 and 120");
        var terrain = command.Option("--terrain") ?? "flat";
        if (terrain is not ("flat" or "slope" or "steps"))
            throw new UsageException($"--terrain must be flat, slope or steps, not '{terrain}'");
        var replace = command.Flag("--replace");
        var noLink = command.Flag("--no-link");
        var tolerances = Tolerances(command);
        GaitStyle? custom = null;
        if (styleName.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase))
        {
            custom = ResourceLoader.Load<GaitStyle>(MfeProject.ProjectPath(styleName));
            styleName = string.IsNullOrEmpty(custom.ResourceName) ? Path.GetFileNameWithoutExtension(styleName) : custom.ResourceName;
            custom.ResourceName = styleName;
        }
        else if (!Enum.TryParse<Gait>(styleName, ignoreCase: true, out _))
        {
            throw new UsageException($"--style must be walk, run, sneak, limp or a GaitStyle .mfres, not '{styleName}'");
        }

        var name = command.Option("--name") ?? styleName.ToLowerInvariant();
        command.EnsureAllUsed();

        var model = LoadModel(project, modelPath);
        var rig = model.Rig(); // throws on an incomplete map
        var clip = RecordGait(model, styleName, custom, speed, seconds, terrain, name, out var notes, out var ground);
        var written = PoseLibrary.Write(clip, library, model.Path, replace, link: !noLink, importedClips: model.ImportedClips);
        var options = new AnimationCheckOptions { Root = PoseRootMode.Motion, Tolerances = tolerances, Gravity = project.Gravity, Ground = ground };
        var report = AnimationChecks.Run(clip, rig, model.SkeletonPath, options);
        var allNotes = notes.Concat(written.Notes).ToList();
        if (json)
        {
            WriteJson(output, w =>
            {
                w.WriteString("clip", clip.ResourceName);
                w.WriteString("library", library);
                w.WriteString("model", model.Path);
                w.WriteString("style", styleName);
                w.WriteString("terrain", terrain);
                w.WriteBoolean("createdLibrary", written.CreatedLibrary);
                w.WriteBoolean("replacedClip", written.ReplacedClip);
                w.WriteBoolean("linked", written.Linked);
                WriteTracks(w, clip);
                WriteStrings(w, "notes", allNotes);
                w.WritePropertyName("checks");
                WriteReport(w, report);
            });
            return report.HasErrors ? 1 : 0;
        }

        output.WriteLine($"Recorded '{clip.ResourceName}' ({F(clip.Length)} s, {styleName} on {terrain} ground) into {library}" +
                         $"{(written.CreatedLibrary ? " (a new library)" : "")}{(written.ReplacedClip ? ", replacing the previous clip" : "")}" +
                         $"{(written.Linked ? $"; linked to {model.Path}" : "")}.");
        output.WriteLine($"Tracks: {clip.Tracks.Count}, {clip.Tracks.Sum(t => t.Times.Length)} keys (60 Hz).");
        foreach (var note in allNotes)
            output.WriteLine($"Note: {note}");
        output.Write(report.ToText());
        return report.HasErrors ? 1 : 0;
    }

    private static float Number(string? value, string option, float fallback) =>
        value is null ? fallback
        : float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number >= 0f && float.IsFinite(number)
            ? number
            : throw new UsageException($"{option}: '{value}' is not a number of 0 or more");

    /// <summary>
    /// The model on a capsule in headless physics, walked straight ahead (+Z) by a <see cref="Walker"/>: a second of warm-up, then
    /// <paramref name="seconds"/> recorded at 60 Hz with the root motion folded into the hips. <paramref name="ground"/> is
    /// the course's height in the clip's character space, for the checks.
    /// </summary>
    private static Animation RecordGait(Model model, string style, GaitStyle? custom, float speed, float seconds, string terrain, string name,
        out List<string> notes, out Func<float, float, float> ground)
    {
        notes = [];
        var servers = new ServerRegistry();
        servers.Register(new PhysicsServer3D(new PhysicsSettings3D()));
        var tree = new SceneTree(servers);
        var world = tree.World;
        try
        {
            Box(world, new Vector3(0, -0.5f, 0), new Vector3(400, 1, 400));
            Func<float, float> course = _ => 0f; // the course's height along +Z
            if (terrain == "slope")
            {
                const float start = 2f;
                var rise = MathF.Tan(10f * MathF.PI / 180f);
                Incline(world, 10f, start);
                course = z => MathF.Max(0f, z - start) * rise;
            }
            else if (terrain == "steps")
            {
                // A flight of 12 stairs (17 cm rise, 28 cm tread) up from 2 m, then level.
                const float start = 2f, rise = 0.17f, tread = 0.28f;
                const int count = 12;
                for (var i = 1; i <= count; i++)
                {
                    var from = start + (i - 1) * tread;
                    Box(world, new Vector3(0, i * rise / 2f, from + 100f), new Vector3(400, i * rise, 200));
                }

                course = z => rise * Math.Clamp(MathF.Floor((z - start) / tread) + 1f, 0f, count);
            }

            var height = MathF.Max(model.Rig().Proportions.Height, 0.5f);
            var capsule = new CapsuleShape3D { Radius = 0.17f * height, Height = height };
            var body = world.Spawn(new LocalTransform(Vector3.Zero), default(GlobalTransform), new Body3D(BodyMode.Kinematic), new Collider3D(capsule, new Vector3(0, height / 2f, 0)), default(BodyVelocity3D));
            world.Add(body, new Character3D());
            var parts = model.Scene.Spawn(world);
            foreach (var part in parts.All)
                if (world.Has<Animator>(part))
                    world.Remove<Animator>(part); // the walker has the whole pose
            var root = parts.All.ToArray().Single(part => !world.Has<Parent>(part));
            world.Set(root, LocalTransform.Identity);
            world.Add(root, new Parent(body));
            var settings = ResourceHandle.Of(new WalkerSettings { Map = model.Map, Styles = custom is null ? [] : [custom] });
            world.Add(body, new Walker(parts.All[model.SkeletonNumber]) { Settings = settings, Style = style });

            var time = new GameTime { DeltaTime = GaitStep };
            Go(30); // settle on the ground
            var rig = world.Resource<Walkers>().RigOf(body) ?? throw new InputException($"{model.Path}: the walker cannot use its skeleton (the log says why).");

            // Stand the model on the floor, not on the capsule's collision margin.
            world.Get<LocalTransform>(root).Translation = new Vector3(0, -world.Read<LocalTransform>(body).Translation.Y, 0);
            (world.Get<Walker>(body).Speed, world.Get<Walker>(body).Direction) = (speed, Vector3.UnitZ);
            Go(60);

            var recorder = new LocomotionRecorder(rig, model.SkeletonPath);
            var frames = (int)MathF.Round(seconds / GaitStep);
            var origin = rig.SpaceTransform.Origin; // the clip's character space starts here, facing +Z
            ground = (x, z) => course(origin.Z + z) - origin.Y;
            recorder.Capture(0f);
            for (var i = 1; i <= frames; i++)
            {
                Go(1);
                recorder.Capture(i * GaitStep);
            }

            var active = custom ?? GaitStyle.Create(Enum.Parse<Gait>(style, ignoreCase: true));
            if (speed > 0f && (speed < active.MinSpeed || speed > active.MaxSpeed))
                notes.Add($"{F(speed)} m/s is outside {active.ResourceName}'s range {F(active.MinSpeed)}…{F(active.MaxSpeed)} m/s.");
            ResourceHandle.Release(settings.Value!);
            return recorder.ToAnimation(name);

            void Go(int steps)
            {
                for (var i = 0; i < steps; i++)
                {
                    world.Get<BodyVelocity3D>(body).Linear.Y -= 9.81f * GaitStep; // gravity is the game's; the walker steers
                    tree.Tick(time);
                }
            }
        }
        finally
        {
            tree.Shutdown();
            servers.Dispose();
        }
    }

    /// <summary>A solid incline of <paramref name="degrees"/> rising toward +Z from the floor at z = <paramref name="start"/>.</summary>
    private static void Incline(World world, float degrees, float start)
    {
        const float length = 400f, thickness = 4f;
        var angle = degrees * MathF.PI / 180f;
        var up = new Vector3(0, MathF.Cos(angle), -MathF.Sin(angle));
        var forward = new Vector3(0, MathF.Sin(angle), MathF.Cos(angle));
        var center = new Vector3(0, 0, start) - up * (thickness / 2f) + forward * (length / 2f);
        Box(world, center, new Vector3(8, thickness, length), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -angle));
    }

    private static void Box(World world, Vector3 position, Vector3 size, Quaternion? rotation = null) =>
        world.Spawn(new LocalTransform(position, rotation ?? Quaternion.Identity), new Body3D(BodyMode.Static), new Collider3D(new BoxShape3D { Size = size }));
}
