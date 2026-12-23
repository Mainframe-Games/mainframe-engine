using Silk.NET.Maths;

namespace MainframeEngine;

/// <summary>
/// A game project's settings — the contents of <c>project.mfproj</c> next to its <c>Assets/</c> folder: name, main
/// scene, game assemblies, demo build, window, physics, input map, audio, localization, rendering, Steam and autoloads, plus the
/// engine version the project was created with. <see cref="GameHost"/> applies them; the editor edits them.
/// </summary>
/// <remarks>
/// The file is JSON in the scene-format conventions (UTF-8, LF, indented, comments and trailing commas tolerated,
/// only non-default values written) with a <c>format</c> number; older formats are upgraded step by step on load
/// (<see cref="ProjectSettingsFormat"/>). See docs/engine/project-and-gamehost.md.
/// </remarks>
public sealed class ProjectSettings
{
    /// <summary>The project file's name.</summary>
    public const string FileName = "project.mfproj";

    /// <summary>Display name; the default window title and the user-data folder name.</summary>
    public string Name
    {
        get;
        set
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(value);
            field = value;
        }
    } = "Game";

    /// <summary>The game's own version (Godot's <c>application/config/version</c>); empty when the project sets none.</summary>
    public string Version { get; set; } = "";

    /// <summary>
    /// The user-data folder's name (Godot's <c>config/custom_user_dir_name</c>); null uses <see cref="Name"/>. Set it once
    /// and keep it, so renaming the project or its window title never orphans player saves and settings. New projects get
    /// their name.
    /// </summary>
    public string? UserDataName
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>The folder name <see cref="GameHost.UserDataDirectory"/> uses: <see cref="UserDataName"/>, else <see cref="Name"/>.</summary>
    public string UserDataFolderName => UserDataName ?? Name;

    /// <summary>The scene <see cref="GameHost"/> starts with: a UID (<c>scn_…</c>) or a <c>Assets/…</c> path.</summary>
    public string? MainScene { get; set; }

    /// <summary>
    /// The engine version the project was created with (or last upgraded to). New projects get
    /// <see cref="EngineInfo.Version"/>.
    /// </summary>
    public string EngineVersion { get; set; } = EngineInfo.Version;

    /// <summary>
    /// Game assemblies (names, without <c>.dll</c>) holding the project's node and resource types. <see cref="GameHost"/>
    /// loads them so their types register before any scene loads; the editor loads them into a collectible context.
    /// </summary>
    public List<string> Assemblies { get; } = [];

    /// <summary>
    /// This is the game's demo (a Steam demo: its own app on Steam, <see cref="SteamProjectSettings.DemoAppId"/>), not the
    /// full game. Game projects compile with <c>DEMO</c> defined when it is set (<c>#if DEMO</c>; the engine's
    /// <c>build/MainframeGame.props</c>, overridden per build with <c>-p:MainframeDemo=true|false</c>), and
    /// <see cref="GameHost"/> replaces it with the value the running game was built with.
    /// </summary>
    public bool IsDemo { get; set; }

    public WindowSettings Window { get; } = new();

    public PhysicsProjectSettings Physics { get; } = new();

    /// <summary>The project's actions; <see cref="GameHost"/> installs it as the tree's <see cref="InputState.Map"/>.</summary>
    public InputMap Input
    {
        get;
        set => field = value ?? throw new ArgumentNullException(nameof(value));
    } = new();

    public AudioProjectSettings Audio { get; } = new();

    public LocalizationProjectSettings Localization { get; } = new();

    public RenderingProjectSettings Rendering { get; } = new();

    /// <summary>The game UI's scale (<see cref="UiServer.Scaling"/>, ADR 0181); <see cref="GameHost"/> applies it.</summary>
    public UiProjectSettings Ui { get; } = new();

    public SteamProjectSettings Steam { get; } = new();

    /// <summary>How <see cref="GameHost"/> loads the start scene: on a worker thread behind a loading screen (ADR 0183).</summary>
    public LoadingProjectSettings Loading { get; } = new();

    /// <summary>Save games (<see cref="SaveServer"/>): size limit, backups, compression and thumbnails.</summary>
    public SavesProjectSettings Saves { get; } = new();

    /// <summary>Crash reports (<see cref="CrashReporter"/>, G15): the prompt, GPU breadcrumbs, native dumps and the upload endpoint.</summary>
    public CrashProjectSettings Crash { get; } = new();

    /// <summary>Navigation (G3.10): async query workers and the agents' default path mode.</summary>
    public NavigationProjectSettings Navigation { get; } = new();

    /// <summary>The job system (#242): its worker count.</summary>
    public JobsProjectSettings Jobs { get; } = new();

    /// <summary>
    /// The Steam app id this build starts Steam with (<see cref="EngineOptions.SteamAppId"/>):
    /// <see cref="SteamProjectSettings.DemoAppId"/> for a demo (<see cref="IsDemo"/>), else
    /// <see cref="SteamProjectSettings.AppId"/>. 0 leaves Steam alone.
    /// </summary>
    public uint SteamAppId => IsDemo ? Steam.DemoAppId : Steam.AppId;

    /// <summary>Singleton nodes added under the root before the main scene, in order (Godot's autoloads).</summary>
    public List<AutoloadSettings> Autoloads { get; } = [];

    /// <summary>
    /// The editor's Run › Play Instances (Godot's "Customize Run Instances"): processes launched together, each with its
    /// own game arguments and start delay, e.g. a host and two tiled joiners. Empty: the command plays the main scene once.
    /// </summary>
    public List<PlayInstanceSettings> PlayInstances { get; } = [];

    /// <summary>
    /// The <c>export</c> section: presets for the editor's File › Export, <c>mf-export</c> and (M12.7) mobile exports
    /// (docs/export/game-export.md). Names are unique. Exported builds carry none.
    /// </summary>
    public List<ExportPreset> ExportPresets { get; } = [];

    /// <summary>
    /// The key exports encrypt <c>Assets.mfpak</c> with (<c>packKey</c>: 32 bytes, base64; G19, ADR 0240), committed with the
    /// project: it ships inside the game anyway, and a stable key keeps rebuilds byte-identical and Steam patches small.
    /// Format 6's migration generates it; <c>MF_PACK_KEY</c> overrides it for an export. Exported builds carry none.
    /// </summary>
    public string? PackKey
    {
        get;
        set => field = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    /// <summary>
    /// The <see cref="PackKey"/> was generated while loading (the file has none yet): an export refuses to encrypt with a
    /// key that is not saved, since the next load would generate another (<c>pack-key-missing</c>). Saving clears it.
    /// </summary>
    public bool PackKeyUnsaved { get; set; }

    /// <summary>The file these settings were loaded from or last saved to (null for in-memory settings).</summary>
    public string? FilePath { get; internal set; }

    /// <summary>The folder holding <see cref="FilePath"/> (the project root), or null.</summary>
    public string? ProjectDirectory => FilePath is null ? null : Path.GetDirectoryName(FilePath);

    /// <summary>Reads <paramref name="path"/> (a <c>project.mfproj</c> file, or a folder containing one).</summary>
    public static ProjectSettings Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = ContentFiles.DirectoryExists(path) ? Path.Combine(path, FileName) : path;
        file = Path.GetFullPath(file);
        if (!ContentFiles.Exists(file))
            throw new FileNotFoundException($"No project file at '{file}'.", file);
        var settings = ProjectSettingsFormat.Parse(ContentFiles.ReadAllBytes(file), file);
        settings.FilePath = file;
        return settings;
    }

    /// <summary>
    /// The project file next to the application (<see cref="ContentPaths.BaseDirectory"/>), or null when there is none.
    /// </summary>
    public static ProjectSettings? LoadFromApplicationDirectory()
    {
        var file = Path.Combine(ContentPaths.BaseDirectory, FileName);
        return ContentFiles.Exists(file) ? Load(file) : null;
    }

    /// <summary>Parses <c>project.mfproj</c> JSON (older formats are upgraded); <paramref name="source"/> names it in errors.</summary>
    public static ProjectSettings Parse(ReadOnlySpan<byte> json, string source = FileName) => ProjectSettingsFormat.Parse(json, source);

    /// <summary>Serializes to <c>project.mfproj</c> JSON (current format, LF line endings).</summary>
    public byte[] ToJson() => ProjectSettingsFormat.Write(this);

    /// <summary>Writes the settings to <paramref name="path"/> (a file, or a folder to put <see cref="FileName"/> in).</summary>
    public void Save(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = Path.GetFullPath(Directory.Exists(path) ? Path.Combine(path, FileName) : path); // disk-io: saves to disk
        ResourceSaver.WriteAtomically(file, ToJson());
        FilePath = file;
        PackKeyUnsaved = false;
    }

    /// <summary>
    /// Engine options from these settings (window, VSync, physics, audio, localization, Steam, frame capture for save
    /// thumbnails). Settings that need a running engine (frame cap, exposure, shadow quality, input, autoloads, main scene)
    /// are applied by <see cref="GameHost"/>.
    /// </summary>
    public EngineOptions ToEngineOptions() => new()
    {
        EnableFrameCapture = Saves.Thumbnails,
        GpuBreadcrumbs = Crash.Enabled && Crash.GpuBreadcrumbs,
        GameName = Window.Title ?? Name,
        WindowSize = new Vector2D<int>(Window.Width, Window.Height),
        WindowMode = Window.Mode,
        ContentScale = Window.ContentScale,
        IconPath = Window.Icon,
        VSync = Window.VSync,
        PhysicsTicksPerSecond = Physics.TicksPerSecond,
        Physics3D = Physics.Physics3D,
        Physics2D = Physics.Physics2D,
        SteamAppId = SteamAppId,
        Locale = Localization.DefaultLocale,
        Localization = Localization.ToOptions(),
        Audio = new AudioOptions
        {
            Enabled = Audio.Enabled,
            BusLayoutPath = Audio.BusLayout,
            SampleRate = Audio.SampleRate,
            BufferMilliseconds = Audio.BufferMilliseconds,
        },
    };
}

