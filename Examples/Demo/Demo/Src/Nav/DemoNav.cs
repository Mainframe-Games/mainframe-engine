using System.Globalization;
using MainframeEngine;
using MainframeEngine.Ecs;
using MainframeEngine.Localization;
using MainframeEngine.UI.Rml;

namespace Demo;

/// <summary>
/// The bar on top, which stays while the scenes change. Two rows: the scene categories (with FPS, language picker and the settings menu: gear, F12 hint,
/// F10 / Start), and under them the open category's scenes. The input actions <c>scene_next</c>/<c>scene_prev</c> (Page Down/Up, RB/LB) step through every
/// scene, crossing categories; <c>category_…</c> (the number keys) open a category; <c>quit</c> (Escape) quits.
/// Debug builds also have buttons for the developer tools: edit mode and Studio.
/// </summary>
public sealed partial class DemoNav
{
    /// <summary>
    /// The Demo's own argument <c>++ --clean</c>: no nav bar and no scene panel, only the scene (the website's clips).
    /// World-space UI and HUD markers stay, they are the scene.
    /// </summary>
    public const string CleanArg = "--clean";

    /// <summary>What the Studio button opens the first time: the song of the Music scene.</summary>
    public const string Song = "Assets/Music/adaptive_theme.mfsong";

    private static readonly StringName s_categories = "categories", s_scenes = "scenes", s_locales = "locales", s_locale = "locale", s_fps = "fps";
    private static readonly StringName s_category = "category", s_open = "open", s_settings = "settings", s_next = "scene_next", s_previous = "scene_prev", s_quit = "quit";
    private static readonly StringName s_edit = "edit", s_studio = "studio", s_hasEdit = "has_edit", s_hasStudio = "has_studio";
    private static readonly StringName[] s_categoryActions = [.. DemoScenes.Categories.Select(static it => (StringName)("category_" + it.Id))];

    private static readonly RmlStructType<Tab> s_tab = new RmlStructType<Tab>()
        .Member("title", static t => t.Title)
        .Member("index", static t => t.Index)
        .Member("active", static t => t.Active);

    private readonly bool _clean;
    private readonly Tab[] _categories = [.. DemoScenes.Categories.Select(static (_, i) => new Tab { Index = i })];
    private readonly Tab[] _scenes = [.. DemoScenes.All.Select(static (_, i) => new Tab { Index = i })];
    private readonly int[] _lastInCategory = [.. DemoScenes.Categories.Select(static it => DemoScenes.All.TakeWhile(scene => scene.Category != it.Id).Count())];
    private readonly DevOverlay? _tools; // null without a window
    private bool _openSettings;
    private bool _studioWasOpened;
    private SceneEntities? _entities;
    private string? _locale;
    private int _scene = -1;
    private int _category;
    private float _sinceFps = 1f; // the first frame shows a number already

    private sealed class Tab
    {
        public required int Index { get; init; }
        public string Title { get; set; } = "";
        public bool Active { get; set; }
    }

    private DemoNav(Entity page, DevOverlay? tools, bool clean, bool openSettings) => (Page, _tools, _clean, _openSettings) = (page, tools, clean, openSettings);

    /// <summary>The entity with the bar's <see cref="UiPage"/>.</summary>
    public Entity Page { get; }

    /// <summary>The scene that is open, of <see cref="DemoScenes.All"/>; empty for none of them.</summary>
    public string ActiveId => _scene < 0 ? "" : DemoScenes.All[_scene].Id;

    /// <summary>The open category's id (<see cref="DemoScenes.Categories"/>).</summary>
    public string ActiveCategory => DemoScenes.Categories[_category].Id;

