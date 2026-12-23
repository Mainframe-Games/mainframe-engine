using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using MainframeEngine.Serialization;

namespace MainframeEngine;

/// <summary>One upgrade step of <c>project.mfproj</c>: rewrites a format-<see cref="From"/> document into format From+1.</summary>
public readonly record struct ProjectMigration(int From, Action<JsonObject> Upgrade);

/// <summary>
/// Reads and writes <c>project.mfproj</c>. The file carries a <c>format</c> number; on load, documents older than
/// <see cref="Current"/> run through <see cref="Migrations"/> one step at a time (each step edits the JSON tree), and
/// newer ones are rejected. Saving always writes the current format.
/// </summary>
public static class ProjectSettingsFormat
{
    /// <summary>The format this engine writes. Bump it and add a <see cref="ProjectMigration"/> when the layout changes.</summary>
    public const int Current = 9;

    /// <summary>The engine's upgrade steps, ordered by <see cref="ProjectMigration.From"/>.</summary>
    public static IReadOnlyList<ProjectMigration> Migrations { get; } =
    [
        // 1 → 2: the top-level "steamAppId" moved into the "steam" section (with the demo app id and start-up options).
        new(1, static root =>
        {
            if (root["steamAppId"] is not { } appId)
                return;
            root.Remove("steamAppId");
            if (root["steam"] is not JsonObject steam)
                root["steam"] = steam = new JsonObject();
            steam["appId"] ??= appId;
        }),

        // 2 → 3: the "ui" section (ADR 0181). New projects scale the UI with the screen from a 1080p reference; older
        // projects keep the size they were made with: dp = the content scale.
        new(2, static root =>
        {
            if (root["ui"] is not JsonObject ui)
                root["ui"] = ui = new JsonObject();
            ui["scaleMode"] ??= nameof(UiScalingMode.ConstantPixelSize);
        }),

        // 3 → 4: the content folder is "Assets/", no longer "Content/" (ADR 0197). Every "Content/…" path value moves;
        // the editor renames the folder itself (a game build only reads the file).
        new(3, static root => UpgradeLegacyPaths(root)),

        // 4 → 5: the "export" section (G5, ADR 0229). Nothing moves; the bump makes an older editor reject the file
        // ("Update the engine.") instead of reading it, dropping the presets it does not model and deleting them on save.
        new(4, static _ => { }),

        // 5 → 6: the project's pack key (G19 phase 3, ADR 0240), generated once; the file keeps it from its next save.
        new(5, static root => root["packKey"] ??= PackKeys.NewKey()),

        // 6 → 7: the "navigation" section (G3.10). Nothing moves; the bump makes an older editor reject the file instead of
        // dropping the section on save (as 4 → 5 did for "export").
        new(6, static _ => { }),

        // 7 → 8: the "jobs" section (#242). Nothing moves; the bump makes an older editor reject the file instead of
        // dropping the section on save.
        new(7, static _ => { }),

        // 8 → 9: 3D physics runs on Jolt (ADR 0347). The solver's iterations become Jolt's steps, in proportion to the defaults (6 → 10
        // and 4 → 2); the switches for threads and determinism go, as Jolt uses the job workers and gives the same results on any number.
        new(8, static root =>
        {
            if (root["physics"] is not JsonObject physics || physics["3d"] is not JsonObject settings)
                return;
            Rescale(settings, "solverIterations", "velocitySteps", 6, 10);
            Rescale(settings, "relaxationIterations", "positionSteps", 4, 2);
            settings.Remove("multiThreaded");
            settings.Remove("deterministic");
        }),
    ];

    private static void Rescale(JsonObject settings, string from, string to, int oldDefault, int newDefault)
    {
        if (settings[from] is JsonValue value && value.TryGetValue<int>(out var count))
            settings[to] ??= Math.Clamp(((long)count * newDefault + oldDefault - 1) / oldDefault, 1L, 256L); // the reader takes longs
        settings.Remove(from);
    }