/// <summary>The <c>window</c> section of <c>project.mfproj</c>.</summary>
public sealed class WindowSettings
{
    public const int DefaultWidth = 1280;
    public const int DefaultHeight = 720;

    /// <summary>Window title; null uses <see cref="ProjectSettings.Name"/>.</summary>
    public string? Title { get; set; }

    public int Width
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = DefaultWidth;

    public int Height
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = DefaultHeight;

    public bool VSync { get; set; } = true;

    /// <summary>
    /// How the game's window opens: <see cref="WindowMode.Maximized"/> (the default), or windowed at <see cref="Width"/> ×
    /// <see cref="Height"/>, or fullscreen. A player's saved choice (<see cref="UserSettings.WindowMode"/>) wins; automated
    /// runs (<c>--screenshot</c>, <c>--max-frames</c>, <c>--hidden</c>, <c>--record</c>) open windowed at the project's size.
    /// Restoring a maximized window returns to <see cref="Width"/> × <see cref="Height"/>.
    /// </summary>
    public WindowMode Mode
    {
        get;
        set
        {
            if (!Enum.IsDefined(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "Unknown window mode.");
            field = value;
        }
    } = WindowMode.Maximized;

    /// <summary>Frame-rate cap (<see cref="Engine.MaxFPS"/>) when VSync is off; 0 = unlimited.</summary>
    public int MaxFps
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>Window icon (a <c>Assets/…</c> PNG), or null.</summary>
    public string? Icon { get; set; }

    /// <summary>
    /// How 2D content scales with the window (Godot's <c>display/window/stretch/mode</c>); the base size is
    /// <see cref="Width"/> × <see cref="Height"/>. <see cref="ContentScaleMode.Disabled"/> (default): one canvas unit per pixel.
    /// </summary>
    public ContentScaleMode StretchMode { get; set; }

    /// <summary>Godot's <c>display/window/stretch/aspect</c> (default keep).</summary>
    public ContentScaleAspect StretchAspect { get; set; } = ContentScaleAspect.Keep;

    /// <summary>Godot's <c>display/window/stretch/scale</c>.</summary>
    public float StretchScale
    {
        get;
        set
        {
            if (!(value > 0) || !float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The stretch scale must be positive and finite.");
            field = value;
        }
    } = 1f;

    /// <summary>Godot's <c>display/window/stretch/scale_mode</c>.</summary>
    public ContentScaleStretch StretchScaleMode { get; set; }

    /// <summary>
    /// Pixels per point of <see cref="Width"/> × <see cref="Height"/> (<see cref="EngineOptions.ContentScale"/>). 0 (default):
    /// the size is in OS points (a Retina window is twice as many pixels). 1: the size is in pixels on every display, as in
    /// Godot (a 1920×1080 window is 960×540 points on a 2× screen).
    /// </summary>
    public float ContentScale
    {
        get;
        set
        {
            if (!(value >= 0) || !float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The content scale must be 0 or positive and finite.");
            field = value;
        }
    }
}

/// <summary>The <c>physics</c> section: the fixed tick and the 3D/2D server settings.</summary>
public sealed class PhysicsProjectSettings
{
    /// <summary>Fixed rate of <see cref="Node.OnPhysicsProcess"/> and the physics servers.</summary>
    public int TicksPerSecond
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1000);
            field = value;
        }
    } = 60;

