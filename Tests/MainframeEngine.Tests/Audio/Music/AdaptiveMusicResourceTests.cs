using System.Text;
using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using MainframeEngine.Ecs;
using static MainframeEngine.Tests.Audio.Music.MusicTestStems;

namespace MainframeEngine.Tests.Audio.Music;

/// <summary>
/// <c>.mfmusic</c> through <see cref="ResourceLoader"/> (path and the file's own <c>mus_</c> UID), a scene of entities
/// referencing it, and the bus layout's <see cref="AudioBusInfo.MusicVoices"/>.
/// </summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class AdaptiveMusicResourceTests : IDisposable
{
    private readonly string _project = Path.Combine(Path.GetTempPath(), "mf-mmusic-" + Guid.NewGuid().ToString("N"));
    private readonly AssetDatabase _previous = AssetDatabase.Current;
    private readonly string _uid = AssetUid.Generate(AssetUid.MusicPrefix);

    public AdaptiveMusicResourceTests()
    {
        Directory.CreateDirectory(Path.Combine(_project, "Assets", "Music", "Theme.stems"));
        WriteStem("explore.base.wav", 2, 0.25f, 1f);
        WriteStem("combat.base.wav", 2, 0.5f, 2f);
        var manifest = Manifest(
            Section("explore", 2, stems: ("base", new MusicStemRef { Uid = "aud_unknown", Path = "Assets/Music/Theme.stems/explore.base.wav" }, null)),
            Section("combat", 2, stems: ("base", new MusicStemRef { Path = "Assets/Music/Theme.stems/combat.base.wav" }, null)));
        manifest.Uid = _uid;
        File.WriteAllBytes(Path.Combine(_project, "Assets", "Music", "Theme.mfmusic"), MusicManifestFormat.Write(manifest));
        AssetDatabase.Current = new AssetDatabase(_project);
        ResourceLoader.ClearCache();
    }

    public void Dispose()
    {
        ResourceLoader.ClearCache();
        AudioClipCache.Clear();
        AssetDatabase.Current = _previous;
        try
        {
            Directory.Delete(_project, recursive: true);
        }
        catch (IOException)
        {
            // a stem may still be open on the streaming thread
        }
    }

    [Fact]
    public void MmusicLoadsThroughTheImporterWithItsOwnUid()
    {
        var music = ResourceLoader.Load<AdaptiveMusic>("Assets/Music/Theme.mfmusic");
        Assert.Equal(_uid, music.Uid);
        Assert.Equal("Assets/Music/Theme.mfmusic", music.ResourcePath);
        Assert.Equal(["explore", "combat"], music.Plan.Sections.Select(s => s.Id));
        Assert.Same(music, ResourceLoader.Load<AdaptiveMusic>(_uid));
        Assert.True(music.Preload()); // an unknown stem UID falls back to the path
        Assert.IsType<AdaptiveMusicImporter>(AssetImporters.Find("x.mfmusic"));
        music.Release();
    }

    [Fact]
    public void ScenesReferenceTheMusicByUidAndItsPlayerPlaysIt()
    {
        using var world = new World();
        var entity = world.Spawn(new MusicPlayer(ResourceHandle.Of(ResourceLoader.Load<AdaptiveMusic>("Assets/Music/Theme.mfmusic")))
        {
            VolumeDb = -6f,
            StartSection = "combat",
            ScheduleAhead = 0.2f,
        });
        var json = EntityScene.FromWorld(world, new Dictionary<string, Entity> { ["Music"] = entity }).ToJson();
        Assert.Contains(_uid, Encoding.UTF8.GetString(json), StringComparison.Ordinal);

        var tree = new SceneTree();
        using var server = AudioTestUtil.CreateServer(tree);
        var loaded = EntityScene.Parse(json).Spawn(tree.World)["Music"];
        var player = tree.World.Read<MusicPlayer>(loaded);
        Assert.Equal(_uid, player.Music.Value!.Uid);
        Assert.Equal((-6f, "combat", 0.2f), (player.VolumeDb, player.StartSection.Value, player.ScheduleAhead));
        tree.Tick(AudioTestUtil.Frame);
        server.Flush();
        Assert.True(server.WaitForStreams(4096, TimeSpan.FromSeconds(5)));
        var output = AudioTestUtil.Render(server, 4096, tree);
        Assert.Equal(2f * AudioMath.DbToLinear(-6f), output[0], 1e-4f); // combat's downbeat at −6 dB
        tree.Shutdown();
    }

    [Fact]
    public void MusicVoicesAreTwoOnTheMusicBusByDefaultAndRoundTripTheLayout()
    {
        using var server = AudioTestUtil.CreateServer();
        Assert.Equal(2, server.TotalMusicVoices);
        Assert.Equal(0, server.GetBus("SFX")!.MusicVoices);
        Assert.All(server.GetBusLayout().Buses, b => Assert.Equal(AudioBusInfo.AutoMusicVoices, b.MusicVoices));

        var layout = AudioBusLayout.CreateDefault();
        layout.Buses[1].MusicVoices = 0;
        layout.Buses[2].MusicVoices = 3;
        server.ApplyBusLayout(layout);
        Assert.Equal(3, server.TotalMusicVoices);
        Assert.Equal(3, server.GetBus("SFX")!.MusicVoices);
        Assert.Equal(3, server.GetBusLayout().Buses[2].MusicVoices);

        layout.Buses[2].MusicVoices = 17;
        Assert.NotNull(layout.Validate());
    }

    [Fact]
    public void ALayoutSwapStopsThePlayingMusicWithoutFinished()
    {
        using var server = AudioTestUtil.CreateServer();
        var music = ResourceLoader.Load<AdaptiveMusic>(_uid);
        music.PreloadSections.AddRange(["explore", "combat"]);
        using var instance = new AdaptiveMusicInstance(server, music);
        var finished = false;
        instance.Finished += () => finished = true;
        instance.Play();
        AudioTestUtil.Render(server, 800);
        Assert.True(instance.Playing);

        server.ApplyBusLayout(AudioBusLayout.CreateDefault());
        Assert.False(instance.Playing);
        AudioTestUtil.Render(server, 800);
        instance.Play(); // a voice of the new graph
        Assert.True(instance.Playing);
        Assert.Equal(1f, AudioTestUtil.Render(server, 800)[0], 1e-5f);
        Assert.False(finished);
    }

    private void WriteStem(string name, int bars, float dc, float impulse)
    {
        var samples = new float[bars * Bar];
        Array.Fill(samples, dc);
        samples[0] = impulse;
        WavWriter.Write(Path.Combine(_project, "Assets", "Music", "Theme.stems", name), samples, 1, Rate, WavSampleFormat.IeeeFloat);
    }
}
