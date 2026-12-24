using MainframeEngine.Audio;
using MainframeEngine.Audio.Music;
using MainframeEngine.Ecs;
using static MainframeEngine.Tests.Audio.Music.MusicTestStems;

namespace MainframeEngine.Tests.Audio.Music;

/// <summary>#377: an entity with a <see cref="MusicPlayer"/> plays adaptive music as <see cref="AdaptiveMusicPlayer"/> does.</summary>
[Collection(nameof(Scene.SerialResources))]
public sealed class MusicPlayerTests : IDisposable
{
    private readonly SceneTree _tree = new();
    private readonly AudioServer _server;
    private readonly MusicTestStems _stems = new();

    public MusicPlayerTests() => _server = AudioTestUtil.CreateServer(_tree);

    public void Dispose()
    {
        _tree.Shutdown();
        _server.Dispose();
        AudioClipCache.Clear();
        _stems.Dispose();
    }

    private World World => _tree.World;

    private AdaptiveMusic Music(float explore = 0.25f, float combat = 0.5f) => InMemory(Manifest(
        Section("explore", 2, stems: ("base", _stems.Body(2, explore), null)),
        Section("combat", 2, stems: ("base", _stems.Body(2, combat), null))));

    private float Peak(int frames = 800) => AudioTestUtil.Peak(AudioTestUtil.Render(_server, frames, _tree), 0);

    // The start of the music: its stems have to be read first.
    private void Start()
    {
        _tree.Tick(AudioTestUtil.Frame);
        _server.Flush();
        Assert.True(_server.WaitForStreams(4096, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void ItPlaysItsSectionAndSaysWhatHappens()
    {
        var events = World.ReadEvents<MusicEvent>();
        var entity = World.Spawn(new MusicPlayer(ResourceHandle.Of(Music())) { StartSection = "combat", VolumeDb = -6f });
        Start();
        Assert.Equal(0.5f * AudioMath.DbToLinear(-6f), Peak(4096), 1e-3f);
        Peak();
        var heard = events.Read().ToArray();
        Assert.Contains(new MusicEvent(entity, MusicEventKind.Section, "combat"), heard);
        Assert.Contains(new MusicEvent(entity, MusicEventKind.Bar, Bar: 1), heard);
        Assert.Contains(new MusicEvent(entity, MusicEventKind.Beat, Bar: 1, Beat: 1), heard);
        Assert.Equal("combat", World.Resource<MusicPlayers>().Of(entity)!.CurrentSection);
    }

    [Fact]
    public void ItPausesStopsAndStartsAgain()
    {
        var entity = World.Spawn(new MusicPlayer(ResourceHandle.Of(Music())) { Playing = false });
        Start();
        Assert.Equal(0f, Peak());
        World.Get<MusicPlayer>(entity).Playing = true;
        Start();
        Assert.Equal(0.25f, Peak(4096), 1e-3f);

        World.Get<MusicPlayer>(entity).Paused = true;
        Peak();
        Assert.Equal(0f, Peak());
        World.Get<MusicPlayer>(entity).Paused = false;
        _tree.Paused = true; // the game's pause does the same
        Peak();
        Assert.Equal(0f, Peak());
        Assert.True(World.Read<MusicPlayer>(entity).Playing);
        _tree.Paused = false;
        Peak();
        Assert.Equal(0.25f, Peak(), 1e-3f);

        World.Get<MusicPlayer>(entity).Playing = false;
        Peak(2400);
        Assert.Equal(0f, Peak());
        World.Get<MusicPlayer>(entity).Playing = true;
        Start();
        Assert.Equal(0.25f, Peak(4096), 1e-3f);
        World.Despawn(entity);
        Peak(2400);
        Assert.Equal(0f, Peak());
    }

    [Fact]
    public void APauseMenusMusicPlaysOnAndAnEditedSceneHasNone()
    {
        var entity = World.Spawn(new MusicPlayer(ResourceHandle.Of(Music())) { PlaysWhilePaused = true });
        _tree.Paused = true;
        Start();
        Assert.Equal(0.25f, Peak(4096), 1e-3f);
        World.Get<MusicPlayer>(entity).PlaysWhilePaused = false;
        Peak();
        Assert.Equal(0f, Peak());

        World.Despawn(entity);
        _tree.Paused = false;
        Peak(4096);
        _tree.EditMode = true;
        World.Spawn(new MusicPlayer(ResourceHandle.Of(Music())) { PlaysWhilePaused = true });
        _tree.Tick(AudioTestUtil.Frame);
        Assert.Equal(0f, Peak(4096));
    }

    [Fact]
    public void OtherBusesStopTheMusicAndItPlaysOnThem()
    {
        var entity = World.Spawn(new MusicPlayer(ResourceHandle.Of(Music())));
        Start();
        Peak(4096);
        _server.ApplyBusLayout(AudioBusLayout.CreateDefault());
        Peak();
        Assert.False(World.Read<MusicPlayer>(entity).Playing);
        World.Get<MusicPlayer>(entity).Playing = true;
        Start();
        Assert.Equal(0.25f, Peak(4096), 1e-3f);
    }

    [Fact]
    public void OtherMusicTakesOverAndAStopIsWrittenBack()
    {
        var entity = World.Spawn(new MusicPlayer(ResourceHandle.Of(Music())));
        Start();
        Peak(4096);
        World.Get<MusicPlayer>(entity).Music = ResourceHandle.Of(Music(0.125f));
        Start();
        Peak(4096);
        Assert.Equal(0.125f, Peak(), 1e-3f);

        World.Resource<MusicPlayers>().Of(entity)!.StopImmediately();
        _tree.Tick(AudioTestUtil.Frame);
        Assert.False(World.Read<MusicPlayer>(entity).Playing); // and it does not start again
        Peak(2400);
        Assert.Equal(0f, Peak());
    }

    [Fact]
    public void ThereIsNoMusicOfOtherEntities()
    {
        var entity = World.Spawn(new MusicPlayer(ResourceHandle.Of(Music())));
        var players = World.Resource<MusicPlayers>();
        Assert.Null(players.Of(entity)); // not met yet
        Start();
        Assert.NotNull(players.Of(entity));
        Assert.Null(players.Of(World.Spawn(LocalTransform.Identity)));
        World.Despawn(entity);
        Assert.Null(players.Of(entity));

        var next = World.Spawn(new MusicPlayer());
        _tree.Tick(AudioTestUtil.Frame);
        Assert.False(World.Read<MusicPlayer>(next).Playing); // without music there is nothing to play
    }

    [Fact]
    public void PlayingAllocatesNothing()
    {
        World.Spawn(new MusicPlayer(ResourceHandle.Of(Music())));
        World.Spawn(new LocalTransform(System.Numerics.Vector3.One), new AudioListener());
        Start();
        Peak(4096);
        void Frames()
        {
            for (var i = 0; i < 20; i++)
                _tree.Tick(AudioTestUtil.Frame);
        }

        Frames();
        Assert.Equal(0, AllocationGate.SmallestWindow(Frames));
    }
}