    /// <summary>Most fixed steps one frame may run (<see cref="SceneTree.MaxPhysicsStepsPerFrame"/>).</summary>
    public int MaxStepsPerFrame
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 5;

    public PhysicsSettings3D Physics3D { get; } = new();

    public PhysicsSettings2D Physics2D { get; } = new();
}

/// <summary>The <c>audio</c> section (<see cref="AudioOptions"/>).</summary>
public sealed class AudioProjectSettings
{
    public bool Enabled { get; set; } = true;

    /// <summary>The bus layout resource (<c>.mfres</c> path or UID); null uses the built-in default layout.</summary>
    public string? BusLayout { get; set; } = AudioBusLayout.DefaultPath;

    public int SampleRate
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 8000);
            field = value;
        }
    } = 48000;

    public int BufferMilliseconds
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 10;
}

/// <summary>The <c>localization</c> section (the M9 <c>LocalizationOptions</c>).</summary>
public sealed class LocalizationProjectSettings
{
    /// <summary>The locale the game starts in (<c>es</c>, <c>pt_BR</c>); null picks the OS language when a catalog exists.</summary>
    public string? DefaultLocale { get; set; }

    /// <summary>The language msgids are written in; ends every fallback chain.</summary>
    public string SourceLocale { get; set; } = "en";

