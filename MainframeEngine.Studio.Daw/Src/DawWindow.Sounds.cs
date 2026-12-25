using System.Text;

namespace MainframeEngine.Studio.Daw;

// The sound that is open in place of the song (docs/audio/daw.md#sounds). The song stays open behind it.
internal sealed partial class DawWindow
{
    private const string SoundPattern = "*" + FileExtensions.Resource;
    private const int HeadBytes = 512; // where a file says what it is

    private DebouncedFileWatcher? _soundWatcher;
    private volatile bool _isSoundTouched; // set on the watcher's thread

    /// <summary>The impact or granular sound that is on the screen, or null.</summary>
    public SoundDocument? Sound { get; private set; }

    public SoundPanel SoundPanel { get; private set; } = null!;

    /// <summary>Opens an <see cref="ImpactSound"/> or a <see cref="GranularSound"/>; what is not saved of the one before is asked about first.</summary>
    /// <param name="path">The file, or its path in the project.</param>
    public void OpenSound(string path)
    {
        var full = Path.GetFullPath(path, ProjectRoot);
        if (Sound is { } open && IsSamePath(open.FilePath, full))
            return;
        AskToSaveSound(() => Guard($"Could not open {Path.GetFileName(full)}", () => Show(SoundDocument.Load(full))));
    }

    /// <summary>Makes a sound, and opens it.</summary>
    public void CreateSound(string path, AudioStream sound) => AskToSaveSound(() => Guard($"Could not create {Path.GetFileName(path)}", () =>
    {
        Show(SoundDocument.Create(path, sound));
        SongPanel.Browser.Invalidate();
    }));

    private void Show(SoundDocument? sound)
    {
        _soundWatcher?.Dispose();
        (_soundWatcher, _isSoundTouched) = (null, false);
        Sound = sound;
        SoundPanel.Show(sound);
        SongPanel.Visible = sound is null;
        if (sound is null)
            return;
        Tab?.Deactivate();
        SynthWindow.Close();
        PluginWindow.Close();
        try
        {
            _soundWatcher = new DebouncedFileWatcher(Path.GetDirectoryName(sound.FilePath)!, Path.GetFileName(sound.FilePath), recursive: false);
            _soundWatcher.Changed += _ => _isSoundTouched = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[Studio] Changes to '{sound.FilePath}' from outside will not be noticed: {e.Message}");
        }
    }

    private void CloseSound() => AskToSaveSound(() => Show(null));

    private void UpdateSound()
    {
        if (_isSoundTouched && Sound is { } sound && !IsMouseDown && !IsDialogOpen)
        {
            _isSoundTouched = false;
            CheckSoundFile(sound);
        }

        SoundPanel.Tick();
    }

    /// <summary>Takes what somebody else, such as an agent, wrote to the file. It asks if there is something to lose.</summary>
    internal void CheckSoundFile(SoundDocument sound)
    {
        if (sound.FindFileChange() is not { } file)
            return;
        if (!sound.History.IsDirty)
        {
            sound.Take(file);
            Say($"{sound.Name} was changed outside");
            return;
        }

        Message.Show(new MessageRequest
        {
            Title = "Changed Outside",
            Message = $"{sound.Name} was changed outside, and you have changes that are not saved.",
            Buttons = ["Load the File", "Keep Mine"],
            DefaultButton = 1,
            CancelButton = 1,
            Callback = (button, _) =>
            {
                if (button == 0)
                    sound.Take(file);
                else
                    sound.Refuse(file);
            },
        });
    }

    private bool SaveSound()
    {
        if (Sound is not { } sound)
            return true;
        if (sound.FindFileChange() is not null)
        {
            CheckSoundFile(sound);
            return false; // never over what nobody has seen
        }

        try
        {
            sound.Save();
        }
        catch (Exception e) when (IsRecoverable(e))
        {
            ReportError($"Could not save {sound.Name}", e);
            return false;
        }

        Say($"Saved {Path.GetRelativePath(ProjectRoot, sound.FilePath)}");
        return true;
    }

    private void AskToSaveSound(Action then)
    {
        if (Sound is not { History.IsDirty: true } sound)
            then();
        else
            AskToSave(sound.Name, SaveSound, then);
    }

    private void NewSound(string name, AudioStream sound)
    {
        var folder = Path.Combine(ProjectRoot, AssetDatabase.ContentFolder, "Audio");
        Directory.CreateDirectory(folder);
        Files.Show(new FilePickerModel(FilePickerMode.Save, folder, [SoundPattern], name + FileExtensions.Resource), "New Sound", "Create", path => CreateSound(path, sound));
    }

    // True for what is the sound's while one is open.
    private bool RunOnSound(string command)
    {
        if (command.StartsWith("sound.", StringComparison.Ordinal))
        {
            if (command == "sound.close")
                CloseSound();
            else
                SoundPanel.Run(command);
            return true;
        }

        if (Sound is not { } sound)
            return false;
        switch (command)
        {
            case "file.save": SaveSound(); break;
            case "edit.undo": sound.History.Undo(); break;
            case "edit.redo": sound.History.Redo(); break;
            case "edit.delete": SoundPanel.Run("sound.delete"); break;
        }

        return true; // those of the song wait until it is seen again
    }

    /// <summary>The project's impact and granular sounds, by name.</summary>
    internal static List<string> FindSounds(string projectRoot)
    {
        var content = Path.Combine(projectRoot, AssetDatabase.ContentFolder);
        if (!Directory.Exists(content))
            return [];
        try
        {
            return [.. Directory.EnumerateFiles(content, SoundPattern, SearchOption.AllDirectories).Where(IsSound).OrderBy(static f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[Studio] Could not list the project's sounds: {e.Message}");
            return [];
        }
    }

    // There can be thousands of other resources, so only the start is read: the first type in a file is its own.
    private static bool IsSound(string path)
    {
        Span<byte> head = stackalloc byte[HeadBytes];
        using var file = File.OpenRead(path);
        var text = Encoding.UTF8.GetString(head[..file.ReadAtLeast(head, HeadBytes, throwOnEndOfStream: false)]);
        var at = text.IndexOf("\"type\"", StringComparison.Ordinal);
        if (at < 0)
            return false;
        var type = text.AsSpan(at + 6).TrimStart(": \"");
        return type.StartsWith(nameof(ImpactSound), StringComparison.Ordinal) || type.StartsWith(nameof(GranularSound), StringComparison.Ordinal);
    }
}
