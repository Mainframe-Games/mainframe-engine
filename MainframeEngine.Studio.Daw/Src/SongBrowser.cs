using MainframeEngine.UI.Rml;

namespace MainframeEngine.Studio.Daw;

/// <summary>A plugin being dragged from the <see cref="SongBrowser"/> (<c>fx:eq</c>, <c>inst:wavetable</c>, <c>vst:</c> or <c>vsti:</c> and a class ID).</summary>
internal sealed record SongPluginDrag(string ItemId, string Label, string Icon);

/// <summary>
/// The browser in the column on the right: the project's songs (a click opens one), the effects by category and the instruments. An effect or an instrument goes to the selected track, or the master, with a double-click, or is dragged
/// to the head of a track, a strip of the mixer, a slot (which it replaces) or a lane of the arrangement. Groups close and stay so (<see cref="DawSettings"/>); the search field is over all of it.
/// </summary>
internal sealed class SongBrowser(DawWindow daw)
{
    public const int SectionKind = 0;
    public const int GroupKind = 1;
    public const int ItemKind = 2;
    public const int NoteKind = 3;

    public sealed class Row
    {
        public required int Index { get; init; }
        public required int Kind { get; init; }
        public required string Label { get; init; }
        public required string Icon { get; init; }
        public required string Tooltip { get; init; }
        public required bool Current { get; init; }
        public required bool Collapsed { get; init; }
        public required bool Plugin { get; init; }
    }

    public static readonly RmlStructType<Row> RowType = new RmlStructType<Row>()
        .Member("index", static r => r.Index)
        .Member("kind", static r => r.Kind)
        .Member("label", static r => r.Label)
        .Member("icon", static r => r.Icon)
        .Member("tooltip", static r => r.Tooltip)
        .Member("current", static r => r.Current)
        .Member("collapsed", static r => r.Collapsed)
        .Member("plugin", static r => r.Plugin);

    private readonly List<Row> _rows = [];
    private readonly List<string> _ids = [];
    private HashSet<string>? _collapsed;
    private string? _current;
    private PluginCatalog? _catalog;
    private string _builtSearch = "";
    private int _collapsedVersion;
    private int _builtCollapsed = -1;
    private bool _built;

    /// <summary>The rows the panel binds (<see cref="RowType"/>).</summary>
    public List<Row> Rows => _rows;

    /// <summary>Each row's id: <c>songs</c>/<c>plugins</c> (sections), <c>fx:&lt;category&gt;</c>, <c>inst</c>, <c>vst</c> and <c>vsti</c> (groups), <c>song:&lt;path&gt;</c> and plugin ids (items).</summary>
    public IReadOnlyList<string> Ids => _ids;

    /// <summary>The search text (case-insensitive substring of names).</summary>
    public string Search { get; set; } = "";

    /// <summary>The plugin being dragged, or null.</summary>
    public SongPluginDrag? Drag { get; private set; }

    private HashSet<string> Collapsed => _collapsed ??= new HashSet<string>(daw.Settings.BrowserCollapsed, StringComparer.Ordinal);

    /// <summary>Every frame while the Browser shows: rebuilds the rows when the project, its songs, the active song, the plugin catalog, the search or the collapsed set changed. True when it did.</summary>
    public bool Update(SongTab? tab)
    {
        var current = tab?.FilePath;
        var catalog = daw.Catalog();
        if (_built && ReferenceEquals(catalog, _catalog) && string.Equals(current, _current, StringComparison.Ordinal) && string.Equals(Search, _builtSearch, StringComparison.Ordinal) && _builtCollapsed == _collapsedVersion)
            return false;
        _built = true;
        (_current, _catalog, _builtSearch, _builtCollapsed) = (current, catalog, Search, _collapsedVersion);
        Build(daw.ProjectRoot, current, catalog);
        return true;
    }

    /// <summary>The rows are read again on the next <see cref="Update"/> (a song was created or saved).</summary>
    public void Invalidate() => _built = false;