    /// <summary>Locales tried after the requested one and its parents, before <see cref="SourceLocale"/>.</summary>
    public List<string> Fallbacks { get; } = [];

    /// <summary>Folder holding one sub-folder per locale.</summary>
    public string LocaleDirectory { get; set; } = "Assets/locale";

    /// <summary>Catalog domain (<c>{Domain}.mo</c>).</summary>
    public string Domain { get; set; } = "messages";

    /// <summary>
    /// The <see cref="Localization.Tr"/> options for this section (<see cref="EngineOptions.Localization"/>; the engine
    /// passes them to <see cref="Localization.Tr.Configure"/> with <see cref="DefaultLocale"/> before any game code runs).
    /// </summary>
    public Localization.LocalizationOptions ToOptions() => new()
    {
        Domain = Domain,
        LocaleDirectory = LocaleDirectory,
        SourceLocale = SourceLocale,
        FallbackLocales = [.. Fallbacks],
    };
}

/// <summary>The <c>steam</c> section: Steamworks app ids and start-up behaviour (docs/networking/steamworks.md).</summary>
public sealed class SteamProjectSettings
{
    /// <summary>The full game's Steam app id; 0 (default) leaves Steam alone in full builds.</summary>
    public uint AppId { get; set; }

    /// <summary>
    /// The demo's Steam app id (a demo is a separate app on Steamworks), used by demo builds
    /// (<see cref="ProjectSettings.IsDemo"/>); 0 (default) leaves Steam alone in demo builds.
    /// </summary>
    public uint DemoAppId { get; set; }

    /// <summary>
    /// Development runs (started by the editor's Play, or a Debug build) write <c>steam_appid.txt</c> next to the game so
    /// Steam starts without the game being launched by Steam. Default true; shipped (Release) builds never write it.
    /// </summary>
    public bool DevAppIdFile { get; set; } = true;

    /// <summary>
    /// Shipped (Release) builds started outside Steam ask Steam to relaunch them through the Steam client and exit
    /// (<see cref="MainframeEngine.Steam.RestartAppIfNecessary"/>), so ownership and the overlay always apply. Default
    /// false; development runs never restart.
    /// </summary>
    public bool RestartThroughSteam { get; set; }
}

/// <summary>The <c>rendering</c> section.</summary>
public sealed class RenderingProjectSettings
{
    /// <summary>Exposure the renderer starts with (<see cref="IVulkanContext.Exposure"/>).</summary>
    public float Exposure
    {
        get;
        set
        {
            if (!(value > 0) || !float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "Exposure must be positive and finite.");
            field = value;
        }
    } = IVulkanContext.DefaultExposure;

    /// <summary>
    /// Shadow quality (<see cref="RenderServer.ShadowQuality"/>). <see cref="ShadowQuality.Off"/> disables shadow maps;
    /// the other levels select the shadow budget — atlas size, PCF filter, cascades, map resolution
    /// (<see cref="ShadowQualitySettings.For"/>). Default <see cref="ShadowQuality.High"/>, the engine's defaults.
    /// </summary>
    public ShadowQuality Shadows { get; set; } = ShadowQuality.High;

    /// <summary>
    /// Anti-aliasing of the main view (<see cref="IVulkanContext.AntiAliasing"/>, ADR 0154, ADR 0166): none (default),
    /// FXAA on the tonemapped image, or TAA on the HDR image; both under the UI.
    /// </summary>
    public AntiAliasing AntiAliasing { get; set; } = AntiAliasing.None;

    /// <summary>
    /// The sharpen after TAA, 0 (off) to 1 (<see cref="IVulkanContext.TaaSharpness"/>, ADR 0166; default
    /// <see cref="IVulkanContext.DefaultTaaSharpness"/>). Only with <see cref="AntiAliasing.Taa"/>.
    /// </summary>
    public float TaaSharpness
    {
        get;
        set
        {
            if (!(value >= 0f && value <= 1f))
                throw new ArgumentOutOfRangeException(nameof(value), value, "TAA sharpness must be between 0 and 1.");
            field = value;
        }
    } = IVulkanContext.DefaultTaaSharpness;

