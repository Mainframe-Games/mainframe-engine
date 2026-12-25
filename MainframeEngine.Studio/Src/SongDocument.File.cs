namespace MainframeEngine.Studio;

/// <summary>What somebody else wrote to the file of an open song.</summary>
/// <param name="Song">The song in it; null when it cannot be read.</param>
/// <param name="Problem">Why it cannot be read; null when it can.</param>
internal sealed record SongFileChange(Song? Song, string? Problem)
{
    internal byte[] Content { get; init; } = [];
}

// The file, which an agent or another program can write while the song is open (docs/audio/daw.md#changes-from-outside).
public sealed partial class SongDocument
{
    private byte[]? _file; // as it was last read or written here, or was accepted; null for one that is not written yet

    /// <summary>Whether the file has another song in it than the one that was last read or written here. Null for no, and for a file that is gone.</summary>
    internal SongFileChange? FindFileChange()
    {
        byte[] content;
        try
        {
            if (_file is null || !File.Exists(FilePath))
                return null;
            content = File.ReadAllBytes(FilePath);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null; // it is being written: there will be another look
        }

        if (content.AsSpan().SequenceEqual(_file))
            return null;
        try
        {
            var read = SongFormat.Parse(content, Path.GetFileName(FilePath));
            return (read.ReadOnly ? new SongFileChange(null, read.Notice) : new SongFileChange(read.Song, null)) with { Content = content };
        }
        catch (InvalidDataException e)
        {
            return new SongFileChange(null, e.Message) { Content = content };
        }
    }

    /// <summary>Makes the song that of the file, as one step that can be undone. Tracks that are the same stay the same objects.</summary>
    internal void Take(SongFileChange change)
    {
        var theirs = change.Song ?? throw new ArgumentException("The file cannot be read.", nameof(change));
        for (var i = 0; i < theirs.Tracks.Count; i++)
        {
            if (Song.FindTrack(theirs.Tracks[i].Id) is { } mine && SongChanges.AreEqual(mine, theirs.Tracks[i]))
                theirs.Tracks[i] = mine;
        }

        var before = new Song();
        before.SetTo(Song);
        Commit("Change from Outside", () => Song.SetTo(theirs), () => Song.SetTo(before));
        _file = change.Content;
        History.MarkSaved();
    }

    /// <summary>Whether the file has just this song, written differently. It counts as saved then.</summary>
    internal bool IsSameAs(SongFileChange change)
    {
        if (change.Song is null || !SongFormat.Write(change.Song).AsSpan().SequenceEqual(SongFormat.Write(Song)))
            return false;
        _file = change.Content;
        History.MarkSaved();
        return true;
    }

    /// <summary>Stays with the song as it is here: saving writes over the file.</summary>
    internal void Refuse(SongFileChange change)
    {
        _file = change.Content;
        History.MarkUnsaved();
    }

    private void WriteFile()
    {
        var content = SongFormat.Write(Song);
        DurableFile.Write(FilePath, content);
        _file = content;
    }
}