    /// <summary>Adds the bar to the game, with its systems.</summary>
    /// <param name="args">The Demo's own arguments: <see cref="CleanArg"/>, and <c>--settings</c> for a start with the settings menu open (build/demo-screenshots.sh).</param>
    public static DemoNav AddTo(SceneTree tree, IReadOnlyList<string> args)
    {
        var clean = args.Contains(CleanArg);
        var page = tree.World.Spawn(new UiPage("Assets/Nav/nav.rml") { Layer = 100, AutoFocus = false, Visible = !clean });
        var nav = new DemoNav(page, tree.Servers.Get<DevOverlay>(), clean, args.Contains("--settings"));
        tree.World.SetResource(nav);
        AddSystems(tree.Schedules);
        return nav;
    }

    /// <summary>What the player asks for. Also while the settings menu pauses the game, and alone in the world, since another language concerns everything.</summary>
    [System(Schedule.PostUpdate)]
    private static void Obey(World world, EventReader<ActionInput> input, EventReader<UiAction> actions, ResMut<NextScene> next, ResMut<SettingsScreen> settings, ResMut<GameExit> exit)
    {
        var nav = world.Resource<DemoNav>();
        var wanted = -1;
        var openSettings = nav._openSettings;
        nav._openSettings = false;
        foreach (ref readonly var it in actions)
        {
            if (it.Page != nav.Page)
                continue;
            if (it.Action == s_category)
                wanted = nav._lastInCategory[int.Parse(it.Value, CultureInfo.InvariantCulture)];
            else if (it.Action == s_open)
                wanted = int.Parse(it.Value, CultureInfo.InvariantCulture);
            else if (it.Action == s_settings)
                openSettings = true;
            else if (it.Action == s_edit)
                nav._tools?.ToggleEditMode();
            else if (it.Action == s_studio)
                nav.OpenStudio();
            else if (it.Action == s_locale)
                SetLanguage(it.Value);
        }

        foreach (ref readonly var it in input)
        {
            if (!it.Pressed)
                continue;
            if (it.Action == s_settings)
                openSettings = true;
            else if (it.Action == s_next)
                wanted = nav._scene < 0 ? 0 : (nav._scene + 1) % DemoScenes.All.Count;
            else if (it.Action == s_previous)
                wanted = nav._scene < 0 ? 0 : (nav._scene + DemoScenes.All.Count - 1) % DemoScenes.All.Count;
            else if (it.Action == s_quit)
                exit.Value.Quit();
            else if (Array.IndexOf(s_categoryActions, it.Action) is >= 0 and var category)
                wanted = nav._lastInCategory[category];
        }

        if (wanted >= 0 && wanted != nav._scene)
            next.Value.Path = DemoScenes.All[wanted].Path;
        if (!openSettings)
            return;
        settings.Value.Open = true;
        settings.Value.Options = new SettingsMenuOptions { PauseTree = true, BusLabels = { ["SFX"] = Tr._("Effects"), ["UI"] = Tr._("Interface") } };
    }

    /// <summary>The bar says what is open, and how fast it runs.</summary>
    [System(Schedule.PostUpdate), After(typeof(DemoNav), nameof(Obey))]
    private static void Show(ResMut<DemoNav> nav, ResMut<UiPages> pages, Res<SceneEntities> scene, Res<ScheduleTime> time, LookupMut<UiPage> all)
    {
        var self = nav.Value;
        var values = pages.Value[self.Page];
        if (self._locale != Tr.CurrentLocale)
        {
            if (self._locale is null)
            {
                values.List<string>(s_locales).AddRange(Tr.GetAvailableLocales());
                values.Changed(s_locales);
                values.List(s_categories, s_tab).AddRange(self._categories);
                values.Set(s_hasEdit, self._tools?.HasEditMode == true);
                values.Set(s_hasStudio, self._tools?.HasStudio == true);
            }

            self._locale = Tr.CurrentLocale;
            self.Translate();
            values.Set(s_locale, self._locale);
            self.ShowTabs(values);
        }

        if (!ReferenceEquals(self._entities, scene.Value))
        {
            self._entities = scene.Value;
            self._scene = SceneAt(scene.Value.Path);
            if (self._scene >= 0)
            {
                self._category = DemoScenes.CategoryIndex(DemoScenes.All[self._scene].Category);
                self._lastInCategory[self._category] = self._scene;
            }

            self.ShowTabs(values);
            if (self._clean && scene.Value.Find("panel") is { IsNull: false } panel) // every scene's info panel
                all[panel].Visible = false;
        }

        self._sinceFps += (float)time.Value.Delta;
        if (self._sinceFps < 0.5f)
            return;
        self._sinceFps = 0f;
        values.Set(s_fps, (int)MathF.Round(1f / MathF.Max((float)time.Value.Delta, 1e-4f)));
    }