    /// <summary>
    /// TAA keeps its history at twice the output resolution on each side (<see cref="IVulkanContext.TaaSupersampledHistory"/>,
    /// ADR 0304; off by default): moving edges stay sharper, at four times the history's memory (about 470 MB at
    /// 2560 × 1440) and about three times TAA's GPU time.
    /// </summary>
    public bool TaaSupersampledHistory { get; set; }

    /// <summary>
    /// Screen-space reflections of refracting water (<see cref="RenderServer.WaterSsr"/>, ADR 0173): Off (sky only), Low
    /// (default) or High.
    /// </summary>
    public WaterSsrQuality WaterSsr { get; set; } = WaterSsrQuality.Low;

    /// <summary>
    /// How far, in metres along the reflected ray, water's screen-space reflections reach
    /// (<see cref="RenderServer.WaterSsrMaxDistance"/>, ADR 0299): a cap on the trace. 0 (default) traces to the screen edge.
    /// Finite and at least 0.
    /// </summary>
    public float WaterSsrMaxDistance
    {
        get;
        set
        {
            if (!(value >= 0f && float.IsFinite(value)))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The water SSR distance must be finite and at least 0.");
            field = value;
        }
    }

    /// <summary>
    /// How finely volumetric fog is marched (<see cref="RenderServer.VolumetricFogQuality"/>, G8e.3, ADR 0276): High
    /// (default; half resolution, 24 steps) or Medium (quarter resolution, 12 steps).
    /// </summary>
    public VolumetricFogQuality VolumetricFogQuality { get; set; } = VolumetricFogQuality.High;

    /// <summary>
    /// The physical sky's cloud tier (<see cref="RenderServer.CloudQuality"/>, ADR 0297): Volumetric (default; a quarter
    /// resolution ray march) or Layer (a 2D layer drawn by the sky shader, the low-end fallback). Same clouds, same shadows.
    /// </summary>
    public CloudQuality CloudQuality { get; set; } = CloudQuality.Volumetric;

    /// <summary>
    /// The largest projected error, in pixels, a mesh level of detail may have and still draw (G6.4, Godot's
    /// <c>mesh_lod_threshold</c>; <see cref="RenderServer.MeshLodThreshold"/>; default 1). Higher is faster and coarser;
    /// 0 always draws the full surfaces.
    /// </summary>
    public float MeshLodThreshold
    {
        get;
        set
        {
            if (!(value >= 0f) || !float.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The mesh LOD threshold must be finite and not negative.");
            field = value;
        }
    } = 1f;

    /// <summary>
    /// How the 3D view upscales from its render resolution (Godot's <c>scaling_3d_mode</c>; <see cref="IVulkanContext.Scaling3DMode"/>,
    /// ADR 0174): bilinear (default), FSR 1 or TAAU (which turns TAA on). Only with a <see cref="Scaling3DScale"/> below 1.
    /// </summary>
    public Scaling3DMode Scaling3DMode { get; set; } = Scaling3DMode.Bilinear;

    /// <summary>
    /// The 3D view's render scale, 0.25–1 (Godot's <c>scaling_3d_scale</c>; <see cref="IVulkanContext.Scaling3DScale"/>,
    /// ADR 0174; default 1, native). The 2D canvas and UI always render at the window's resolution.
    /// </summary>
    public float Scaling3DScale
    {
        get;
        set
        {
            if (!(value >= RenderScaling.MinScale && value <= RenderScaling.MaxScale))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The 3D scale must be between 0.25 and 1.");
            field = value;
        }
    } = RenderScaling.MaxScale;

    /// <summary>
    /// RCAS's attenuation after an FSR 1 upscale, in stops: 0 is the sharpest, 2 the softest (Godot's <c>fsr_sharpness</c>;
    /// <see cref="IVulkanContext.FsrSharpness"/>; default <see cref="RenderScaling.DefaultFsrSharpness"/>).
    /// </summary>
    public float FsrSharpness
    {
        get;
        set
        {
            if (!(value >= 0f && value <= RenderScaling.MaxFsrSharpness))
                throw new ArgumentOutOfRangeException(nameof(value), value, "FSR sharpness must be between 0 and 2.");
            field = value;
        }
    } = RenderScaling.DefaultFsrSharpness;

    /// <summary>
    /// Texture mip streaming (ADR 0302, docs/rendering/texture-streaming.md; <see cref="RenderServer.TextureStreaming"/>):
    /// KTX2 textures with stored mips load their small levels with the scene and stream finer ones as the camera needs
    /// them, under <see cref="TextureBudgetMB"/>. Off by default.
    /// </summary>
    public bool TextureStreaming { get; set; }

    /// <summary>
    /// The GPU memory streamed textures and everything resident whole may take, MB (<see cref="RenderServer.TextureBudgetMB"/>;
    /// default 1024). Only with <see cref="TextureStreaming"/>.
    /// </summary>
    public int TextureBudgetMB
    {
        get;
        set
        {
            if (value < 16)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The texture budget must be at least 16 MB.");
            field = value;
        }
    } = 1024;

    /// <summary>
    /// Opaque background of the 2D canvas (<see cref="CanvasServer.ClearColor"/>; a 2D game: Godot's viewport clear colour,
    /// gamma-space RGBA), or null (default) to draw the canvas over the 3D scene.
    /// </summary>
    public System.Numerics.Vector4? CanvasClearColor { get; set; }
}

/// <summary>
/// The <c>ui</c> section: how every game UI (each <see cref="UiLayer"/> in <see cref="UiScaleMode.Project"/> mode, the
/// developer overlay, the RmlUi debugger) scales with the window — Unity's <c>CanvasScaler</c> (ADR 0181). New projects
/// scale with the screen from a 1920×1080 reference; projects from before format 3 keep
/// <see cref="UiScalingMode.ConstantPixelSize"/> (the migration writes it).
/// </summary>
public sealed class UiProjectSettings
{
    /// <summary><see cref="UiScalingMode.ScaleWithScreenSize"/> (default) or <see cref="UiScalingMode.ConstantPixelSize"/> (dp = the display's pixels per point).</summary>
    public UiScalingMode ScaleMode { get; set; } = UiScalingMode.ScaleWithScreenSize;

