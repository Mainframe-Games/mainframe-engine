using System.Globalization;

namespace MainframeEngine.Studio.Daw;

// Which song is open, and its file.
internal sealed partial class DawWindow
{
    private SongViewRequest? _view;
    private (ToolRect ArrangeRect, ToolRect RollRect) _viewSizes;

    private const string Pattern = "*" + SongFormat.Extension;

    /// <summary>Where new songs go.</summary>
    private string MusicFolder => Path.Combine(ProjectRoot, AssetDatabase.ContentFolder, "Music");

    /// <summary>Opens a song, or a sound (.mfres); what is not saved of the one before is asked about first.</summary>
    /// <param name="path">The file, or its path in the project.</param>
    public void OpenSong(string path)
    {
        if (path.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase))
            OpenSound(path);
        else
            OpenSong(path, isGuarded: true);
    }

    /// <param name="path">The file, or its path in the project.</param>
    /// <param name="isGuarded">Says in a dialog what is wrong with the file, and asks about the song before; else it throws, and what is not saved is lost.</param>
    internal void OpenSong(string path, bool isGuarded)
    {
        var full = Path.GetFullPath(path, ProjectRoot);
        if (Tab is { } open && IsSamePath(open.FilePath, full))
        {
            if (Sound is not null)
                CloseSound();
            return;
        }

        if (!isGuarded)
        {
            Show(null);
            Load(full);
            return;
        }

        AskToSave(() => Guard($"Could not open {Path.GetFileName(full)}", () =>
        {
            Load(full);
            Show(null);
        }));
    }

    /// <summary>Has what it names of the open song on the screen, from the next frame on.</summary>
    public void ShowView(SongViewRequest request)
    {
        if (request.Pane is { } pane)
            SetPane(pane);
        _view = request;
    }

    // Once the canvases have their sizes: a new document is laid out for a window of some other size at first.
    private void ApplyView()
    {
        if (_view is not { } request || Tab is not { } tab)
            return;
        var sizes = (SongPanel.ArrangeRect, SongPanel.RollRect);
        var isSettled = sizes == _viewSizes && sizes.ArrangeRect.Width > 0f && (tab.Panel != SongBottomPanel.PianoRoll || sizes.RollRect.Width > 0f);
        _viewSizes = sizes;
        if (!isSettled)
            return;
        _view = null;
        Apply(request, tab);
    }

    private void Apply(SongViewRequest request, SongTab tab) => Guard("Could not show that", () => request.ApplyTo(tab));

    private void Load(string full)
    {
        var document = SongDocument.Load(full);
        SongPlayer player;
        try
        {
            player = new SongPlayer(_tree.Servers.Get<AudioServer>(), plugins: MakeRack);
        }
        catch
        {
            document.Dispose();
            throw;
        }

        CloseSong();
        Tab = new SongTab(document, player);
        Tab.SetPanel(Settings.Pane);
        SongView.Attach(Tab);
        Watch(Tab);
        SongPanel.InvalidateRecent();
    }

    /// <summary>Closes it, saved or not.</summary>
    private void CloseSong()
    {
        if (Tab is not { } tab)
            return;
        SongView.Attach(null);
        Watch(null);
        Tab = null;
        tab.Dispose();
        SongPanel.InvalidateRecent();
    }

    /// <summary>Asks where to put a new song, and opens it.</summary>
    private void NewSong()
    {
        Directory.CreateDirectory(MusicFolder);
        Files.Show(new FilePickerModel(FilePickerMode.Save, MusicFolder, [Pattern], "NewSong" + SongFormat.Extension), "New Song", "Create", CreateSong);
    }

    /// <summary>Makes a song with one track, and opens it.</summary>
    public void CreateSong(string path) => Guard($"Could not create {Path.GetFileName(path)}", () => OpenSong(SongTab.CreateFile(path)));

    private void ChooseFile() =>
        Files.Show(new FilePickerModel(FilePickerMode.Open, Directory.Exists(MusicFolder) ? MusicFolder : ProjectRoot, [Pattern, SoundPattern]), "Open a Song or a Sound", "Open", OpenSong);

    // As the list of the empty window and of the menu has them.
    private void OpenRecent(int index)
    {
        var songs = SongPanel.FindSongs(ProjectRoot, SongPanel.MaxRecentSongs);
        if ((uint)index < (uint)songs.Count)
            OpenSong(songs[index]);
    }

    /// <summary>Writes the song.</summary>
    /// <param name="path">Another file for it from now on, or null.</param>
    /// <returns>False when it could not be written; that was said.</returns>
    public bool Save(string? path = null)
    {
        if (Tab is not { } tab)
            return true;
        if (path is null && tab.Document.IsReadOnly)
        {
            ReportError($"Could not save {tab.DisplayName}", new InvalidOperationException(tab.Document.ReadOnlyNotice ?? "The song is read-only."));
            return false;
        }

        if (path is null && !MaySave(tab))
            return false;

        try
        {
            CapturePlugins(onlyShown: false);
            if (path is not null)
                Rename(tab, Path.GetFullPath(path));
            tab.Document.Save();
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            ReportError($"Could not save {tab.DisplayName}", e);
            return false;
        }

        if (path is not null)
            Watch(tab);
        SongPanel.InvalidateRecent();
        Say($"Saved {Path.GetRelativePath(ProjectRoot, tab.FilePath)}");
        return true;
    }

    private static void Rename(SongTab tab, string full)
    {
        if (!full.EndsWith(SongFormat.Extension, StringComparison.OrdinalIgnoreCase))
            full += SongFormat.Extension;
        if (IsSamePath(full, tab.FilePath))
            return;
        tab.Document.Song.Uid = AssetUid.Generate(AssetUid.SongPrefix); // a copy is another asset
        tab.Document.Rename(full);
        tab.Document.History.MarkUnsaved();
    }

    private void SaveAs()
    {
        if (Tab is { } tab)
            Files.Show(new FilePickerModel(FilePickerMode.Save, Path.GetDirectoryName(tab.FilePath)!, [Pattern], tab.DisplayName), "Save Song As", "Save", path => Save(path));
    }

    /// <summary>There is something to lose.</summary>
    public bool HasUnsaved => Sound is { History.IsDirty: true } || HasUnsavedSong;

    private bool HasUnsavedSong => Tab is { IsDirty: true, Document.IsReadOnly: false };

    /// <summary>Goes on once the sound and the song are saved, or are not to be. It does not when that is cancelled.</summary>
    public void AskToSave(Action then) => AskToSaveSound(() =>
    {
        CapturePlugins(onlyShown: true);
        if (HasUnsavedSong)
            AskToSave(Tab!.DisplayName, () => Save(), then);
        else
            then();
    });

    private void AskToSave(string name, Func<bool> save, Action then)
    {
        Message.Show(new MessageRequest
        {
            Title = "Unsaved Changes",
            Message = $"Save the changes to {name}?",
            Buttons = ["Save", "Don't Save", "Cancel"],
            DefaultButton = 0,
            CancelButton = 2,
            Icon = "device-floppy",
            Callback = (button, _) =>
            {
                if (button == 1 || (button == 0 && save()))
                    then();
            },
        });
    }

    internal static bool IsSamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);

    // The project's songs for the menu, newest first.
    private List<MenuItem> RecentItems()
    {
        var songs = SongPanel.FindSongs(ProjectRoot, SongPanel.MaxRecentSongs);
        var items = new List<MenuItem>(songs.Count + 1);
        if (songs.Count > 0)
            items.Add(MenuItem.Header("Songs"));
        for (var i = 0; i < songs.Count; i++)
            items.Add(new MenuItem(Path.GetFileNameWithoutExtension(songs[i]), RecentCommand + i.ToString(CultureInfo.InvariantCulture), Icon: "music"));
        return items;
    }
}