    // Later the song that is open by then stays, with what is not saved.
    private void OpenStudio()
    {
        _tools?.OpenStudio(_studioWasOpened ? null : Song);
        _studioWasOpened = true;
    }

    private void ShowTabs(UiValues values)
    {
        foreach (var tab in _categories)
            tab.Active = tab.Index == _category;
        var shown = values.List(s_scenes, s_tab);
        shown.Clear();
        foreach (var tab in _scenes)
        {
            tab.Active = tab.Index == _scene;
            if (DemoScenes.All[tab.Index].Category == ActiveCategory)
                shown.Add(tab);
        }

        values.Changed(s_categories);
        values.Changed(s_scenes);
    }

    private static void SetLanguage(string locale)
    {
        if (string.IsNullOrEmpty(locale) || locale == Tr.CurrentLocale)
            return;
        if (UserSettings.Current is { } settings)
        {
            settings.Language = locale; // applies it and remembers it for the next start
            settings.Save();
        }
        else
        {
            Tr.SetLocale(locale);
        }
    }

    private static int SceneAt(string? path)
    {
        for (var i = 0; i < DemoScenes.All.Count; i++)
        {
            if (DemoScenes.All[i].Path == path)
                return i;
        }

        return -1;
    }

    private void Translate()
    {
        // Literals at the call site so the extractor sees them.
        foreach (var tab in _categories)
            tab.Title = DemoScenes.Categories[tab.Index].Id switch
            {
                "3d" => Tr._("3D"),
                "2d" => Tr._("2D"),
                "physics" => Tr._("Physics"),
                "animation" => Tr._("Animation"),
                "audio" => Tr._("Audio"),
                "ui" => Tr._("UI"),
                _ => DemoScenes.Categories[tab.Index].Title,
            };
        foreach (var tab in _scenes)
            tab.Title = DemoScenes.All[tab.Index].Id switch
            {
                "basic_3d" => Tr._("Basic 3D"),
                "particles" => Tr._("Particles"),
                "shaders" => Tr._("Shaders"),
                "sky_clouds" => Tr._("Sky & Clouds"),
                "basic_2d" => Tr._("Basic 2D"),
                "sprites_2d" => Tr._("Sprites 2D"),
                "tiles_2d" => Tr._("Tiles 2D"),
                "navigation_2d" => Tr._("Navigation A* 2D"),
                "navmesh_2d" => Tr._("Navigation Mesh 2D"),
                "paths_2d" => Tr._("Paths 2D"),
                "physics_2d" => Tr._("Physics 2D"),
                "physics_3d" => Tr._("Physics 3D"),
                "paths_3d" => Tr._("Paths 3D"),
                "navigation_3d" => Tr._("Navigation A* 3D"),
                "navmesh_3d" => Tr._("Navigation Mesh 3D"),
                "spine" => Tr._("Spine"),
                "animation_3d" => Tr._("Animation 3D"),
                "audio_2d" => Tr._("Audio 2D"),
                "audio_3d" => Tr._("Audio 3D"),
                "adaptive_music" => Tr._("Music"),
                "ui" => Tr._("UI"),
                "world_ui" => Tr._("World UI"),
                _ => DemoScenes.All[tab.Index].Title,
            };
    }
}