    /// <summary>The resolution (pixels) the UI is authored for: 1 dp = 1 pixel there. Default 1920×1080.</summary>
    public Vector2I ReferenceResolution
    {
        get;
        set
        {
            if (value.X < 1 || value.Y < 1 || value.X > 16384 || value.Y > 16384)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The reference resolution must be between 1×1 and 16384×16384.");
            field = value;
        }
    } = new(1920, 1080);

    /// <summary>0 = scale with the width, 1 = with the height (default), between: a log-space blend (<see cref="UiScaling.MatchWidthOrHeight"/>).</summary>
    public float MatchWidthOrHeight
    {
        get;
        set
        {
            if (!(value >= 0f && value <= 1f))
                throw new ArgumentOutOfRangeException(nameof(value), value, "Match width or height must be between 0 and 1.");
            field = value;
        }
    } = 1f;

    /// <summary>Smallest UI scale (pixels per dp) when scaling with the screen; 0 (default) = no limit.</summary>
    public float MinScale
    {
        get;
        set
        {
            if (!(value >= 0f) || !float.IsFinite(value) || (MaxScale > 0f && value > MaxScale))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The minimum scale must be 0 (none) or positive, and not above the maximum.");
            field = value;
        }
    }

    /// <summary>Largest UI scale (pixels per dp) when scaling with the screen; 0 (default) = no limit.</summary>
    public float MaxScale
    {
        get;
        set
        {
            if (!(value >= 0f) || !float.IsFinite(value) || (value > 0f && value < MinScale))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum scale must be 0 (none) or positive, and not below the minimum.");
            field = value;
        }
    }

    /// <summary>The <see cref="UiServer.Scaling"/> these settings describe.</summary>
    public UiScaling ToScaling() => new()
    {
        Mode = ScaleMode,
        ReferenceResolution = new System.Numerics.Vector2(ReferenceResolution.X, ReferenceResolution.Y),
        MatchWidthOrHeight = MatchWidthOrHeight,
        MinScale = MinScale,
        MaxScale = MaxScale,
    };
}

/// <summary>
/// The <c>loading</c> section (ADR 0183): <see cref="GameHost"/> loads the start scene with
/// <see cref="SceneTree.ChangeSceneToFileAsync"/> and shows a <see cref="LoadingScreen"/> while it loads, so the window
/// answers and animates from its first frame instead of freezing until the scene is ready.
/// </summary>
public sealed class LoadingProjectSettings
{
    /// <summary>Load the start scene asynchronously with a loading screen (default); false loads it synchronously, as before.</summary>
    public bool Async { get; set; } = true;