    private void Build(string root, string? current, PluginCatalog catalog)
    {
        _rows.Clear();
        _ids.Clear();
        var search = Search.Trim();
        var filtering = search.Length > 0;
        bool Matches(string text) => !filtering || text.Contains(search, StringComparison.OrdinalIgnoreCase);

        // Songs.
        var songs = SongPanel.FindSongs(root, int.MaxValue).Where(p => Matches(Path.GetFileNameWithoutExtension(p))).ToList();
        if (Section("songs", "Songs", "music", "Songs — every .mfsong in the project; click to open"))
        {
            var content = Path.Combine(root, AssetDatabase.ContentFolder);
            foreach (var song in songs.OrderBy(static p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase))
            {
                var relative = Path.GetRelativePath(content, song);
                Add("song:" + song, ItemKind, Path.GetFileNameWithoutExtension(song), "music", $"{relative} — click to open",
                    current is not null && DawWindow.IsSamePath(current, song));
            }

            if (songs.Count == 0)
                Add("", NoteKind, filtering ? "No songs match" : "No songs yet — File › New Song", "", "", false);
        }

        // Impacts and textures.
        var sounds = DawWindow.FindSounds(root).Where(p => Matches(Path.GetFileNameWithoutExtension(p))).ToList();
        if ((!filtering || sounds.Count > 0) && Section("sounds", "Sounds", "wave-sine", "Sounds — the project's impact and granular sounds; click to open"))
        {
            foreach (var sound in sounds)
                Add("song:" + sound, ItemKind, Path.GetFileNameWithoutExtension(sound), "wave-sine", $"{Path.GetRelativePath(Path.Combine(root, AssetDatabase.ContentFolder), sound)} — click to open", false);
            if (sounds.Count == 0)
                Add("", NoteKind, "No sounds yet — File › New Impact Sound", "", "", false);
        }

        // The effects by category, then the instrument.
        if (!Section("plugins", "Instruments and Effects", "plug", "Instruments and Effects — double-click to add to the selected track (or the master); drag onto a track, mixer strip or insert slot"))
            return;
        foreach (var category in Enum.GetValues<BuiltinCategory>())
        {
            var effects = BuiltinEffects.InCategory(category).Where(i => Matches(i.Name)).ToList();
            if (filtering && effects.Count == 0)
                continue;
            if (!Group("fx:" + category, BuiltinEffects.CategoryName(category), "Effects"))
                continue;
            foreach (var info in effects)
                Add("fx:" + info.Id, ItemKind, info.Name, info.Icon, info.Tooltip, false);
        }

        if (Matches(SynthParams.ProductName) && Group("inst", "Instruments", "Drop one on an instrument track"))
            Add("inst:wavetable", ItemKind, SynthParams.ProductName, "wave-square", "Two wavetable oscillators, unison, two filters, envelopes, LFOs and a mod matrix — double-click sets the selected track's instrument", false);

        // Only for who has some.
        var effectsOfOthers = catalog.Effects.Where(p => Matches(p.DisplayName)).ToList();
        if (effectsOfOthers.Count > 0 && Group("vst", "VST3 Effects", "The VST3 effects of this computer (Song › VST3 Plugins)"))
        {
            foreach (var plugin in effectsOfOthers)
                Add("vst:" + plugin.ClassId, ItemKind, plugin.DisplayName, "plug", $"{plugin.DisplayName} — VST3 effect", false);
        }

        var instrumentsOfOthers = catalog.Instruments.Where(p => Matches(p.DisplayName)).ToList();
        if (instrumentsOfOthers.Count > 0 && Group("vsti", "VST3 Instruments", "The VST3 instruments of this computer: drop one on an instrument track"))
        {
            foreach (var plugin in instrumentsOfOthers)
                Add("vsti:" + plugin.ClassId, ItemKind, plugin.DisplayName, "piano", $"{plugin.DisplayName} — VST3 instrument; double-click sets the selected track's instrument", false);
        }

        // Search shows everything that matches: sections and groups stay open.
        bool Section(string id, string label, string icon, string tooltip)
        {
            var collapsed = !filtering && Collapsed.Contains(id);
            Add(id, SectionKind, label, icon, tooltip, false, collapsed);
            return !collapsed;
        }

        bool Group(string id, string label, string tooltip)
        {
            var collapsed = !filtering && Collapsed.Contains(id);
            Add(id, GroupKind, label, "", tooltip, false, collapsed);
            return !collapsed;
        }
    }

    private void Add(string id, int kind, string label, string icon, string tooltip, bool current, bool collapsed = false)
    {
        _rows.Add(new Row
        {
            Index = _rows.Count,
            Kind = kind,
            Label = label,
            Icon = icon.Length == 0 ? "" : "icon icon-sm icon-" + icon,
            Tooltip = tooltip,
            Current = current,
            Collapsed = collapsed,
            Plugin = kind == ItemKind && !id.StartsWith("song:", StringComparison.Ordinal),
        });
        _ids.Add(id);
    }

    // --- interaction --------------------------------------------------------------------------------------------------

    /// <summary>A click on row <paramref name="index"/>: a section or group collapses or opens, a song opens.</summary>
    public void Click(int index)
    {
        if ((uint)index >= (uint)_rows.Count)
            return;
        var id = _ids[index];
        switch (_rows[index].Kind)
        {
            case SectionKind or GroupKind:
                ToggleCollapsed(id);
                break;
            case ItemKind when id.StartsWith("song:", StringComparison.Ordinal):
                daw.OpenSong(id[5..]);
                break;
        }
    }

    /// <summary>A double-click on a plugin: added to the active song's selected track (or, with none, the master).</summary>
    public void DoubleClick(int index)
    {
        if ((uint)index >= (uint)_rows.Count || _rows[index].Kind != ItemKind || _ids[index].StartsWith("song:", StringComparison.Ordinal) ||
            daw.Tab is not { } tab)
            return;
        Apply(tab, _ids[index], tab.SelectedTrack, null);
    }

