extern alias DevTools;

using System.Numerics;
using MainframeEngine.Audio;
using MainframeEngine.Studio.Daw;
using MainframeEngine.Tests.UI;
using Silk.NET.Input;

namespace MainframeEngine.Tests.Studio.Daw;

/// <summary>Impact and granular sounds in Studio's window (docs/audio/daw.md#sounds).</summary>
[Collection(nameof(SerialRmlUi))]
public sealed class SoundPanelTests : IDisposable
{
    private readonly StudioHost _host = new();

    public void Dispose() => _host.Dispose();

    private DawWindow Window => _host.Window;

    private SoundPanel Panel => Window.SoundPanel;

    private string PathOf(string name) => Path.Combine(_host.Directory, "Assets", "Audio", name);

    private SoundDocument Open(string name, AudioStream sound)
    {
        Window.CreateSound(PathOf(name + ".mfres"), sound);
        _host.Tick(3);
        return Window.Sound!;
    }

    private string Recording()
    {
        var path = PathOf("tone.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var samples = new float[48000];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = 0.5f * MathF.Exp(-6.9f * i / 48000f / 0.5f) * MathF.Sin(MathF.Tau * 700f * i / 48000f);
        WavWriter.Write(path, samples, 1, 48000);
        return path;
    }

    private void Drag(bool isMain, Vector2 from, Vector2 to)
    {
        Panel.Press(isMain, from);
        Panel.Move(isMain, to);
        Panel.EndMove();
        _host.Tick();
    }

    [Fact]
    public void ASoundIsShownInPlaceOfTheSongUntilItIsClosed()
    {
        _host.OpenNew();
        Open("Crate", ImpactSound.Of(ImpactMaterial.Wood));

        Assert.True(Panel.Visible);
        Assert.False(Window.SongPanel.Visible);
        Assert.NotNull(Window.Tab);
        Assert.Equal(9, Panel.Tones.Tones.Count);
        Assert.Contains("ImpactSound", File.ReadAllText(PathOf("Crate.mfres")), StringComparison.Ordinal);

        _host.Key(Key.Escape);
        Assert.Null(Window.Sound);
        Assert.False(Panel.Visible);
        Assert.True(Window.SongPanel.Visible);
        Assert.False(Window.WantsToClose);
        Window.ShowRightTab(adaptive: false);
        _host.Tick(2);
        Assert.Contains(Window.SongPanel.Browser.Rows, static row => row.Label == "Crate");
        Assert.Empty(_host.RmlMessages);
    }

    [Fact]
    public void AMaterialsTonesBecomeItsOwnAndAreChangedStepByStep()
    {
        var sound = Open("Bar", ImpactSound.Of(ImpactMaterial.Metal, size: 2f));
        var before = Panel.Tones.Tones.ToArray();

        Window.Execute("sound.own");
        _host.Tick();
        Assert.Equal(before.Length, sound.Impact!.Modes.Count);
        for (var i = 0; i < before.Length; i++)
            Assert.Equal(before[i].Hz, Panel.Tones.Tones[i].Hz, 0.1f); // it sounds as it did

        var tones = Panel.Tones;
        var from = new Vector2(tones.X(before[0].Hz), tones.Y(before[0].Gain));
        Drag(isMain: true, from, new Vector2(tones.X(500f), tones.Y(0.25f)));
        Assert.InRange(sound.Impact.Modes[0].Frequency, 498f, 502f);
        Assert.InRange(sound.Impact.Modes[0].Gain, 0.24f, 0.26f);

        Panel.DoubleClick(isMain: true, new Vector2(tones.X(60f), tones.Y(0.05f)));
        _host.Tick();
        Assert.Equal(before.Length + 1, sound.Impact.Modes.Count);
        _host.Key(Key.Delete);
        Assert.Equal(before.Length, sound.Impact.Modes.Count);

        _host.Key(Key.Z, Key.ControlLeft);
        _host.Key(Key.Z, Key.ControlLeft);
        _host.Key(Key.Z, Key.ControlLeft);
        Assert.Equal(before[0].Hz, sound.Impact.Modes[0].Frequency, 0.1f);
        _host.Key(Key.Z, Key.ControlLeft);
        Assert.Empty(sound.Impact.Modes);
        Assert.False(sound.History.IsDirty);
    }

    [Fact]
    public void ThePadHitsHarderUpwardsAndLargerThingsToTheRight()
    {
        var sound = Open("Crate", ImpactSound.Of(ImpactMaterial.Wood, fullImpulse: 20f));
        Panel.Press(isMain: false, Panel.Pad.PointOf(3f, 0.1f));
        Panel.EndMove();
        var (size, force) = Panel.Pad.Last!.Value;
        Assert.Equal(3f, size, 0.01f);
        Assert.Equal(0.1f, force, 0.001f);
        var impulse = Panel.Knobs.All.Find(static k => k.Param.Name == "Impulse")!;
        Assert.Equal(2f, impulse.Get(), 0.02f);
        Assert.False(sound.History.CanUndo); // trying it changes nothing
    }

    [Fact]
    public void ARecordedHitGivesTheTones()
    {
        var sound = Open("Pan", ImpactSound.Of(ImpactMaterial.Metal, size: 0.3f));
        Panel.Fit(Recording());
        Assert.InRange(sound.Impact!.Modes.MaxBy(static m => m.Gain)!.Frequency, 699f, 701f);
        Assert.Equal(0.3f, sound.Impact.ModesSize);
        Assert.False(Window.IsDialogOpen);

        _host.Key(Key.S, Key.ControlLeft);
        Assert.False(sound.History.IsDirty);
        Assert.InRange(SoundDocument.Load(sound.FilePath).Impact!.Modes.MaxBy(static m => m.Gain)!.Frequency, 699f, 701f);
    }

    [Fact]
    public void GrainsGetARecordingARegionAndACurve()
    {
        var recording = Recording();
        var sound = Open("Wind", new GranularSound { Layers = [new GranularLayer()] });
        Panel.AddClip(recording);
        _host.Tick(2);
        var region = Panel.Region;
        Assert.Equal(1f, region.Seconds, 0.001f);

        Drag(isMain: true, new Vector2(region.X(0f), 40f), new Vector2(region.X(0.25f), 40f));
        Drag(isMain: true, new Vector2(region.X(1f), 40f), new Vector2(region.X(0.75f), 40f));
        Assert.Equal(0.25f, sound.Granular!.Layers[0].RegionStart, 0.002f);
        Assert.Equal(0.75f, sound.Granular.Layers[0].RegionEnd, 0.002f);

        Panel.SetParameter(null, "speed 0 30 5");
        Window.Execute("sound.curve_add:Cutoff speed");
        _host.Tick(2);
        var curve = Panel.GrainCurve;
        Assert.Equal(2, curve.Curve!.Points.Length);
        Drag(isMain: false, curve.PointOf(curve.Curve.Points[0]), curve.PointOf(new Vector2(0f, 300f)));
        Panel.DoubleClick(isMain: false, curve.PointOf(new Vector2(15f, 2000f)));
        _host.Tick();
        var points = sound.Granular.Layers[0].Curves[0].Points;
        Assert.Equal(3, points.Length);
        Assert.InRange(points[0].Y, 290f, 310f);
        Assert.InRange(points[1].X, 14.8f, 15.2f);

        Panel.SetParameter("speed", "gale 0 40 5"); // its curves go with it
        Assert.Equal("gale", sound.Granular.Layers[0].Curves[0].Parameter);
        _host.Key(Key.S, Key.ControlLeft);
        var saved = SoundDocument.Load(sound.FilePath).Granular!;
        Assert.Equal("tone.wav", Path.GetFileName(saved.Layers[0].Clips[0].ResourcePath));
        Assert.Empty(_host.RmlMessages);
    }

    [Fact]
    public void AKnobIsOneStepAndAWriteFromOutsideIsTaken()
    {
        var sound = Open("Crate", ImpactSound.Of(ImpactMaterial.Wood));
        Panel.Knobs.Set(0, 0.2f, "turn");
        Panel.Knobs.Set(0, 0.9f, "turn");
        sound.History.EndMerge();
        var size = sound.Impact!.Size;
        sound.History.Undo();
        Assert.Equal(1f, sound.Impact.Size);
        sound.History.Redo();
        Assert.Equal(size, sound.Impact.Size);
        sound.Save();

        File.WriteAllText(sound.FilePath, File.ReadAllText(sound.FilePath).Replace("\"Wood\"", "\"Glass\"", StringComparison.Ordinal).Replace("\"props\": {", "\"props\": { \"Material\": \"Glass\",", StringComparison.Ordinal));
        Window.CheckSoundFile(sound);
        Assert.Equal(ImpactMaterial.Glass, sound.Impact.Material);
        Assert.False(sound.History.IsDirty);

        // With changes of its own, it asks.
        Panel.Knobs.Set(0, 0.5f, null);
        File.WriteAllText(sound.FilePath, File.ReadAllText(sound.FilePath).Replace("Glass", "Stone", StringComparison.Ordinal));
        _host.Key(Key.S, Key.ControlLeft);
        Assert.True(Window.IsDialogOpen);
        Assert.Contains("Stone", File.ReadAllText(sound.FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void WhatIsNotSavedIsAskedAbout()
    {
        Open("Crate", ImpactSound.Of(ImpactMaterial.Wood));
        Panel.Knobs.Set(0, 0.2f, null);
        Assert.True(Window.HasUnsaved);
        _host.Key(Key.Escape);
        Assert.True(Window.IsDialogOpen);
        Assert.NotNull(Window.Sound);
    }

    [Fact]
    public void OtherResourcesAreRefused()
    {
        var path = PathOf("Box.mfres");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ResourceSaver.Save(new BoxShape3D(), path);
        Window.OpenSong(path);
        Assert.True(Window.IsDialogOpen);
        Assert.Null(Window.Sound);
        Assert.Empty(DawWindow.FindSounds(_host.Directory));
    }
}