    /// <summary>
    /// The loading screen's document (<c>Assets/…</c> <c>.rml</c> binding the <c>loading</c> data model); null (default) is
    /// the engine's (<see cref="LoadingScreen.DefaultSource"/>), an empty string shows none.
    /// </summary>
    public string? Screen { get; set; }
}

/// <summary>
/// The <c>navigation</c> section of <c>project.mfproj</c> (G3.10), applied to the <see cref="NavigationServer2D"/> by
/// <see cref="GameHost"/> and <see cref="HeadlessHost"/>. Every key is optional.
/// </summary>
public sealed class NavigationProjectSettings
{
    /// <summary>
    /// Threads for async path queries (<c>workers</c>; null = automatic: a quarter of the processors, 1–4; 0 runs them on
    /// the main thread at the next sync).
    /// </summary>
    public int? Workers
    {
        get;
        set
        {
            if (value is < 0 or > 64)
                throw new ArgumentOutOfRangeException(nameof(value), "navigation.workers is 0 to 64.");
            field = value;
        }
    }

    /// <summary>Agents whose path mode is the project default path asynchronously (<c>asyncAgents</c>; default false).</summary>
    public bool AsyncAgents { get; set; }

    /// <summary>Applies the section to <paramref name="server"/>.</summary>
    public void ApplyTo(NavigationServer2D server)
    {
        ArgumentNullException.ThrowIfNull(server);
        if (Workers is { } workers)
            server.QueryWorkerCount = workers;
        server.AsyncAgentsByDefault = AsyncAgents;
    }
}

/// <summary>
/// The <c>jobs</c> section of <c>project.mfproj</c> (#242), applied to <see cref="MainframeEngine.Jobs"/> by
/// <see cref="GameHost"/> and <see cref="HeadlessHost"/> before the first frame. Every key is optional.
/// </summary>
public sealed class JobsProjectSettings
{
    /// <summary>
    /// Job worker threads (<c>workers</c>; null = automatic: one fewer than the processors; 0 runs every job on the thread
    /// that completes it).
    /// </summary>
    public int? Workers
    {
        get;
        set
        {
            if (value is < 0 or > JobScheduler.MaxWorkers)
                throw new ArgumentOutOfRangeException(nameof(value), "jobs.workers is 0 to 32.");
            field = value;
        }
    }

    /// <summary>Sets <see cref="MainframeEngine.Jobs.WorkerCount"/> when <see cref="Workers"/> is set.</summary>
    public void Apply()
    {
        if (Workers is not null)
            ApplyTo(MainframeEngine.Jobs.Shared);
    }

    internal void ApplyTo(JobScheduler jobs)
    {
        if (Workers is { } workers)
            jobs.WorkerCount = workers;
    }
}

/// <summary>
/// The <c>saves</c> section of <c>project.mfproj</c>: how <see cref="SaveServer"/> writes save games
/// (<see cref="SaveOptions.FromProject"/>). Every key is optional.
/// </summary>
public sealed class SavesProjectSettings
{
    public const long DefaultMaxBytes = 16L * 1024 * 1024;
    public const int DefaultBackups = 2;
    public const int DefaultThumbnailWidth = 320;
    public const int DefaultThumbnailHeight = 180;

    /// <summary>The largest payload a save may have (uncompressed bytes; <c>maxBytes</c>, default 16 MiB).</summary>
    public long MaxBytes
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = DefaultMaxBytes;

    /// <summary>Previous versions kept per slot (<c>backups</c>, 0..<see cref="DurableFile.MaxBackups"/>, default 2).</summary>
    public int Backups
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, DurableFile.MaxBackups);
            field = value;
        }
    } = DefaultBackups;

    /// <summary>How payloads are stored (<c>compression</c>: <c>"none"</c> or <c>"gzip"</c>).</summary>
    public SaveCompression Compression { get; set; }

    /// <summary>
    /// Save thumbnails (<c>thumbnails</c>, default off): <see cref="GameHost"/> then starts the engine with frame capture
    /// (<see cref="EngineOptions.EnableFrameCapture"/>), which slows some drivers, so it is opt-in.
    /// </summary>
    public bool Thumbnails { get; set; }

    /// <summary>Thumbnail width in pixels (<c>thumbnail.width</c>, default 320).</summary>
    public int ThumbnailWidth
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 4096);
            field = value;
        }
    } = DefaultThumbnailWidth;

    /// <summary>Thumbnail height in pixels (<c>thumbnail.height</c>, default 180).</summary>
    public int ThumbnailHeight
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 4096);
            field = value;
        }
    } = DefaultThumbnailHeight;
}

/// <summary>Whether the next start shows the player <see cref="CrashPrompt"/> (<c>crash.prompt</c>).</summary>
public enum CrashPromptMode
{
    /// <summary>Show the prompt once per unhandled report (default).</summary>
    Ask,

    /// <summary>No prompt: the game has its own flow (<see cref="CrashReporter.PendingReports"/>).</summary>
    None,
}

