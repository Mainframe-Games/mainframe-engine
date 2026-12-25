using System.Numerics;
using MainframeEngine;
using MainframeEngine.Audio.Music;
using MainframeEngine.Ecs;

namespace Demo.Tests;

/// <summary>
/// The Adaptive music scene plays the committed bake (<c>Assets/Music/adaptive_theme.mfmusic</c> and its stems) on the
/// manual null device: Intro continues to Explore, intensity brings the Perc and Lead layers in, area = Combat moves to
/// Combat on the next bar and back with the Hit stinger, and the panel's controls drive the player.
/// </summary>
[Collection(nameof(SerialRmlUi))]
public sealed class AdaptiveMusicSceneTests() : SceneTest("adaptive_music", static servers =>
    servers.Register(AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = null }, null)))
{
    private const int FrameSamples = 800; // 1/60 s at 48 kHz

    private readonly float[] _capture = new float[FrameSamples * 2];

    private AudioServer Audio => Servers.Get<AudioServer>()!;

    private AdaptiveMusicInstance Music => World.Resource<MusicPlayers>().Of(this["music"])!;

    // One game frame, then its audio (waiting for the streamed stems, as a real device's buffer would).
    private float Frame()
    {
        Tick();
        Audio.WaitForStreams(FrameSamples * 2, TimeSpan.FromSeconds(2));
        Audio.RenderNullDevice(FrameSamples, _capture);
        var peak = 0f;
        foreach (var sample in _capture)
            peak = MathF.Max(peak, MathF.Abs(sample));
        return peak;
    }

    private void RunUntil(Func<bool> done, int maxFrames, string what)
    {
        for (var i = 0; i < maxFrames; i++)
        {
            if (done())
                return;
            Frame();
        }

        Assert.Fail($"{what} did not happen in {maxFrames} frames (section {Music.CurrentSection}, pending {Music.PendingTransition}).");
    }

    private float LayerDb(string id)
    {
        var director = Music.Director!;
        return director.LayerGainDb(director.Plan.FindLayer(id));
    }

    [Fact]
    public void TheBakeLoadsAndPlaysFromTheIntroIntoExplore()
    {
        Assert.Equal(0, Music.Music!.MissingStems);
        Assert.Empty(Music.Music.Plan.Problems);
        Assert.Equal(["main", "perc", "lead"], Music.Music.Plan.Layers.Select(l => l.Id));
        Assert.True(Music.Playing);
        var loudest = 0f;
        RunUntil(() => Music.CurrentSection == "intro", 120, "the intro");
        for (var i = 0; i < 30; i++)
            loudest = MathF.Max(loudest, Frame());
        Assert.True(loudest > 0.05f, $"the intro is silent (peak {loudest})");
        RunUntil(() => Music.CurrentSection == "explore", 60 * 5, "Intro → Explore"); // two bars at 140 BPM: 3.4 s
    }

    [Fact]
    public void IntensityBringsTheLayersInAndAreaChangesTheSectionOnTheBar()
    {
        RunUntil(() => Music.CurrentSection == "explore", 60 * 5, "Explore");
        Panel.Set("intensity", 0f);
        RunUntil(() => LayerDb("perc") <= -79f && LayerDb("lead") <= -79f, 120, "the layers fading out");
        Assert.Equal(0f, LayerDb("main"));

        Panel.Set("intensity", 1f); // seeks at 0.6 per second
        RunUntil(() => LayerDb("perc") >= -0.01f && LayerDb("lead") >= -0.01f, 180, "the layers fading in");
        var director = Music.Director!;
        Assert.True(director.LayerCutoffHz(director.Plan.FindLayer("lead")) > 15000f); // the lead's filter opened

        Panel.Set("area", 1);
        RunUntil(() => Music.PendingTransition == "combat", 10, "the transition to be scheduled");
        Assert.InRange(Music.PendingSeconds, 0f, 60f / 140f * 4f); // within a bar
        RunUntil(() => Music.CurrentSection == "combat", 60 * 3, "Explore → Combat");

        Panel.Set("area", 0); // back at the next bar, with the Hit stinger
        RunUntil(() => Music.PendingTransition == "explore", 10, "the way back to be scheduled");
        RunUntil(() => Music.CurrentSection == "explore", 60 * 3, "Combat → Explore");
    }

    [Fact]
    public void ThePanelFiresTheStingerAndStopsAndRestartsTheMusic()
    {
        RunUntil(() => Music.CurrentSection == "explore", 60 * 5, "Explore");
        var quiet = 0f;
        for (var i = 0; i < 20; i++)
            quiet = MathF.Max(quiet, Frame());
        Panel.Set("intensity", 0f);
        PanelView.QuerySelector("button.hit")!.PerformClick(); // on the next beat: louder than the music under it
        var loudest = 0f;
        for (var i = 0; i < 40; i++)
            loudest = MathF.Max(loudest, Frame());
        Assert.True(loudest > quiet * 1.1f, $"the stinger was not heard ({loudest} over {quiet})");
        var document = PanelView.Document.AsElement();
        Assert.Contains("Explore", document.InnerRml, StringComparison.Ordinal);
        Assert.Contains("Hit stinger", document.InnerRml, StringComparison.Ordinal);

        Panel.Set("music", false); // stops at the next bar, the tails ring out
        RunUntil(() => !Music.Playing, 60 * 4, "the stop");
        Panel.Set("music", true);
        RunUntil(() => Music.Playing, 3, "the start");
    }
}
