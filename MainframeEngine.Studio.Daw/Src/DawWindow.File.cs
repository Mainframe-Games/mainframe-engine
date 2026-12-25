namespace MainframeEngine.Studio.Daw;

// What somebody else writes to the file of the open song, such as an agent with mfe music edit (docs/audio/daw.md#changes-from-outside).
internal sealed partial class DawWindow
{
    private const int MaxDifferences = 12;

    private DebouncedFileWatcher? _watcher;
    private volatile bool _isFileTouched; // set on the watcher's thread
    private SongFileChange? _theirs;

    /// <summary>The file has another song than the one here, which is not saved either: the user chooses. Null without.</summary>
    public string? FileNotice => _theirs is null ? null : $"{Tab!.DisplayName} was changed outside, and you have changes that are not saved.";

    private void Watch(SongTab? tab)
    {
        _watcher?.Dispose();
        (_watcher, _isFileTouched, _theirs) = (null, false, null);
        if (tab is null)
            return;
        try
        {
            _watcher = new DebouncedFileWatcher(Path.GetDirectoryName(tab.FilePath)!, tab.DisplayName, recursive: false);
            _watcher.Changed += _ => _isFileTouched = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[Studio] Changes to '{tab.FilePath}' from outside will not be noticed: {e.Message}");
        }
    }

    // Not in the middle of a drag or a recording, which would lose what it is about.
    private void UpdateFile()
    {
        if (Tab is not { } tab || IsMouseDown || IsDialogOpen || tab.Midi.IsRecording)
            return;
        if (_theirs is { } theirs && !tab.IsDirty) // the changes here were undone
            Take(tab, theirs);
        if (!_isFileTouched)
            return;
        _isFileTouched = false;
        CheckFile();
    }

    /// <summary>Looks at the file: a song without changes of its own becomes what is in it.</summary>
    internal void CheckFile()
    {
        if (Tab is not { } tab)
            return;
        var change = tab.Document.FindFileChange();
        if (change is { Song: null })
        {
            Say($"{tab.DisplayName} was changed outside, and cannot be read: {change.Problem}");
            change = null;
        }

        if (change is not null && tab.Document.IsSameAs(change))
            change = null;
        if (change is not null)
            CapturePlugins(onlyShown: true);
        if (change is not null && !tab.IsDirty)
        {
            Take(tab, change);
            return;
        }

        if (change is null && _theirs is null)
            return;
        _theirs = change;
        tab.Touch();
    }

    private void Take(SongTab tab, SongFileChange change)
    {
        _theirs = null;
        if (tab.Document.IsReadOnly)
        {
            Load(tab.FilePath);
            return;
        }

        var differences = SongChanges.Between(tab.Document.Song, change.Song!);
        var (synth, effect) = (SynthWindow.IsOpen ? SynthWindow.Track : null, PluginWindow.IsOpen ? PluginWindow.Track : null);
        var insert = effect is null || PluginWindow.Insert is null ? -1 : effect.Inserts.IndexOf(PluginWindow.Insert);
        tab.Document.Take(change);
        tab.Touch();
        // The windows go on with what now is at their place.
        if (synth is not null && tab.Document.Song.FindTrack(synth.Id) is { } track && track != synth)
            SynthWindow.Open(tab, track);
        if (insert >= 0 && tab.Document.Song.FindTrack(effect!.Id) is { } other && other != effect && insert < other.Inserts.Count && other.Inserts[insert].Builtin == effect.Inserts[insert].Builtin)
            PluginWindow.Open(tab, other, other.Inserts[insert]);
        Say(differences.Count == 0 ? $"{tab.DisplayName} was changed outside" : $"Changed outside: {string.Join("; ", differences.Take(3))}{(differences.Count > 3 ? "; …" : "")}");
    }

    private void TakeTheirs(SongTab tab)
    {
        if (_theirs is { } theirs)
            Take(tab, theirs);
    }

    private void KeepMine(SongTab tab)
    {
        if (_theirs is not { } theirs)
            return;
        _theirs = null;
        tab.Document.Refuse(theirs);
        tab.Touch();
    }

    private void CompareWithTheirs(SongTab tab)
    {
        if (_theirs is not { } theirs)
            return;
        var differences = SongChanges.Between(tab.Document.Song, theirs.Song!);
        var lines = string.Join('\n', differences.Take(MaxDifferences));
        if (differences.Count > MaxDifferences)
            lines += $"\nand {differences.Count - MaxDifferences} more";
        AskAboutFile(tab, "What the File Has", $"In the file, and not in yours:\n{lines}");
    }

    private void AskAboutFile(SongTab tab, string title, string message, Action? thenKeep = null) => Message.Show(new MessageRequest
    {
        Title = title,
        Message = message,
        Buttons = [thenKeep is null ? "Keep Mine" : "Save Mine", "Load the File", "Cancel"],
        DefaultButton = 2,
        CancelButton = 2,
        Icon = "replace",
        Callback = (button, _) =>
        {
            if (Tab != tab || button == 2)
                return;
            if (button == 1)
            {
                TakeTheirs(tab);
                return;
            }

            KeepMine(tab);
            thenKeep?.Invoke();
        },
    });

    // False when the file has something that saving would write over: the user is asked.
    private bool MaySave(SongTab tab)
    {
        if (tab.Document.FindFileChange() is not { } change || tab.Document.IsSameAs(change))
            return true;
        if (change.Song is null)
            return true; // it is no song any more
        _theirs = change;
        tab.Touch();
        AskAboutFile(tab, "Changed Outside", $"{tab.DisplayName} was changed outside since you opened it. Saving yours writes over that.", () => Save());
        return false;
    }
}
