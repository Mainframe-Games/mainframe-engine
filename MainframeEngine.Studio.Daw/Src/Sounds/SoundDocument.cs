using MainframeEngine.Serialization;

namespace MainframeEngine.Studio.Daw;

/// <summary>An open <see cref="ImpactSound"/> or <see cref="GranularSound"/>: its <c>.mfres</c>, and what was done to it. It is not the one that the game plays, which takes over what is saved by hot reload.</summary>
internal sealed class SoundDocument
{
    private readonly string _uid;
    private byte[] _state;
    private byte[] _saved; // what the file has, as far as is known

    private SoundDocument(string path, AudioStream sound, byte[] file)
    {
        (FilePath, Sound, _saved) = (path, sound, file);
        _uid = sound.Uid ?? AssetUid.Generate(AssetUid.ResourcePrefix);
        _state = Write(sound);
    }

    public string FilePath { get; }

    public string Name => Path.GetFileNameWithoutExtension(FilePath);

    public UndoRedo History { get; } = new();

    /// <summary>One more with every change.</summary>
    public int Version { get; private set; }

    /// <summary>The sound as it is now. Undoing makes another object of it.</summary>
    public AudioStream Sound { get; private set; }

    public ImpactSound? Impact => Sound as ImpactSound;

    public GranularSound? Granular => Sound as GranularSound;

    /// <exception cref="InvalidDataException">The file is another resource.</exception>
    public static SoundDocument Load(string path)
    {
        var file = File.ReadAllBytes(path);
        return new SoundDocument(path, Read(file, path), file);
    }

    /// <summary>Writes a new file.</summary>
    public static SoundDocument Create(string path, AudioStream sound)
    {
        if (!path.EndsWith(FileExtensions.Resource, StringComparison.OrdinalIgnoreCase))
            path += FileExtensions.Resource;
        sound.ResourceName = Path.GetFileNameWithoutExtension(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ResourceSaver.WriteAtomically(path, new SceneWriter().WriteResource(sound, AssetUid.Generate(AssetUid.ResourcePrefix)));
        return Load(path);
    }

    private static AudioStream Read(byte[] bytes, string path) =>
        ResourceLoader.ReadResourceFile(bytes, AssetDatabase.Current.ToProjectPath(path)) switch
        {
            ImpactSound impact => impact,
            GranularSound granular => granular,
            var other => throw new InvalidDataException($"It is a {other.GetType().Name}, and neither an ImpactSound nor a GranularSound."),
        };

    private byte[] Write(AudioStream sound) => new SceneWriter().WriteResource(sound, _uid);

    /// <summary>Changes the sound, as one step that can be undone.</summary>
    /// <param name="name">Of the step.</param>
    /// <param name="change">What it does to <see cref="Sound"/>.</param>
    /// <param name="mergeKey">Steps with the same one are one step, until <see cref="UndoRedo.EndMerge"/>.</param>
    public void Edit(string name, Action change, string? mergeKey = null)
    {
        change();
        var after = Write(Sound);
        if (after.AsSpan().SequenceEqual(_state))
            return;
        var before = _state;
        Changed(after);
        History.Commit(new Step(this, name, before, after), alreadyApplied: true, mergeKey);
    }

    private void Changed(byte[] state)
    {
        _state = state;
        Version++;
        (Sound as ImpactSound)?.Rebuild();
        (Sound as GranularSound)?.Rebuild();
    }

    private void Restore(byte[] state)
    {
        Sound = Read(state, FilePath);
        Changed(state);
    }

    public void Save()
    {
        ResourceSaver.WriteAtomically(FilePath, _state);
        _saved = _state;
        History.EndMerge();
        History.MarkSaved();
    }

    /// <summary>Somebody else wrote the file since it was read or saved: what it has now. Null when nobody did, or while it cannot be read.</summary>
    public byte[]? FindFileChange()
    {
        try
        {
            var file = File.ReadAllBytes(FilePath);
            if (file.AsSpan().SequenceEqual(_saved))
                return null;
            _ = Read(file, FilePath);
            return file;
        }
        catch (Exception e) when (DawWindow.IsRecoverable(e))
        {
            return null; // it is gone, or half written
        }
    }

    /// <summary>The sound becomes what the file has, as a step.</summary>
    public void Take(byte[] file)
    {
        var after = Write(Read(file, FilePath));
        History.EndMerge();
        if (!after.AsSpan().SequenceEqual(_state))
            History.Commit(new Step(this, "Change from Outside", _state, after));
        _saved = file;
        History.MarkSaved();
    }

    /// <summary>Stays as it is; saving writes over the file.</summary>
    public void Refuse(byte[] file)
    {
        _saved = file;
        History.MarkUnsaved();
    }

    private sealed class Step(SoundDocument document, string name, byte[] before, byte[] after) : IUndoAction
    {
        private byte[] _after = after;

        public string Name => name;

        public void Do() => document.Restore(_after);

        public void Undo() => document.Restore(before);

        public bool TryMerge(IUndoAction next)
        {
            _after = ((Step)next)._after;
            return true;
        }
    }
}
