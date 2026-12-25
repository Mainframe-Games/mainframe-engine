using MainframeEngine.Studio;

namespace MainframeEngine.Tests.Studio;

/// <summary>Times and pitches as text, and loudness as ITU-R BS.1770 measures it.</summary>
public sealed class SongAuthoringTests
{
    [Theory]
    [InlineData("0", 0)]
    [InlineData("1:1", 0)]
    [InlineData("3:1", 2 * 2880)]
    [InlineData("1:2.5", 1440)]
    [InlineData("2:3:240", 2880 + 1920 + 240)]
    public void PositionsAreReadInBarsAndBeats(string text, long tick)
    {
        var song = new Song { TimeSignature = [3, 4] };
        Assert.True(SongTime.TryParsePosition(text, song, out var read));
        Assert.Equal(tick, read);
        Assert.True(SongTime.TryParsePosition(SongTime.Position(tick, song), song, out read));
        Assert.Equal(tick, read);
    }

    [Theory]
    [InlineData("")]
    [InlineData("0:1")]
    [InlineData("1:0")]
    [InlineData("1:1:1:1")]
    [InlineData("-3")]
    public void APositionBeforeTheSongIsNone(string text) => Assert.False(SongTime.TryParsePosition(text, new Song(), out _));

    [Theory]
    [InlineData("2 bars", 7680)]
    [InlineData("1bar", 3840)]
    [InlineData("1.5 beats", 1440)]
    [InlineData("1/16", 240)]
    [InlineData("3/8", 1440)]
    [InlineData("1/8.", 720)]
    [InlineData("1/8t", 320)]
    [InlineData("-1/4", -960)]
    [InlineData("77", 77)]
    public void LengthsAreReadInBarsBeatsAndNoteValues(string text, long ticks)
    {
        Assert.True(SongTime.TryParseLength(text, new Song(), out var read));
        Assert.Equal(ticks, read);
    }

    [Fact]
    public void PitchesAreReadAsTheyAreWritten()
    {
        for (var pitch = 0; pitch < 128; pitch++)
        {
            Assert.True(SongTime.TryParsePitch(SongGrid.NoteName(pitch), out var read));
            Assert.Equal(pitch, read);
        }

        Assert.True(SongTime.TryParsePitch("Db4", out var flat));
        Assert.Equal(61, flat);
        Assert.False(SongTime.TryParsePitch("H2", out _));
        Assert.False(SongTime.TryParsePitch("A", out _));
        Assert.False(SongTime.TryParsePitch("G#9", out _));
        Assert.False(SongTime.TryParsePitch("128", out _));
    }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    public void LoudnessMatchesTheStandardsReferences(int rate)
    {
        // EBU Tech 3341: a stereo 1 kHz sine at -23 dBFS is -23 LUFS; what is 40 dB quieter is gated out of the mean.
        var quiet = Sine(rate, 10, -63);
        var loud = Sine(rate, 20, -23);
        Assert.Equal(-23.0, LoudnessMeter.Integrated(loud, rate), 0.1);
        Assert.Equal(-23.0, LoudnessMeter.Integrated([.. quiet, .. loud, .. quiet], rate), 0.1);
        Assert.Equal(LoudnessMeter.Silence, LoudnessMeter.Integrated(new float[rate * 2], rate));
        Assert.Equal(LoudnessMeter.Silence, LoudnessMeter.Integrated(loud.AsSpan(0, 100), rate));
    }

    [Theory]
    [InlineData(1920, true)] // the sound starts half way and is cut at the loop's end: the next pass starts with a jump to silence
    [InlineData(0, false)]
    public void ASoundCutAtTheLoopsEndIsFoundAsAClick(long start, bool clicks)
    {
        var song = new Song { Loop = { Enabled = true, Start = 0, End = 3840 } };
        song.Tracks.Add(new SongTrack { Id = "t1", Name = "Drone", Kind = SongTrackKind.Audio, Clips = [new AudioClip { File = "drone.wav", Start = start, Length = 3840 - start }] });
        var report = SongCheck.Run(song, "Loop", new AssetDatabase(System.IO.Path.GetTempPath()), clipLoader: _ => MusicTestUtil.Constant(0.4f, 4),
            cancellation: TestContext.Current.CancellationToken);
        Assert.Equal(clicks, report.Problems.Any(p => p.Code == "loop-click"));
        Assert.DoesNotContain(report.Problems, p => p.Code is "clipping" or "silent-track");
    }

    private static float[] Sine(int rate, int seconds, double db)
    {
        var samples = new float[rate * seconds * 2];
        var gain = Math.Pow(10, db / 20);
        for (var i = 0; i < samples.Length / 2; i++)
            samples[i * 2] = samples[i * 2 + 1] = (float)(gain * Math.Sin(2 * Math.PI * 1000 * i / rate));
        return samples;
    }
}