/// <summary>Native dumps for shipped desktop games (<c>crash.nativeDumps</c>, ADR 0221): the .NET runtime's <c>createdump</c>.</summary>
public enum NativeDumpMode
{
    /// <summary>No dumps (default): native crashes are noticed through the session sentinel only.</summary>
    Off,

    /// <summary>Triage dumps: stacks, no memory (small).</summary>
    Triage,

    /// <summary>Mini dumps: stacks and some memory (tens of MB).</summary>
    Mini,

    /// <summary>Heap dumps: the managed heap too (hundreds of MB).</summary>
    Heap,
}

/// <summary>What <see cref="HttpCrashUploader"/> sends (<c>crash.upload.format</c>).</summary>
public enum CrashUploadFormat
{
    /// <summary>A Sentry envelope (an event, breadcrumbs, attachments) to <c>/api/&lt;project&gt;/envelope/</c> of the DSN.</summary>
    SentryEnvelope,

    /// <summary>A multipart POST of the bundle as a zip to the game's own endpoint.</summary>
    Zip,
}

/// <summary>When reports are sent (<c>crash.upload.mode</c>).</summary>
public enum CrashUploadMode
{
    /// <summary>Only when the player presses Send report (default).</summary>
    Ask,

    /// <summary>On the next start while the player's consent (<see cref="CrashReporter.UploadConsent"/>) is on.</summary>
    Consented,
}

/// <summary>The <c>crash.upload</c> object: where and how reports go (nothing is sent without <see cref="Url"/>).</summary>
public sealed class CrashUploadSettings
{
    /// <summary>The endpoint: a Sentry DSN (<c>https://key@host/project</c>) or the game's URL; empty sends nothing.</summary>
    public string Url { get; set; } = "";

    public CrashUploadFormat Format { get; set; }

    public CrashUploadMode Mode { get; set; }

    /// <summary>Send <c>log.txt</c> (game logs can hold player names or chat; ADR 0222 keeps the default on).</summary>
    public bool IncludeLog { get; set; } = true;

    /// <summary>Send native dumps (large, and they hold memory).</summary>
    public bool IncludeDumps { get; set; }
}

/// <summary>The <c>crash</c> section of <c>project.mfproj</c> (docs/tools/crash-reporting.md). Every key is optional.</summary>
public sealed class CrashProjectSettings
{
    /// <summary>Report crashes at all (default true).</summary>
    public bool Enabled { get; set; } = true;

    public CrashPromptMode Prompt { get; set; }

    /// <summary>Log entries kept for a report (<c>logEntries</c>, 1–10000, default 200).</summary>
    public int LogEntries
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 10_000);
            field = value;
        }
    } = CrashReporterOptions.DefaultLogEntries;

    /// <summary>Bundles kept (<c>maxReports</c>, 1–1000, default 10).</summary>
    public int MaxReports
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 1000);
            field = value;
        }
    } = CrashReporterOptions.DefaultMaxReports;

    /// <summary>Per-pass GPU breadcrumbs, so a lost device names the passes in flight (default true; <see cref="EngineOptions.GpuBreadcrumbs"/>).</summary>
    public bool GpuBreadcrumbs { get; set; } = true;

    public NativeDumpMode NativeDumps { get; set; }

    public CrashUploadSettings Upload { get; } = new();
}

/// <summary>One process of <see cref="ProjectSettings.PlayInstances"/>.</summary>
public sealed class PlayInstanceSettings
{
    /// <summary>The instance's label in the editor (its toolbar chip and log prefix).</summary>
    public required string Label { get; set; }

    /// <summary>The game's own arguments (passed after <c>++</c>, <see cref="GameHost.UserArgs"/>), e.g. <c>--host --tile 0:2</c>.</summary>
    public List<string> Arguments { get; } = [];

    /// <summary>Seconds after the first instance starts (a joiner waits for the host to listen).</summary>
    public double DelaySeconds { get; set; }
}

/// <summary>
/// One autoload: a node created at startup and added under the root as <c>/root/{Name}</c>, before the main scene,
/// living for the whole game. Either a scene (<see cref="Scene"/>) or a registered node type (<see cref="Type"/>).
/// </summary>
public sealed class AutoloadSettings
{
    /// <summary>The node's name under the root (must be unique among autoloads).</summary>
    public required string Name { get; set; }

    /// <summary>A scene (UID or <c>Assets/…</c> path) to instantiate.</summary>
    public string? Scene { get; set; }

    /// <summary>A registered node type name (<see cref="Serialization.TypeRegistry"/>) to create.</summary>
    public string? Type { get; set; }

    /// <summary>Disabled autoloads stay in the file but are not created.</summary>
    public bool Enabled { get; set; } = true;
}