    private static void UpgradeLegacyPaths(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var key in obj.Select(p => p.Key).ToArray())
                {
                    if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text) && IsLegacyPath(text))
                        obj[key] = ContentPaths.UpgradeLegacyPath(text);
                    else
                        UpgradeLegacyPaths(obj[key]);
                }

                break;
            case JsonArray array:
                for (var i = 0; i < array.Count; i++)
                {
                    if (array[i] is JsonValue value && value.TryGetValue<string>(out var text) && IsLegacyPath(text))
                        array[i] = ContentPaths.UpgradeLegacyPath(text);
                    else
                        UpgradeLegacyPaths(array[i]);
                }

                break;
        }
    }

    // A path under the folder ("Content/x"); a bare "Content" (e.g. a game named so) stays.
    private static bool IsLegacyPath(string text) =>
        text.Length > ContentPaths.LegacyFolderName.Length && ContentPaths.UpgradeLegacyPath(text) != text;

    /// <summary>Parses <paramref name="json"/> with the engine's migrations.</summary>
    public static ProjectSettings Parse(ReadOnlySpan<byte> json, string source) => Parse(json, source, Current, Migrations);

    /// <summary>Parses with an explicit target format and migration chain (tests and tools).</summary>
    public static ProjectSettings Parse(ReadOnlySpan<byte> json, string source, int currentFormat, IReadOnlyList<ProjectMigration> migrations)
    {
        ArgumentNullException.ThrowIfNull(migrations);
        try
        {
            return ParseCore(json, source, currentFormat, migrations);
        }
        catch (ArgumentException e)
        {
            // JsonObject materializes properties lazily and throws ArgumentException for a duplicate key; a migration
            // may throw one too. Every file problem surfaces as InvalidDataException.
            throw new InvalidDataException($"'{source}' is invalid: {e.Message}", e);
        }
    }

    private static ProjectSettings ParseCore(ReadOnlySpan<byte> json, string source, int currentFormat, IReadOnlyList<ProjectMigration> migrations)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json, documentOptions: SceneFormat.ReadOptions) as JsonObject
                   ?? throw new InvalidDataException($"'{source}' is not a JSON object.");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"'{source}' is not valid JSON: {e.Message}", e);
        }

        var reader = new Reader(source);
        var format = reader.Int(root, "format", "format", 1);
        if (format > currentFormat)
            throw new InvalidDataException($"'{source}' has project format {format}; this engine reads up to {currentFormat}. Update the engine.");
        if (format < 1)
            throw new InvalidDataException($"'{source}' has an invalid project format {format}.");
        var hadKey = root.ContainsKey("packKey");
        Upgrade(root, format, currentFormat, migrations, source);
        var settings = reader.Read(root);
        settings.PackKeyUnsaved = !hadKey && settings.PackKey is not null;
        return settings;
    }

    /// <summary>Runs the steps from <paramref name="format"/> to <paramref name="currentFormat"/> on <paramref name="root"/>.</summary>
    public static void Upgrade(JsonObject root, int format, int currentFormat, IReadOnlyList<ProjectMigration> migrations, string source)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(migrations);
        var steps = new JsonMigration[migrations.Count];
        for (var i = 0; i < steps.Length; i++)
            steps[i] = new JsonMigration(migrations[i].From, migrations[i].Upgrade);
        JsonMigrations.Upgrade(root, format, currentFormat, steps, source, "project format");
        root["format"] = currentFormat;
    }

    /// <summary>Serializes <paramref name="settings"/> (current format, only non-default values below the top level).</summary>
    public static byte[] Write(ProjectSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, SceneFormat.WriteOptions))
        {
            w.WriteStartObject();
            w.WriteNumber("format", Current);
            w.WriteString("name", settings.Name);
            w.WriteString("engineVersion", settings.EngineVersion);
            if (settings.Version.Length > 0)
                w.WriteString("version", settings.Version);
            if (settings.UserDataName is { Length: > 0 } userDataName)
                w.WriteString("userDataName", userDataName);
            if (settings.MainScene is { Length: > 0 } main)
                w.WriteString("mainScene", main);
            if (settings.Assemblies.Count > 0)
                WriteStrings(w, "assemblies", settings.Assemblies);
            if (settings.IsDemo)
                w.WriteBoolean("isDemo", true);
            WriteSteam(w, settings.Steam);
            WriteWindow(w, settings.Window);
            WritePhysics(w, settings.Physics);
            WriteInput(w, settings.Input);
            WriteAudio(w, settings.Audio);
            WriteLocalization(w, settings.Localization);
            WriteRendering(w, settings.Rendering);
            WriteUi(w, settings.Ui);
            WriteLoading(w, settings.Loading);
            WriteSaves(w, settings.Saves);
            WriteCrash(w, settings.Crash);
            WriteNavigation(w, settings.Navigation);
            WriteJobs(w, settings.Jobs);
            WriteAutoloads(w, settings.Autoloads);
            WritePlayInstances(w, settings.PlayInstances);
            WriteExport(w, settings.ExportPresets);
            if (settings.PackKey is { } packKey)
                w.WriteString("packKey", packKey);
            w.WriteEndObject();
        }

        stream.WriteByte((byte)'\n');
        return stream.ToArray();
    }

    // ----------------------------------------------------------------------------------------------------
    // Writing (sections are omitted when every value is the default)
    // ----------------------------------------------------------------------------------------------------

    private static void WriteSteam(Utf8JsonWriter w, SteamProjectSettings s)
    {
        var d = new SteamProjectSettings();
        if (s.AppId == d.AppId && s.DemoAppId == d.DemoAppId && s.DevAppIdFile == d.DevAppIdFile && s.RestartThroughSteam == d.RestartThroughSteam)
            return;
        w.WriteStartObject("steam");
        if (s.AppId != d.AppId)
            w.WriteNumber("appId", s.AppId);
        if (s.DemoAppId != d.DemoAppId)
            w.WriteNumber("demoAppId", s.DemoAppId);
        if (s.DevAppIdFile != d.DevAppIdFile)
            w.WriteBoolean("devAppIdFile", s.DevAppIdFile);
        if (s.RestartThroughSteam != d.RestartThroughSteam)
            w.WriteBoolean("restartThroughSteam", s.RestartThroughSteam);
        w.WriteEndObject();
    }

    private static void WriteWindow(Utf8JsonWriter w, WindowSettings s)
    {
        var d = new WindowSettings();
        if (s.Title == d.Title && s.Width == d.Width && s.Height == d.Height && s.VSync == d.VSync && s.MaxFps == d.MaxFps && s.Icon == d.Icon
            && s.StretchMode == d.StretchMode && s.StretchAspect == d.StretchAspect && s.StretchScale == d.StretchScale
            && s.StretchScaleMode == d.StretchScaleMode && s.ContentScale == d.ContentScale)
            return;
        w.WriteStartObject("window");
        if (s.Title is not null)
            w.WriteString("title", s.Title);
        if (s.Width != d.Width)
            w.WriteNumber("width", s.Width);
        if (s.Height != d.Height)
            w.WriteNumber("height", s.Height);
        if (s.Mode != d.Mode)
            w.WriteString("mode", char.ToLowerInvariant(s.Mode.ToString()[0]) + s.Mode.ToString()[1..]);
        if (s.VSync != d.VSync)
            w.WriteBoolean("vsync", s.VSync);
        if (s.MaxFps != d.MaxFps)
            w.WriteNumber("maxFps", s.MaxFps);
        if (s.Icon is not null)
            w.WriteString("icon", s.Icon);
        if (s.StretchMode != d.StretchMode)
            w.WriteString("stretchMode", s.StretchMode.ToString());
        if (s.StretchAspect != d.StretchAspect)
            w.WriteString("stretchAspect", s.StretchAspect.ToString());
        if (s.StretchScale != d.StretchScale)
            w.WriteNumber("stretchScale", s.StretchScale);
        if (s.StretchScaleMode != d.StretchScaleMode)
            w.WriteString("stretchScaleMode", s.StretchScaleMode.ToString());
        if (s.ContentScale != d.ContentScale)
            w.WriteNumber("contentScale", s.ContentScale);
        w.WriteEndObject();
    }

    private static void WritePhysics(Utf8JsonWriter w, PhysicsProjectSettings s)
    {
        var d = new PhysicsProjectSettings();
        var p3 = s.Physics3D;
        var d3 = d.Physics3D;
        var p2 = s.Physics2D;
        var d2 = d.Physics2D;
        var changed3 = p3.Gravity != d3.Gravity || p3.SubstepCount != d3.SubstepCount || p3.VelocitySteps != d3.VelocitySteps
                       || p3.PositionSteps != d3.PositionSteps || p3.AllowDeactivation != d3.AllowDeactivation;
        var changed2 = p2.Gravity != d2.Gravity || p2.PixelsPerMeter != d2.PixelsPerMeter || p2.SubstepCount != d2.SubstepCount
                       || p2.AllowSleep != d2.AllowSleep || p2.EnableContinuous != d2.EnableContinuous;
        if (s.TicksPerSecond == d.TicksPerSecond && s.MaxStepsPerFrame == d.MaxStepsPerFrame && !changed3 && !changed2)
            return;

        w.WriteStartObject("physics");
        if (s.TicksPerSecond != d.TicksPerSecond)
            w.WriteNumber("ticksPerSecond", s.TicksPerSecond);
        if (s.MaxStepsPerFrame != d.MaxStepsPerFrame)
            w.WriteNumber("maxStepsPerFrame", s.MaxStepsPerFrame);
        if (changed3)
        {
            w.WriteStartObject("3d");
            if (p3.Gravity != d3.Gravity)
                WriteFloats(w, "gravity", [p3.Gravity.X, p3.Gravity.Y, p3.Gravity.Z]);
            if (p3.SubstepCount != d3.SubstepCount)
                w.WriteNumber("substeps", p3.SubstepCount);
            if (p3.VelocitySteps != d3.VelocitySteps)
                w.WriteNumber("velocitySteps", p3.VelocitySteps);
            if (p3.PositionSteps != d3.PositionSteps)
                w.WriteNumber("positionSteps", p3.PositionSteps);
            if (p3.AllowDeactivation != d3.AllowDeactivation)
                w.WriteBoolean("allowDeactivation", p3.AllowDeactivation);
            w.WriteEndObject();
        }

        if (changed2)
        {
            w.WriteStartObject("2d");
            if (p2.Gravity != d2.Gravity)
                WriteFloats(w, "gravity", [p2.Gravity.X, p2.Gravity.Y]);
            if (p2.PixelsPerMeter != d2.PixelsPerMeter)
                w.WriteNumber("pixelsPerMeter", p2.PixelsPerMeter);
            if (p2.SubstepCount != d2.SubstepCount)
                w.WriteNumber("substeps", p2.SubstepCount);
            if (p2.AllowSleep != d2.AllowSleep)
                w.WriteBoolean("allowSleep", p2.AllowSleep);
            if (p2.EnableContinuous != d2.EnableContinuous)
                w.WriteBoolean("continuous", p2.EnableContinuous);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static void WriteInput(Utf8JsonWriter w, InputMap map)
    {
        if (map.Actions.Count == 0)
            return;
        w.WriteStartObject("input");
        foreach (var action in map.Actions)
        {
            w.WriteStartObject(action.Name);
            if (action.Deadzone != InputAction.DefaultDeadzone)
                w.WriteNumber("deadzone", action.Deadzone);
            if (action.Label is { } label)
                w.WriteString("label", label);
            if (action.Group.Length > 0)
                w.WriteString("group", action.Group);
            if (!action.Rebindable)
                w.WriteBoolean("rebindable", false);
            w.WriteStartArray("bindings");
            foreach (var binding in action.Bindings)
                w.WriteStringValue(binding.ToString());
            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static void WriteAudio(Utf8JsonWriter w, AudioProjectSettings s)
    {
        var d = new AudioProjectSettings();
        if (s.Enabled == d.Enabled && s.BusLayout == d.BusLayout && s.SampleRate == d.SampleRate && s.BufferMilliseconds == d.BufferMilliseconds)
            return;
        w.WriteStartObject("audio");
        if (s.Enabled != d.Enabled)
            w.WriteBoolean("enabled", s.Enabled);
        if (s.BusLayout != d.BusLayout)
        {
            if (s.BusLayout is null)
                w.WriteNull("busLayout");
            else
                w.WriteString("busLayout", s.BusLayout);
        }

        if (s.SampleRate != d.SampleRate)
            w.WriteNumber("sampleRate", s.SampleRate);
        if (s.BufferMilliseconds != d.BufferMilliseconds)
            w.WriteNumber("bufferMs", s.BufferMilliseconds);
        w.WriteEndObject();
    }

    private static void WriteLocalization(Utf8JsonWriter w, LocalizationProjectSettings s)
    {
        var d = new LocalizationProjectSettings();
        if (s.DefaultLocale == d.DefaultLocale && s.SourceLocale == d.SourceLocale && s.Fallbacks.Count == 0
            && s.LocaleDirectory == d.LocaleDirectory && s.Domain == d.Domain)
            return;
        w.WriteStartObject("localization");
        if (s.DefaultLocale is not null)
            w.WriteString("defaultLocale", s.DefaultLocale);
        if (s.SourceLocale != d.SourceLocale)
            w.WriteString("sourceLocale", s.SourceLocale);
        if (s.Fallbacks.Count > 0)
            WriteStrings(w, "fallbacks", s.Fallbacks);
        if (s.LocaleDirectory != d.LocaleDirectory)
            w.WriteString("directory", s.LocaleDirectory);
        if (s.Domain != d.Domain)
            w.WriteString("domain", s.Domain);
        w.WriteEndObject();
    }

    private static void WriteRendering(Utf8JsonWriter w, RenderingProjectSettings s)
    {
        var d = new RenderingProjectSettings();
        if (s.Exposure == d.Exposure && s.Shadows == d.Shadows && s.CanvasClearColor is null && s.AntiAliasing == d.AntiAliasing
            && s.TaaSharpness == d.TaaSharpness && s.TaaSupersampledHistory == d.TaaSupersampledHistory && s.WaterSsr == d.WaterSsr && s.WaterSsrMaxDistance == d.WaterSsrMaxDistance && s.VolumetricFogQuality == d.VolumetricFogQuality
            && s.CloudQuality == d.CloudQuality
            && s.Scaling3DMode == d.Scaling3DMode
            && s.Scaling3DScale == d.Scaling3DScale && s.FsrSharpness == d.FsrSharpness && s.MeshLodThreshold == d.MeshLodThreshold
            && s.TextureStreaming == d.TextureStreaming && s.TextureBudgetMB == d.TextureBudgetMB)
            return;
        w.WriteStartObject("rendering");
        if (s.Exposure != d.Exposure)
            w.WriteNumber("exposure", s.Exposure);
        if (s.Shadows != d.Shadows)
            w.WriteString("shadows", s.Shadows.ToString());
        if (s.AntiAliasing != d.AntiAliasing)
            w.WriteString("antiAliasing", s.AntiAliasing.ToString());
        if (s.TaaSharpness != d.TaaSharpness)
            w.WriteNumber("taaSharpness", s.TaaSharpness);
        if (s.TaaSupersampledHistory != d.TaaSupersampledHistory)
            w.WriteBoolean("taaSupersampledHistory", s.TaaSupersampledHistory);
        if (s.WaterSsr != d.WaterSsr)
            w.WriteString("waterSsr", s.WaterSsr.ToString());
        if (s.WaterSsrMaxDistance != d.WaterSsrMaxDistance)
            w.WriteNumber("waterSsrMaxDistance", s.WaterSsrMaxDistance);
        if (s.VolumetricFogQuality != d.VolumetricFogQuality)
            w.WriteString("volumetricFogQuality", s.VolumetricFogQuality.ToString());
        if (s.CloudQuality != d.CloudQuality)
            w.WriteString("cloudQuality", s.CloudQuality.ToString());
        if (s.Scaling3DMode != d.Scaling3DMode)
            w.WriteString("scaling3DMode", s.Scaling3DMode.ToString());
        if (s.Scaling3DScale != d.Scaling3DScale)
            w.WriteNumber("scaling3DScale", s.Scaling3DScale);
        if (s.FsrSharpness != d.FsrSharpness)
            w.WriteNumber("fsrSharpness", s.FsrSharpness);
        if (s.MeshLodThreshold != d.MeshLodThreshold)
            w.WriteNumber("meshLodThreshold", s.MeshLodThreshold);
        if (s.TextureStreaming != d.TextureStreaming)
            w.WriteBoolean("textureStreaming", s.TextureStreaming);
        if (s.TextureBudgetMB != d.TextureBudgetMB)
            w.WriteNumber("textureBudgetMB", s.TextureBudgetMB);
        if (s.CanvasClearColor is { } c)
            WriteFloats(w, "canvasClearColor", [c.X, c.Y, c.Z, c.W]);
        w.WriteEndObject();
    }

    private static void WriteUi(Utf8JsonWriter w, UiProjectSettings s)
    {
        var d = new UiProjectSettings();
        if (s.ScaleMode == d.ScaleMode && s.ReferenceResolution == d.ReferenceResolution && s.MatchWidthOrHeight == d.MatchWidthOrHeight
            && s.MinScale == d.MinScale && s.MaxScale == d.MaxScale)
            return;
        w.WriteStartObject("ui");
        if (s.ScaleMode != d.ScaleMode)
            w.WriteString("scaleMode", s.ScaleMode.ToString());
        if (s.ReferenceResolution != d.ReferenceResolution)
            WriteFloats(w, "referenceResolution", [s.ReferenceResolution.X, s.ReferenceResolution.Y]);
        if (s.MatchWidthOrHeight != d.MatchWidthOrHeight)
            w.WriteNumber("matchWidthOrHeight", s.MatchWidthOrHeight);
        if (s.MinScale != d.MinScale)
            w.WriteNumber("minScale", s.MinScale);
        if (s.MaxScale != d.MaxScale)
            w.WriteNumber("maxScale", s.MaxScale);
        w.WriteEndObject();
    }

    private static void WriteLoading(Utf8JsonWriter w, LoadingProjectSettings s)
    {
        var d = new LoadingProjectSettings();
        if (s.Async == d.Async && s.Screen == d.Screen)
            return;
        w.WriteStartObject("loading");
        if (s.Async != d.Async)
            w.WriteBoolean("async", s.Async);
        if (s.Screen is { } screen)
            w.WriteString("screen", screen);
        w.WriteEndObject();
    }

    private static void WriteNavigation(Utf8JsonWriter w, NavigationProjectSettings s)
    {
        if (s.Workers is null && !s.AsyncAgents)
            return;
        w.WriteStartObject("navigation");
        if (s.Workers is { } workers)
            w.WriteNumber("workers", workers);
        if (s.AsyncAgents)
            w.WriteBoolean("asyncAgents", true);
        w.WriteEndObject();
    }

    private static void WriteJobs(Utf8JsonWriter w, JobsProjectSettings s)
    {
        if (s.Workers is not { } workers)
            return;
        w.WriteStartObject("jobs");
        w.WriteNumber("workers", workers);
        w.WriteEndObject();
    }

    private static void WriteSaves(Utf8JsonWriter w, SavesProjectSettings s)
    {
        var d = new SavesProjectSettings();
        var thumbnailSize = s.ThumbnailWidth != d.ThumbnailWidth || s.ThumbnailHeight != d.ThumbnailHeight;
        if (s.MaxBytes == d.MaxBytes && s.Backups == d.Backups && s.Compression == d.Compression && s.Thumbnails == d.Thumbnails && !thumbnailSize)
            return;
        w.WriteStartObject("saves");
        if (s.MaxBytes != d.MaxBytes)
            w.WriteNumber("maxBytes", s.MaxBytes);
        if (s.Backups != d.Backups)
            w.WriteNumber("backups", s.Backups);
        if (s.Compression != d.Compression)
            w.WriteString("compression", s.Compression.ToString().ToLowerInvariant());
        if (s.Thumbnails != d.Thumbnails)
            w.WriteBoolean("thumbnails", s.Thumbnails);
        if (thumbnailSize)
        {
            w.WriteStartObject("thumbnail");
            if (s.ThumbnailWidth != d.ThumbnailWidth)
                w.WriteNumber("width", s.ThumbnailWidth);
            if (s.ThumbnailHeight != d.ThumbnailHeight)
                w.WriteNumber("height", s.ThumbnailHeight);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static void WriteCrash(Utf8JsonWriter w, CrashProjectSettings s)
    {
        var d = new CrashProjectSettings();
        var u = s.Upload;
        var du = d.Upload;
        var upload = u.Url != du.Url || u.Format != du.Format || u.Mode != du.Mode || u.IncludeLog != du.IncludeLog || u.IncludeDumps != du.IncludeDumps;
        if (s.Enabled == d.Enabled && s.Prompt == d.Prompt && s.LogEntries == d.LogEntries && s.MaxReports == d.MaxReports &&
            s.GpuBreadcrumbs == d.GpuBreadcrumbs && s.NativeDumps == d.NativeDumps && !upload)
            return;
        w.WriteStartObject("crash");
        if (s.Enabled != d.Enabled)
            w.WriteBoolean("enabled", s.Enabled);
        if (s.Prompt != d.Prompt)
            w.WriteString("prompt", s.Prompt == CrashPromptMode.None ? "none" : "ask");
        if (s.LogEntries != d.LogEntries)
            w.WriteNumber("logEntries", s.LogEntries);
        if (s.MaxReports != d.MaxReports)
            w.WriteNumber("maxReports", s.MaxReports);
        if (s.GpuBreadcrumbs != d.GpuBreadcrumbs)
            w.WriteBoolean("gpuBreadcrumbs", s.GpuBreadcrumbs);
        if (s.NativeDumps != d.NativeDumps)
            w.WriteString("nativeDumps", s.NativeDumps.ToString().ToLowerInvariant());
        if (upload)
        {
            w.WriteStartObject("upload");
            if (u.Url != du.Url)
                w.WriteString("url", u.Url);
            if (u.Format != du.Format)
                w.WriteString("format", u.Format == CrashUploadFormat.Zip ? "zip" : "sentry-envelope");
            if (u.Mode != du.Mode)
                w.WriteString("mode", u.Mode == CrashUploadMode.Consented ? "consented" : "ask");
            if (u.IncludeLog != du.IncludeLog)
                w.WriteBoolean("includeLog", u.IncludeLog);
            if (u.IncludeDumps != du.IncludeDumps)
                w.WriteBoolean("includeDumps", u.IncludeDumps);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static void WriteAutoloads(Utf8JsonWriter w, List<AutoloadSettings> autoloads)
    {
        if (autoloads.Count == 0)
            return;
        w.WriteStartArray("autoloads");
        foreach (var a in autoloads)
        {
            w.WriteStartObject();
            w.WriteString("name", a.Name);
            if (a.Scene is not null)
                w.WriteString("scene", a.Scene);
            if (a.Type is not null)
                w.WriteString("type", a.Type);
            if (!a.Enabled)
                w.WriteBoolean("enabled", false);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void WritePlayInstances(Utf8JsonWriter w, List<PlayInstanceSettings> instances)
    {
        if (instances.Count == 0)
            return;
        w.WriteStartArray("playInstances");
        foreach (var instance in instances)
        {
            w.WriteStartObject();
            w.WriteString("label", instance.Label);
            if (instance.Arguments.Count > 0)
                WriteStrings(w, "args", instance.Arguments);
            if (instance.DelaySeconds > 0)
                w.WriteNumber("delay", instance.DelaySeconds);
            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void WriteExport(Utf8JsonWriter w, List<ExportPreset> presets)
    {
        if (presets.Count == 0)
            return;
        w.WriteStartArray("export");
        foreach (var p in presets)
        {
            w.WriteStartObject();
            w.WriteString("name", p.Name);
            w.WriteString("platform", ExportPreset.PlatformKey(p.Platform));
            var desktop = p.Options as DesktopExportOptions;
            if (desktop is { Rid.Length: > 0 })
                w.WriteString("rid", desktop.Rid);
            if (p.Output is not null)
                w.WriteString("output", p.Output);
            if (p.Configuration != "Release")
                w.WriteString("configuration", p.Configuration);
            if (p.Demo)
                w.WriteBoolean("demo", true);
            if (p.Version.Length > 0)
                w.WriteString("version", p.Version);
            if (p.Icon.Length > 0)
                w.WriteString("icon", p.Icon);
            if (!p.Archive)
                w.WriteBoolean("archive", false);
            if (!p.Include.SequenceEqual(ExportPreset.DefaultInclude))
                WriteStrings(w, "include", p.Include);
            if (!p.Exclude.SequenceEqual(ExportPreset.DefaultExclude))
                WriteStrings(w, "exclude", p.Exclude);
            if (!p.Pack)
                w.WriteBoolean("pack", false);
            if (!p.Encrypt)
                w.WriteBoolean("encrypt", false);
            if (p.Loose.Count > 0)
                WriteStrings(w, "loose", p.Loose);
            if (desktop is not null)
            {
                if (desktop.Steam)
                    w.WriteBoolean("steam", true);
                if (desktop.Exe.Length > 0)
                    w.WriteString("exe", desktop.Exe);
                if (!desktop.SelfContained)
                    w.WriteBoolean("selfContained", false);
                if (!desktop.ReadyToRun)
                    w.WriteBoolean("readyToRun", false);
                if (desktop.SingleFile)
                    w.WriteBoolean("singleFile", true);
                if (desktop.Trim)
                    w.WriteBoolean("trim", true);
                if (desktop.NativeAot)
                    w.WriteBoolean("nativeAot", true);
                if (desktop.Symbols == ExportSymbols.Separate)
                    w.WriteString("symbols", "separate");
                if (!desktop.Profiler)
                    w.WriteBoolean("profiler", false);
                if (desktop.MacOs is { } mac)
                {
                    if (mac.BundleId.Length > 0)
                        w.WriteString("bundleId", mac.BundleId);
                    if (mac.Copyright.Length > 0)
                        w.WriteString("copyright", mac.Copyright);
                    if (mac.Sign.Length > 0)
                        w.WriteString("sign", mac.Sign);
                    if (mac.NotaryProfile.Length > 0)
                        w.WriteString("notaryProfile", mac.NotaryProfile);
                }
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();
    }

    private static void WriteStrings(Utf8JsonWriter w, string name, List<string> values)
    {
        w.WriteStartArray(name);
        foreach (var value in values)
            w.WriteStringValue(value);
        w.WriteEndArray();
    }

    private static void WriteFloats(Utf8JsonWriter w, string name, ReadOnlySpan<float> values)
    {
        w.WriteStartArray(name);
        foreach (var value in values)
            w.WriteNumberValue(value);
        w.WriteEndArray();
    }

    // ----------------------------------------------------------------------------------------------------
    // Reading (unknown keys warn, wrong types throw with the key path)
    // ----------------------------------------------------------------------------------------------------

    private sealed class Reader(string source)
    {
        public ProjectSettings Read(JsonObject root)
        {
            var s = new ProjectSettings();
            Known(root, "", "format", "name", "engineVersion", "version", "userDataName", "mainScene", "assemblies", "isDemo", "steam", "window", "physics", "input",
                "audio", "localization", "rendering", "ui", "loading", "saves", "crash", "navigation", "jobs", "autoloads", "playInstances", "export",
                "packKey");
            if (String(root, "name", "name") is { } name)
                Guard("name", () => s.Name = name);
            s.EngineVersion = String(root, "engineVersion", "engineVersion") ?? s.EngineVersion;
            s.Version = String(root, "version", "version") ?? "";
            s.UserDataName = String(root, "userDataName", "userDataName");
            s.MainScene = String(root, "mainScene", "mainScene");
            s.Assemblies.AddRange(Strings(root, "assemblies", "assemblies"));
            s.IsDemo = Bool(root, "isDemo", "isDemo", s.IsDemo);
            if (Object(root, "steam") is { } steam)
                ReadSteam(steam, s.Steam);

            if (Object(root, "window") is { } window)
                ReadWindow(window, s.Window);
            if (Object(root, "physics") is { } physics)
                ReadPhysics(physics, s.Physics);
            if (Object(root, "input") is { } input)
                ReadInput(input, s.Input);
            if (Object(root, "audio") is { } audio)
                ReadAudio(audio, s.Audio);
            if (Object(root, "localization") is { } localization)
                ReadLocalization(localization, s.Localization);
            if (Object(root, "rendering") is { } rendering)
                ReadRendering(rendering, s.Rendering);
            if (Object(root, "ui") is { } ui)
                ReadUi(ui, s.Ui);
            if (Object(root, "loading") is { } loading)
                ReadLoading(loading, s.Loading);
            if (Object(root, "saves") is { } saves)
                ReadSaves(saves, s.Saves);
            if (Object(root, "crash") is { } crash)
                ReadCrash(crash, s.Crash);
            if (Object(root, "navigation") is { } navigation)
                ReadNavigation(navigation, s.Navigation);
            if (Object(root, "jobs") is { } jobs)
                ReadJobs(jobs, s.Jobs);
            if (Array(root, "autoloads", "autoloads") is { } autoloads)
                ReadAutoloads(autoloads, s.Autoloads);
            if (Array(root, "playInstances", "playInstances") is { } instances)
                ReadPlayInstances(instances, s.PlayInstances);
            if (Array(root, "export", "export") is { } export)
                ReadExport(export, s.ExportPresets);
            if (String(root, "packKey", "packKey") is { } packKey)
            {
                if (!PackKeys.TryParse(packKey, out _))
                    throw Error("packKey", "must be 32 bytes in base64 (mf-export --init-pack-key writes a new one)");
                s.PackKey = packKey;
            }

            return s;
        }

        private void ReadSteam(JsonObject o, SteamProjectSettings s)
        {
            Known(o, "steam.", "appId", "demoAppId", "devAppIdFile", "restartThroughSteam");
            s.AppId = (uint)Long(o, "appId", "steam.appId", s.AppId, 0, uint.MaxValue);
            s.DemoAppId = (uint)Long(o, "demoAppId", "steam.demoAppId", s.DemoAppId, 0, uint.MaxValue);
            s.DevAppIdFile = Bool(o, "devAppIdFile", "steam.devAppIdFile", s.DevAppIdFile);
            s.RestartThroughSteam = Bool(o, "restartThroughSteam", "steam.restartThroughSteam", s.RestartThroughSteam);
        }

        private void ReadWindow(JsonObject o, WindowSettings s)
        {
            Known(o, "window.", "title", "width", "height", "mode", "vsync", "maxFps", "icon", "stretchMode", "stretchAspect", "stretchScale", "stretchScaleMode", "contentScale");
            s.Title = String(o, "title", "window.title");
            s.Width = Int(o, "width", "window.width", s.Width, 1, 16384);
            s.Height = Int(o, "height", "window.height", s.Height, 1, 16384);
            s.Mode = EnumValue(o, "mode", "window.mode", s.Mode);
            s.VSync = Bool(o, "vsync", "window.vsync", s.VSync);
            s.MaxFps = Int(o, "maxFps", "window.maxFps", s.MaxFps, 0, 10000);
            s.Icon = String(o, "icon", "window.icon");
            s.StretchMode = EnumValue(o, "stretchMode", "window.stretchMode", s.StretchMode);
            s.StretchAspect = EnumValue(o, "stretchAspect", "window.stretchAspect", s.StretchAspect);
            var scale = Float(o, "stretchScale", "window.stretchScale", s.StretchScale);
            Guard("window.stretchScale", () => s.StretchScale = scale);
            s.StretchScaleMode = EnumValue(o, "stretchScaleMode", "window.stretchScaleMode", s.StretchScaleMode);
            var contentScale = Float(o, "contentScale", "window.contentScale", s.ContentScale);
            Guard("window.contentScale", () => s.ContentScale = contentScale);
        }

        // Enum names, case-insensitive; Godot's snake_case spellings ("canvas_items", "keep_width") are accepted too.
        private T EnumValue<T>(JsonObject o, string key, string where, T fallback) where T : struct, Enum
        {
            if (String(o, key, where) is not { } text)
                return fallback;
            var name = text.Replace("_", "", StringComparison.Ordinal);
            if (!Enum.TryParse<T>(name, ignoreCase: true, out var value) || !Enum.IsDefined(value) || char.IsDigit(name[0]))
                throw Error(where, $"'{text}' is not one of {string.Join(", ", Enum.GetNames<T>())}");
            return value;
        }

        private void ReadPhysics(JsonObject o, PhysicsProjectSettings s)
        {
            Known(o, "physics.", "ticksPerSecond", "maxStepsPerFrame", "3d", "2d");
            s.TicksPerSecond = Int(o, "ticksPerSecond", "physics.ticksPerSecond", s.TicksPerSecond, 1, 1000);
            s.MaxStepsPerFrame = Int(o, "maxStepsPerFrame", "physics.maxStepsPerFrame", s.MaxStepsPerFrame, 1, 100);
            if (Object(o, "3d") is { } p3)
            {
                Known(p3, "physics.3d.", "gravity", "substeps", "velocitySteps", "positionSteps", "allowDeactivation");
                var g = Floats(p3, "gravity", "physics.3d.gravity", 3);
                if (g is not null)
                    s.Physics3D.Gravity = new Vector3(g[0], g[1], g[2]);
                s.Physics3D.SubstepCount = Int(p3, "substeps", "physics.3d.substeps", s.Physics3D.SubstepCount, 1, 64);
                s.Physics3D.VelocitySteps = Int(p3, "velocitySteps", "physics.3d.velocitySteps", s.Physics3D.VelocitySteps, 1, 256);
                s.Physics3D.PositionSteps = Int(p3, "positionSteps", "physics.3d.positionSteps", s.Physics3D.PositionSteps, 1, 256);
                s.Physics3D.AllowDeactivation = Bool(p3, "allowDeactivation", "physics.3d.allowDeactivation", s.Physics3D.AllowDeactivation);
            }

            if (Object(o, "2d") is { } p2)
            {
                Known(p2, "physics.2d.", "gravity", "pixelsPerMeter", "substeps", "allowSleep", "continuous");
                var g = Floats(p2, "gravity", "physics.2d.gravity", 2);
                if (g is not null)
                    s.Physics2D.Gravity = new Vector2(g[0], g[1]);
                var ppm = Float(p2, "pixelsPerMeter", "physics.2d.pixelsPerMeter", s.Physics2D.PixelsPerMeter);
                Guard("physics.2d.pixelsPerMeter", () => s.Physics2D.PixelsPerMeter = ppm);
                s.Physics2D.SubstepCount = Int(p2, "substeps", "physics.2d.substeps", s.Physics2D.SubstepCount, 1, 64);
                s.Physics2D.AllowSleep = Bool(p2, "allowSleep", "physics.2d.allowSleep", s.Physics2D.AllowSleep);
                s.Physics2D.EnableContinuous = Bool(p2, "continuous", "physics.2d.continuous", s.Physics2D.EnableContinuous);
            }
        }

        private void ReadInput(JsonObject o, InputMap map)
        {
            foreach (var (name, node) in o)
            {
                var where = "input." + name;
                if (string.IsNullOrWhiteSpace(name))
                    throw Error("input", "action names must not be empty");
                if (node is not JsonObject action)
                    throw Error(where, "must be an object with \"bindings\"");
                Known(action, where + ".", "deadzone", "label", "group", "rebindable", "bindings");
                var created = map.AddAction(name, Float(action, "deadzone", where + ".deadzone", InputAction.DefaultDeadzone));
                created.Label = String(action, "label", where + ".label");
                created.Group = String(action, "group", where + ".group") ?? "";
                created.Rebindable = Bool(action, "rebindable", where + ".rebindable", true);
                foreach (var text in Strings(action, "bindings", where + ".bindings"))
                {
                    if (!InputBinding.TryParse(text, out var binding))
                        throw Error(where + ".bindings", $"'{text}' is not a binding (key:<Key>, mouse:<Button>, pad[N]:<Button>, axis[N]:<Axis>+/-)");
                    map.Bind(created.Name, binding);
                }
            }
        }

        private void ReadAudio(JsonObject o, AudioProjectSettings s)
        {
            Known(o, "audio.", "enabled", "busLayout", "sampleRate", "bufferMs");
            s.Enabled = Bool(o, "enabled", "audio.enabled", s.Enabled);
            if (o.ContainsKey("busLayout"))
                s.BusLayout = String(o, "busLayout", "audio.busLayout");
            s.SampleRate = Int(o, "sampleRate", "audio.sampleRate", s.SampleRate, 8000, 384000);
            s.BufferMilliseconds = Int(o, "bufferMs", "audio.bufferMs", s.BufferMilliseconds, 1, 1000);
        }

        private void ReadLocalization(JsonObject o, LocalizationProjectSettings s)
        {
            Known(o, "localization.", "defaultLocale", "sourceLocale", "fallbacks", "directory", "domain");
            s.DefaultLocale = String(o, "defaultLocale", "localization.defaultLocale");
            s.SourceLocale = String(o, "sourceLocale", "localization.sourceLocale") ?? s.SourceLocale;
            s.Fallbacks.AddRange(Strings(o, "fallbacks", "localization.fallbacks"));
            s.LocaleDirectory = String(o, "directory", "localization.directory") ?? s.LocaleDirectory;
            s.Domain = String(o, "domain", "localization.domain") ?? s.Domain;
        }

        private void ReadRendering(JsonObject o, RenderingProjectSettings s)
        {
            Known(o, "rendering.", "exposure", "shadows", "canvasClearColor", "antiAliasing", "taaSharpness", "taaSupersampledHistory", "waterSsr", "waterSsrMaxDistance", "volumetricFogQuality", "cloudQuality",
                "scaling3DMode", "scaling3DScale", "fsrSharpness", "meshLodThreshold", "textureStreaming", "textureBudgetMB");
            s.TextureStreaming = Bool(o, "textureStreaming", "rendering.textureStreaming", s.TextureStreaming);
            var budget = (int)Long(o, "textureBudgetMB", "rendering.textureBudgetMB", s.TextureBudgetMB, 16, 1 << 20);
            Guard("rendering.textureBudgetMB", () => s.TextureBudgetMB = budget);
            s.AntiAliasing = EnumValue(o, "antiAliasing", "rendering.antiAliasing", s.AntiAliasing);
            s.WaterSsr = EnumValue(o, "waterSsr", "rendering.waterSsr", s.WaterSsr);
            var ssrDistance = Float(o, "waterSsrMaxDistance", "rendering.waterSsrMaxDistance", s.WaterSsrMaxDistance);
            Guard("rendering.waterSsrMaxDistance", () => s.WaterSsrMaxDistance = ssrDistance);
            s.VolumetricFogQuality = EnumValue(o, "volumetricFogQuality", "rendering.volumetricFogQuality", s.VolumetricFogQuality);
            s.CloudQuality = EnumValue(o, "cloudQuality", "rendering.cloudQuality", s.CloudQuality); // ADR 0297
            var taaSharpness = Float(o, "taaSharpness", "rendering.taaSharpness", s.TaaSharpness);
            Guard("rendering.taaSharpness", () => s.TaaSharpness = taaSharpness);
            s.TaaSupersampledHistory = Bool(o, "taaSupersampledHistory", "rendering.taaSupersampledHistory", s.TaaSupersampledHistory); // ADR 0304
            s.Scaling3DMode = EnumValue(o, "scaling3DMode", "rendering.scaling3DMode", s.Scaling3DMode);
            var scale = Float(o, "scaling3DScale", "rendering.scaling3DScale", s.Scaling3DScale);
            Guard("rendering.scaling3DScale", () => s.Scaling3DScale = scale);
            var fsrSharpness = Float(o, "fsrSharpness", "rendering.fsrSharpness", s.FsrSharpness);
            Guard("rendering.fsrSharpness", () => s.FsrSharpness = fsrSharpness);
            var lodThreshold = Float(o, "meshLodThreshold", "rendering.meshLodThreshold", s.MeshLodThreshold);
            Guard("rendering.meshLodThreshold", () => s.MeshLodThreshold = lodThreshold);
            if (Floats(o, "canvasClearColor", "rendering.canvasClearColor", 4) is { } clear)
                s.CanvasClearColor = new System.Numerics.Vector4(clear[0], clear[1], clear[2], clear[3]);
            var exposure = Float(o, "exposure", "rendering.exposure", s.Exposure);
            Guard("rendering.exposure", () => s.Exposure = exposure);
            if (String(o, "shadows", "rendering.shadows") is { } shadows)
            {
                if (!Enum.TryParse<ShadowQuality>(shadows, ignoreCase: true, out var quality) || !Enum.IsDefined(quality) || char.IsDigit(shadows[0]))
                    throw Error("rendering.shadows", $"'{shadows}' is not one of {string.Join(", ", Enum.GetNames<ShadowQuality>())}");
                s.Shadows = quality;
            }
        }

        private void ReadUi(JsonObject o, UiProjectSettings s)
        {
            Known(o, "ui.", "scaleMode", "referenceResolution", "matchWidthOrHeight", "minScale", "maxScale");
            s.ScaleMode = EnumValue(o, "scaleMode", "ui.scaleMode", s.ScaleMode);
            if (Floats(o, "referenceResolution", "ui.referenceResolution", 2) is { } reference)
            {
                if (reference[0] != MathF.Round(reference[0]) || reference[1] != MathF.Round(reference[1]))
                    throw Error("ui.referenceResolution", "must be whole pixels");
                Guard("ui.referenceResolution", () => s.ReferenceResolution = new Vector2I((int)reference[0], (int)reference[1]));
            }

            var match = Float(o, "matchWidthOrHeight", "ui.matchWidthOrHeight", s.MatchWidthOrHeight);
            Guard("ui.matchWidthOrHeight", () => s.MatchWidthOrHeight = match);
            var max = Float(o, "maxScale", "ui.maxScale", s.MaxScale);
            Guard("ui.maxScale", () => s.MaxScale = max);
            var min = Float(o, "minScale", "ui.minScale", s.MinScale);
            Guard("ui.minScale", () => s.MinScale = min);
        }

        private void ReadLoading(JsonObject o, LoadingProjectSettings s)
        {
            Known(o, "loading.", "async", "screen");
            s.Async = Bool(o, "async", "loading.async", s.Async);
            s.Screen = String(o, "screen", "loading.screen") ?? s.Screen;
        }

        private void ReadNavigation(JsonObject o, NavigationProjectSettings s)
        {
            Known(o, "navigation.", "workers", "asyncAgents");
            if (o["workers"] is not null)
                s.Workers = (int)Long(o, "workers", "navigation.workers", 0, 0, 64);
            s.AsyncAgents = Bool(o, "asyncAgents", "navigation.asyncAgents", s.AsyncAgents);
        }

        private void ReadJobs(JsonObject o, JobsProjectSettings s)
        {
            Known(o, "jobs.", "workers");
            if (o["workers"] is not null)
                s.Workers = (int)Long(o, "workers", "jobs.workers", 0, 0, JobScheduler.MaxWorkers);
        }

        private void ReadSaves(JsonObject o, SavesProjectSettings s)
        {
            Known(o, "saves.", "maxBytes", "backups", "compression", "thumbnails", "thumbnail");
            var maxBytes = Long(o, "maxBytes", "saves.maxBytes", s.MaxBytes, 1, long.MaxValue);
            Guard("saves.maxBytes", () => s.MaxBytes = maxBytes);
            var backups = Int(o, "backups", "saves.backups", s.Backups, 0, DurableFile.MaxBackups);
            Guard("saves.backups", () => s.Backups = backups);
            if (String(o, "compression", "saves.compression") is { } compression)
            {
                s.Compression = compression switch
                {
                    "none" => SaveCompression.None,
                    "gzip" => SaveCompression.Gzip,
                    _ => throw Error("saves.compression", $"'{compression}' is not \"none\" or \"gzip\""),
                };
            }

            s.Thumbnails = Bool(o, "thumbnails", "saves.thumbnails", s.Thumbnails);
            if (Object(o, "thumbnail") is { } thumbnail)
            {
                Known(thumbnail, "saves.thumbnail.", "width", "height");
                var width = Int(thumbnail, "width", "saves.thumbnail.width", s.ThumbnailWidth, 1, 4096);
                Guard("saves.thumbnail.width", () => s.ThumbnailWidth = width);
                var height = Int(thumbnail, "height", "saves.thumbnail.height", s.ThumbnailHeight, 1, 4096);
                Guard("saves.thumbnail.height", () => s.ThumbnailHeight = height);
            }
        }

        private void ReadCrash(JsonObject o, CrashProjectSettings s)
        {
            Known(o, "crash.", "enabled", "prompt", "logEntries", "maxReports", "gpuBreadcrumbs", "nativeDumps", "upload");
            s.Enabled = Bool(o, "enabled", "crash.enabled", s.Enabled);
            if (String(o, "prompt", "crash.prompt") is { } prompt)
            {
                s.Prompt = prompt switch
                {
                    "ask" => CrashPromptMode.Ask,
                    "none" => CrashPromptMode.None,
                    _ => throw Error("crash.prompt", $"'{prompt}' is not \"ask\" or \"none\""),
                };
            }

            s.LogEntries = Int(o, "logEntries", "crash.logEntries", s.LogEntries, 1, 10_000);
            s.MaxReports = Int(o, "maxReports", "crash.maxReports", s.MaxReports, 1, 1000);
            s.GpuBreadcrumbs = Bool(o, "gpuBreadcrumbs", "crash.gpuBreadcrumbs", s.GpuBreadcrumbs);
            if (String(o, "nativeDumps", "crash.nativeDumps") is { } dumps)
            {
                s.NativeDumps = dumps switch
                {
                    "off" => NativeDumpMode.Off,
                    "triage" => NativeDumpMode.Triage,
                    "mini" => NativeDumpMode.Mini,
                    "heap" => NativeDumpMode.Heap,
                    _ => throw Error("crash.nativeDumps", $"'{dumps}' is not \"off\", \"triage\", \"mini\" or \"heap\""),
                };
            }

            if (Object(o, "upload") is not { } upload)
                return;
            Known(upload, "crash.upload.", "url", "format", "mode", "includeLog", "includeDumps");
            s.Upload.Url = String(upload, "url", "crash.upload.url") ?? s.Upload.Url;
            if (String(upload, "format", "crash.upload.format") is { } format)
            {
                s.Upload.Format = format switch
                {
                    "sentry-envelope" => CrashUploadFormat.SentryEnvelope,
                    "zip" => CrashUploadFormat.Zip,
                    _ => throw Error("crash.upload.format", $"'{format}' is not \"sentry-envelope\" or \"zip\""),
                };
            }

            if (String(upload, "mode", "crash.upload.mode") is { } mode)
            {
                s.Upload.Mode = mode switch
                {
                    "ask" => CrashUploadMode.Ask,
                    "consented" => CrashUploadMode.Consented,
                    _ => throw Error("crash.upload.mode", $"'{mode}' is not \"ask\" or \"consented\""),
                };
            }

            s.Upload.IncludeLog = Bool(upload, "includeLog", "crash.upload.includeLog", s.Upload.IncludeLog);
            s.Upload.IncludeDumps = Bool(upload, "includeDumps", "crash.upload.includeDumps", s.Upload.IncludeDumps);
        }

        private void ReadAutoloads(JsonArray array, List<AutoloadSettings> autoloads)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < array.Count; i++)
            {
                var where = $"autoloads[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (array[i] is not JsonObject o)
                    throw Error(where, "must be an object");
                Known(o, where + ".", "name", "scene", "type", "enabled");
                var name = String(o, "name", where + ".name");
                if (string.IsNullOrWhiteSpace(name) || name.Contains('/', StringComparison.Ordinal))
                    throw Error(where + ".name", "must be a node name (no '/')");
                if (!names.Add(name))
                    throw Error(where + ".name", $"'{name}' is used by another autoload");
                var scene = String(o, "scene", where + ".scene");
                var type = String(o, "type", where + ".type");
                if ((scene is null) == (type is null))
                    throw Error(where, "needs exactly one of \"scene\" or \"type\"");
                autoloads.Add(new AutoloadSettings { Name = name, Scene = scene, Type = type, Enabled = Bool(o, "enabled", where + ".enabled", true) });
            }
        }

        private void ReadPlayInstances(JsonArray array, List<PlayInstanceSettings> instances)
        {
            for (var i = 0; i < array.Count; i++)
            {
                var where = $"playInstances[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (array[i] is not JsonObject o)
                    throw Error(where, "must be an object");
                Known(o, where + ".", "label", "args", "delay");
                var label = String(o, "label", where + ".label");
                if (string.IsNullOrWhiteSpace(label))
                    throw Error(where + ".label", "must not be empty");
                var instance = new PlayInstanceSettings { Label = label, DelaySeconds = Math.Clamp(Float(o, "delay", where + ".delay", 0f), 0f, 600f) };
                instance.Arguments.AddRange(Strings(o, "args", where + ".args"));
                instances.Add(instance);
            }
        }

        // The keys every preset may have, then the desktop and macOS ones (an Android key on a Windows preset warns).
        private static readonly string[] CommonExportKeys =
            ["name", "platform", "output", "configuration", "demo", "version", "icon", "archive", "include", "exclude", "pack", "encrypt", "loose"];

        private static readonly string[] DesktopExportKeys = ["rid", "steam", "exe", "selfContained", "readyToRun", "singleFile", "trim", "nativeAot", "symbols", "profiler"];

        private static readonly string[] MacOsExportKeys = ["bundleId", "copyright", "sign", "notaryProfile"];

        private void ReadExport(JsonArray array, List<ExportPreset> presets)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < array.Count; i++)
            {
                var where = $"export[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (array[i] is not JsonObject o)
                    throw Error(where, "must be an object");
                var name = String(o, "name", where + ".name");
                if (string.IsNullOrWhiteSpace(name))
                    throw Error(where + ".name", "must not be empty");
                if (!names.Add(name))
                    throw Error(where + ".name", $"'{name}' is used by another preset");
                var platformText = String(o, "platform", where + ".platform")
                                   ?? throw Error(where + ".platform", "is required (\"windows\", \"macos\" or \"linux\")");
                if (!ExportPreset.TryParsePlatform(platformText, out var platform))
                    throw Error(where + ".platform", $"'{platformText}' is not \"windows\", \"macos\" or \"linux\" (update the engine for other platforms)");

                List<string> known = [.. CommonExportKeys, .. DesktopExportKeys];
                if (platform == ExportPlatform.MacOS)
                    known.AddRange(MacOsExportKeys);
                Known(o, where + ".", [.. known]);

                var preset = ExportPreset.Create(name, platform);
                preset.Output = String(o, "output", where + ".output");
                if (String(o, "configuration", where + ".configuration") is { } configuration)
                    Guard(where + ".configuration", () => preset.Configuration = configuration);
                preset.Demo = Bool(o, "demo", where + ".demo", false);
                preset.Version = String(o, "version", where + ".version") ?? "";
                preset.Icon = String(o, "icon", where + ".icon") ?? "";
                preset.Archive = Bool(o, "archive", where + ".archive", true);
                if (o.ContainsKey("include"))
                {
                    preset.Include.Clear();
                    preset.Include.AddRange(Strings(o, "include", where + ".include"));
                }

                if (o.ContainsKey("exclude"))
                {
                    preset.Exclude.Clear();
                    preset.Exclude.AddRange(Strings(o, "exclude", where + ".exclude"));
                }

                preset.Pack = Bool(o, "pack", where + ".pack", true);
                preset.Encrypt = Bool(o, "encrypt", where + ".encrypt", true);
                preset.Loose.AddRange(Strings(o, "loose", where + ".loose"));

                var desktop = preset.Desktop;
                desktop.Rid = String(o, "rid", where + ".rid") ?? "";
                desktop.Steam = Bool(o, "steam", where + ".steam", false);
                desktop.Exe = String(o, "exe", where + ".exe") ?? "";
                desktop.SelfContained = Bool(o, "selfContained", where + ".selfContained", true);
                desktop.ReadyToRun = Bool(o, "readyToRun", where + ".readyToRun", true);
                desktop.SingleFile = Bool(o, "singleFile", where + ".singleFile", false);
                desktop.Trim = Bool(o, "trim", where + ".trim", false);
                desktop.NativeAot = Bool(o, "nativeAot", where + ".nativeAot", false);
                desktop.Profiler = Bool(o, "profiler", where + ".profiler", true);
                if (String(o, "symbols", where + ".symbols") is { } symbols)
                {
                    desktop.Symbols = symbols switch
                    {
                        "ship" => ExportSymbols.Ship,
                        "separate" => ExportSymbols.Separate,
                        _ => throw Error(where + ".symbols", $"'{symbols}' is not \"ship\" or \"separate\""),
                    };
                }

                if (desktop.MacOs is { } mac)
                {
                    mac.BundleId = String(o, "bundleId", where + ".bundleId") ?? "";
                    mac.Copyright = String(o, "copyright", where + ".copyright") ?? "";
                    mac.Sign = String(o, "sign", where + ".sign") ?? "";
                    mac.NotaryProfile = String(o, "notaryProfile", where + ".notaryProfile") ?? "";
                }

                presets.Add(preset);
            }
        }

        // --- typed accessors ------------------------------------------------------------------------------

        private void Known(JsonObject o, string prefix, params ReadOnlySpan<string> keys)
        {
            foreach (var (key, _) in o)
            {
                var known = false;
                foreach (var k in keys)
                {
                    if (string.Equals(k, key, StringComparison.Ordinal))
                    {
                        known = true;
                        break;
                    }
                }

                if (!known)
                    Log.Warning($"[Project] '{source}': unknown setting '{prefix}{key}' ignored.");
            }
        }

        private InvalidDataException Error(string where, string message) => new($"'{source}': {where} {message}.");

        // Runs a validating setter; its ArgumentException becomes a file error naming the setting.
        private void Guard(string where, Action assign)
        {
            try
            {
                assign();
            }
            catch (ArgumentException e)
            {
                throw new InvalidDataException($"'{source}': {where} is invalid: {e.Message}", e);
            }
        }

        private JsonObject? Object(JsonObject o, string key) =>
            o[key] switch
            {
                null => null,
                JsonObject value => value,
                _ => throw Error(key, "must be an object"),
            };

        private JsonArray? Array(JsonObject o, string key, string where) =>
            o[key] switch
            {
                null => null,
                JsonArray value => value,
                _ => throw Error(where, "must be an array"),
            };

        public string? String(JsonObject o, string key, string where)
        {
            var node = o[key];
            if (node is null)
                return null;
            if (node is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                return v.GetValue<string>();
            throw Error(where, "must be a string");
        }

        private List<string> Strings(JsonObject o, string key, string where)
        {
            var result = new List<string>();
            if (Array(o, key, where) is not { } array)
                return result;
            foreach (var item in array)
            {
                if (item is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                    result.Add(v.GetValue<string>());
                else
                    throw Error(where, "must contain only strings");
            }

            return result;
        }

        public int Int(JsonObject o, string key, string where, int fallback, int min = int.MinValue, int max = int.MaxValue) =>
            (int)Long(o, key, where, fallback, min, max);

        private long Long(JsonObject o, string key, string where, long fallback, long min, long max)
        {
            var node = o[key];
            if (node is null)
                return fallback;
            if (node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<long>(out var value))
            {
                if (value < min || value > max)
                    throw Error(where, $"must be between {min.ToString(CultureInfo.InvariantCulture)} and {max.ToString(CultureInfo.InvariantCulture)} (got {value.ToString(CultureInfo.InvariantCulture)})");
                return value;
            }

            throw Error(where, "must be an integer");
        }

        private float Float(JsonObject o, string key, string where, float fallback)
        {
            var node = o[key];
            if (node is null)
                return fallback;
            if (node is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var value) && double.IsFinite(value))
                return (float)value;
            throw Error(where, "must be a finite number");
        }

        private bool Bool(JsonObject o, string key, string where, bool fallback)
        {
            var node = o[key];
            if (node is null)
                return fallback;
            if (node is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False)
                return v.GetValue<bool>();
            throw Error(where, "must be true or false");
        }

        private float[]? Floats(JsonObject o, string key, string where, int count)
        {
            if (Array(o, key, where) is not { } array)
                return null;
            if (array.Count != count)
                throw Error(where, $"must have {count.ToString(CultureInfo.InvariantCulture)} numbers");
            var result = new float[count];
            for (var i = 0; i < count; i++)
            {
                if (array[i] is JsonValue v && v.GetValueKind() == JsonValueKind.Number && v.TryGetValue<double>(out var value) && double.IsFinite(value))
                    result[i] = (float)value;
                else
                    throw Error(where, "must contain only finite numbers");
            }

            return result;
        }
    }
}