    public void ToggleCollapsed(string id)
    {
        if (!Collapsed.Remove(id))
            Collapsed.Add(id);
        _collapsedVersion++;
        daw.Change(daw.Settings with { BrowserCollapsed = [.. Collapsed] });
        daw.SaveSettings();
    }

    /// <summary>Starts dragging the plugin of row <paramref name="index"/> (after the mouse moved a few dp); false for other rows.</summary>
    public bool BeginDrag(int index)
    {
        if ((uint)index >= (uint)_rows.Count || _rows[index].Kind != ItemKind || _ids[index].StartsWith("song:", StringComparison.Ordinal))
            return false;
        Drag = new SongPluginDrag(_ids[index], _rows[index].Label, _rows[index].Icon);
        return true;
    }

    public void CancelDrag() => Drag = null;

    /// <summary>
    /// Drops the dragged plugin (or <paramref name="itemId"/>) on <paramref name="target"/>: <c>track:i</c> or <c>strip:i</c>
    /// (appended to that track's inserts, or an instrument set), <c>slot:i:j</c> (replaces insert j), <c>master</c> or
    /// <c>mslot:j</c>. False when it does not apply.
    /// </summary>
    public bool Drop(string target, string? itemId = null)
    {
        itemId ??= Drag?.ItemId;
        Drag = null;
        if (itemId is null || daw.Tab is not { } tab)
            return false;
        var song = tab.Document.Song;
        var parts = target.Split(':');
        SongTrack? TrackOf(string s) => int.TryParse(s, out var i) && (uint)i < (uint)song.Tracks.Count ? song.Tracks[i] : null;
        switch (parts[0])
        {
            case "track" or "strip" when parts.Length == 2 && TrackOf(parts[1]) is { } track:
                return Apply(tab, itemId, track, null);
            case "slot" when parts.Length == 3 && TrackOf(parts[1]) is { } track && int.TryParse(parts[2], out var j) && (uint)j < (uint)track.Inserts.Count:
                return Apply(tab, itemId, track, track.Inserts[j]);
            case "master":
                return Apply(tab, itemId, null, null);
            case "mslot" when parts.Length == 2 && int.TryParse(parts[1], out var m) && (uint)m < (uint)song.Master.Inserts.Count:
                return Apply(tab, itemId, null, song.Master.Inserts[m]);
            default:
                return false;
        }
    }

    /// <summary>
    /// Applies plugin <paramref name="itemId"/> to <paramref name="track"/> (null: the master): an effect is appended to its
    /// inserts, or replaces <paramref name="replace"/>; an instrument becomes an instrument track's instrument. A built-in
    /// effect's window opens, a VST3 plugin's does not. False (logged) when it does not fit there.
    /// </summary>
    public bool Apply(SongTab tab, string itemId, SongTrack? track, PluginInsert? replace)
    {
        var document = tab.Document;
        if (document.IsReadOnly)
            return false;
        try
        {
            var colon = itemId.IndexOf(':', StringComparison.Ordinal);
            var (kind, id) = colon < 0 ? (itemId, "") : (itemId[..colon], itemId[(colon + 1)..]);
            switch (kind)
            {
                case "fx" when BuiltinEffects.Find(id) is { } info:
                    {
                        PluginInsert insert;
                        if (replace is null)
                        {
                            insert = document.AddBuiltinInsert(track, info.Id);
                        }
                        else
                        {
                            insert = PluginInsert.ForBuiltin(info);
                            document.ReplaceInsert(track, replace, insert);
                        }

                        tab.Player.Update(document);
                        daw.PluginWindow.Open(tab, track, insert);
                        return true;
                    }

                case "inst" when id == InstrumentDescriptor.WavetableBuiltin:
                    if (track is not { Kind: SongTrackKind.Instrument })
                    {
                        daw.Say("Instruments go on instrument tracks.");
                        return false;
                    }

                    document.SetTrackInstrument(track, InstrumentDescriptor.Wavetable());
                    tab.Player.Update(document);
                    daw.SynthWindow.Open(tab, track);
                    return true;
                case "vst" when daw.Catalog().Find(id) is { IsInstrument: false } plugin:
                    if (replace is null)
                        document.AddInsert(track, plugin.ToDescriptor());
                    else
                        document.ReplaceInsert(track, replace, new PluginInsert { Plugin = plugin.ToDescriptor() });
                    return true;
                case "vsti" when daw.Catalog().Find(id) is { IsInstrument: true } instrument:
                    if (track is not { Kind: SongTrackKind.Instrument })
                    {
                        daw.Say("Instruments go on instrument tracks.");
                        return false;
                    }

                    document.SetTrackInstrument(track, new InstrumentDescriptor { Plugin = instrument.ToDescriptor() });
                    return true;
                default:
                    return false;
            }
        }
        catch (Exception e) when (DawWindow.IsRecoverable(e))
        {
            daw.ReportError("Could not add the plugin", e);
            return false;
        }
    }
}
