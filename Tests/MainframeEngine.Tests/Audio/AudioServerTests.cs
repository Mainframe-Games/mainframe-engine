namespace MainframeEngine.Tests.Audio;

/// <summary>
/// The audio server end to end on the manual null device: the real SoundFlow mixer graph renders into a capture
/// buffer, so levels, buses, voices and timing are measured on actual output samples.
/// </summary>
[Collection(nameof(Scene.SerialResources))] // the layout tests swap AssetDatabase.Current and the loader cache
public sealed class AudioServerTests
{
    private const int Rate = AudioTestUtil.Rate;

    [Fact]
    public void NullDeviceStartsWithTheDefaultBusLayout()
    {
        using var server = AudioTestUtil.CreateServer();
        Assert.True(server.IsNullDevice);
        Assert.Equal(Rate, server.SampleRate);
        Assert.Equal(["Master", "Music", "SFX", "UI", "Voice"], server.Buses.Select(b => b.Name));
        Assert.Equal([16, 4, 32, 8, 8], server.Buses.Select(b => b.MaxVoices));
        Assert.Equal(68, server.TotalVoices);
        Assert.All(server.Buses.Skip(1), bus => Assert.Same(server.Master, bus.Parent));
    }

    [Fact]
    public void RealtimeNullDeviceAdvancesOnItsOwn()
    {
        using var server = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.Null, BusLayoutPath = null });
        Assert.True(server.IsNullDevice);
        var handle = server.PlayOneShot(AudioTestUtil.Constant(0.5f, 0.05f));
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (server.IsPlaying(handle) && DateTime.UtcNow < deadline)
        {
            Thread.Sleep(10);
            server.Process(AudioTestUtil.Frame);
        }

        Assert.False(server.IsPlaying(handle)); // finished in real time without anyone rendering
        Assert.True(server.Stats.RenderedFrames > 0);
    }

    [Fact]
    public void ABrokenBusLayoutFileFallsBackToTheDefault()
    {
        var path = Path.Combine(Path.GetTempPath(), $"mf-bad-layout-{Guid.NewGuid():N}.mfres");
        File.WriteAllText(path, "{ this is not json");
        try
        {
            using var server = AudioServer.Create(new AudioOptions { Device = AudioDeviceMode.NullManual, BusLayoutPath = path });
            Assert.Equal(5, server.Buses.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TheMixChainHasUnityGain()
    {
        using var server = AudioTestUtil.CreateServer();
        server.PlayOneShot(AudioTestUtil.Constant(0.5f, 1f), bus: "SFX");
        var output = AudioTestUtil.Render(server, 2048);
        Assert.Equal(0.5f, output[2000], 4);
        Assert.Equal(0.5f, output[2001], 4);
        Assert.Equal(0.5f, AudioTestUtil.Peak(output, 0), 4); // starts at level (no fade-in on play)
    }

    [Fact]
    public void VoiceAndBusVolumesMultiply()
    {
        using var server = AudioTestUtil.CreateServer();
        server.PlayOneShot(AudioTestUtil.Constant(0.5f, 2f), bus: "SFX", volumeDb: -6.0206f);
        Assert.Equal(0.25f, AudioTestUtil.Render(server, 512)[1000], 3);

        server.GetBus("SFX")!.VolumeDb = -6.0206f;
        server.Master.VolumeDb = -6.0206f;
        var output = AudioTestUtil.Render(server, Rate / 4); // past the 10 ms fader ramp
        Assert.Equal(0.0625f, output[^2], 1e-3f);
        Assert.Equal(0.25f, server.GetBus("SFX")!.EffectiveGain * server.Master.EffectiveGain, 1e-3f);
    }

    [Fact]
    public void MuteAndSoloSilenceTheRightBuses()
    {
        using var server = AudioTestUtil.CreateServer();
        server.PlayOneShot(AudioTestUtil.Constant(0.25f, 2f), bus: "SFX");
        server.PlayOneShot(AudioTestUtil.Constant(0.5f, 2f), bus: "Music");
        Assert.Equal(0.75f, AudioTestUtil.Render(server, 512)[1000], 3);

        server.GetBus("SFX")!.Mute = true;
        Assert.Equal(0.5f, AudioTestUtil.Render(server, Rate / 10)[^2], 3);
        server.GetBus("SFX")!.Mute = false;

        server.GetBus("SFX")!.Solo = true; // only SFX (and Master, which it passes through) is heard
        Assert.Equal(0.25f, AudioTestUtil.Render(server, Rate / 10)[^2], 3);
        Assert.True(server.Master.DirectAudible is false);
        Assert.Equal(1f, server.Master.EffectiveGain);
        Assert.Equal(0f, server.GetBus("Music")!.EffectiveGain);

        server.GetBus("SFX")!.Solo = false;
        Assert.Equal(0.75f, AudioTestUtil.Render(server, Rate / 10)[^2], 3);
        server.Master.Mute = true;
        Assert.Equal(0f, AudioTestUtil.Render(server, Rate / 10)[^2], 4);
    }

    [Fact]
    public void SoloOfANestedBusSilencesItsParentsOwnVoices()
    {
        var layout = AudioBusLayout.CreateDefault();
        layout.Buses.Add(new AudioBusInfo { Name = "Footsteps", Send = "SFX", MaxVoices = 4 });
        using var server = AudioTestUtil.CreateServer(layout: layout);
        server.PlayOneShot(AudioTestUtil.Constant(0.25f, 2f), bus: "SFX");
        server.PlayOneShot(AudioTestUtil.Constant(0.125f, 2f), bus: "Footsteps");
        Assert.Equal(0.375f, AudioTestUtil.Render(server, 512)[1000], 3);

        server.GetBus("Footsteps")!.Solo = true;
        var output = AudioTestUtil.Render(server, Rate / 10);
        Assert.Equal(0.125f, output[^2], 3); // SFX passes Footsteps through but its own voice is silenced
        Assert.False(server.GetBus("SFX")!.DirectAudible);
        Assert.Equal(1f, server.GetBus("SFX")!.EffectiveGain);
    }

    [Fact]
    public void OneShotsFinishAndFreeTheirVoice()
    {
        using var server = AudioTestUtil.CreateServer();
        var handle = server.PlayOneShot(AudioTestUtil.Constant(0.5f, 0.1f));
        Assert.True(handle.IsValid);
        Assert.True(server.IsPlaying(handle));
        Assert.Equal(1, server.Stats.ActiveVoices);

        var output = AudioTestUtil.Render(server, Rate / 5); // 0.2 s
        Assert.Equal(0.5f, output[2 * (Rate / 20)], 3); // 50 ms: playing
        Assert.Equal(0f, output[2 * (Rate / 10 + 100)]); // after 0.1 s: silence
        server.Process(AudioTestUtil.Frame); // the finished event reaches the game thread
        Assert.False(server.IsPlaying(handle));
        Assert.Equal(0, server.Stats.ActiveVoices);
    }

    [Fact]
    public void StopFadesOutWithoutAClick()
    {
        using var server = AudioTestUtil.CreateServer();
        var handle = server.PlayOneShot(AudioTestUtil.Constant(0.5f, 2f));
        AudioTestUtil.Render(server, 512);
        server.Stop(handle);
        Assert.False(server.IsPlaying(handle)); // freed on the game thread immediately
        var output = AudioTestUtil.Render(server, Rate / 10);
        Assert.True(output[0] > 0.3f); // still fading at the start of the block
        var maxStep = 0f;
        for (var i = 2; i < output.Length; i += 2)
            maxStep = Math.Max(maxStep, Math.Abs(output[i] - output[i - 2]));
        Assert.True(maxStep < 0.01f, $"step {maxStep}");
        Assert.Equal(0f, output[^2], 4);
    }

    [Fact]
    public void PlayAndStopInTheSameFrameNeverSounds()
    {
        using var server = AudioTestUtil.CreateServer();
        var handle = server.PlayOneShot(AudioTestUtil.Constant(0.5f, 2f));
        server.Stop(handle);
        var output = AudioTestUtil.Render(server, Rate / 20);
        Assert.True(AudioTestUtil.Peak(output.AsSpan(2 * 600), 0) < 1e-3f); // commands applied in order: play, then stop (fade)
        Assert.Equal(0, server.Stats.ActiveVoices);
    }

    [Fact]
    public void AFullBusStealsTheLowestPriorityThenTheQuietestThenTheOldest()
    {
        var layout = AudioBusLayout.CreateDefault();
        layout.Buses[2].MaxVoices = 2; // SFX
        using var server = AudioTestUtil.CreateServer(layout: layout);
        var tone = AudioTestUtil.Constant(0.1f, 5f);

        // Equal priority and gain: the oldest goes.
        var a = server.PlayOneShot(tone);
        var b = server.PlayOneShot(tone);
        var c = server.PlayOneShot(tone);
        Assert.False(server.IsPlaying(a));
        Assert.True(server.IsPlaying(b) && server.IsPlaying(c));
        Assert.Equal(1, server.Stats.Steals);

        // Lower priority than everything playing: rejected, nothing stolen.
        var d = server.PlayOneShot(tone, priority: -1);
        Assert.False(d.IsValid);
        Assert.Equal(1, server.Stats.Rejected);
        Assert.True(server.IsPlaying(b) && server.IsPlaying(c));

        // Equal priority: the quietest goes, even when it is the newer one.
        server.Stop(b);
        server.Stop(c);
        var loud = server.PlayOneShot(tone);
        var quiet = server.PlayOneShot(tone, volumeDb: -20f);
        var e = server.PlayOneShot(tone);
        Assert.True(server.IsPlaying(loud));
        Assert.False(server.IsPlaying(quiet));
        Assert.True(server.IsPlaying(e));

        // Lower priority goes before quieter.
        server.Stop(loud);
        server.Stop(e);
        var important = server.PlayOneShot(tone, volumeDb: -30f, priority: 5);
        var normal = server.PlayOneShot(tone);
        var medium = server.PlayOneShot(tone, priority: 1);
        Assert.True(server.IsPlaying(important));
        Assert.False(server.IsPlaying(normal));
        Assert.True(server.IsPlaying(medium));
    }

    [Fact]
    public void OneShotsUseTheirProcessModeAgainstTreePause()
    {
        var tree = new SceneTree();
        using var server = AudioTestUtil.CreateServer(tree);
        server.PlayOneShot(AudioTestUtil.Constant(0.25f, 5f), bus: "SFX");
        server.PlayOneShot(AudioTestUtil.Constant(0.5f, 5f), bus: "UI", processMode: ProcessMode.Always);
        Assert.Equal(0.75f, AudioTestUtil.Render(server, 512, tree)[1000], 3);
        tree.Paused = true;
        Assert.Equal(0.5f, AudioTestUtil.Render(server, 512, tree)[1000], 3); // the menu click keeps playing

        // A pausable sound started while paused waits (silently) for the unpause.
        server.PlayOneShot(AudioTestUtil.Constant(0.125f, 5f), bus: "SFX");
        server.Flush();
        var capture = new float[1024];
        server.RenderNullDevice(512, capture);
        Assert.Equal(0.5f, capture[1], 3);
        Assert.Equal(0.5f, capture[1000], 3);
        tree.Paused = false;
        Assert.Equal(0.875f, AudioTestUtil.Render(server, 512, tree)[1000], 3);
        tree.Shutdown();
    }

    [Fact]
    public void SeekAndPlaybackPositionWorkOnClips()
    {
        using var server = AudioTestUtil.CreateServer();
        var sound = server.PlayOneShot(AudioTestUtil.Sine(440, 4f));
        AudioTestUtil.Render(server, Rate / 4);
        server.Process(AudioTestUtil.Frame);
        Assert.Equal(0.25, server.GetPlaybackPosition(sound), 2);
        server.Seek(sound, 3);
        AudioTestUtil.Render(server, Rate / 4);
        Assert.Equal(3.25, server.GetPlaybackPosition(sound), 2);
    }

    [Fact]
    public void StreamedAndMemoryPlaybackProduceTheSameSamples()
    {
        using var server = AudioTestUtil.CreateServer();
        const string file = "sine440_mono16_44k.wav"; // 44.1 kHz: both paths resample to 48 kHz
        var memory = new AudioStream { File = AudioTestUtil.Asset(file), LoadMode = AudioLoadMode.Memory };
        var streamed = new AudioStream { File = AudioTestUtil.Asset(file), LoadMode = AudioLoadMode.Stream };

        var handle = server.PlayOneShot(memory);
        var fromMemory = AudioTestUtil.Render(server, 8192);
        server.Stop(handle);
        AudioTestUtil.Render(server, 1024); // let the stop fade finish

        server.PlayOneShot(streamed);
        server.Flush();
        Assert.True(server.WaitForStreams(8192 + 64, TimeSpan.FromSeconds(5))); // decoded ahead of the first block
        var fromStream = AudioTestUtil.Render(server, 8192);

        Assert.True(AudioTestUtil.Peak(fromStream, 0) > 0.45f);
        for (var i = 0; i < fromMemory.Length; i++)
            Assert.True(Math.Abs(fromMemory[i] - fromStream[i]) < 1e-3f, $"sample {i}: {fromMemory[i]} vs {fromStream[i]}");
    }

    [Fact]
    public void BusLayoutsSaveLoadAndApply()
    {
        var project = Path.Combine(Path.GetTempPath(), "mf-audio-layout", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        var previous = AssetDatabase.Current;
        try
        {
            AssetDatabase.Current = new AssetDatabase(project);
            ResourceLoader.ClearCache();
            using (var server = AudioTestUtil.CreateServer())
            {
                server.GetBus("Music")!.VolumeDb = -12f;
                server.GetBus("UI")!.Mute = true;
                var layout = server.GetBusLayout();
                layout.Buses.Add(new AudioBusInfo
                {
                    Name = "Reverb",
                    Send = "SFX",
                    MaxVoices = 2,
                    Effects = [new AudioEffectReverb { RoomSize = 0.8f }, new AudioEffectLowPass { CutoffHz = 3000 }],
                });
                server.ApplyBusLayout(layout);
                Assert.Equal(6, server.Buses.Count);
                Assert.Equal(2, server.GetBus("Reverb")!.Effects.Count);
                server.SaveBusLayout("Assets/Settings/AudioBusLayout.mfres");
            }

            Assert.True(File.Exists(Path.Combine(project, "Assets", "Settings", "AudioBusLayout.mfres")));
            ResourceLoader.ClearCache();
            using (var reloaded = AudioServer.Create(new AudioOptions
            {
                Device = AudioDeviceMode.NullManual,
                BusLayoutPath = "Assets/Settings/AudioBusLayout.mfres",
            }))
            {
                Assert.Equal(-12f, reloaded.GetBus("Music")!.VolumeDb);
                Assert.True(reloaded.GetBus("UI")!.Mute);
                var reverb = reloaded.GetBus("Reverb")!;
                Assert.Equal("SFX", reverb.Send);
                Assert.Equal(0.8f, Assert.IsType<AudioEffectReverb>(reverb.Effects[0]).RoomSize);
                Assert.Equal(3000f, Assert.IsType<AudioEffectLowPass>(reverb.Effects[1]).CutoffHz);

                // The effect chain processes the bus: a voice on it still plays (through reverb + low-pass).
                reloaded.PlayOneShot(AudioTestUtil.Sine(200f, 1f), bus: "Reverb");
                Assert.True(AudioTestUtil.Peak(AudioTestUtil.Render(reloaded, Rate / 10), 0) > 0.05f);
            }
        }
        finally
        {
            ResourceLoader.ClearCache();
            AssetDatabase.Current = previous;
            Directory.Delete(project, recursive: true);
        }
    }

    [Fact]
    public void ApplyingALayoutStopsVoicesAndRetiresTheOldGraph()
    {
        using var server = AudioTestUtil.CreateServer();
        var tone = AudioTestUtil.Constant(0.5f, 5f);
        var sound = server.PlayOneShot(tone);
        AudioTestUtil.Render(server, 512);

        var layout = AudioBusLayout.CreateDefault();
        layout.Buses.RemoveAt(4); // drop Voice
        server.ApplyBusLayout(layout);
        Assert.False(server.IsPlaying(sound));
        Assert.Equal(4, server.Buses.Count);
        Assert.Equal(0f, AudioTestUtil.Render(server, 512)[1000]);

        server.PlayOneShot(tone); // on the new graph
        Assert.Equal(0.5f, AudioTestUtil.Render(server, 512)[1000], 3);
        Assert.Throws<ArgumentException>(() => server.ApplyBusLayout(new AudioBusLayout()));
    }

    [Fact]
    public void UnknownBusesFallBackToMasterAndInvalidStreamsAreIgnored()
    {
        using var server = AudioTestUtil.CreateServer();
        var handle = server.PlayOneShot(AudioTestUtil.Constant(0.5f, 1f), bus: "Nope");
        Assert.True(handle.IsValid);
        Assert.Equal(0.5f, AudioTestUtil.Render(server, 512)[1000], 3);
        Assert.Equal(1, server.Master.ActiveVoices);

        var broken = new AudioStream { File = "Assets/Audio/does-not-exist.ogg" };
        Assert.False(server.PlayOneShot(broken).IsValid);
    }
}
