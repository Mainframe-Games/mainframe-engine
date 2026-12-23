using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Project;

public sealed class ProjectSettingsTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "mf-project-tests", Guid.NewGuid().ToString("N"));

    public ProjectSettingsTests() => Directory.CreateDirectory(_directory);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static ProjectSettings Parse(string json) => ProjectSettings.Parse(Encoding.UTF8.GetBytes(json), "test.mfproj");

    private static string Text(ProjectSettings settings) => Encoding.UTF8.GetString(settings.ToJson());

    internal static ProjectSettings Everything()
    {
        var s = new ProjectSettings
        {
            Name = "Space Game ✓",
            MainScene = "scn_0123456789ab",
            EngineVersion = "1.4.2",
            Version = "2026.9.2",
            UserDataName = "SpaceGame",
            IsDemo = true,
            Input = new InputMap().Bind("jump", "key:Space", "pad:A").Bind("move_left", "key:A", "axis:LeftX-").Bind("pause", "key:Escape", "pad:Start"),
        };
        s.Input.GetAction("move_left")!.Deadzone = 0.25f;
        s.Input.GetAction("jump")!.Label = "Jump ✓";
        s.Input.GetAction("jump")!.Group = "gameplay";
        s.Input.GetAction("pause")!.Rebindable = false;
        s.Assemblies.Add("SpaceGame");
        s.Steam.AppId = 480;
        s.Steam.DemoAppId = 481;
        s.Steam.DevAppIdFile = false;
        s.Steam.RestartThroughSteam = true;
        s.Window.Title = "Space!";
        s.Window.Width = 1920;
        s.Window.Height = 1080;
        s.Window.VSync = false;
        s.Window.MaxFps = 144;
        s.Window.Mode = WindowMode.Windowed;
        s.Window.Icon = "Assets/icon.png";
        s.Physics.TicksPerSecond = 120;
        s.Physics.MaxStepsPerFrame = 8;
        s.Physics.Physics3D.Gravity = new Vector3(0, -20, 0);
        s.Physics.Physics3D.SubstepCount = 2;
        s.Physics.Physics3D.VelocitySteps = 12;
        s.Physics.Physics3D.PositionSteps = 3;
        s.Physics.Physics3D.AllowDeactivation = false;
        s.Physics.Physics2D.Gravity = new Vector2(0, -500);
        s.Physics.Physics2D.PixelsPerMeter = 64;
        s.Physics.Physics2D.SubstepCount = 8;
        s.Physics.Physics2D.AllowSleep = false;
        s.Physics.Physics2D.EnableContinuous = false;
        s.Audio.Enabled = false;
        s.Audio.BusLayout = "res_00000000beef";
        s.Audio.SampleRate = 44100;
        s.Audio.BufferMilliseconds = 20;
        s.Localization.DefaultLocale = "es";
        s.Localization.SourceLocale = "en_GB";
        s.Localization.Fallbacks.AddRange(["es", "fr"]);
        s.Localization.LocaleDirectory = "Assets/lang";
        s.Localization.Domain = "game";
        s.Rendering.Exposure = 1.1f;
        s.Rendering.Shadows = ShadowQuality.Low;
        s.Ui.ReferenceResolution = new Vector2I(2560, 1440);
        s.Ui.MatchWidthOrHeight = 0.5f;
        s.Ui.MaxScale = 2f;
        s.Ui.MinScale = 0.75f;
        s.Loading.Async = false;
        s.Loading.Screen = "Assets/UI/loading.rml";
        s.Saves.MaxBytes = 1 << 20;
        s.Saves.Backups = 4;
        s.Saves.Compression = SaveCompression.Gzip;
        s.Saves.Thumbnails = true;
        s.Saves.ThumbnailWidth = 256;
        s.Saves.ThumbnailHeight = 144;
        s.Autoloads.Add(new AutoloadSettings { Name = "Music", Scene = "Assets/Autoload/Music.mfscene" });
        s.Autoloads.Add(new AutoloadSettings { Name = "Stats", Type = "GameStats", Enabled = false });
        var host = new PlayInstanceSettings { Label = "Host" };
        host.Arguments.AddRange(["--host", "--tile", "0:2"]);
        var joiner = new PlayInstanceSettings { Label = "Joiner", DelaySeconds = 2.5 };
        joiner.Arguments.AddRange(["--join", "--tile", "1:2"]);
        s.PlayInstances.AddRange([host, joiner]);
        return s;
    }

    private static void AssertSame(ProjectSettings expected, ProjectSettings actual)
    {
        Assert.Equal(expected.Name, actual.Name);
        Assert.Equal(expected.MainScene, actual.MainScene);
        Assert.Equal(expected.EngineVersion, actual.EngineVersion);
        Assert.Equal(expected.Version, actual.Version);
        Assert.Equal(expected.UserDataName, actual.UserDataName);
        Assert.Equal(expected.IsDemo, actual.IsDemo);
        Assert.Equivalent(expected.Steam, actual.Steam, strict: true);
        Assert.Equal(expected.Assemblies, actual.Assemblies);
        Assert.Equivalent(expected.Window, actual.Window, strict: true);
        Assert.Equal(expected.Physics.TicksPerSecond, actual.Physics.TicksPerSecond);
        Assert.Equal(expected.Physics.MaxStepsPerFrame, actual.Physics.MaxStepsPerFrame);
        Assert.Equivalent(expected.Physics.Physics3D, actual.Physics.Physics3D, strict: true);
        Assert.Equivalent(expected.Physics.Physics2D, actual.Physics.Physics2D, strict: true);
        Assert.Equivalent(expected.Audio, actual.Audio, strict: true);
        Assert.Equivalent(expected.Localization, actual.Localization, strict: true);
        Assert.Equivalent(expected.Rendering, actual.Rendering, strict: true);
        Assert.Equivalent(expected.Ui, actual.Ui, strict: true);
        Assert.Equivalent(expected.Loading, actual.Loading, strict: true);
        Assert.Equivalent(expected.Saves, actual.Saves, strict: true);
        Assert.Equal(expected.Autoloads.Select(a => (a.Name, a.Scene, a.Type, a.Enabled)), actual.Autoloads.Select(a => (a.Name, a.Scene, a.Type, a.Enabled)));
        Assert.Equal(expected.PlayInstances.Select(p => (p.Label, string.Join(' ', p.Arguments), p.DelaySeconds)),
            actual.PlayInstances.Select(p => (p.Label, string.Join(' ', p.Arguments), p.DelaySeconds)));
        Assert.Equal(expected.Input.Actions.Select(a => (a.Name, a.Deadzone, a.Label, a.Group, a.Rebindable, string.Join(' ', a.Bindings))),
            actual.Input.Actions.Select(a => (a.Name, a.Deadzone, a.Label, a.Group, a.Rebindable, string.Join(' ', a.Bindings))));
    }

    [Fact]
    public void DefaultsWriteOnlyTheIdentity()
    {
        var json = Text(new ProjectSettings { Name = "Tiny", EngineVersion = "0.3.0" });

        Assert.Equal("{\n  \"format\": 9,\n  \"name\": \"Tiny\",\n  \"engineVersion\": \"0.3.0\"\n}\n", json);
        AssertSame(new ProjectSettings { Name = "Tiny", EngineVersion = "0.3.0" }, Parse(json));
    }

    [Fact]
    public void EverySettingRoundTripsAndRewritesIdentically()
    {
        var original = Everything();
        var bytes = original.ToJson();
        var parsed = ProjectSettings.Parse(bytes, "x");

        AssertSame(original, parsed);
        Assert.Equal(bytes, parsed.ToJson());
        Assert.DoesNotContain("\r", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Contains("\"name\": \"Space Game ✓\"", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal); // not escaped
    }

    [Fact]
    public void GamesOpenMaximizedUnlessTheProjectSaysOtherwise()
    {
        var s = new ProjectSettings { Name = "Game" };
        Assert.Equal(WindowMode.Maximized, s.Window.Mode);
        Assert.Equal(WindowMode.Maximized, s.ToEngineOptions().WindowMode);
        Assert.DoesNotContain("\"mode\"", Encoding.UTF8.GetString(s.ToJson())); // the default is not written

        var windowed = ProjectSettings.Parse("""{ "format": 4, "name": "Game", "window": { "mode": "windowed", "width": 1600 } }"""u8);
        Assert.Equal(WindowMode.Windowed, windowed.Window.Mode);
        Assert.Contains("\"mode\": \"windowed\"", Encoding.UTF8.GetString(windowed.ToJson()));
        Assert.Equal(WindowMode.Fullscreen,
            ProjectSettings.Parse("""{ "format": 4, "name": "G", "window": { "mode": "fullscreen" } }"""u8).Window.Mode);

        // Automated runs open windowed at the project's size, whatever the project says.
        Assert.Equal(WindowMode.Windowed, GameHostOptions.Parse(["--max-frames", "10"]).Apply(s.ToEngineOptions()).WindowMode);
        Assert.Equal(WindowMode.Windowed, GameHostOptions.Parse(["--hidden"]).Apply(s.ToEngineOptions()).WindowMode);
        Assert.Equal(WindowMode.Windowed, GameHostOptions.Parse(["--windowed"]).Apply(s.ToEngineOptions()).WindowMode);
        Assert.Equal(WindowMode.Maximized, GameHostOptions.Parse([]).Apply(s.ToEngineOptions()).WindowMode);
    }

    [Fact]
    public void TheInputSectionIsHumanReadable()
    {
        var json = JsonNode.Parse(Text(Everything()))!;

        Assert.Equal("key:Space", (string?)json["input"]!["jump"]!["bindings"]![0]);
        Assert.Equal("pad:A", (string?)json["input"]!["jump"]!["bindings"]![1]);
        Assert.Equal("axis:LeftX-", (string?)json["input"]!["move_left"]!["bindings"]![1]);
        Assert.Equal(0.25, (double)json["input"]!["move_left"]!["deadzone"]!, 3);
        Assert.Null(json["input"]!["jump"]!["deadzone"]); // the default is not written
        Assert.Equal("Jump ✓", (string?)json["input"]!["jump"]!["label"]);
        Assert.Equal("gameplay", (string?)json["input"]!["jump"]!["group"]);
        Assert.False((bool)json["input"]!["pause"]!["rebindable"]!);
        Assert.Null(json["input"]!["move_left"]!["label"]);      // defaults (no label, no group, rebindable) are not written
        Assert.Null(json["input"]!["move_left"]!["group"]);
        Assert.Null(json["input"]!["jump"]!["rebindable"]);
        Assert.Equal("Low", (string?)json["rendering"]!["shadows"]);
    }

    [Fact]
    public void HandEditedFilesWithCommentsAndTrailingCommasLoad()
    {
        var s = Parse("""
            {
              // a hand edit
              "format": 1,
              "name": "Edited",
              "mainScene": "Assets/Scenes/Main.mfscene",
              "window": { "width": 640, "height": 480, },
              "input": { "fire": { "bindings": ["mouse:Left", "KEY:enter"] } },
            }
            """);

        Assert.Equal("Edited", s.Name);
        Assert.Equal(640, s.Window.Width);
        Assert.Equal(InputBinding.Key(Key.Enter), s.Input.GetAction("fire")!.Bindings[1]);
        Assert.Equal(EngineInfo.Version, s.EngineVersion); // missing → this engine
    }

    [Fact]
    public void UnknownSettingsAreIgnored()
    {
        var s = Parse("""{ "format": 1, "name": "N", "future": 1, "window": { "fullscreen": true } }""");

        Assert.Equal("N", s.Name);
    }

    [Theory]
    [InlineData("""{ "format": 1, "window": { "width": "wide" } }""", "window.width must be an integer")]
    [InlineData("""{ "format": 1, "window": { "width": 0 } }""", "window.width must be between 1 and 16384")]
    [InlineData("""{ "format": 1, "window": 3 }""", "window must be an object")]
    [InlineData("""{ "format": 1, "name": "" }""", "name is invalid")]
    [InlineData("""{ "format": 1, "physics": { "3d": { "gravity": [0, 1] } } }""", "physics.3d.gravity must have 3 numbers")]
    [InlineData("""{ "format": 1, "physics": { "2d": { "pixelsPerMeter": -1 } } }""", "physics.2d.pixelsPerMeter is invalid")]
    [InlineData("""{ "format": 1, "input": { "jump": { "bindings": ["key:Nope"] } } }""", "input.jump.bindings 'key:Nope' is not a binding")]
    [InlineData("""{ "format": 1, "input": { "jump": ["key:Space"] } }""", "input.jump must be an object")]
    [InlineData("""{ "format": 1, "rendering": { "shadows": "Ultra" } }""", "rendering.shadows 'Ultra' is not one of")]
    [InlineData("""{ "format": 1, "rendering": { "exposure": 0 } }""", "rendering.exposure is invalid")]
    [InlineData("""{ "format": 1, "autoloads": [ { "name": "A", "scene": "s", "type": "T" } ] }""", "needs exactly one of")]
    [InlineData("""{ "format": 1, "autoloads": [ { "name": "A", "type": "T" }, { "name": "A", "type": "U" } ] }""", "'A' is used by another autoload")]
    [InlineData("""{ "format": 1, "autoloads": [ { "name": "a/b", "type": "T" } ] }""", "must be a node name")]
    [InlineData("""{ "format": 1, "assemblies": [1] }""", "assemblies must contain only strings")]
    [InlineData("""{ "format": 99 }""", "has project format 99; this engine reads up to 9")]
    [InlineData("""{ "format": 0 }""", "invalid project format 0")]
    [InlineData("""[1, 2]""", "is not a JSON object")]
    [InlineData("""{ "format": 1, """, "is not valid JSON")]
    [InlineData("""{ "format": 1, "name": "A", "name": "B" }""", "is invalid")]
    [InlineData("""{ "format": 1, "window": { "width": 1, "width": 2 } }""", "is invalid")]
    public void InvalidFilesNameTheProblem(string json, string expected)
    {
        var e = Assert.Throws<InvalidDataException>(() => Parse(json));

        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
        Assert.Contains("test.mfproj", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OlderFormatsMigrateStepByStep()
    {
        // A pretend history: format 1 had a top-level "tickRate"; format 2 moved it into "physics"; format 3 renamed
        // "title" to "name".
        var order = new List<int>();
        ProjectMigration[] migrations =
        [
            new(2, root =>
            {
                order.Add(2);
                root["name"] = root["title"]?.DeepClone();
                root.Remove("title");
            }),
            new(1, root =>
            {
                order.Add(1);
                root["physics"] = new JsonObject { ["ticksPerSecond"] = root["tickRate"]!.DeepClone() };
                root.Remove("tickRate");
            }),
        ];

        var settings = ProjectSettingsFormat.Parse("""{ "format": 1, "title": "Old", "tickRate": 30 }"""u8, "old.mfproj", 3, migrations);

        Assert.Equal([1, 2], order);
        Assert.Equal("Old", settings.Name);
        Assert.Equal(30, settings.Physics.TicksPerSecond);

        var current = ProjectSettingsFormat.Parse("""{ "format": 3, "name": "New" }"""u8, "new.mfproj", 3, migrations);
        Assert.Equal("New", current.Name);
        Assert.Equal([1, 2], order); // no step ran for a current file
    }

    [Fact]
    public void Format1SteamAppIdMovesIntoTheSteamSection()
    {
        var s = Parse("""{ "format": 1, "name": "Old", "steamAppId": 480 }""");
        Assert.Equal(480u, s.Steam.AppId);
        Assert.Equal(0u, s.Steam.DemoAppId);
        Assert.False(s.IsDemo);
        Assert.Equal(480u, s.SteamAppId);

        var json = JsonNode.Parse(Text(s))!;
        Assert.Equal(ProjectSettingsFormat.Current, (int)json["format"]!);
        Assert.Null(json["steamAppId"]);
        Assert.Equal(480u, (uint)json["steam"]!["appId"]!);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void OlderProjectsKeepAConstantPixelSizeUi(int format)
    {
        // ADR 0181: format 3 added the "ui" section and new projects scale with the screen; a project made before keeps
        // the UI size it was made with, and says so in its file once saved.
        var s = Parse($$"""{ "format": {{format}}, "name": "Old" }""");
        Assert.Equal(UiScalingMode.ConstantPixelSize, s.Ui.ScaleMode);
        Assert.Equal(UiScalingMode.ConstantPixelSize, s.Ui.ToScaling().Mode);

        var json = JsonNode.Parse(Text(s))!;
        Assert.Equal(ProjectSettingsFormat.Current, (int)json["format"]!);
        Assert.Equal("ConstantPixelSize", (string?)json["ui"]!["scaleMode"]);
        Assert.Equal(UiScalingMode.ConstantPixelSize, Parse(Text(s)).Ui.ScaleMode);

        // A format-2 file that already chose a mode keeps its choice; the rest of the section is untouched.
        var chosen = Parse("""{ "format": 2, "ui": { "scaleMode": "ScaleWithScreenSize", "referenceResolution": [1280, 720] } }""");
        Assert.Equal(UiScalingMode.ScaleWithScreenSize, chosen.Ui.ScaleMode);
        Assert.Equal(new Vector2I(1280, 720), chosen.Ui.ReferenceResolution);
    }

    [Fact]
    public void Format3ContentPathsMoveToTheAssetsFolder()
    {
        // ADR 0197: format 4 renamed the content folder; every "Content/…" value follows, a bare "Content" does not.
        var s = Parse("""
            { "format": 3, "name": "Content", "mainScene": "Content/Scenes/Main.mfscene",
              "window": { "title": "Content/Title", "icon": "Content\\icon.png" },
              "audio": { "busLayout": "Content/Settings/AudioBusLayout.mfres" },
              "localization": { "directory": "Content/locale" },
              "loading": { "screen": "Content/UI/loading.rml" },
              "autoloads": [ { "name": "Music", "scene": "Content/Autoload/Music.mfscene" } ] }
            """);

        Assert.Equal("Content", s.Name);
        Assert.Equal("Assets/Scenes/Main.mfscene", s.MainScene);
        Assert.Equal("Assets/Title", s.Window.Title);
        Assert.Equal("Assets\\icon.png", s.Window.Icon);
        Assert.Equal("Assets/Settings/AudioBusLayout.mfres", s.Audio.BusLayout);
        Assert.Equal("Assets/locale", s.Localization.LocaleDirectory);
        Assert.Equal("Assets/UI/loading.rml", s.Loading.Screen);
        Assert.Equal("Assets/Autoload/Music.mfscene", s.Autoloads[0].Scene);
        Assert.Equal(ProjectSettingsFormat.Current, (int)JsonNode.Parse(Text(s))!["format"]!);
    }

    [Fact]
    public void NewProjectsScaleTheUiWithTheScreenFrom1080p()
    {
        var defaults = new ProjectSettings();
        Assert.Equal(UiScalingMode.ScaleWithScreenSize, defaults.Ui.ScaleMode);
        Assert.Equal(new Vector2I(1920, 1080), defaults.Ui.ReferenceResolution);
        Assert.Equal(1f, defaults.Ui.MatchWidthOrHeight);
        Assert.Equal((0f, 0f), (defaults.Ui.MinScale, defaults.Ui.MaxScale));
        Assert.Equal(UiScaling.ScaleWithScreenSize, defaults.Ui.ToScaling()); // record equality
        Assert.Equal(UiScalingMode.ScaleWithScreenSize, Parse("""{ "format": 3, "name": "New" }""").Ui.ScaleMode);
        Assert.Null(JsonNode.Parse(Text(defaults))!["ui"]); // defaults are not written

        var s = Everything();
        var scaling = s.Ui.ToScaling();
        Assert.Equal(new UiScaling
        {
            Mode = UiScalingMode.ScaleWithScreenSize,
            ReferenceResolution = new Vector2(2560, 1440),
            MatchWidthOrHeight = 0.5f,
            MinScale = 0.75f,
            MaxScale = 2f,
        }, scaling);
        var ui = JsonNode.Parse(Text(s))!["ui"]!;
        Assert.Equal([2560, 1440], ui["referenceResolution"]!.AsArray().Select(n => (int)n!));
        Assert.Null(ui["scaleMode"]);
    }

    [Theory]
    [InlineData("""{ "format": 3, "ui": { "scaleMode": "Huge" } }""", "ui.scaleMode 'Huge' is not one of")]
    [InlineData("""{ "format": 3, "ui": { "referenceResolution": [0, 1080] } }""", "ui.referenceResolution is invalid")]
    [InlineData("""{ "format": 3, "ui": { "referenceResolution": [1920.5, 1080] } }""", "ui.referenceResolution must be whole pixels")]
    [InlineData("""{ "format": 3, "ui": { "referenceResolution": [1920] } }""", "ui.referenceResolution must have 2 numbers")]
    [InlineData("""{ "format": 3, "ui": { "matchWidthOrHeight": 2 } }""", "ui.matchWidthOrHeight is invalid")]
    [InlineData("""{ "format": 3, "ui": { "minScale": -1 } }""", "ui.minScale is invalid")]
    [InlineData("""{ "format": 3, "ui": { "minScale": 2, "maxScale": 1 } }""", "is invalid")]
    [InlineData("""{ "format": 3, "ui": 1 }""", "ui must be an object")]
    public void InvalidUiSettingsNameTheProblem(string json, string expected)
    {
        var e = Assert.Throws<InvalidDataException>(() => Parse(json));
        Assert.Contains(expected, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheSavesSectionIsOptionalAndValidated()
    {
        var defaults = new ProjectSettings();
        Assert.Equal(16L * 1024 * 1024, defaults.Saves.MaxBytes);
        Assert.Equal(2, defaults.Saves.Backups);
        Assert.Equal(SaveCompression.None, defaults.Saves.Compression);
        Assert.False(defaults.Saves.Thumbnails);
        Assert.Equal((320, 180), (defaults.Saves.ThumbnailWidth, defaults.Saves.ThumbnailHeight));
        Assert.DoesNotContain("\"saves\"", Text(defaults), StringComparison.Ordinal);
        Assert.False(defaults.ToEngineOptions().EnableFrameCapture); // frame capture is opt-in

        var s = Parse("""{ "format": 3, "name": "G", "saves": { "compression": "gzip", "thumbnails": true, "thumbnail": { "height": 90 } } }""");
        Assert.Equal(SaveCompression.Gzip, s.Saves.Compression);
        Assert.True(s.Saves.Thumbnails);
        Assert.Equal((320, 90), (s.Saves.ThumbnailWidth, s.Saves.ThumbnailHeight));
        Assert.True(s.ToEngineOptions().EnableFrameCapture); // thumbnails need it
        var json = JsonNode.Parse(Text(s))!["saves"]!;
        Assert.Equal("gzip", (string?)json["compression"]);
        Assert.Null(json["maxBytes"]); // defaults are not written
        Assert.Equal(90, (int)json["thumbnail"]!["height"]!);
        Assert.Null(json["thumbnail"]!["width"]);

        Assert.Contains("saves.compression", Assert.Throws<InvalidDataException>(() => Parse("""{ "format": 3, "name": "G", "saves": { "compression": "zip" } }""")).Message, StringComparison.Ordinal);
        Assert.Contains("saves.backups", Assert.Throws<InvalidDataException>(() => Parse("""{ "format": 3, "name": "G", "saves": { "backups": 99 } }""")).Message, StringComparison.Ordinal);
        Assert.Contains("saves.maxBytes", Assert.Throws<InvalidDataException>(() => Parse("""{ "format": 3, "name": "G", "saves": { "maxBytes": 0 } }""")).Message, StringComparison.Ordinal);
        Assert.Contains("saves.thumbnail.width", Assert.Throws<InvalidDataException>(() => Parse("""{ "format": 3, "name": "G", "saves": { "thumbnail": { "width": -1 } } }""")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TheLoadingSectionDefaultsToAnAsyncStartWithTheEngineScreen()
    {
        // ADR 0183: every project loads its start scene asynchronously behind the engine's loading screen by default.
        var defaults = new ProjectSettings();
        Assert.True(defaults.Loading.Async);
        Assert.Null(defaults.Loading.Screen);
        Assert.DoesNotContain("\"loading\"", Text(defaults), StringComparison.Ordinal);

        var none = Parse("""{ "format": 3, "name": "G", "loading": { "screen": "" } }""");
        Assert.Equal("", none.Loading.Screen); // no loading screen, still async
        Assert.True(none.Loading.Async);
        Assert.Contains("\"screen\": \"\"", Text(none), StringComparison.Ordinal);

        var sync = Parse("""{ "format": 3, "name": "G", "loading": { "async": false } }""");
        Assert.False(sync.Loading.Async);
        var error = Assert.Throws<InvalidDataException>(() => Parse("""{ "format": 3, "name": "G", "loading": { "async": "yes" } }"""));
        Assert.Contains("loading.async", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AWindowWithOnlyStretchSettingsIsWritten()
    {
        // The window section used to be skipped unless one of its first six values changed, dropping stretch-only edits.
        var s = new ProjectSettings();
        s.Window.StretchMode = ContentScaleMode.CanvasItems;
        Assert.Equal(ContentScaleMode.CanvasItems, Parse(Text(s)).Window.StretchMode);
        s = new ProjectSettings();
        s.Window.ContentScale = 1f;
        Assert.Equal(1f, Parse(Text(s)).Window.ContentScale);
    }

    [Fact]
    public void TheSteamAppIdFollowsTheDemoFlag()
    {
        var s = new ProjectSettings();
        s.Steam.AppId = 480;
        s.Steam.DemoAppId = 481;
        Assert.Equal(480u, s.SteamAppId);
        Assert.Equal(480u, s.ToEngineOptions().SteamAppId);
        s.IsDemo = true;
        Assert.Equal(481u, s.SteamAppId);
        Assert.Equal(481u, s.ToEngineOptions().SteamAppId);

        s.Steam.DemoAppId = 0; // no demo app: Steam stays off in the demo
        Assert.Equal(0u, s.ToEngineOptions().SteamAppId);
    }

    [Fact]
    public void TheUserDataFolderFollowsUserDataNameNotTheProjectName()
    {
        var s = Parse("""{ "name": "Space Game", "userDataName": "SpaceGame" }""");
        Assert.Equal("SpaceGame", s.UserDataFolderName);

        s.Name = "Space Game 2"; // a rename keeps the players' folder
        Assert.Equal("SpaceGame", s.UserDataFolderName);
        Assert.Contains("\"userDataName\": \"SpaceGame\"", Text(s), StringComparison.Ordinal);

        s.UserDataName = " ";
        Assert.Null(s.UserDataName);
        Assert.Equal("Space Game 2", s.UserDataFolderName);
        Assert.DoesNotContain("userDataName", Text(s), StringComparison.Ordinal);
    }

    [Fact]
    public void AMissingMigrationStepIsAnError()
    {
        var e = Assert.Throws<InvalidDataException>(() =>
            ProjectSettingsFormat.Parse("""{ "format": 1 }"""u8, "gap.mfproj", 3, [new ProjectMigration(1, _ => { })]));

        Assert.Contains("no migration from project format 2 to 3", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UpgradeStampsTheCurrentFormat()
    {
        var root = new JsonObject { ["format"] = 1 };
        ProjectSettingsFormat.Upgrade(root, 1, 2, [new ProjectMigration(1, r => r["upgraded"] = true)], "x");

        Assert.Equal(2, (int)root["format"]!);
        Assert.True((bool)root["upgraded"]!);
    }

    [Fact]
    public void SaveAndLoadByFileOrFolder()
    {
        var settings = Everything();
        settings.Save(_directory);

        var file = Path.Combine(_directory, ProjectSettings.FileName);
        Assert.Equal(file, settings.FilePath);
        Assert.False(File.Exists(file + ".tmp"));

        var byFolder = ProjectSettings.Load(_directory);
        var byFile = ProjectSettings.Load(file);
        AssertSame(settings, byFolder);
        AssertSame(settings, byFile);
        Assert.Equal(file, byFolder.FilePath);
        Assert.Equal(_directory, byFolder.ProjectDirectory);

        Assert.Throws<FileNotFoundException>(() => ProjectSettings.Load(Path.Combine(_directory, "missing")));
    }

    [Fact]
    public void EngineOptionsCarryTheSettings()
    {
        var s = Everything();
        var o = s.ToEngineOptions();

        Assert.Equal("Space!", o.GameName);
        Assert.Equal((1920, 1080), (o.WindowSize.X, o.WindowSize.Y));
        Assert.Equal("Assets/icon.png", o.IconPath);
        Assert.False(o.VSync);
        Assert.Equal(120, o.PhysicsTicksPerSecond);
        Assert.Same(s.Physics.Physics3D, o.Physics3D);
        Assert.Same(s.Physics.Physics2D, o.Physics2D);
        Assert.Equal(481u, o.SteamAppId); // a demo starts Steam with the demo app id
        Assert.False(o.Audio.Enabled);
        Assert.Equal("res_00000000beef", o.Audio.BusLayoutPath);
        Assert.Equal(44100, o.Audio.SampleRate);
        Assert.Equal(20, o.Audio.BufferMilliseconds);
        Assert.Equal("es", o.Locale);
        Assert.NotNull(o.Localization);
        Assert.Equal("game", o.Localization.Domain);
        Assert.Equal("Assets/lang", o.Localization.LocaleDirectory);
        Assert.Equal("en_GB", o.Localization.SourceLocale);
        Assert.Equal(["es", "fr"], o.Localization.FallbackLocales);

        var defaults = new ProjectSettings().ToEngineOptions();
        Assert.Null(defaults.Locale); // the OS language when a catalog exists, else the source locale
        Assert.Equal(new MainframeEngine.Localization.LocalizationOptions(), defaults.Localization! with { FallbackLocales = [] });

        Assert.Equal("Untitled", new ProjectSettings { Name = "Untitled" }.ToEngineOptions().GameName); // title defaults to the name
    }

    [Fact]
    public void ShadowQualityLevelsScaleTheShadowBudget()
    {
        var low = ShadowQualitySettings.For(ShadowQuality.Low);
        var medium = ShadowQualitySettings.For(ShadowQuality.Medium);
        var high = ShadowQualitySettings.For(ShadowQuality.High);

        // High is exactly what a new shadow system starts with (the render tests and the Demo).
        Assert.Equal(new ShadowQualitySettings(ShadowPlanner.DefaultMaxAtlasSize, new ShadowPlanner().Filter, new ShadowPlanner().FilterRadius,
            new ShadowPlanner().CascadeLimit, new ShadowPlanner().ResolutionLimit, new ShadowPlanner().ContactShadows), high);
        // ADR 0167: PCSS (soft for a sun with an angular size, else Poisson 16) and contact shadows only on High.
        Assert.Equal((ShadowFilter.Pcss, true), (high.Filter, high.ContactShadows));
        Assert.False(medium.ContactShadows || low.ContactShadows);
        Assert.Equal((1024, ShadowFilter.Hard, 2, 1024), (low.MaxAtlasSize, low.Filter, low.CascadeLimit, low.ResolutionLimit));
        Assert.Equal((2048, ShadowFilter.Pcf3x3, 3, 2048), (medium.MaxAtlasSize, medium.Filter, medium.CascadeLimit, medium.ResolutionLimit));
        Assert.True(low.MaxAtlasSize < medium.MaxAtlasSize && medium.MaxAtlasSize < high.MaxAtlasSize);
        Assert.True(low.CascadeLimit < medium.CascadeLimit && medium.CascadeLimit < high.CascadeLimit);
        Assert.Equal(ShadowQuality.High, new ProjectSettings().Rendering.Shadows);
        Assert.Throws<ArgumentOutOfRangeException>(() => ShadowQualitySettings.For((ShadowQuality)42));
    }

    [Fact]
    public void TheRenderServerAppliesShadowQuality()
    {
        var render = new RenderServer(new HeadlessRenderer());
        Assert.Equal(ShadowQuality.High, render.ShadowQuality);
        render.ShadowQuality = ShadowQuality.Off;
        Assert.False(render.ShadowsEnabled);
        Assert.Null(render.Shadows);
        render.ShadowQuality = ShadowQuality.Medium;
        Assert.True(render.ShadowsEnabled);
        Assert.Throws<ArgumentOutOfRangeException>(() => render.ShadowQuality = (ShadowQuality)9);
        Assert.Equal(ShadowQuality.Medium, render.ShadowQuality);
    }

    [Theory]
    [InlineData("1.2.3", "1.2.9", false)]
    [InlineData("1.2.3", "1.3.0", true)]
    [InlineData("2.0.0", "1.0.0", true)]
    [InlineData("0.0.0-dev", "1.0.0", false)]
    [InlineData("1.0.0", "0.0.0-dev", false)]
    [InlineData("garbage", "1.0.0", false)]
    [InlineData("1.2.3+abc", "1.2.0-rc.1", false)]
    public void ReleaseComparisonIgnoresPatchAndDevBuilds(string project, string engine, bool different) =>
        Assert.Equal(different, EngineInfo.IsDifferentRelease(project, engine));

    [Fact]
    public void EngineVersionHasNoBuildMetadata()
    {
        Assert.False(string.IsNullOrWhiteSpace(EngineInfo.Version));
        Assert.DoesNotContain('+', EngineInfo.Version);
        Assert.Equal(EngineInfo.Version, new ProjectSettings().EngineVersion);
    }

    /// <summary>An <see cref="IRenderer"/> that is not an <see cref="IVulkanContext"/> (no shadow system is ever created).</summary>
    private sealed class HeadlessRenderer : IRenderer
    {
        public RenderingBackend Backend => RenderingBackend.Vulkan;
        public bool VSync { get; set; }
        public void OnResize(Silk.NET.Maths.Vector2D<int> newSize) { }
        public void BeginFrame() { }
        public void EndFrame() { }
        public void SetClearColor(float r, float g, float b, float a = 1) { }
        public void Clear() { }
        public void EnableDepthTest() { }
        public void DisableDepthTest() { }
        public void RequestCapture() { }

        public bool TryTakeCapture([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out FrameCapture? capture)
        {
            capture = null;
            return false;
        }

        public void Dispose() { }
    }

    [Fact]
    public void TheNavigationSectionRoundTripsAndConfiguresTheServer()
    {
        var settings = ProjectSettings.Parse("""{ "format": 7, "name": "Nav", "navigation": { "workers": 2, "asyncAgents": true } }"""u8);
        Assert.Equal(2, settings.Navigation.Workers);
        Assert.True(settings.Navigation.AsyncAgents);
        var json = JsonNode.Parse(Text(settings))!;
        Assert.Equal(2, (int)json["navigation"]!["workers"]!);
        Assert.True((bool)json["navigation"]!["asyncAgents"]!);

        using var server = new NavigationServer2D();
        settings.Navigation.ApplyTo(server);
        Assert.Equal(2, server.QueryWorkerCount);
        Assert.True(server.AsyncAgentsByDefault);

        var plain = ProjectSettings.Parse("""{ "format": 6, "name": "Old" }"""u8); // 6 → 7 changes nothing
        Assert.Null(plain.Navigation.Workers);
        Assert.False(plain.Navigation.AsyncAgents);
        Assert.Null(JsonNode.Parse(Text(plain))!["navigation"]); // all defaults: no section
        Assert.Throws<InvalidDataException>(() => ProjectSettings.Parse("""{ "format": 7, "navigation": { "workers": 65 } }"""u8));
    }

    [Fact]
    public void Format8sPhysicsSettingsBecomeJoltsSteps()
    {
        var settings = ProjectSettings.Parse("""
            { "format": 8, "name": "Old", "physics": { "3d": { "substeps": 2, "solverIterations": 9, "relaxationIterations": 0, "multiThreaded": false, "deterministic": true } } }
            """u8);
        Assert.Equal(2, settings.Physics.Physics3D.SubstepCount);
        Assert.Equal(15, settings.Physics.Physics3D.VelocitySteps);
        Assert.Equal(1, settings.Physics.Physics3D.PositionSteps); // Jolt needs one
        var written = JsonNode.Parse(Text(settings))!["physics"]!["3d"]!.AsObject();
        Assert.Equal(["substeps", "velocitySteps", "positionSteps"], written.Select(p => p.Key));

        // The old defaults, written out, are the new ones: no section.
        var plain = ProjectSettings.Parse("""{ "format": 8, "name": "Old", "physics": { "3d": { "solverIterations": 6, "relaxationIterations": 4 } } }"""u8);
        Assert.Null(JsonNode.Parse(Text(plain))!["physics"]);
    }

    [Fact]
    public void TheJobsSectionRoundTripsAndSetsTheWorkerCount()
    {
        var settings = ProjectSettings.Parse("""{ "format": 8, "name": "Jobs", "jobs": { "workers": 2 } }"""u8);
        Assert.Equal(2, settings.Jobs.Workers);
        Assert.Equal(2, (int)JsonNode.Parse(Text(settings))!["jobs"]!["workers"]!);

        using var jobs = new JobScheduler(5, "Settings job worker");
        settings.Jobs.ApplyTo(jobs);
        Assert.Equal(2, jobs.WorkerCount);

        var plain = ProjectSettings.Parse("""{ "format": 7, "name": "Old" }"""u8); // 7 → 8 changes nothing
        Assert.Null(plain.Jobs.Workers);
        Assert.Null(JsonNode.Parse(Text(plain))!["jobs"]); // automatic: no section
        plain.Jobs.ApplyTo(jobs);
        Assert.Equal(2, jobs.WorkerCount); // unset leaves the count alone
        Assert.Throws<InvalidDataException>(() => ProjectSettings.Parse("""{ "format": 8, "jobs": { "workers": 33 } }"""u8));
        Assert.Throws<ArgumentOutOfRangeException>(() => settings.Jobs.Workers = -1);
    }
}
