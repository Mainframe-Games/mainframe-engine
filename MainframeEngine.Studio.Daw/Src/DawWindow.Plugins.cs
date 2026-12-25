using System.Globalization;

namespace MainframeEngine.Studio.Daw;

// The computer's VST3 plugins (docs/audio/studio-plugins.md).
internal sealed partial class DawWindow
{
    private PluginCatalog? _shownCatalog;
    private Task<PluginCatalog?>? _scan;
    private bool _isScanQuiet;

    /// <summary>What was found by the last scan. Tests have their own.</summary>
    internal Func<PluginCatalog> Catalog { get; set; } = static () => PluginCatalog.Current;

    /// <summary>Starts the helper that a song's plugins run in. Tests have their own.</summary>
    internal Func<IPluginHost?> PluginHost { get; set; } = static () => PluginHostClient.TryCreate();

    private PluginRack MakeRack(int sampleRate)
    {
        var rack = new PluginRack(() => PluginHost(), sampleRate, id => Catalog().Find(id)?.BundlePath);
        rack.EditorFailed += (instance, error) => Say($"Could not open the window of {instance.DisplayName}: {error}");
        return rack;
    }

    /// <summary>Has what was turned in the plugins' own windows in the song.</summary>
    /// <param name="onlyShown">Only that; else also the states of the others, for a file that is about to be written.</param>
    public void CapturePlugins(bool onlyShown)
    {
        if (Tab is { } tab)
            tab.Player.CapturePluginStates(tab.Document, onlyShown);
    }

    /// <summary>Opens a plugin's own window.</summary>
    /// <param name="owner">The <see cref="InstrumentDescriptor"/> or the <see cref="PluginInsert"/>.</param>
    public void OpenPlugin(SongTab tab, object owner)
    {
        if (tab.Player.Plugins is not { } rack || rack.Instances.FirstOrDefault(i => ReferenceEquals(i.Owner, owner)) is not { } instance)
            Say("The plugin is not loaded yet.");
        else if (instance.Error is { } error)
            Say($"{instance.Name}: {error}");
        else
            Guard($"Could not open the window of {instance.DisplayName}", () => rack.OpenEditor(instance));
    }

    private void ClosePluginWindows()
    {
        CapturePlugins(onlyShown: true);
        Tab?.Player.Plugins?.CloseEditors();
    }

    /// <summary>Looks for plugins on another thread.</summary>
    /// <param name="force">Asks those that were found before again too.</param>
    /// <param name="isQuiet">Nobody asked for it, so nothing is said about it.</param>
    public void ScanPlugins(bool force, bool isQuiet = false)
    {
        if (_scan is not null || !PluginHostClient.IsAvailable)
            return;
        _isScanQuiet = isQuiet;
        _scan = PluginScanner.RescanInBackground(force);
        if (!isQuiet)
            Say("Looking for VST3 plugins…");
    }

    // Once a frame: what a scan found, and plugins that were missing until then.
    private void UpdatePlugins()
    {
        if (_scan is { IsCompleted: true } scan)
        {
            _scan = null;
            if (scan.IsFaulted)
                ReportError("Could not look for plugins", scan.Exception!.InnerException!);
            else if (!_isScanQuiet && scan.Result is { } found)
                Say(Found(found) + ".");
        }

        var catalog = Catalog();
        if (ReferenceEquals(catalog, _shownCatalog))
            return;
        var isFirst = _shownCatalog is null;
        _shownCatalog = catalog;
        if (isFirst || Tab is not { } tab)
            return;
        tab.Player.Plugins?.LoadMissing();
        tab.Touch(); // what is marked as missing
    }

    private static string Found(PluginCatalog catalog)
    {
        var instruments = catalog.Instruments.Count();
        var text = string.Create(CultureInfo.InvariantCulture, $"{instruments} VST3 instruments and {catalog.Plugins.Count - instruments} effects");
        return catalog.Failures.Count == 0 ? text : string.Create(CultureInfo.InvariantCulture, $"{text}; {catalog.Failures.Count} could not be loaded");
    }

    private void PluginsMenu()
    {
        const string Remove = "remove:";
        var catalog = Catalog();
        var folders = PluginScanner.ExtraFolders;
        var hasHelper = PluginHostClient.IsAvailable;
        List<MenuItem> items =
        [
            MenuItem.Header("VST3 plugins"),
            new MenuItem(!hasHelper ? $"{PluginHostClient.ExecutableName}, which plays them, is not here" : _scan is not null ? "Looking for them…" : Found(catalog), null, Enabled: false, Icon: "plug"),
            new MenuItem("Look Again", "scan", Enabled: hasHelper && _scan is null, Icon: "refresh"),
            new MenuItem("Add a Folder…", "add", Enabled: hasHelper, Icon: "folder-plus"),
        ];
        for (var i = 0; i < folders.Count; i++)
            items.Add(new MenuItem($"Remove {folders[i]}", Remove + i.ToString(CultureInfo.InvariantCulture), Icon: "trash"));
        foreach (var (bundle, error) in catalog.Failures.Take(8))
            items.Add(new MenuItem($"{Path.GetFileNameWithoutExtension(bundle)}: {error}", null, Enabled: false, Icon: "plug-x"));
        var (x, y) = Bar.Below("menu-song");
        Popup.Show(items, x, y, command => Guard("Could not change the plugin folders", () =>
        {
            if (command == "scan")
                ScanPlugins(force: true);
            else if (command == "add")
                AskForPluginFolder();
            else if (command.StartsWith(Remove, StringComparison.Ordinal))
                SetPluginFolders(folders.Where((_, i) => i != int.Parse(command.AsSpan(Remove.Length), NumberStyles.None, CultureInfo.InvariantCulture)));
        }));
    }

    private void AskForPluginFolder() => Message.Show(new MessageRequest
    {
        Title = "Add a Plugin Folder",
        Message = "A folder with VST3 plugins, besides the usual ones of this computer:",
        Input = "",
        Buttons = ["Add", "Cancel"],
        DefaultButton = 0,
        CancelButton = 1,
        Callback = (button, text) =>
        {
            if (button != 0 || string.IsNullOrWhiteSpace(text))
                return;
            var folder = text.Trim();
            if (Directory.Exists(folder))
                Guard("Could not add the folder", () => SetPluginFolders([.. PluginScanner.ExtraFolders, folder]));
            else
                Say($"There is no folder {folder}.");
        },
    });

    private void SetPluginFolders(IEnumerable<string> folders)
    {
        PluginScanner.SetExtraFolders(folders);
        ScanPlugins(force: false);
    }
}
