using System.Text;
using MainframeEngine.Studio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>The file of the open song is written by somebody else (docs/audio/daw.md#changes-from-outside, issue #388).</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class ExternalEditTests : IDisposable
{
    private readonly StudioHost _studio = new();
    private readonly SongTab _tab;

    public ExternalEditTests()
    {
        _tab = _studio.OpenNew();
        Doc.AddNote(Doc.AddMidiClip(Doc.Song.Tracks[0], 0, 3840), 60, 0, 960);
        Doc.AddTrack(SongTrackKind.Instrument, "Bass");
        Doc.Save();
        _studio.Tick();
    }

    private DawWindow W => _studio.Window;

    private SongDocument Doc => _tab.Document;

    // As mfe music edit does it.
    private void EditOutside(Action<SongDocument> edit)
    {
        using var other = SongDocument.Load(_tab.FilePath);
        edit(other);
        other.Save();
    }

    [Fact]
    public void CleanDocumentReloads()
    {
        var (lead, bass) = (Doc.Song.Tracks[0], Doc.Song.Tracks[1]);
        _tab.SelectClip(lead, lead.Clips[0]);
        _tab.ArrangeScrollTick = 480;
        _tab.RollScrollTick = 240;
        EditOutside(static song =>
        {
            song.SetTempo(90);
            song.AddNote((MidiClip)song.Song.Tracks[0].Clips[0], 64, 1920, 960);
        });

        W.CheckFile();

        Assert.Equal(90, Doc.Song.Tempo);
        Assert.Equal(2, _tab.RollClip!.Notes.Count);
        Assert.False(_tab.IsDirty);
        // The same things are selected and in view, and a track that did not change is the same object.
        Assert.Same(Doc.Song.Tracks[0], _tab.SelectedTrack);
        Assert.Same(Doc.Song.Tracks[0].Clips[0], _tab.SelectedClip);
        Assert.Equal((480, 240), (_tab.ArrangeScrollTick, _tab.RollScrollTick));
        Assert.Same(bass, Doc.Song.Tracks[1]);

        Doc.History.Undo(); // it was one step
        Assert.Equal(120, Doc.Song.Tempo);
        Assert.Same(lead, Doc.Song.Tracks[0]);
        Assert.True(_tab.IsDirty);
        Doc.History.Redo();
        Assert.Equal(90, Doc.Song.Tempo);
        Assert.False(_tab.IsDirty);
        _studio.Tick(2);
        Assert.Empty(_studio.RmlMessages);
    }

    [Fact]
    public void DirtyDocumentAsks()
    {
        Doc.RenameTrack(Doc.Song.Tracks[1], "Sub");
        EditOutside(static song => song.SetTempo(90));
        W.CheckFile();
        _studio.Tick(3);
        Assert.Equal(120, Doc.Song.Tempo);
        Assert.NotNull(W.FileNotice);
        Assert.InRange(W.RectOf(W.SongPanel.View.Document!.GetElementById("file-notice")).Height, 20f, 40f);

        W.Execute("file.compare");
        Assert.Contains("Tempo: 90, was 120", W.Message.Current!.Message, StringComparison.Ordinal);
        W.Message.Answer(1); // Load the File
        Assert.Equal((90, "Bass"), (Doc.Song.Tempo, Doc.Song.Tracks[1].Name));
        Assert.Null(W.FileNotice);
        Doc.History.Undo();
        Assert.Equal((120, "Sub"), (Doc.Song.Tempo, Doc.Song.Tracks[1].Name)); // what was not saved is not lost
    }

    [Fact]
    public void KeepingMineWritesOverTheFileWhenItIsSaved()
    {
        Doc.RenameTrack(Doc.Song.Tracks[1], "Sub");
        EditOutside(static song => song.SetTempo(90));
        W.CheckFile();
        W.Execute("file.keep");
        Assert.Null(W.FileNotice);
        W.CheckFile(); // it is not asked about again
        Assert.Null(W.FileNotice);
        Assert.True(_tab.IsDirty);
        Assert.True(W.Save());
        Assert.Equal(("Sub", 120), (SongFormat.Load(_tab.FilePath).Song.Tracks[1].Name, SongFormat.Load(_tab.FilePath).Song.Tempo));
    }

    [Theory]
    [InlineData(0, 120)]
    [InlineData(1, 90)]
    [InlineData(2, 90)]
    public void SavingAsksBeforeItWritesOverAnotherSong(int answer, int tempo)
    {
        Doc.RenameTrack(Doc.Song.Tracks[1], "Sub");
        EditOutside(static song => song.SetTempo(90)); // and nobody noticed yet
        Assert.False(W.Save());
        Assert.NotNull(W.Message.Current);
        W.Message.Answer(answer);
        Assert.Equal(tempo, SongFormat.Load(_tab.FilePath).Song.Tempo);
        Assert.Equal(answer == 2, _tab.IsDirty);
    }

    [Fact]
    public void UndoingOnesOwnChangesTakesTheFile()
    {
        Doc.RenameTrack(Doc.Song.Tracks[1], "Sub");
        EditOutside(static song => song.SetTempo(90));
        W.CheckFile();
        _studio.Key(Key.Z, Key.ControlLeft);
        _studio.Tick();
        Assert.Equal(90, Doc.Song.Tempo);
        Assert.Null(W.FileNotice);
    }

    [Fact]
    public void WhatCannotBeReadLeavesTheSong()
    {
        File.WriteAllText(_tab.FilePath, "{ \"tracks\": [");
        W.CheckFile();
        Assert.False(W.IsDialogOpen);
        Assert.Equal(2, Doc.Song.Tracks.Count);
        Assert.Null(W.FileNotice);
        Doc.SetTempo(90);
        Assert.True(W.Save());
        Assert.Equal(90, SongFormat.Load(_tab.FilePath).Song.Tempo);
    }

    [Fact]
    public void TheSameSongWrittenDifferentlyIsNoChange()
    {
        File.WriteAllText(_tab.FilePath, File.ReadAllText(_tab.FilePath) + "\n\n", new UTF8Encoding(false));
        W.CheckFile();
        Assert.False(_tab.IsDirty);
        Assert.False(Doc.History.CanRedo);
        Assert.NotEqual("Change from Outside", Doc.History.UndoAction?.Name);
    }

    [Fact]
    public void TheSynthStaysOpenOnItsTrack()
    {
        W.SynthWindow.Open(_tab, Doc.Song.Tracks[0]);
        _studio.Tick(2);
        EditOutside(static song => song.SetTrackVolume(song.Song.Tracks[0], -6));
        W.CheckFile();
        _studio.Tick(2);
        Assert.True(W.SynthWindow.IsOpen);
        Assert.Same(Doc.Song.Tracks[0], W.SynthWindow.Track);
    }

    [Fact]
    public void ItIsNoticedWithoutBeingAsked()
    {
        EditOutside(static song => song.SetTempo(90));
        for (var i = 0; i < 500 && Doc.Song.Tempo != 90; i++)
        {
            Thread.Sleep(20);
            _studio.Tick();
        }

        Assert.Equal(90, Doc.Song.Tempo);
    }

    [Fact]
    public void DifferencesAreSaidInWords()
    {
        var before = Doc.Song.Clone();
        var bass = Doc.Song.Tracks[1];
        Doc.RemoveTrack(Doc.Song.Tracks[0]);
        Doc.AddNote(Doc.AddMidiClip(bass, 3840 * 4, 3840 * 2), 40, 4000, 480);
        Doc.SetTrackVolume(bass, -3);
        Doc.AddTrack(SongTrackKind.Audio, "Rain");
        Assert.Equal([$"{before.Tracks[0].Name}: removed", "Bass: notes in bar 6, volume", "Rain: new"], SongChanges.Between(before, Doc.Song));
        Assert.Empty(SongChanges.Between(before, before.Clone()));
    }

    [Fact]
    public void AViewIsShownWhenTheSongOpens()
    {
        Doc.AddNote(Doc.AddMidiClip(Doc.Song.Tracks[1], 3840 * 4, 3840 * 2), 40, 0, 480);
        W.ShowView(SongViewRequest.Parse("pane=roll&track=Bass&bar=6&fit"));
        _studio.Tick(3);
        Assert.Same(Doc.Song.Tracks[1].Clips[0], _tab.SelectedClip);
        Assert.Equal((3840 * 5, 3840), (_tab.ArrangeScrollTick, _tab.RollScrollTick));
        Assert.InRange(_tab.Controller.RollX(3840 * 2), _tab.Controller.RollSize.X - 40, _tab.Controller.RollSize.X);
        Assert.Throws<FormatException>(static () => SongViewRequest.Parse("pane=lyrics"));
        Assert.Throws<FormatException>(static () => SongViewRequest.Parse("bar=0"));
    }

    public void Dispose() => _studio.Dispose();
}
